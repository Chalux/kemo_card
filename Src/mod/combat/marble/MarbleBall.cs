namespace KemoCard.Mod.Combat.Marble;

/// <summary>
/// 场上的弹珠实体：通过组合 <see cref="MarblePhysicsBody"/>（物理体与生命周期）、
/// <see cref="MarbleStrikeCounters"/>（独立 CP/SCP 计数）与 <see cref="Effects"/>（可扩展效果管线）构建。
/// 各活动体之间默认互不碰撞（相互穿透），只与墙壁和撞钉碰撞。
/// </summary>
public sealed class MarbleBall
{
    private readonly HashSet<string> _triggeredChargePegIds = new(StringComparer.Ordinal);
    private readonly List<IMarbleBallEffect> _effects = [];
    private MarbleStrikeCounters _strikes;

    internal MarbleBall(int id, MarbleBallSpec spec, MarbleVec position, MarbleVec velocity, MarblePhysicsConfig config)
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
        foreach (var effect in spec.Effects)
            _effects.Add(effect.Clone());
    }

    public int Id { get; }

    public MarbleBallSpec Spec { get; }

    public MarblePhysicsBody Body { get; }

    public MarbleStrikeCounters Strikes => _strikes;

    internal ref MarbleStrikeCounters StrikesRef => ref _strikes;

    public IReadOnlyList<IMarbleBallEffect> Effects => _effects;

    public int Points => Spec.Points;

    public float Radius => Body.Radius;

    public MarbleColor Color => Spec.Color;

    public float CountMultiplier => Spec.CountMultiplier;

    public MarbleVec Position
    {
        get => Body.Position;
        internal set => Body.Position = value;
    }

    public MarbleVec Velocity
    {
        get => Body.Velocity;
        internal set => Body.Velocity = value;
    }

    /// <summary>当前运行时特殊改造；可由盘面效果在飞行中追加 / 覆盖。</summary>
    public MarbleBallTraits Traits => Body.Traits;

    public MarbleLifetime Lifetime => Body.Lifetime;

    /// <summary>当前生命周期（秒）；<c>null</c> 表示不过期。初始值来自 <see cref="Spec"/>。</summary>
    public float? LifetimeSeconds => Body.Lifetime.DurationSeconds;

    /// <summary>已在场年龄（秒），随固定物理步累计。</summary>
    public float AgeSeconds => Body.Lifetime.AgeSeconds;

    /// <summary>剩余生命周期；无生命周期时为 <c>null</c>。</summary>
    public float? RemainingLifetimeSeconds => Body.Lifetime.RemainingSeconds;

    /// <summary>是否已耗尽生命周期，应在当前物理步后回收。</summary>
    public bool IsExpired => Body.Lifetime.IsExpired;

    /// <summary>本颗弹珠独立统计的物理碰撞次数（§3.1 / §3.2，不跨球继承）。</summary>
    public int PhysicalStrikeCount => _strikes.PhysicalStrikeCount;

    /// <summary>
    /// 持续贴合去重集合：在接触范围内且已计过分的撞钉。
    /// 只有后续物理步中心距严格大于半径和 + <c>DetachMargin</c> 后才移出。
    /// </summary>
    public IReadOnlyCollection<string> ContactedPegIds => Body.ContactedPegIds;

    /// <summary>接近困球阈值时给界面的提示状态（由盘面在每步结束后刷新）。</summary>
    public bool IsStuckWarning { get; internal set; }

    public void AddEffect(IMarbleBallEffect effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        _effects.Add(effect.Clone());
    }

    public bool HasActiveEffect<TEffect>() where TEffect : class, IMarbleBallEffect
    {
        for (var i = 0; i < _effects.Count; i++)
        {
            if (_effects[i] is TEffect && !_effects[i].IsExhausted)
                return true;
        }
        return false;
    }

    internal bool TryMarkChargePegTriggered(MarblePeg peg)
    {
        if (peg.HasAnyLineageIdIn(_triggeredChargePegIds))
            return false;

        peg.AddLineageIdsTo(_triggeredChargePegIds);
        return true;
    }

    internal void DispatchCollisionEffects(MarbleBoard board, MarbleVec position, List<MarbleEvent>? events)
    {
        var count = _effects.Count;
        if (count == 0)
            return;

        var context = new MarbleBallCollisionEffectContext(board, this, position, events);
        for (var i = 0; i < count; i++)
        {
            var effect = _effects[i];
            if (effect.IsExhausted)
                continue;
            effect.OnCollision(in context);
        }
    }

    internal void DispatchPegStrikeEffects(
        MarbleBoard board,
        MarblePeg peg,
        MarbleVec position,
        float radiusScale,
        List<MarbleEvent>? events,
        MarbleVec preImpactVelocity = default)
    {
        var count = _effects.Count;
        if (count == 0)
            return;

        var context = new MarbleBallPegStrikeEffectContext(board, this, peg, position, radiusScale, events, preImpactVelocity);
        for (var i = 0; i < count; i++)
        {
            var effect = _effects[i];
            if (effect.IsExhausted)
                continue;
            effect.OnPegStrike(in context);
        }
    }

    internal void DispatchStepFinishedEffects(MarbleBoard board, float deltaSeconds, List<MarbleEvent>? events)
    {
        var count = _effects.Count;
        if (count == 0)
            return;

        var context = new MarbleBallEffectContext(board, this, events);
        for (var i = 0; i < count; i++)
        {
            var effect = _effects[i];
            if (effect.IsExhausted)
                continue;
            effect.OnStepFinished(in context, deltaSeconds);
        }
    }

    internal void DispatchRemovedEffects(MarbleBoard board, MarbleBodyRemovalReason reason, List<MarbleEvent>? events)
    {
        var count = _effects.Count;
        if (count == 0)
            return;

        var context = new MarbleBallEffectContext(board, this, events);
        for (var i = 0; i < count; i++)
        {
            var effect = _effects[i];
            if (effect.IsExhausted)
                continue;
            effect.OnRemoved(in context, reason);
        }
    }

    internal EMarbleBombSize? ForecastEffectBombOnNextStrike()
    {
        EMarbleBombSize? largest = null;
        for (var i = 0; i < _effects.Count; i++)
        {
            var effect = _effects[i];
            if (effect.IsExhausted)
                continue;
            if (effect.ForecastBombOnNextStrike(this) is { } bombSize &&
                (largest is null || bombSize > largest.Value))
            {
                largest = bombSize;
            }
        }
        return largest;
    }
}
