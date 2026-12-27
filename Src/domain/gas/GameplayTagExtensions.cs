using KemoCard.Frame.Gas;

namespace KemoCard.Domain.Gas;

/// <summary>
/// 领域层免疫标签语义扩展：将业务 <c>immunity.*</c> 前缀约定与纯框架标签容器解耦。
/// </summary>
public static class GameplayTagExtensions
{
    public const string ImmunityPrefix = "immunity.";

    /// <summary>
    /// 目标是否对 <paramref name="categoryTag"/> 免疫。
    /// 规范化查询为 <c>immunity.&lt;category&gt;</c>，并反向匹配已持有标签是否为查询本身或其祖先。
    /// </summary>
    public static bool HasImmunityTo(this GameplayTagContainer tags, string categoryTag)
    {
        ArgumentNullException.ThrowIfNull(tags);
        if (string.IsNullOrWhiteSpace(categoryTag))
            return false;

        var immunityTag = categoryTag.StartsWith(ImmunityPrefix, StringComparison.Ordinal)
            ? categoryTag
            : $"{ImmunityPrefix}{categoryTag}";

        return tags.HasAncestorTag(immunityTag);
    }
}