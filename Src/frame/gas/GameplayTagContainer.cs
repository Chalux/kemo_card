namespace KemoCard.Frame.Gas;

public sealed class GameplayTagContainer
{
    private readonly HashSet<string> _inherentTags = new(StringComparer.Ordinal);
    private readonly HashSet<string> _grantedTags = new(StringComparer.Ordinal);

    public event Action? InherentTagsChanged;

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

        if (_inherentTags.Contains(queryTag) || _grantedTags.Contains(queryTag))
            return true;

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
    /// 当前是否持有 <paramref name="queryTag"/> 本身或其任意祖先标签
    /// （如持有 <c>a.b</c> 可匹配查询 <c>a.b.c</c>，持有窄标签不会误匹配广义分类 <c>a</c>）。
    /// </summary>
    public bool HasAncestorTag(string queryTag)
    {
        if (string.IsNullOrWhiteSpace(queryTag))
            return false;

        if (_inherentTags.Contains(queryTag) || _grantedTags.Contains(queryTag))
            return true;

        foreach (var ownedTag in _inherentTags)
        {
            if (GameplayTag.Matches(queryTag, ownedTag))
                return true;
        }

        foreach (var ownedTag in _grantedTags)
        {
            if (GameplayTag.Matches(queryTag, ownedTag))
                return true;
        }

        return false;
    }
}