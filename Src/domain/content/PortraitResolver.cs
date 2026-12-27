using KemoCard.Frame.Content;
using KemoCard.Domain.Content.Definitions;

namespace KemoCard.Domain.Content;

public static class PortraitResolver
{
    public static CharacterPortraitsDto NormalizePortraits(CharacterDto character)
    {
        ArgumentNullException.ThrowIfNull(character);

        var neutralKey = nameof(EPortraitKey.Neutral);

        if (character.Portraits is null)
        {
            if (string.IsNullOrEmpty(character.ArtPath))
                return new CharacterPortraitsDto();

            return new CharacterPortraitsDto
            {
                Default = neutralKey,
                Entries =
                [
                    new PortraitEntryDto { Key = neutralKey, Path = character.ArtPath },
                ],
            };
        }

        var portraits = character.Portraits;
        var entries = portraits.Entries ?? [];
        if (string.IsNullOrEmpty(character.ArtPath))
        {
            return portraits;
        }

        var hasNeutral = entries.Any(entry =>
            entry is not null
            && string.Equals(entry.Key, neutralKey, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(entry.Path));
        if (hasNeutral)
            return portraits;

        var updatedEntries = new List<PortraitEntryDto>(entries.Count + 1);
        foreach (var entry in entries)
        {
            if (entry is not null)
            {
                updatedEntries.Add(entry);
            }
        }

        updatedEntries.Add(new PortraitEntryDto { Key = neutralKey, Path = character.ArtPath });
        return new CharacterPortraitsDto
        {
            Default = string.IsNullOrWhiteSpace(portraits.Default) ? neutralKey : portraits.Default,
            Entries = updatedEntries,
            Routes = portraits.Routes ?? new Dictionary<string, string>(StringComparer.Ordinal),
        };
    }

    public static string ResolveByRoute(
        CharacterDto character,
        string routeKey,
        Func<string, bool> pathExists)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(routeKey);
        ArgumentNullException.ThrowIfNull(pathExists);

        var portraits = NormalizePortraits(character);
        var neutralKey = nameof(EPortraitKey.Neutral);
        var fallbackKey = string.IsNullOrWhiteSpace(portraits.Default) ? neutralKey : portraits.Default;

        if (portraits.Routes is null || !portraits.Routes.TryGetValue(routeKey, out var targetKey) ||
            string.IsNullOrWhiteSpace(targetKey))
            return ResolveByKeyNormalized(portraits, fallbackKey, pathExists);

        return ResolveByKeyNormalized(portraits, targetKey, pathExists);
    }

    public static string ResolveByKey(
        CharacterDto character,
        string portraitKey,
        Func<string, bool> pathExists)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(portraitKey);
        ArgumentNullException.ThrowIfNull(pathExists);

        var portraits = NormalizePortraits(character);
        return ResolveByKeyNormalized(portraits, portraitKey, pathExists);
    }

    private static string ResolveByKeyNormalized(
        CharacterPortraitsDto portraits,
        string portraitKey,
        Func<string, bool> pathExists)
    {
        var neutralKey = nameof(EPortraitKey.Neutral);
        var defaultKey = string.IsNullOrWhiteSpace(portraits.Default) ? neutralKey : portraits.Default;
        var tried = new HashSet<string>(StringComparer.Ordinal);

        if (TryResolveKey(portraits, portraitKey, pathExists, tried, out var path))
            return path;
        if (TryResolveKey(portraits, defaultKey, pathExists, tried, out path))
            return path;
        if (TryResolveKey(portraits, neutralKey, pathExists, tried, out path))
            return path;
        return "";
    }

    private static bool TryResolveKey(
        CharacterPortraitsDto portraits,
        string? key,
        Func<string, bool> pathExists,
        HashSet<string> tried,
        out string path)
    {
        path = "";
        if (string.IsNullOrWhiteSpace(key) || !tried.Add(key))
            return false;

        var candidate = FindPath(portraits, key);
        if (string.IsNullOrWhiteSpace(candidate) || !pathExists(candidate))
            return false;

        path = candidate;
        return true;
    }

    private static string? FindPath(CharacterPortraitsDto portraits, string key)
    {
        if (portraits.Entries is null)
            return null;

        foreach (var entry in portraits.Entries)
        {
            if (entry is not null && string.Equals(entry.Key, key, StringComparison.Ordinal))
                return entry.Path;
        }

        return null;
    }
}
