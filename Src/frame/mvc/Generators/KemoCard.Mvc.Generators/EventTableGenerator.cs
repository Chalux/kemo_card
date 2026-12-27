using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace KemoCard.Mvc.Generators;

/// <summary>
/// 解析带 <c>[EventTable]</c> 的 partial 表类与其枚举上的 <c>[EventPayload]</c> 标注，
/// 生成 <c>EventKey</c> 静态字段以及对应 Mod 的 On*/Notify* 包装方法。
/// </summary>
/// <remarks>
/// 固定约定：框架 MVC 核心命名空间为 <c>KemoCard.Frame.Mvc</c>（重命名该命名空间时需同步更新本常量）。
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class EventTableGenerator : IIncrementalGenerator
{
    private const string MvcNamespace = "KemoCard.Frame.Mvc";
    private const string EventTableAttributeName = MvcNamespace + ".EventTableAttribute";
    private const string EventPayloadAttributeName = MvcNamespace + ".EventPayloadAttribute";
    private const string BaseModFullName = MvcNamespace + ".BaseMod";

    private static readonly DiagnosticDescriptor NotPartial = new(
        "KMV001",
        "事件表必须是 partial",
        "事件表 '{0}' 标注了 [EventTable]，但未声明为 partial，无法生成 EventKey 字段",
        "KemoCard.Mvc",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NotEnum = new(
        "KMV002",
        "EventTable 的 EnumType 必须是枚举",
        "事件表 '{0}' 的 EnumType 参数 '{1}' 不是枚举类型",
        "KemoCard.Mvc",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NotBaseMod = new(
        "KMV003",
        "EventTable 的 ModType 必须派生自 BaseMod",
        "事件表 '{0}' 的 ModType 参数 '{1}' 不是 BaseMod 的子类",
        "KemoCard.Mvc",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NoEvents = new(
        "KMV004",
        "事件表没有可生成的事件",
        "事件表 '{0}' 对应的枚举 '{1}' 没有任何带 [EventPayload] 的成员",
        "KemoCard.Mvc",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NotStatic = new(
        "KMV005",
        "事件表必须是 static 类",
        "事件表 '{0}' 标注了 [EventTable]，必须声明为 static partial class",
        "KemoCard.Mvc",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor ModNotPartial = new(
        "KMV006",
        "EventTable 的 ModType 必须是 partial",
        "事件表 '{0}' 的 ModType '{1}' 未声明为 partial，无法生成事件包装方法",
        "KemoCard.Mvc",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NestedType = new(
        "KMV007",
        "事件表与 ModType 不能是嵌套类型",
        "事件表 '{0}' 的 {1} '{2}' 嵌套在另一类型中，无法生成顶层 partial 声明",
        "KemoCard.Mvc",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InvalidPayload = new(
        "KMV008",
        "枚举成员上的 [EventPayload] 声明无效",
        "事件枚举成员 '{0}' 的 [EventPayload] 声明无效：{1}",
        "KemoCard.Mvc",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor DuplicatePayloadConflict = new(
        "KMV009",
        "同值枚举成员声明了冲突的载荷类型",
        "事件枚举 '{0}' 的同值成员 '{1}' 与 '{2}' 声明了不同的载荷类型，已跳过 '{1}'",
        "KemoCard.Mvc",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor CrossAssemblyMod = new(
        "KMV010",
        "EventTable 的 ModType 必须与事件表在同一程序集",
        "事件表 '{0}' 的 ModType '{1}' 定义在程序集 '{2}'，与事件表程序集 '{3}' 不同，无法生成 partial 扩展方法",
        "KemoCard.Mvc",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var models = context.SyntaxProvider.ForAttributeWithMetadataName(
            EventTableAttributeName,
            predicate: static (node, _) => node is ClassDeclarationSyntax,
            transform: static (ctx, cancellationToken) => Transform(ctx, cancellationToken))
            .Where(static m => m is not null)
            .Select(static (m, _) => m!);

        context.RegisterSourceOutput(models, static (spc, model) =>
        {
            foreach (var diagnostic in model.Diagnostics)
            {
                spc.ReportDiagnostic(diagnostic.ToDiagnostic());
            }

            if (!model.HasSources)
            {
                return;
            }

            string hintPrefix = string.IsNullOrEmpty(model.TableNamespace)
                ? string.Empty
                : model.TableNamespace + ".";
            string tableHint = $"{hintPrefix}{model.TableName}.EventKeys.g.cs";
            string modHint = $"{hintPrefix}{model.TableName}.{model.ModName}.ModEvents.g.cs";

            spc.AddSource(tableHint, SourceText.From(BuildTableSource(model), Encoding.UTF8));
            spc.AddSource(modHint, SourceText.From(BuildModSource(model), Encoding.UTF8));
        });
    }

    private static TableGen? Transform(GeneratorAttributeSyntaxContext ctx, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ctx.TargetSymbol is not INamedTypeSymbol tableSymbol)
        {
            return null;
        }

        var attribute = ctx.Attributes[0];
        if (attribute.ConstructorArguments.Length < 2)
        {
            return null;
        }

        var diagnostics = new List<DiagnosticInfo>();
        var tableDisplay = tableSymbol.ToDisplayString();
        var location = DiagnosticInfo.From(tableSymbol);
        bool structuralValid = true;

        if (tableSymbol.ContainingType is not null)
        {
            diagnostics.Add(new DiagnosticInfo(NestedType, location, tableDisplay, "事件表类", tableDisplay));
            structuralValid = false;
        }

        if (!tableSymbol.IsStatic)
        {
            diagnostics.Add(new DiagnosticInfo(NotStatic, location, tableDisplay));
            structuralValid = false;
        }

        bool isPartial = IsPartialDeclaration(tableSymbol, cancellationToken);
        if (!isPartial)
        {
            diagnostics.Add(new DiagnosticInfo(NotPartial, location, tableDisplay));
            structuralValid = false;
        }

        if (tableSymbol.Arity > 0)
        {
            diagnostics.Add(new DiagnosticInfo(InvalidPayload, location, tableDisplay, "事件表类不能是泛型类"));
            structuralValid = false;
        }

        var enumArgSymbol = attribute.ConstructorArguments[0].Value as ITypeSymbol;
        var enumSymbol = enumArgSymbol as INamedTypeSymbol;
        var modArgSymbol = attribute.ConstructorArguments[1].Value as ITypeSymbol;
        var modSymbol = modArgSymbol as INamedTypeSymbol;

        if (enumSymbol is null || enumSymbol.TypeKind != TypeKind.Enum)
        {
            diagnostics.Add(new DiagnosticInfo(NotEnum, location, tableDisplay, enumArgSymbol?.ToDisplayString() ?? "<null>"));
            return new TableGen(diagnostics);
        }

        if (modSymbol is null || !DerivesFromBaseMod(modSymbol))
        {
            diagnostics.Add(new DiagnosticInfo(
                NotBaseMod,
                modSymbol is not null ? DiagnosticInfo.From(modSymbol) : location,
                tableDisplay,
                modArgSymbol?.ToDisplayString() ?? "<null>"));
            return new TableGen(diagnostics);
        }

        if (modSymbol.Arity > 0)
        {
            diagnostics.Add(new DiagnosticInfo(
                InvalidPayload,
                DiagnosticInfo.From(modSymbol),
                modSymbol.ToDisplayString(),
                "ModType 不能是泛型类"));
            structuralValid = false;
        }

        if (modSymbol.ContainingType is not null)
        {
            diagnostics.Add(new DiagnosticInfo(
                NestedType, DiagnosticInfo.From(modSymbol), tableDisplay, "ModType", modSymbol.ToDisplayString()));
            structuralValid = false;
        }

        if (!IsPartialDeclaration(modSymbol, cancellationToken))
        {
            diagnostics.Add(new DiagnosticInfo(ModNotPartial, DiagnosticInfo.From(modSymbol), tableDisplay, modSymbol.ToDisplayString()));
            structuralValid = false;
        }

        if (!SymbolEqualityComparer.Default.Equals(modSymbol.ContainingAssembly, tableSymbol.ContainingAssembly))
        {
            diagnostics.Add(new DiagnosticInfo(
                CrossAssemblyMod,
                DiagnosticInfo.From(modSymbol),
                tableDisplay,
                modSymbol.ToDisplayString(),
                modSymbol.ContainingAssembly.Name,
                tableSymbol.ContainingAssembly.Name));
            structuralValid = false;
        }

        var events = new List<EventEntry>();
        var payloadByValue = new Dictionary<int, (string FieldName, ITypeSymbol Payload)>();
        var invalidPayloadSeen = false;
        var enumFq = enumSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        foreach (var member in enumSymbol.GetMembers())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (member is not IFieldSymbol { IsConst: true } field)
            {
                continue;
            }

            var fieldLocation = DiagnosticInfo.From(field);
            EventPayloadAttributeInfo? payloadInfo = null;
            foreach (var attr in field.GetAttributes())
            {
                if (attr.AttributeClass?.ToDisplayString() != EventPayloadAttributeName)
                {
                    continue;
                }

                if (attr.ConstructorArguments.Length != 1
                    || attr.ConstructorArguments[0].Value is not ITypeSymbol payloadSymbol
                    || !IsValidPayloadType(payloadSymbol, out var payloadReason))
                {
                    invalidPayloadSeen = true;
                    diagnostics.Add(new DiagnosticInfo(
                        InvalidPayload,
                        fieldLocation,
                        $"{enumSymbol.ToDisplayString()}.{field.Name}",
                        attr.ConstructorArguments.Length == 1 && attr.ConstructorArguments[0].Value is ITypeSymbol badSym
                            ? GetInvalidPayloadReason(badSym)
                            : "需要一个有效的 CLR 类型参数"));
                    payloadInfo = null;
                    break;
                }

                payloadInfo = new EventPayloadAttributeInfo(payloadSymbol);
                break;
            }

            if (payloadInfo is not { } payload)
            {
                continue;
            }

            var eventId = ConvertToEventId(field.ConstantValue);
            if (payloadByValue.TryGetValue(eventId, out var existingPayload))
            {
                if (!SymbolEqualityComparer.Default.Equals(existingPayload.Payload, payload.Payload))
                {
                    diagnostics.Add(new DiagnosticInfo(
                        DuplicatePayloadConflict,
                        fieldLocation,
                        enumSymbol.ToDisplayString(),
                        field.Name,
                        existingPayload.FieldName));
                    continue;
                }
            }
            else
            {
                payloadByValue[eventId] = (field.Name, payload.Payload);
            }

            var escapedName = EscapeIdentifier(field.Name);
            events.Add(new EventEntry(
                field.Name,
                escapedName,
                payload.Payload.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                $"{enumFq}.{escapedName}"));
        }

        if (events.Count == 0)
        {
            if (!invalidPayloadSeen)
            {
                diagnostics.Add(new DiagnosticInfo(NoEvents, location, tableDisplay, enumSymbol.ToDisplayString()));
            }
            return new TableGen(diagnostics);
        }

        if (!structuralValid)
        {
            return new TableGen(diagnostics);
        }

        var tableNamespace = tableSymbol.ContainingNamespace.IsGlobalNamespace
            ? null
            : tableSymbol.ContainingNamespace.ToDisplayString();
        var modNamespace = modSymbol.ContainingNamespace.IsGlobalNamespace
            ? null
            : modSymbol.ContainingNamespace.ToDisplayString();
        var tableFq = tableSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        return new TableGen(diagnostics)
        {
            TableNamespace = tableNamespace,
            TableName = tableSymbol.Name,
            ModNamespace = modNamespace,
            ModName = modSymbol.Name,
            TableFq = tableFq,
            Events = events.ToImmutableArray(),
            HasSources = true,
        };
    }

    private static bool IsValidPayloadType(ITypeSymbol type, out string reason)
    {
        reason = GetInvalidPayloadReason(type);
        return reason.Length == 0;
    }

    private static string GetInvalidPayloadReason(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Error)
            return "无法解析该类型";
        if (type.SpecialType == SpecialType.System_Void)
            return "载荷类型不能为 void";
        if (type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer)
            return "载荷类型不能为指针";
        if (type.IsRefLikeType)
            return "载荷类型不能为 ref struct";
        if (type is INamedTypeSymbol { IsUnboundGenericType: true })
            return "载荷类型不能为开放泛型类型";
        return string.Empty;
    }

    private static int ConvertToEventId(object? value) => value switch
    {
        byte b => b,
        sbyte sb => sb,
        short s => s,
        ushort us => us,
        int i => i,
        uint ui => unchecked((int)ui),
        long l => unchecked((int)l),
        ulong ul => unchecked((int)ul),
        _ => 0,
    };

    private static string EscapeIdentifier(string name)
    {
        var kind = Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetKeywordKind(name);
        return kind != Microsoft.CodeAnalysis.CSharp.SyntaxKind.None ? "@" + name : name;
    }

    private static bool IsPartialDeclaration(INamedTypeSymbol symbol, CancellationToken cancellationToken)
    {
        foreach (var reference in symbol.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax(cancellationToken) is ClassDeclarationSyntax cds &&
                cds.Modifiers.Any(Microsoft.CodeAnalysis.CSharp.SyntaxKind.PartialKeyword))
            {
                return true;
            }
        }
        return false;
    }

    private static bool DerivesFromBaseMod(INamedTypeSymbol symbol)
    {
        for (var current = symbol.BaseType; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == BaseModFullName)
            {
                return true;
            }
        }
        return false;
    }

    private static string BuildTableSource(TableGen model)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        var indent = AppendNamespaceOpen(sb, model.TableNamespace);
        sb.AppendLine($"{indent}static partial class {model.TableName}");
        sb.AppendLine($"{indent}{{");
        foreach (var e in model.Events)
        {
            sb.AppendLine($"{indent}    public static readonly global::{MvcNamespace}.EventKey<{e.PayloadFq}> {e.EscapedName}");
            sb.AppendLine($"{indent}        = new(unchecked((int){e.EnumMemberFq}));");
        }
        sb.AppendLine($"{indent}}}");
        AppendNamespaceClose(sb, model.TableNamespace);
        return sb.ToString();
    }

    private static string BuildModSource(TableGen model)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        var indent = AppendNamespaceOpen(sb, model.ModNamespace);
        sb.AppendLine($"{indent}partial class {model.ModName}");
        sb.AppendLine($"{indent}{{");
        foreach (var e in model.Events)
        {
            var listener = $"global::{MvcNamespace}.IEventListener<{e.PayloadFq}>";
            sb.AppendLine($"{indent}    public {listener} On{e.RawName}(");
            sb.AppendLine($"{indent}        global::System.Action<{e.PayloadFq}, {listener}> handler,");
            sb.AppendLine($"{indent}        object? caller = null)");
            sb.AppendLine($"{indent}        => InternalBus.On({model.TableFq}.{e.EscapedName}, handler, caller);");
            sb.AppendLine();
            sb.AppendLine($"{indent}    public void Notify{e.RawName}({e.PayloadFq} payload)");
            sb.AppendLine($"{indent}        => InternalBus.Send({model.TableFq}.{e.EscapedName}, payload);");
            sb.AppendLine();
        }
        sb.AppendLine($"{indent}}}");
        AppendNamespaceClose(sb, model.ModNamespace);
        return sb.ToString();
    }

    private static string AppendNamespaceOpen(StringBuilder sb, string? ns)
    {
        if (ns is null)
        {
            return string.Empty;
        }
        sb.AppendLine($"namespace {ns}");
        sb.AppendLine("{");
        return "    ";
    }

    private static void AppendNamespaceClose(StringBuilder sb, string? ns)
    {
        if (ns is not null)
        {
            sb.AppendLine("}");
        }
    }

    private readonly struct EventPayloadAttributeInfo(ITypeSymbol payload)
    {
        public ITypeSymbol Payload { get; } = payload;
    }

    private readonly struct EventEntry(string rawName, string escapedName, string payloadFq, string enumMemberFq) : IEquatable<EventEntry>
    {
        public string RawName { get; } = rawName;
        public string EscapedName { get; } = escapedName;
        public string PayloadFq { get; } = payloadFq;
        public string EnumMemberFq { get; } = enumMemberFq;

        public bool Equals(EventEntry other) =>
            string.Equals(RawName, other.RawName, StringComparison.Ordinal)
            && string.Equals(EscapedName, other.EscapedName, StringComparison.Ordinal)
            && string.Equals(PayloadFq, other.PayloadFq, StringComparison.Ordinal)
            && string.Equals(EnumMemberFq, other.EnumMemberFq, StringComparison.Ordinal);

        public override bool Equals(object? obj) => obj is EventEntry other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = RawName?.GetHashCode() ?? 0;
                hash = (hash * 397) ^ (EscapedName?.GetHashCode() ?? 0);
                hash = (hash * 397) ^ (PayloadFq?.GetHashCode() ?? 0);
                hash = (hash * 397) ^ (EnumMemberFq?.GetHashCode() ?? 0);
                return hash;
            }
        }
    }

    private sealed class TableGen : IEquatable<TableGen>
    {
        public TableGen(List<DiagnosticInfo> diagnostics)
        {
            Diagnostics = diagnostics.ToImmutableArray();
        }

        public ImmutableArray<DiagnosticInfo> Diagnostics { get; }
        public string? TableNamespace { get; set; }
        public string TableName { get; set; } = string.Empty;
        public string? ModNamespace { get; set; }
        public string ModName { get; set; } = string.Empty;
        public string TableFq { get; set; } = string.Empty;
        public ImmutableArray<EventEntry> Events { get; set; } = ImmutableArray<EventEntry>.Empty;
        public bool HasSources { get; set; }

        public bool Equals(TableGen? other)
        {
            if (other is null) return false;
            if (ReferenceEquals(this, other)) return true;

            return HasSources == other.HasSources
                && string.Equals(TableNamespace, other.TableNamespace, StringComparison.Ordinal)
                && string.Equals(TableName, other.TableName, StringComparison.Ordinal)
                && string.Equals(ModNamespace, other.ModNamespace, StringComparison.Ordinal)
                && string.Equals(ModName, other.ModName, StringComparison.Ordinal)
                && string.Equals(TableFq, other.TableFq, StringComparison.Ordinal)
                && DiagnosticsEquals(other.Diagnostics)
                && EventsEqual(other.Events);
        }

        private bool DiagnosticsEquals(ImmutableArray<DiagnosticInfo> other)
        {
            if (Diagnostics.Length != other.Length) return false;
            for (int i = 0; i < Diagnostics.Length; i++)
            {
                if (!Diagnostics[i].Equals(other[i])) return false;
            }
            return true;
        }

        private bool EventsEqual(ImmutableArray<EventEntry> other)
        {
            if (Events.Length != other.Length) return false;
            for (int i = 0; i < Events.Length; i++)
            {
                if (!Events[i].Equals(other[i])) return false;
            }
            return true;
        }

        public override bool Equals(object? obj) => obj is TableGen other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = HasSources.GetHashCode();
                hash = (hash * 397) ^ (TableNamespace?.GetHashCode() ?? 0);
                hash = (hash * 397) ^ (TableName?.GetHashCode() ?? 0);
                hash = (hash * 397) ^ (ModNamespace?.GetHashCode() ?? 0);
                hash = (hash * 397) ^ (ModName?.GetHashCode() ?? 0);
                hash = (hash * 397) ^ (TableFq?.GetHashCode() ?? 0);
                hash = (hash * 397) ^ Diagnostics.Length;
                hash = (hash * 397) ^ Events.Length;
                return hash;
            }
        }
    }
}