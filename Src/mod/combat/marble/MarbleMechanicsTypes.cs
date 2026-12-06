namespace KemoCard.Mod.Combat.Marble;

/// <summary>爆弹 6 档大小（§3.1）：小 → 普通 → 大 → 特大 → 极大 → 激烈（全屏）。</summary>
public enum EMarbleBombSize
{
    Small = 0,
    Normal = 1,
    Large = 2,
    XLarge = 3,
    XXLarge = 4,
    Intense = 5,
}

/// <summary>镭射 8 方位（§3.4，小键盘数字映射，朝盘面中心发射）。</summary>
public enum EMarbleLaserDirection
{
    BottomLeft = 1,
    Bottom = 2,
    BottomRight = 3,
    Left = 4,
    Right = 6,
    TopLeft = 7,
    Top = 8,
    TopRight = 9,
}

/// <summary>镭射 7 档粗细（§3.4）：极细 → 特细 → 细 → 正常 → 大 → 特大 → 极大（全屏）。</summary>
public enum EMarbleLaserWidth
{
    UltraThin = 0,
    ExtraThin = 1,
    Thin = 2,
    Normal = 3,
    Large = 4,
    XLarge = 5,
    XXLarge = 6,
}

/// <summary>连锁目标筛选方式（§3.5）。</summary>
public enum EMarbleChainTargetFilter
{
    Random = 0,
    Nearest = 1,
    Color = 2,
    SameRowOrNearby = 3,
}

/// <summary>撞钉附加效果类型（标准 / 充能撞钉 / 灾变燃烧 / 爆弹 / 连锁）。</summary>
public enum EMarblePegEffectKind
{
    Standard = 0,
    Charge = 1,
    Burning = 2,
    Bomb = 3,
    Chain = 4,
}

/// <summary>弹珠或撞钉持有的连锁规格（§3.5）：剩余次数 + 每次触发的目标数 + 筛选条件。</summary>
public sealed class MarbleChainSpec
{
    public MarbleChainSpec(
        int remainingCharges,
        int targetCount,
        EMarbleChainTargetFilter filter = EMarbleChainTargetFilter.Random,
        MarbleColor? requiredColor = null)
    {
        RemainingCharges = Math.Max(0, remainingCharges);
        TargetCount = Math.Max(1, targetCount);
        Filter = filter;
        RequiredColor = requiredColor;
    }

    public int RemainingCharges { get; set; }

    public int TargetCount { get; }

    public EMarbleChainTargetFilter Filter { get; }

    public MarbleColor? RequiredColor { get; }

    public MarbleChainSpec Clone() => new(RemainingCharges, TargetCount, Filter, RequiredColor);
}
