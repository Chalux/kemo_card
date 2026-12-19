using Godot;

namespace KemoCard.Mod.Global.Ui.Comp;

/// <summary>星级图标条：以实心/空心五角星图标展示角色当前星级与星级上限。</summary>
public partial class StarRatingBar : HBoxContainer
{
    [Export] public Texture2D? FilledStarTexture { get; set; }
    [Export] public Texture2D? EmptyStarTexture { get; set; }
    [Export] public Vector2 IconSize { get; set; } = new(20f, 20f);
    [Export] public Color FilledColor { get; set; } = new("ffd15c");
    [Export] public Color EmptyColor { get; set; } = new(0.6275f, 0.5882f, 0.7255f, 0.55f);

    private readonly List<TextureRect> _icons = [];

    public void SetStars(int stars, int maxStars)
    {
        maxStars = Math.Max(0, maxStars);
        stars = Math.Clamp(stars, 0, maxStars);
        Visible = maxStars > 0;

        while (_icons.Count < maxStars)
        {
            var icon = new TextureRect
            {
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                TextureFilter = TextureFilterEnum.Linear,
                MouseFilter = MouseFilterEnum.Ignore,
            };
            AddChild(icon);
            _icons.Add(icon);
        }

        for (var i = 0; i < _icons.Count; i++)
        {
            var icon = _icons[i];
            var active = i < maxStars;
            icon.Visible = active;
            if (!active)
            {
                continue;
            }

            var filled = i < stars;
            icon.CustomMinimumSize = IconSize;
            icon.Texture = filled ? FilledStarTexture : (EmptyStarTexture ?? FilledStarTexture);
            icon.SelfModulate = filled ? FilledColor : EmptyColor;
        }
    }
}