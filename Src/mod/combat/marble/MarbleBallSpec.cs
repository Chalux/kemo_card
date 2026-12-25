namespace KemoCard.Mod.Combat.Marble;

/// <summary>
/// 一颗弹珠的静态规格：点数决定撞钉得分，半径决定碰撞体大小，颜色决定粉色分流与表现，
/// 可扩展效果通过 <see cref="Effects"/> 统一挂载。
/// 待发队列按 FIFO 保存这些属性；场上活动体持有同一份属性副本。
/// </summary>
public readonly record struct MarbleBallSpec
{
    private readonly IMarbleBallEffect[]? _effects;

    public MarbleBallSpec(
        int points,
        float radius,
        MarbleColor color = MarbleColor.None,
        MarbleBallTraits traits = MarbleBallTraits.None,
        float? lifetimeSeconds = null,
        IReadOnlyList<IMarbleBallEffect>? effects = null,
        float countMultiplier = 1f)
    {
        if (points < 0)
            throw new ArgumentOutOfRangeException(nameof(points), "弹珠点数不能为负。");
        if (!float.IsFinite(radius) || radius <= 0f)
            throw new ArgumentOutOfRangeException(nameof(radius), "弹珠半径必须为正有限值。");
        if (!MarbleBallTraitsRules.IsValid(traits))
            throw new ArgumentOutOfRangeException(nameof(traits), "弹珠特殊改造包含未定义标志。");
        if (lifetimeSeconds is { } lifetime && (!float.IsFinite(lifetime) || lifetime <= 0f))
            throw new ArgumentOutOfRangeException(nameof(lifetimeSeconds), "弹珠生命周期必须为正有限值。");
        if (!float.IsFinite(countMultiplier) || countMultiplier <= 0f)
            throw new ArgumentOutOfRangeException(nameof(countMultiplier), "弹珠 Count 倍率必须为正有限值。");
        MarbleColorRules.Validate(color, nameof(color));

        Points = points;
        Radius = radius;
        Color = color;
        Traits = traits;
        LifetimeSeconds = lifetimeSeconds;
        CountMultiplier = countMultiplier;
        if (effects is { Count: > 0 })
        {
            var cloned = new IMarbleBallEffect[effects.Count];
            for (var i = 0; i < effects.Count; i++)
            {
                var effect = effects[i] ?? throw new ArgumentException("弹珠效果列表不能包含 null 元素。", nameof(effects));
                cloned[i] = effect.Clone();
            }
            _effects = cloned;
        }
        else
        {
            _effects = Array.Empty<IMarbleBallEffect>();
        }
    }

    public int Points { get; }

    public float Radius { get; }

    public MarbleColor Color { get; }

    /// <summary>初始特殊改造（运行时可通过盘面效果追加 / 覆盖，见 <see cref="MarblePhysicsBody.Traits"/>）。</summary>
    public MarbleBallTraits Traits { get; }

    /// <summary>初始生命周期（秒）；<c>null</c> 表示不因时间自动消失（虚无状态下由盘面补默认生命周期）。</summary>
    public float? LifetimeSeconds { get; }

    /// <summary>弹珠 Count 计数倍率（默认 1.0；单球在虚无下获得 *1.5 倍）。</summary>
    public float CountMultiplier { get; }

    /// <summary>弹珠携带的可扩展效果列表（已按 <see cref="IMarbleBallEffect.Clone"/> 防御性复制）。</summary>
    public IReadOnlyList<IMarbleBallEffect> Effects => _effects ?? Array.Empty<IMarbleBallEffect>();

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
        float.IsFinite(CountMultiplier) &&
        CountMultiplier > 0f &&
        (LifetimeSeconds is null || (float.IsFinite(LifetimeSeconds.Value) && LifetimeSeconds.Value > 0f));

    public MarbleBallSpec WithPoints(int points) =>
        new(points, Radius, Color, Traits, LifetimeSeconds, Effects, CountMultiplier);

    public MarbleBallSpec WithRadius(float radius) =>
        new(Points, radius, Color, Traits, LifetimeSeconds, Effects, CountMultiplier);

    public MarbleBallSpec WithColor(MarbleColor color) =>
        new(Points, Radius, color, Traits, LifetimeSeconds, Effects, CountMultiplier);

    public MarbleBallSpec WithTraits(MarbleBallTraits traits, float? lifetimeSeconds = null, bool replace = false) =>
        new(Points, Radius, Color, replace ? traits : Traits | traits, lifetimeSeconds ?? LifetimeSeconds, Effects, CountMultiplier);

    public MarbleBallSpec WithCountMultiplier(float countMultiplier) =>
        new(Points, Radius, Color, Traits, LifetimeSeconds, Effects, countMultiplier);

    public MarbleBallSpec WithAddedEffect(IMarbleBallEffect effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        var current = Effects;
        var next = new IMarbleBallEffect[current.Count + 1];
        for (var i = 0; i < current.Count; i++)
            next[i] = current[i];
        next[current.Count] = effect;
        return new MarbleBallSpec(Points, Radius, Color, Traits, LifetimeSeconds, next, CountMultiplier);
    }

    public MarbleBallSpec WithReplacedEffect<TEffect>(TEffect? effect)
        where TEffect : class, IMarbleBallEffect
    {
        var current = Effects;
        var next = new List<IMarbleBallEffect>(current.Count + (effect is null ? 0 : 1));
        for (var i = 0; i < current.Count; i++)
        {
            if (current[i] is not TEffect)
                next.Add(current[i]);
        }
        if (effect is not null)
            next.Add(effect);
        return new MarbleBallSpec(Points, Radius, Color, Traits, LifetimeSeconds, next, CountMultiplier);
    }
}

/// <summary>弹珠特殊改造标志的合法性校验。</summary>
public static class MarbleBallTraitsRules
{
    private const MarbleBallTraits All =
        MarbleBallTraits.IgnoreGravity | MarbleBallTraits.GhostThroughPegs | MarbleBallTraits.VoidBound;

    public static bool IsValid(MarbleBallTraits traits) => (traits & ~All) == 0;

    public static bool Has(MarbleBallTraits traits, MarbleBallTraits flag) => (traits & flag) == flag;
}
