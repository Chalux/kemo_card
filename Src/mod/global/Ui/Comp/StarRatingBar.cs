using Godot;
using KemoCard.Frame.Logging;
using KemoCard.Frame.UI;

namespace KemoCard.Mod.Global.Ui.Comp;

/// <summary>星级图标条：以实心/空心五角星图标展示角色当前星级与星级上限。</summary>
public partial class StarRatingBar : HBoxContainer
{
    private const string DefaultIconScenePath = "res://Src/mod/global/Ui/Comp/StarIcon.tscn";

    [Export] public Texture2D? FilledStarTexture { get; set; }
    [Export] public Texture2D? EmptyStarTexture { get; set; }
    [Export] public Vector2 IconSize { get; set; } = new(20f, 20f);
    [Export] public Color FilledColor { get; set; } = new("ffd15c");
    [Export] public Color EmptyColor { get; set; } = new(0.6275f, 0.5882f, 0.7255f, 0.55f);
    [Export] public PackedScene? StarIconScene { get; set; }

    private readonly UiNodePool<TextureRect> _icons = new();
    private bool _iconsConfigured;
    private bool _iconsAvailable;

    public void SetStars(int stars, int maxStars)
    {
        maxStars = Math.Max(0, maxStars);
        stars = Math.Clamp(stars, 0, maxStars);
        Visible = maxStars > 0;

        if (!_iconsAvailable)
        {
            EnsureIconPool();
            if (!_iconsAvailable)
                return;
        }

        _icons.SyncCount(maxStars, (icon, i) =>
        {
            var filled = i < stars;
            icon.CustomMinimumSize = IconSize;
            icon.Texture = filled ? FilledStarTexture : (EmptyStarTexture ?? FilledStarTexture);
            icon.SelfModulate = filled ? FilledColor : EmptyColor;
        });
    }

    private void EnsureIconPool()
    {
        if (_iconsConfigured)
            return;

        _iconsConfigured = true;
        var scene = StarIconScene;
        if (scene is null && ResourceLoader.Exists(DefaultIconScenePath))
            scene = ResourceLoader.Load<PackedScene>(DefaultIconScenePath);

        if (scene is null)
        {
            AppLog.Warning("StarRatingBar: 缺少星级图标预制体，无法显示星级。", nameof(StarRatingBar));
            return;
        }

        _icons.Configure(this, scene);
        _iconsAvailable = true;
    }
}
