using System;
using System.Collections.Generic;
using Godot;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;

namespace KemoCard.Mod.Global.Ui;

/// <summary>
/// 角色头部裁剪：把 Neutral 立绘的不透明区顶部一条带（头部所在高度）居中切成正方形，
/// 供只放得下头像的小部件使用。
/// </summary>
/// <remarks>
/// 全身立绘里头部大致落在顶部 <see cref="HeadBandRatio"/> 这一段，因此先取这一段里不透明像素的
/// 横向范围，再以它的中点为轴取正方形；比"固定裁左上角"稳得多（角色不一定站在画布正中）。
/// 结果按角色 id 缓存——立绘不会在运行期变化，而每个列表项都可能反复请求。
/// </remarks>
public static class CharacterHeadCrop
{
    /// <summary>头部占立绘不透明区高度的比例。</summary>
    private const float HeadBandRatio = 0.14f;

    private const byte AlphaThreshold = 16;

    private static readonly Dictionary<string, Texture2D?> Cache = new(StringComparer.Ordinal);
    private static readonly object CacheGate = new();
    private static int _cacheDefinitionVersion = int.MinValue;

    /// <summary>清空头部裁剪缓存（内容重载 / 应用关闭时调用）。</summary>
    public static void ClearCache()
    {
        lock (CacheGate)
        {
            Cache.Clear();
            _cacheDefinitionVersion = int.MinValue;
        }
    }

    /// <summary>取角色头部裁剪；立绘缺失或裁不出有效区域时返回 null。</summary>
    public static Texture2D? Resolve(CharacterDto character)
    {
        ArgumentNullException.ThrowIfNull(character);

        var version = ModArtAssets.SyncDefinitionVersion();
        lock (CacheGate)
        {
            if (_cacheDefinitionVersion != version)
            {
                Cache.Clear();
                _cacheDefinitionVersion = version;
            }

            if (Cache.TryGetValue(character.Id, out var cached))
                return cached;
        }

        var crop = Build(character);
        lock (CacheGate)
        {
            if (_cacheDefinitionVersion == version)
                Cache[character.Id] = crop;
        }

        return crop;
    }

    private static Texture2D? Build(CharacterDto character)
    {
        var path = PortraitResolver.ResolveByKey(
            character,
            nameof(EPortraitKey.Neutral),
            relative => CharacterArtLoader.PathExists(relative, character.Id));
        if (string.IsNullOrEmpty(path))
            return null;

        var texture = CharacterArtLoader.TryLoadTexture(path, character.Id);
        var image = texture?.GetImage();
        if (image is null)
            return null;

        if (image.IsCompressed())
            image.Decompress();
        image.Convert(Image.Format.Rgba8);

        var data = image.GetData();
        var width = image.GetWidth();
        var height = image.GetHeight();
        if (data.Length < width * height * 4)
            return null;

        var used = ScanUsedRect(data, width, height);
        if (used.Size.X <= 0 || used.Size.Y <= 0)
            return null;

        var bandHeight = Math.Max(1, (int)(used.Size.Y * HeadBandRatio));
        var (minX, maxX) = ScanBandExtent(data, width, used, bandHeight);
        if (maxX < minX)
            return null;

        var side = Math.Min(Math.Max(bandHeight, maxX - minX + 1), used.Size.X);
        var left = Math.Clamp(
            (minX + maxX) / 2 - side / 2,
            used.Position.X,
            used.Position.X + used.Size.X - side);

        return new AtlasTexture
        {
            Atlas = texture,
            Region = new Rect2(left, used.Position.Y, side, side),
        };
    }

    private static Rect2I ScanUsedRect(byte[] data, int width, int height)
    {
        var minX = width;
        var minY = height;
        var maxX = -1;
        var maxY = -1;
        for (var y = 0; y < height; y++)
        {
            var row = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                if (data[row + x * 4 + 3] <= AlphaThreshold)
                    continue;

                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }

        return maxX < 0 ? new Rect2I() : new Rect2I(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    private static (int MinX, int MaxX) ScanBandExtent(byte[] data, int width, Rect2I used, int bandHeight)
    {
        var minX = int.MaxValue;
        var maxX = int.MinValue;
        var bottom = Math.Min(used.Position.Y + bandHeight, used.Position.Y + used.Size.Y);
        for (var y = used.Position.Y; y < bottom; y++)
        {
            var row = y * width * 4;
            for (var x = used.Position.X; x < used.Position.X + used.Size.X; x++)
            {
                if (data[row + x * 4 + 3] <= AlphaThreshold)
                    continue;

                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
            }
        }

        return (minX, maxX);
    }
}