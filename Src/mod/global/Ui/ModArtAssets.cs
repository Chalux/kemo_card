using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;

namespace KemoCard.Mod.Global.Ui;

/// <summary>
/// Global 卡面/角色美术资源统一路径解析与缓存：Mod content 根 → <c>res://Resource/Assets/</c>。
/// 缓存按已解析的资源路径复用贴图与 SpriteFrames，并在内容定义版本变化时整体失效。
/// </summary>
internal static class ModArtAssets
{
    private static readonly Dictionary<string, Texture2D> Textures = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, SpriteFrames> FrameSets = new(StringComparer.Ordinal);
    private static readonly object CacheGate = new();
    private static int _definitionVersion = int.MinValue;

    public static string ToResPath(string relativePath) =>
        $"res://Resource/Assets/{relativePath.Replace('\\', '/')}";

    /// <summary>同步当前内容定义版本；版本变化时清空缓存并返回当前版本。</summary>
    public static int SyncDefinitionVersion()
    {
        var version = TryGetDefinitionVersion();
        lock (CacheGate)
        {
            if (_definitionVersion != version)
            {
                _definitionVersion = version;
                Textures.Clear();
                FrameSets.Clear();
            }
        }

        return version;
    }

    public static void Clear()
    {
        lock (CacheGate)
        {
            _definitionVersion = int.MinValue;
            Textures.Clear();
            FrameSets.Clear();
        }
    }

    public static bool TryResolveModFile(
        EContentCategory category,
        string definitionId,
        string relativePath,
        out string fullPath)
    {
        fullPath = "";
        if (string.IsNullOrWhiteSpace(definitionId) || string.IsNullOrWhiteSpace(relativePath))
            return false;

        try
        {
            var pipeline = AppRoot.Services.ContentModPipeline;
            if (!pipeline.Registry.TryGetOwnerModId(category, definitionId, out var modId))
                return false;

            if (!pipeline.ScriptCatalog.TryGetContentRootPath(modId, out var contentRoot))
                return false;

            var relative = relativePath.Replace('/', Path.DirectorySeparatorChar);
            fullPath = Path.GetFullPath(Path.Combine(contentRoot, relative));
            var rootFull = Path.GetFullPath(contentRoot);
            if (!rootFull.EndsWith(Path.DirectorySeparatorChar))
                rootFull += Path.DirectorySeparatorChar;

            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            if (!fullPath.StartsWith(rootFull, comparison))
            {
                fullPath = "";
                return false;
            }

            return true;
        }
        catch (InvalidOperationException)
        {
            // AppRoot 未初始化
            fullPath = "";
            return false;
        }
        catch (ArgumentException)
        {
            fullPath = "";
            return false;
        }
        catch (NotSupportedException)
        {
            fullPath = "";
            return false;
        }
    }

    public static Texture2D? LoadModTexture(string modFile)
    {
        var key = "mod:" + modFile;
        if (TryGetTexture(key, out var cached))
            return cached;

        var image = Image.LoadFromFile(modFile);
        if (image is null)
            return null;

        var texture = ImageTexture.CreateFromImage(image);
        StoreTexture(key, texture);
        return texture;
    }

    public static Texture2D? LoadResTexture(string resPath)
    {
        var key = "res:" + resPath;
        if (TryGetTexture(key, out var cached))
            return cached;

        if (!ResourceLoader.Exists(resPath))
            return null;

        var texture = ResourceLoader.Load<Texture2D>(resPath);
        if (texture is not null)
            StoreTexture(key, texture);
        return texture;
    }

    public static SpriteFrames? LoadModSpriteFrames(string modFile)
    {
        var key = "mod:" + modFile;
        if (TryGetSpriteFrames(key, out var cached))
            return cached;

        var frames = ResourceLoader.Load<SpriteFrames>(modFile);
        if (frames is not null)
            StoreSpriteFrames(key, frames);
        return frames;
    }

    public static SpriteFrames? LoadResSpriteFrames(string resPath)
    {
        var key = "res:" + resPath;
        if (TryGetSpriteFrames(key, out var cached))
            return cached;

        if (!ResourceLoader.Exists(resPath))
            return null;

        var frames = ResourceLoader.Load<SpriteFrames>(resPath);
        if (frames is not null)
            StoreSpriteFrames(key, frames);
        return frames;
    }

    private static bool TryGetTexture(string key, out Texture2D? texture)
    {
        lock (CacheGate)
        {
            if (Textures.TryGetValue(key, out var cached))
            {
                texture = cached;
                return true;
            }
        }

        texture = null;
        return false;
    }

    private static void StoreTexture(string key, Texture2D texture)
    {
        lock (CacheGate)
            Textures[key] = texture;
    }

    private static bool TryGetSpriteFrames(string key, out SpriteFrames? frames)
    {
        lock (CacheGate)
        {
            if (FrameSets.TryGetValue(key, out var cached))
            {
                frames = cached;
                return true;
            }
        }

        frames = null;
        return false;
    }

    private static void StoreSpriteFrames(string key, SpriteFrames frames)
    {
        lock (CacheGate)
            FrameSets[key] = frames;
    }

    private static int TryGetDefinitionVersion()
    {
        try
        {
            return AppRoot.Services.ContentModPipeline.Registry.DefinitionVersion;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }
}
