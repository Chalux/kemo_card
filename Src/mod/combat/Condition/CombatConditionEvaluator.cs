using System.Runtime.CompilerServices;
using System.Text.Json;
using KemoCard.Frame.Condition;
using KemoCard.Domain.Condition;
using KemoCard.Domain.Content.Definitions;

namespace KemoCard.Mod.Combat.Condition;

/// <summary>
/// 战斗条件求值入口（2026-09-26 抽共用）：效果 <c>conditions</c>、钩子/技能动作的
/// <c>targetFilter.condition</c>、buff 持有者条件都走这里，避免各写一套解析/判定。
/// </summary>
/// <remarks>
/// 未知类型 / 参数非法一律视为<b>不通过</b>（运行期保守失败）；内容准入阶段由
/// <c>ContentDefinitionValidator</c> 提前报错。
/// </remarks>
internal static class CombatConditionEvaluator
{
    private sealed record CachedCondition(ICondTypeHandler<ICombatCondContext>? Handler, object? Args, bool Ok);

    /// <summary>按条件定义对象缓存解析结果，避免每帧/每次触发重复序列化与解析参数 JSON。</summary>
    private static readonly ConditionalWeakTable<ConditionRefDto, CachedCondition> Cache = new();

    /// <summary>求值一组条件（AND）。空列表视为通过。</summary>
    public static bool Pass(
        IReadOnlyList<ConditionRefDto> conditions,
        ICombatCondContext context,
        string sourcePath)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        ArgumentNullException.ThrowIfNull(context);

        foreach (var condition in conditions)
        {
            if (!Pass(condition, context, $"{sourcePath}.{condition.Kind}"))
                return false;
        }

        return true;
    }

    /// <summary>求值单条条件。</summary>
    public static bool Pass(ConditionRefDto condition, ICombatCondContext context, string sourcePath)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(context);

        if (!ConditionDomains.Combat.TryGet(condition.Kind, out var handler) || handler is null)
            return false;

        var cached = Cache.GetValue(condition, target => ParseCondition(handler, target, sourcePath));
        if (!cached.Ok || cached.Handler is null || cached.Args is null)
            return false;

        return cached.Handler.Check(cached.Args, context).Passed;
    }

    private static CachedCondition ParseCondition(
        ICondTypeHandler<ICombatCondContext> handler,
        ConditionRefDto condition,
        string sourcePath)
    {
        var args = JsonSerializer.SerializeToElement(
            condition.Params ?? new Dictionary<string, object>(StringComparer.Ordinal));
        return handler.TryParse(args, sourcePath, out var parsedArgs, out _) && parsedArgs is not null
            ? new CachedCondition(handler, parsedArgs, true)
            : new CachedCondition(handler, null, false);
    }
}
