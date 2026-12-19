namespace KemoCard.Mod.Combat.Marble;

/// <summary>
/// 特殊碰撞物（植物族玉米粒 / 石榴籽等）的静态规格。
/// 不携带弹珠专属效果列表。
/// </summary>
public readonly record struct MarbleSpecialObjectSpec
{
    public MarbleSpecialObjectSpec(
        int points,
        float radius,
        MarbleColor color = MarbleColor.None,
        MarbleBallTraits traits = MarbleBallTraits.None,
        float? lifetimeSeconds = null)
    {
        if (points < 0)
            throw new ArgumentOutOfRangeException(nameof(points), "特殊碰撞物点数不能为负。");
        if (!float.IsFinite(radius) || radius <= 0f)
            throw new ArgumentOutOfRangeException(nameof(radius), "特殊碰撞物半径必须为正有限值。");
        if (!MarbleBallTraitsRules.IsValid(traits))
            throw new ArgumentOutOfRangeException(nameof(traits), "特殊碰撞物改造包含未定义标志。");
        if (lifetimeSeconds is { } lifetime && (!float.IsFinite(lifetime) || lifetime <= 0f))
            throw new ArgumentOutOfRangeException(nameof(lifetimeSeconds), "特殊碰撞物生命周期必须为正有限值。");
        MarbleColorRules.Validate(color, nameof(color));

        Points = points;
        Radius = radius;
        Color = color;
        Traits = traits;
        LifetimeSeconds = lifetimeSeconds;
    }

    public int Points { get; }

    public float Radius { get; }

    public MarbleColor Color { get; }

    public MarbleBallTraits Traits { get; }

    public float? LifetimeSeconds { get; }

    public bool IsValid =>
        Points >= 0 &&
        float.IsFinite(Radius) &&
        Radius > 0f &&
        MarbleColorRules.IsValid(Color) &&
        MarbleBallTraitsRules.IsValid(Traits) &&
        (LifetimeSeconds is null || (float.IsFinite(LifetimeSeconds.Value) && LifetimeSeconds.Value > 0f));

    internal static MarbleSpecialObjectSpec FromBallSpec(MarbleBallSpec spec) =>
        new(spec.Points, spec.Radius, spec.Color, spec.Traits, spec.LifetimeSeconds);
}

/// <summary>
/// 场上的特殊碰撞物（玉米粒 / 石榴籽等）：通过组合 <see cref="MarblePhysicsBody"/> 复用连续碰撞物理，
/// 不携带弹珠专属的 CP / SCP 计数、充能去重或弹珠效果列表。
/// </summary>
public sealed class MarbleSpecialObject
{
    internal MarbleSpecialObject(
        int id,
        MarbleSpecialObjectSpec spec,
        MarbleVec position,
        MarbleVec velocity,
        MarblePhysicsConfig config)
    {
        Id = id;
        Spec = spec;
        Body = new MarblePhysicsBody(
            spec.Radius,
            position,
            velocity,
            spec.Traits,
            new MarbleLifetime(spec.LifetimeSeconds),
            config.StuckSamples + 1);
    }

    public int Id { get; }

    public MarbleSpecialObjectSpec Spec { get; }

    public MarblePhysicsBody Body { get; }

    public int Points => Spec.Points;

    public float Radius => Body.Radius;

    public MarbleColor Color => Spec.Color;

    public MarbleVec Position => Body.Position;

    public MarbleVec Velocity => Body.Velocity;

    public MarbleBallTraits Traits => Body.Traits;

    public MarbleLifetime Lifetime => Body.Lifetime;

    public float? LifetimeSeconds => Body.Lifetime.DurationSeconds;

    public float AgeSeconds => Body.Lifetime.AgeSeconds;

    public float? RemainingLifetimeSeconds => Body.Lifetime.RemainingSeconds;

    public bool IsExpired => Body.Lifetime.IsExpired;

    public IReadOnlyCollection<string> ContactedPegIds => Body.ContactedPegIds;
}
