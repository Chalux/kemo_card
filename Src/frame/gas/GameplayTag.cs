namespace KemoCard.Frame.Gas;

public static class GameplayTag
{
    public static bool Matches(string ownedTag, string queryTag)
    {
        if (string.IsNullOrEmpty(ownedTag) || string.IsNullOrEmpty(queryTag))
            return false;

        if (string.Equals(ownedTag, queryTag, StringComparison.Ordinal))
            return true;

        // 避免 queryTag + "." 每次匹配都分配新字符串。
        return ownedTag.Length > queryTag.Length &&
            ownedTag[queryTag.Length] == '.' &&
            ownedTag.StartsWith(queryTag, StringComparison.Ordinal);
    }
}