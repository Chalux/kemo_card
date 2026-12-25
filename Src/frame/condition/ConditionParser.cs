using System.Text.Json;

namespace KemoCard.Frame.Condition;

public static class ConditionParser
{
    /// <summary>
    /// 条件表达式最大嵌套层数：限制数组递归，避免恶意/错误配置的深层嵌套触发栈溢出。
    /// </summary>
    public const int MaxDepth = 64;

    public static bool TryParse<TContext>(
        JsonElement element,
        ConditionRegistry<TContext> registry,
        string sourcePath,
        out ConditionNode? expression,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(registry);
        sourcePath ??= "";

        return TryParseNode(element, registry, sourcePath, depth: 0, out expression, out error);
    }

    private static bool TryParseNode<TContext>(
        JsonElement element,
        ConditionRegistry<TContext> registry,
        string path,
        int depth,
        out ConditionNode? expression,
        out string? error)
    {
        if (depth > MaxDepth)
        {
            expression = null;
            error = $"{path}: 条件表达式嵌套过深（超过 {MaxDepth} 层）";
            return false;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                return TryParseAndObject(element, registry, path, out expression, out error);
            case JsonValueKind.Array:
                return TryParseOrArray(element, registry, path, depth, out expression, out error);
            default:
                expression = null;
                error = $"{path}: 条件表达式须为对象或数组，实际为 {element.ValueKind}";
                return false;
        }
    }

    private static bool TryParseAndObject<TContext>(
        JsonElement obj,
        ConditionRegistry<TContext> registry,
        string path,
        out ConditionNode? expression,
        out string? error)
    {
        var children = new List<ConditionNode>();
        var seenTypeIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prop in obj.EnumerateObject())
        {
            var typeId = prop.Name;
            var leafPath = $"{path}.{typeId}";
            if (!seenTypeIds.Add(typeId))
            {
                expression = null;
                error = $"{leafPath}: AND 对象内 CondType '{typeId}' 不可重复";
                return false;
            }

            if (!registry.TryGet(typeId, out var handler) || handler is null)
            {
                expression = null;
                error = $"{leafPath}: 未知 CondType '{typeId}'";
                return false;
            }

            if (!handler.TryParse(prop.Value, leafPath, out var args, out var parseError))
            {
                expression = null;
                error = parseError ?? $"{leafPath}: 参数解析失败";
                return false;
            }

            children.Add(new LeafNode(typeId, args!));
        }

        // 空 AND 按规格为真（无门槛）。
        expression = new AndNode(children);
        error = null;
        return true;
    }

    private static bool TryParseOrArray<TContext>(
        JsonElement arr,
        ConditionRegistry<TContext> registry,
        string path,
        int depth,
        out ConditionNode? expression,
        out string? error)
    {
        if (arr.GetArrayLength() == 0)
        {
            // 空的 OR 节点运行时恒为假，几乎必然是漏填的条件配置；解析期直接报错，
            // 避免静默生成永不通过的条件而无任何来源路径提示。
            expression = null;
            error = $"{path}: OR 数组不能为空（至少需要一个条件元素）";
            return false;
        }

        var children = new List<ConditionNode>();
        var index = 0;
        foreach (var item in arr.EnumerateArray())
        {
            var childPath = $"{path}[{index}]";
            if (!TryParseNode(item, registry, childPath, depth + 1, out var child, out error))
            {
                expression = null;
                return false;
            }

            children.Add(child!);
            index++;
        }

        expression = new OrNode(children);
        error = null;
        return true;
    }
}
