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

/// <summary>撞钉附加效果类型（标准 / 充能撞钉 / 灾变燃烧 / 爆弹 / 连锁 / 播种裂殖）。</summary>
public enum EMarblePegEffectKind
{
    Standard = 0,
    Charge = 1,
    Burning = 2,
    Bomb = 3,
    Chain = 4,

    /// <summary>播种裂殖：被弹珠 / 镭射直击时在周围生成特殊碰撞物（植物族，玉米粒 / 石榴籽等）。</summary>
    Spawn = 5,
}

/// <summary>
/// 弹珠的运行时特殊改造（不死族「弹珠特殊改造」）。
/// 组合使用：<c>IgnoreGravity</c> 使球悬浮直行；<c>GhostThroughPegs</c> 使球穿过撞钉但不反弹，仍照常触发撞钉命中与记分。
/// </summary>
[Flags]
public enum MarbleBallTraits
{
    None = 0,

    /// <summary>移除重力：球按发射速度直线飞行，不再下落。</summary>
    IgnoreGravity = 1 << 0,

    /// <summary>幽体穿钉：不与撞钉发生物理反弹 / 推出，但仍会触发撞钉的三段式命中与附加效果。</summary>
    GhostThroughPegs = 1 << 1,

    /// <summary>单球虚无：仅该颗弹珠受盘底上方虚无底墙反弹并拥有默认生命周期，不影响盘面全局虚无状态。</summary>
    VoidBound = 1 << 2,
}

/// <summary>浪潮 4 档尺寸（水族机制）：小 → 普通 → 大 → 特大。</summary>
public enum EMarbleWaveSize
{
    Small = 0,
    Normal = 1,
    Large = 2,
    XLarge = 3,
}

/// <summary>弹珠持有的浪潮规格（水族机制）：剩余次数 + 初始档位。</summary>
public sealed class MarbleWaveSpec
{
    public MarbleWaveSpec(int remainingCharges, EMarbleWaveSize size = EMarbleWaveSize.Small)
    {
        RemainingCharges = Math.Max(0, remainingCharges);
        Size = size;
    }

    public int RemainingCharges { get; set; }

    public EMarbleWaveSize Size { get; }

    public MarbleWaveSpec Clone() => new(RemainingCharges, Size);
}

/// <summary>
/// 特殊碰撞物生成规格（植物族「特殊碰撞物生成」）。
/// 生成物是类似弹珠的独立飞行碰撞体：与撞钉物理碰撞并反弹，触发撞钉的「被命中」与记分，
/// 但不触发「被弹珠撞击」钩子，也不参与弹珠侧的 CP / SCP / 球爆弹 / 连锁 / 充能。
/// </summary>
/// <param name="Count">每次触发生成的飞行碰撞物数量。</param>
/// <param name="Points">生成物的点数（作为撞钉记分的乘数点数）。</param>
/// <param name="RadiusScale">生成物半径相对盘面基础弹珠半径的比例。</param>
/// <param name="SpreadRadius">生成物相对生成源位置的出生散布半径。</param>
/// <param name="Speed">生成物的初速度。</param>
/// <param name="LifetimeSeconds">生成物生命周期（秒）；耗尽后消散。</param>
/// <param name="InheritColor">是否继承生成源颜色；false 时由盘面随机取色。</param>
public sealed record MarblePegSpawnSpec(
    int Count,
    int Points,
    float RadiusScale = 0.6f,
    float SpreadRadius = 18f,
    float Speed = 420f,
    float LifetimeSeconds = 4f,
    bool InheritColor = true)
{
    /// <summary>单次生成数量上限（防止内容或调试参数一次铺满盘面）。</summary>
    public const int MaxCount = 12;

    /// <summary>玉米粒预设：小、快、短寿命；数量可按内容 / 调试覆盖。</summary>
    public static MarblePegSpawnSpec Corn(int count = 2) =>
        new(Math.Clamp(count, 1, MaxCount), Points: 1, RadiusScale: 0.55f, SpreadRadius: 18f, Speed: 460f, LifetimeSeconds: 3.5f);

    /// <summary>石榴籽预设：数量多、散布大、寿命稍长。</summary>
    public static MarblePegSpawnSpec Pomegranate(int count = 6) =>
        new(Math.Clamp(count, 1, MaxCount), Points: 1, RadiusScale: 0.45f, SpreadRadius: 24f, Speed: 380f, LifetimeSeconds: 4f);
}

/// <summary>弹珠或撞钉持有的连锁规格（§3.5）：剩余次数 + 每次触发的目标数 + 筛选条件。</summary>
public sealed class MarbleChainSpec
{
    public MarbleChainSpec(
        int remainingCharges,
        int targetCount,
        EMarbleChainTargetFilter filter = EMarbleChainTargetFilter.Random,
        MarbleColor? requiredColor = null,
        int countMultiplier = 1)
    {
        RemainingCharges = Math.Max(0, remainingCharges);
        TargetCount = Math.Max(1, targetCount);
        Filter = filter;
        RequiredColor = requiredColor;
        CountMultiplier = Math.Max(1, countMultiplier);
    }

    public int RemainingCharges { get; set; }

    public int TargetCount { get; }

    public EMarbleChainTargetFilter Filter { get; }

    public MarbleColor? RequiredColor { get; }

    public int CountMultiplier { get; }

    public MarbleChainSpec Clone() => new(RemainingCharges, TargetCount, Filter, RequiredColor, CountMultiplier);
}