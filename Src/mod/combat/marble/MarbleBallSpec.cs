namespace KemoCard.Mod.Combat.Marble;

/// <summary>
/// 一颗弹珠或特殊碰撞物的静态属性：点数决定撞钉得分，半径决定碰撞体大小，颜色决定粉色分流与表现。
/// 待发队列按 FIFO 保存这些属性；场上活动体持有同一份属性副本。
/// </summary>
public readonly record struct MarbleBallSpec
{
    public MarbleBallSpec(
        int points,
        float radius,
        MarbleColor color = MarbleColor.None,
        IReadOnlyList<MarbleChainSpec>? chains = null,
        EMarbleBombSize? bombOnHit = null,
        MarbleBallTraits traits = MarbleBallTraits.None,
        float? lifetimeSeconds = null,
        MarblePegSpawnSpec? firstHitSpawn = null)
    {
        if (points < 0)
            throw new ArgumentOutOfRangeException(nameof(points), "弹珠点数不能为负。");
        if (!float.IsFinite(radius) || radius <= 0f)
            throw new ArgumentOutOfRangeException(nameof(radius), "弹珠半径必须为正有限值。");
        if (!MarbleBallTraitsRules.IsValid(traits))
            throw new ArgumentOutOfRangeException(nameof(traits), "弹珠特殊改造包含未定义标志。");
        if (lifetimeSeconds is { } lifetime && (!float.IsFinite(lifetime) || lifetime <= 0f))
            throw new ArgumentOutOfRangeException(nameof(lifetimeSeconds), "弹珠生命周期必须为正有限值。");
        if (firstHitSpawn is { Count: <= 0 })
            throw new ArgumentOutOfRangeException(nameof(firstHitSpawn), "首次碰撞生成数量必须为正数。");
        MarbleColorRules.Validate(color, nameof(color));

        Points = points;
        Radius = radius;
        Color = color;
        Chains = chains;
        BombOnHit = bombOnHit;
        Traits = traits;
        LifetimeSeconds = lifetimeSeconds;
        FirstHitSpawn = firstHitSpawn;
    }

    public int Points { get; }

    public float Radius { get; }

    public MarbleColor Color { get; }

    public IReadOnlyList<MarbleChainSpec>? Chains { get; }

    public EMarbleBombSize? BombOnHit { get; }

    /// <summary>初始特殊改造（运行时可通过盘面效果追加 / 覆盖，见 <see cref="MarbleBall.Traits"/>）。</summary>
    public MarbleBallTraits Traits { get; }

    /// <summary>初始生命周期（秒）；<c>null</c> 表示不因时间自动消失（虚无状态下由盘面补默认生命周期）。</summary>
    public float? LifetimeSeconds { get; }

    /// <summary>首次物理撞钉时额外生成的特殊碰撞物规格（一次性；调试 / 卡牌一次性附魔）。</summary>
    public MarblePegSpawnSpec? FirstHitSpawn { get; }

    /// <summary>
    /// 是否为有效属性：构造函数保证点数非负、半径为正有限值、颜色与特殊改造枚举合法；
    /// <c>default(MarbleBallSpec)</c> 的半径为零，不能进入队列或盘面。
    /// </summary>
    public bool IsValid =>
        Points >= 0 &&
        float.IsFinite(Radius) &&
        Radius > 0f &&
        MarbleColorRules.IsValid(Color) &&
        MarbleBallTraitsRules.IsValid(Traits) &&
        (LifetimeSeconds is null || (float.IsFinite(LifetimeSeconds.Value) && LifetimeSeconds.Value > 0f)) &&
        (FirstHitSpawn is null || FirstHitSpawn.Count > 0);
}

/// <summary>弹珠特殊改造标志的合法性校验。</summary>
public static class MarbleBallTraitsRules
{
    private const MarbleBallTraits All =
        MarbleBallTraits.IgnoreGravity | MarbleBallTraits.GhostThroughPegs;

    public static bool IsValid(MarbleBallTraits traits) => (traits & ~All) == 0;

    public static bool Has(MarbleBallTraits traits, MarbleBallTraits flag) => (traits & flag) == flag;
}