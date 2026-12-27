using Godot;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Global.Ui;

namespace KemoCard.Mod.Run.Ui.Items;

internal static class ItemArtLoader
{
    public static Texture2D? TryLoad(ItemDto? item)
    {
        if (string.IsNullOrWhiteSpace(item?.ArtPath)) return null;
        var path = item.ArtPath.Replace('\\', '/');
        if (path.StartsWith("res://", StringComparison.Ordinal))
            return ResourceLoader.Exists(path) ? ResourceLoader.Load<Texture2D>(path) : null;
        var resource = "res://Resource/Assets/" + path;
        if (ResourceLoader.Exists(resource)) return ResourceLoader.Load<Texture2D>(resource);
        return CharacterArtLoader.TryLoadCategoryTexture(EContentCategory.Item, item.Id, path);
    }
}