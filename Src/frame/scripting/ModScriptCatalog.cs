using KemoCard.Frame.Content;

namespace KemoCard.Frame.Scripting;

public sealed class ModScriptCatalog
{
    private readonly Dictionary<string, (string FolderPath, string ContentRoot, string DisplayNameKey)> _byModId =
        new(StringComparer.Ordinal);
    private int _version;

    internal int Version => Volatile.Read(ref _version);

    public void Rebuild(IReadOnlyList<DiscoveredModEntry> activeMods)
    {
        _byModId.Clear();
        foreach (var entry in activeMods)
        {
            var manifest = entry.Manifest;
            var modId = manifest?.ModId;
            if (manifest is null || string.IsNullOrWhiteSpace(modId))
            {
                continue;
            }

            var contentRoot = string.IsNullOrWhiteSpace(manifest.ContentRoot)
                ? "content"
                : manifest.ContentRoot;
            _byModId[modId] = (entry.FolderPath, contentRoot, manifest.DisplayName ?? string.Empty);
        }

        Interlocked.Increment(ref _version);
    }

    public bool TryGetFolderPath(string? modId, out string folderPath)
    {
        if (!string.IsNullOrEmpty(modId) && _byModId.TryGetValue(modId, out var entry))
        {
            folderPath = entry.FolderPath;
            return true;
        }

        folderPath = null!;
        return false;
    }

    public bool TryGetContentRootPath(string? modId, out string contentRootPath)
    {
        if (!string.IsNullOrEmpty(modId) && _byModId.TryGetValue(modId, out var entry))
        {
            contentRootPath = Path.Combine(entry.FolderPath, entry.ContentRoot);
            return true;
        }

        contentRootPath = null!;
        return false;
    }

    public bool TryGetDisplayNameKey(string? modId, out string displayNameKey)
    {
        if (!string.IsNullOrEmpty(modId) && _byModId.TryGetValue(modId, out var entry))
        {
            displayNameKey = entry.DisplayNameKey;
            return true;
        }

        displayNameKey = null!;
        return false;
    }
}
