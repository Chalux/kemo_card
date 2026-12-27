using System;
using System.IO;
using Godot;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Frame.Logging;

namespace KemoCard.Mod.Global.Ui;

/// <summary>
/// 卡牌美术路径解析与加载（Mod content 根 → <c>res://Resource/Assets/</c>），
/// 与 <see cref="CharacterArtLoader"/> 共用路径解析与缓存：<see cref="Comp.BaseCardItem"/> 与战斗界面的
/// 已标记卡图标共用同一份加载逻辑（改一处即两处生效）。
/// </summary>
public static class CardArtLoader
{
    public static Texture2D? TryLoadTexture(string relativePath, string? cardId = null)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }

        ModArtAssets.SyncDefinitionVersion();
        if (!string.IsNullOrWhiteSpace(cardId)
            && ModArtAssets.TryResolveModFile(EContentCategory.Card, cardId, relativePath, out var modFile)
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
                AppLog.Warning($"CardArtLoader: mod texture load failed: {ex.Message}", "CardArtLoader");
            }
        }

        var resPath = ModArtAssets.ToResPath(relativePath);
        try
        {
            return ModArtAssets.LoadResTexture(resPath);
        }
        catch (Exception ex)
        {
            AppLog.Warning($"CardArtLoader: resource texture load failed: {ex.Message}", "CardArtLoader");
            return null;
        }
    }

    /// <summary>清空已缓存贴图（内容重载 / 应用关闭时调用）。</summary>
    public static void ClearCache() => ModArtAssets.Clear();
}
