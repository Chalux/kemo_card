using System;
using System.IO;
using Godot;
using KemoCard.Frame.Content;
using KemoCard.Frame.Logging;

namespace KemoCard.Domain.Content;

public sealed class GodotContentModTranslationLoader : IContentModTranslationLoader
{
    private static readonly string[] ResourcePrefixes = ["user://", "res://"];
    private readonly List<Translation> _registered = [];

    public void ClearRegistered()
    {
        try
        {
            foreach (var translation in _registered)
            {
                if (translation is not null && GodotObject.IsInstanceValid(translation))
                {
                    TranslationServer.RemoveTranslation(translation);
                }
            }
        }
        finally
        {
            _registered.Clear();
        }
    }

    public void TryLoadModTranslations(DiscoveredModEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var translationsDir = ContentModTranslationPaths.GetDirectory(entry);
        if (!Directory.Exists(translationsDir))
        {
            return;
        }

        try
        {
            foreach (var filePath in Directory.EnumerateFiles(translationsDir, "*.translation", SearchOption.TopDirectoryOnly)
                         .OrderBy(static p => p, StringComparer.Ordinal))
            {
                TryLoadTranslationFile(entry.Manifest.ModId, filePath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning(
                $"Mod '{entry.Manifest.ModId}': failed to enumerate translations in '{translationsDir}': {ex.Message}",
                "ContentMod");
        }
    }

    private void TryLoadTranslationFile(string modId, string absolutePath)
    {
        var resourcePath = ResolveResourcePath(absolutePath);
        if (resourcePath is null)
        {
            AppLog.Warning($"Mod '{modId}': cannot localize translation path '{absolutePath}'.", "ContentMod");
            return;
        }

        // Mod 翻译可能在重构后更新：忽略 Godot 资源缓存，避免继续返回旧 Translation 对象。
        var translation = ResourceLoader.Load<Translation>(resourcePath, string.Empty, ResourceLoader.CacheMode.Ignore);
        if (translation is null || !GodotObject.IsInstanceValid(translation))
        {
            AppLog.Warning($"Mod '{modId}': failed to load translation '{resourcePath}'.", "ContentMod");
            return;
        }

        TranslationServer.AddTranslation(translation);
        _registered.Add(translation);
    }

    /// <summary>
    /// 把内容目录的绝对路径转换为 Godot 可加载的 <c>user://</c> / <c>res://</c> 路径。
    /// <see cref="ProjectSettings.LocalizePath"/> 对部分 user:// 绝对路径可能原样返回，因此再做一次显式前缀映射。
    /// </summary>
    private static string? ResolveResourcePath(string absolutePath)
    {
        if (string.IsNullOrWhiteSpace(absolutePath))
        {
            return null;
        }

        var localized = ProjectSettings.LocalizePath(absolutePath);
        if (IsResourcePath(localized))
        {
            return localized;
        }

        if (!Path.IsPathRooted(absolutePath))
        {
            return null;
        }

        var normalized = Path.GetFullPath(absolutePath).Replace('\\', '/');
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        foreach (var prefix in ResourcePrefixes)
        {
            var root = Path.GetFullPath(ProjectSettings.GlobalizePath(prefix)).Replace('\\', '/').TrimEnd('/') + "/";
            if (normalized.StartsWith(root, comparison))
            {
                return prefix + normalized[root.Length..];
            }
        }

        return null;
    }

    private static bool IsResourcePath(string? path) =>
        !string.IsNullOrEmpty(path)
        && (path.StartsWith("res://", StringComparison.Ordinal)
            || path.StartsWith("user://", StringComparison.Ordinal));
}
