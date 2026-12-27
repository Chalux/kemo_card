using KemoCard.Frame.Logging;
using System.Text.Json;

namespace KemoCard.Frame.Content;

public sealed class ContentModDiscovery
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public ContentModDiscoveryResult Scan(string modRootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRootDirectory);

        var validMods = new List<DiscoveredModEntry>();
        var skippedMods = new List<ModSkipEntry>();
        var seenModIds = new HashSet<string>(StringComparer.Ordinal);

        if (!Directory.Exists(modRootDirectory))
        {
            return new ContentModDiscoveryResult(validMods, skippedMods);
        }

        List<string> folderPaths;
        try
        {
            folderPaths = Directory.EnumerateDirectories(modRootDirectory)
                .OrderBy(static p => p, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning($"Failed to enumerate content mod directory '{modRootDirectory}': {ex.Message}", "ContentMod");
            skippedMods.Add(new ModSkipEntry(modRootDirectory, ModSkipReason.InvalidManifest, ex.Message));
            return new ContentModDiscoveryResult(validMods, skippedMods);
        }

        foreach (var folderPath in folderPaths)
        {
            var folderName = Path.GetFileName(folderPath);
            // 拷贝/替换过程的临时目录（ContentModBootstrap）不是可发现的内容 Mod。
            if (folderName.EndsWith(".staging", StringComparison.OrdinalIgnoreCase) ||
                folderName.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var manifestPath = Path.Combine(folderPath, "mod.json");
            if (!File.Exists(manifestPath))
            {
                skippedMods.Add(new ModSkipEntry(folderName, ModSkipReason.InvalidManifest, "mod.json missing"));
                continue;
            }

            ContentModManifestDto? manifest;
            try
            {
                var json = File.ReadAllText(manifestPath);
                manifest = JsonSerializer.Deserialize<ContentModManifestDto>(json, JsonOptions);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                skippedMods.Add(new ModSkipEntry(folderName, ModSkipReason.InvalidManifest, ex.Message));
                continue;
            }

            if (manifest is null
                || string.IsNullOrWhiteSpace(manifest.ModId)
                || string.Equals(manifest.ModId, "*", StringComparison.Ordinal)
                || !string.Equals(manifest.ModId, manifest.ModId.Trim(), StringComparison.Ordinal))
            {
                skippedMods.Add(new ModSkipEntry(folderName, ModSkipReason.InvalidManifest, "modId missing or invalid"));
                continue;
            }

            if (!IsContentRootInsideModFolder(folderPath, manifest.ContentRoot))
            {
                skippedMods.Add(new ModSkipEntry(
                    manifest.ModId,
                    ModSkipReason.InvalidManifest,
                    $"contentRoot '{manifest.ContentRoot}' escapes the mod folder"));
                continue;
            }

            if (!seenModIds.Add(manifest.ModId))
            {
                skippedMods.Add(new ModSkipEntry(manifest.ModId, ModSkipReason.DuplicateModId, folderName));
                continue;
            }

            validMods.Add(new DiscoveredModEntry(folderPath, manifest));
        }

        return new ContentModDiscoveryResult(validMods, skippedMods);
    }

    private static bool IsContentRootInsideModFolder(string folderPath, string contentRoot)
    {
        if (string.IsNullOrWhiteSpace(contentRoot) || Path.IsPathRooted(contentRoot))
        {
            return false;
        }

        var segments = contentRoot.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(static segment => segment is "." or ".."))
        {
            return false;
        }

        try
        {
            var rootFullPath = Path.GetFullPath(folderPath);
            var contentFullPath = Path.GetFullPath(Path.Combine(rootFullPath, contentRoot));
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            var rootWithSeparator = rootFullPath.EndsWith(Path.DirectorySeparatorChar)
                ? rootFullPath
                : rootFullPath + Path.DirectorySeparatorChar;
            return contentFullPath.StartsWith(rootWithSeparator, comparison);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
