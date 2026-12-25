using Godot;

namespace KemoCard.Mod.Global.Ui.Themes;

/// <summary>供运行时绘图与动态状态使用的像素街机色板。</summary>
public static class KemoPalette
{
    public static readonly Color SurfaceSunken = new("1c1734");
    public static readonly Color PanelBorder = new("8269af");
    public static readonly Color Accent = new("f2a33a");
    public static readonly Color AccentDim = new("c97a22");
    /// <summary>治疗/回复语义色，与交互强调色分离，避免回复数字被误读为普通高亮。</summary>
    public static readonly Color Heal = new("56c779");
    public static readonly Color Danger = new("fb7189");
    public static readonly Color TextSecondary = new("c2b2e0");
    public static readonly Color TextDanger = new("ff8ca0");
    public static readonly Color TextOnAccent = new("faf4ff");
    public static readonly Color TextDisabled = new("a096b9");

    /// <summary>多层血条由高到低色阶（最后一层为红血，更高层依次取更前色阶，超出则循环回顶层）。</summary>
    public static readonly Color[] LifeBarTiers =
    [
        new("56c779"),
        new("f2a33a"),
        new("b878e0"),
        new("e85a5a"),
    ];
}

/// <summary>全局主题及代码动态切换使用的类型变体。</summary>
public static class KemoTheme
{
    public const string ResourcePath = "res://Resource/Asset/Theme/kemo_theme.tres";
    public const string PrimaryVariation = "Primary";
    public const string MapNodeVariation = "MapNode";
    public const string SelectedVariation = "Selected";
    public const string CaptionVariation = "Caption";
    public const string SectionTitleVariation = "SectionTitle";
    public const string DangerTextVariation = "DangerText";
    public const string QuietTextVariation = "QuietText";
}