namespace KemoCard.Frame.Gas;

public sealed class GameplayTagContainer
{
    private readonly HashSet<string> _inherentTags = new(StringComparer.Ordinal);
    private readonly HashSet<string> _grantedTags = new(StringComparer.Ordinal);

    internal event Action? InherentTagsChanged;

    public void AddTag(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return;

        if (_inherentTags.Add(tag))
            InherentTagsChanged?.Invoke();
    }

    public void RemoveTag(string tag)
    {
        if (_inherentTags.Remove(tag))
            InherentTagsChanged?.Invoke();
    }

    public void AddGrantedTag(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return;

        _grantedTags.Add(tag);
    }

    public void ClearGrantedTags() => _grantedTags.Clear();

    public bool HasTag(string queryTag)
    {
        if (string.IsNullOrWhiteSpace(queryTag))
            return false;

        foreach (var ownedTag in _inherentTags)
        {
            if (GameplayTag.Matches(ownedTag, queryTag))
                return true;
        }

        foreach (var ownedTag in _grantedTags)
        {
            if (GameplayTag.Matches(ownedTag, queryTag))
                return true;
        }

        return false;
    }

    public bool HasAny(IEnumerable<string> queryTags)
    {
        foreach (var queryTag in queryTags)
        {
            if (HasTag(queryTag))
                return true;
        }

        return false;
    }

    public bool HasAll(IEnumerable<string> queryTags)
    {
        foreach (var queryTag in queryTags)
        {
            if (!HasTag(queryTag))
                return false;
        }

        return true;
    }

    /// <summary>
    /// 目标是否对 <paramref name="categoryTag"/> 免疫。
    /// </summary>
    /// <remarks>
    /// 规范化查询为 <c>immunity.&lt;category&gt;</c>，并反向匹配「已持有标签是查询本身或其祖先」：
    /// 持有 <c>immunity.debuff</c> 可拦 <c>immunity.debuff.poison</c>，但持有窄标签不会误拦广义分类；
    /// 目标自身获得的 <c>debuff.*</c> 标签不构成免疫。
    /// </remarks>
    internal bool HasImmunityTo(string categoryTag)
    {
        if (string.IsNullOrWhiteSpace(categoryTag))
            return false;

        var immunityTag = categoryTag.StartsWith("immunity.", StringComparison.Ordinal)
            ? categoryTag
            : $"immunity.{categoryTag}";

        foreach (var ownedTag in _inherentTags)
        {
            if (GameplayTag.Matches(immunityTag, ownedTag))
                return true;
        }

        foreach (var ownedTag in _grantedTags)
        {
            if (GameplayTag.Matches(immunityTag, ownedTag))
                return true;
        }

        return false;
    }
}