namespace KemoCard.Mod.Combat.Marble;

/// <summary>
/// 弹珠与特殊碰撞物共用的纯物理体状态：位置 / 速度 / 半径 / 物理改造 / 生命周期 / 持续贴合集合 / 困球观察窗口。
/// 不包含点数、颜色、CP/SCP 计数或弹珠效果。
/// </summary>
public sealed class MarblePhysicsBody
{
    private readonly HashSet<string> _contactedPegIds = new(StringComparer.Ordinal);
    private MarbleLifetime _lifetime;

    internal MarblePhysicsBody(
        float radius,
        MarbleVec position,
        MarbleVec velocity,
        MarbleBallTraits traits,
        MarbleLifetime lifetime,
        int motionWindowCapacity)
    {
        Radius = radius;
        Position = position;
        Velocity = velocity;
        Traits = traits;
        _lifetime = lifetime;
        if (motionWindowCapacity >= 2)
        {
            Motion = new MarbleMotionWindow(motionWindowCapacity);
            Motion.Push(position, 0f);
        }
    }

    public float Radius { get; }

    public MarbleVec Position { get; internal set; }

    public MarbleVec Velocity { get; internal set; }

    /// <summary>物理行为改造（移除重力 / 幽体穿钉）；可由盘面效果在飞行中追加或覆盖。</summary>
    public MarbleBallTraits Traits { get; internal set; }

    public MarbleLifetime Lifetime => _lifetime;

    /// <summary>
    /// 持续贴合去重集合：在接触范围内且已计过分的撞钉。
    /// 只有后续物理步中心距严格大于半径和 + <c>DetachMargin</c> 后才移出。
    /// </summary>
    public IReadOnlyCollection<string> ContactedPegIds => _contactedPegIds;

    internal MarbleMotionWindow? Motion { get; }

    internal void AdvanceAge(float deltaSeconds) => _lifetime.Advance(deltaSeconds);

    internal void ApplyVoidLifetime(float defaultSeconds) => _lifetime.ApplyVoidDefault(defaultSeconds);

    internal void ClearVoidLifetime() => _lifetime.ClearVoidDefault();

    internal void OverrideLifetime(float durationSeconds) => _lifetime.Override(durationSeconds);

    internal void ApplyTraits(MarbleBallTraits traits, float? lifetimeSeconds, bool replace)
    {
        if (!MarbleBallTraitsRules.IsValid(traits))
            throw new ArgumentOutOfRangeException(nameof(traits), "弹珠特殊改造包含未定义标志。");
        if (lifetimeSeconds is { } lifetime && (!float.IsFinite(lifetime) || lifetime <= 0f))
            throw new ArgumentOutOfRangeException(nameof(lifetimeSeconds), "弹珠生命周期必须为正有限值。");

        Traits = replace ? traits : Traits | traits;
        if (lifetimeSeconds is { } value)
            _lifetime.Override(value);
    }

    internal bool TryRegisterContact(string pegId) => _contactedPegIds.Add(pegId);

    internal bool IsContacting(string pegId) => _contactedPegIds.Contains(pegId);

    internal void RemoveContact(string pegId) => _contactedPegIds.Remove(pegId);

    internal bool IsNearlyStill(int samples, float displacementTolerance, float pathTolerance) =>
        Motion is not null && Motion.IsNearlyStill(samples, displacementTolerance, pathTolerance);

    internal void RecordMotionSample(float distance) => Motion?.Push(Position, distance);

    /// <summary>
    /// 下一次撞钉预测用的轻量副本：仅复制物理状态与已接触集合，跳过困球观察窗口分配。
    /// </summary>
    internal MarblePhysicsBody CloneForForecast()
    {
        var clone = new MarblePhysicsBody(Radius, Position, Velocity, Traits, _lifetime, motionWindowCapacity: 0);
        foreach (var pegId in _contactedPegIds)
            clone._contactedPegIds.Add(pegId);
        return clone;
    }

    internal static MarblePhysicsBody CreateForTrajectoryPrediction(
        MarbleBallSpec spec,
        MarbleVec position,
        MarbleVec velocity,
        MarblePhysicsConfig config) =>
        new(
            spec.Radius,
            position,
            velocity,
            spec.Traits,
            new MarbleLifetime(spec.LifetimeSeconds),
            config.StuckSamples + 1);
}
