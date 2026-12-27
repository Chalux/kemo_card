using System;
using System.IO;
using Godot;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Frame.Logging;

namespace KemoCard.Mod.Global.Ui;

/// <summary>
/// 角色美术路径解析与加载（Mod content 根 → <c>res://Resource/Assets/</c>），对齐 <see cref="Comp.BaseCardItem"/>。
/// 贴图按已解析路径缓存，并在内容定义版本变化时自动失效。
/// </summary>
public static class CharacterArtLoader
{
    public static bool PathExists(
        string relativePath,
        string? characterId = null,
        EContentCategory category = EContentCategory.Character)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        ModArtAssets.SyncDefinitionVersion();
        if (!string.IsNullOrWhiteSpace(characterId)
            && ModArtAssets.TryResolveModFile(category, characterId, relativePath, out var modFile)
            && File.Exists(modFile))
        {
            return true;
        }

        var resPath = ModArtAssets.ToResPath(relativePath);
        return ResourceLoader.Exists(resPath);
    }

    public static Texture2D? TryLoadTexture(
        string relativePath,
        string? characterId = null,
        EContentCategory category = EContentCategory.Character)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }

        ModArtAssets.SyncDefinitionVersion();
        if (!string.IsNullOrWhiteSpace(characterId)
            && ModArtAssets.TryResolveModFile(category, characterId, relativePath, out var modFile)
            && File.Exists(modFile))
        {
            try
            {
                var modTexture = ModArtAssets.LoadModTexture(modFile);
                if (modTexture != null)
                    return modTexture;
            }
            catch (Exception ex)
            {
                AppLog.Warning($"CharacterArtLoader: mod texture load failed: {ex.Message}", "CharacterArtLoader");
            }
        }

        var resPath = ModArtAssets.ToResPath(relativePath);
        try
        {
            return ModArtAssets.LoadResTexture(resPath);
        }
        catch (Exception ex)
        {
            AppLog.Warning($"CharacterArtLoader: resource texture load failed: {ex.Message}", "CharacterArtLoader");
            return null;
        }
    }

    /// <summary>优先从 Mod content 根加载 SpriteFrames，再回退到 <c>res://Resource/Assets/</c>（与贴图口径一致）。</summary>
    public static SpriteFrames? TryLoadSpriteFrames(
        string relativePath,
        string? characterId = null,
        EContentCategory category = EContentCategory.Character)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }

        ModArtAssets.SyncDefinitionVersion();
        if (!string.IsNullOrWhiteSpace(characterId)
            && ModArtAssets.TryResolveModFile(category, characterId, relativePath, out var modFile)
            && File.Exists(modFile))
        {
            try
            {
                var modFrames = ModArtAssets.LoadModSpriteFrames(modFile);
                if (modFrames != null)
                    return modFrames;
            }
            catch (Exception ex)
            {
                AppLog.Warning($"CharacterArtLoader: mod SpriteFrames load failed: {ex.Message}", "CharacterArtLoader");
            }
        }

        var resPath = ModArtAssets.ToResPath(relativePath);
        try
        {
            return ModArtAssets.LoadResSpriteFrames(resPath);
        }
        catch (Exception ex)
        {
            AppLog.Warning($"CharacterArtLoader: resource SpriteFrames load failed: {ex.Message}", "CharacterArtLoader");
            return null;
        }
    }

    public static Texture2D? TryLoadCategoryTexture(EContentCategory category, string definitionId, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || string.IsNullOrWhiteSpace(definitionId))
            return null;

        ModArtAssets.SyncDefinitionVersion();
        try
        {
            if (ModArtAssets.TryResolveModFile(category, definitionId, relativePath, out var modFile)
                && File.Exists(modFile))
            {
                return ModArtAssets.LoadModTexture(modFile);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warning($"CharacterArtLoader: mod texture load failed: {ex.Message}", "CharacterArtLoader");
        }

        return null;
    }

    /// <summary>清空已缓存的贴图、SpriteFrames 与角色头部裁剪（内容重载 / 应用关闭时调用）。</summary>
    public static void ClearCache()
    {
        ModArtAssets.Clear();
        CharacterHeadCrop.ClearCache();
    }
}
