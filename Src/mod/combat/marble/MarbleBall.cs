namespace KemoCard.Mod.Combat.Marble;

/// <summary>
/// 场上的一个活动碰撞体（弹珠或植物族特殊碰撞物）：位置 / 速度 / 半径 / 点数 / 已接触撞钉集合 / 困球观察窗口。
/// 各活动体之间默认互不碰撞（相互穿透），只与墙壁和撞钉碰撞。
/// </summary>
public sealed class MarbleBall
{
    private readonly HashSet<string> _contactedPegIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _triggeredChargePegIds = new(StringComparer.Ordinal);
    private readonly List<MarbleChainSpec> _chains = [];
    private MarblePegSpawnSpec? _firstHitSpawn;

    internal MarbleBall(int id, MarbleBallSpec spec, MarbleVec position, MarbleVec velocity, MarblePhysicsConfig config)
    {
        Id = id;
        Spec = spec;
        Position = position;
        Velocity = velocity;
        Traits = spec.Traits;
        LifetimeSeconds = spec.LifetimeSeconds;
        _firstHitSpawn = spec.FirstHitSpawn;
        Motion = new MarbleMotionWindow(config.StuckSamples + 1);
        Motion.Push(position, 0f);
        if (spec.Chains is not null)
        {
            foreach (var chain in spec.Chains)
                _chains.Add(chain.Clone());
        }
    }

    public int Id { get; }

    public MarbleBallSpec Spec { get; }

    public int Points => Spec.Points;

    public float Radius => Spec.Radius;

    public MarbleColor Color => Spec.Color;

    /// <summary>当前运行时特殊改造；可由盘面效果在飞行中追加 / 覆盖。</summary>
    public MarbleBallTraits Traits { get; internal set; }

    /// <summary>当前生命周期（秒）；<c>null</c> 表示不过期。初始值来自 <see cref="Spec"/>。</summary>
    public float? LifetimeSeconds { get; internal set; }

    /// <summary>当前生命周期是否由虚无状态临时赋予（关闭虚无时清除，不覆盖弹珠自身携带的生命周期）。</summary>
    internal bool LifetimeFromVoid { get; set; }

    /// <summary>已在场年龄（秒），随固定物理步累计；预测副本会一并复制。</summary>
    public float AgeSeconds { get; internal set; }

    /// <summary>剩余生命周期；无生命周期时为 <c>null</c>。</summary>
    public float? RemainingLifetimeSeconds => LifetimeSeconds is { } lifetime
        ? MathF.Max(0f, lifetime - AgeSeconds)
        : null;

    /// <summary>是否已耗尽生命周期，应在当前物理步后回收。</summary>
    public bool IsExpired => LifetimeSeconds is { } lifetime && AgeSeconds >= lifetime;

    public MarbleVec Position { get; internal set; }

    public MarbleVec Velocity { get; internal set; }

    /// <summary>本颗弹珠独立统计的物理碰撞次数（§3.1 / §3.2，不跨球继承）。</summary>
    public int PhysicalStrikeCount { get; internal set; }

    internal int CpStrikeCounter { get; set; }

    internal int CpTriggerCount { get; set; }

    internal int ScpStrikeCounter { get; set; }

    internal int ScpTierIndex { get; set; }

    public IReadOnlyList<MarbleChainSpec> Chains => _chains;

    public void AddChain(MarbleChainSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        _chains.Add(spec.Clone());
    }

    internal bool TryMarkChargePegTriggered(string pegId) => _triggeredChargePegIds.Add(pegId);

    /// <summary>
    /// 持续贴合去重集合：在接触范围内且已计过分的撞钉。
    /// 只有后续物理步中心距严格大于半径和 + <c>DetachMargin</c> 后才移出。
    /// </summary>
    public IReadOnlyCollection<string> ContactedPegIds => _contactedPegIds;

    /// <summary>接近困球阈值时给界面的提示状态（由盘面在每步结束后刷新）。</summary>
    public bool IsStuckWarning { get; internal set; }

    internal MarbleMotionWindow Motion { get; }

    /// <summary>是否还持有「首次撞钉生成特殊碰撞物」的一次性附魔。</summary>
    public bool HasFirstHitSpawn => _firstHitSpawn is not null;

    /// <summary>消耗一次性附魔：返回 true 时调用方应在本次碰撞位置生成对应特殊碰撞物。</summary>
    internal bool TryConsumeFirstHitSpawn(out MarblePegSpawnSpec spec)
    {
        if (_firstHitSpawn is not { } pending)
        {
            spec = default!;
            return false;
        }

        _firstHitSpawn = null;
        spec = pending;
        return true;
    }

    internal bool TryRegisterContact(string pegId) => _contactedPegIds.Add(pegId);

    /// <summary>
    /// 预测用的无副作用副本：位置 / 速度 / 已接触集合与本体一致。
    /// 计数器与困球窗口不复制——预测只关心「下一枚新接触的撞钉」，判定阈值时读本体计数。
    /// </summary>
    internal MarbleBall CloneForPrediction(MarblePhysicsConfig config)
    {
        var clone = new MarbleBall(Id, Spec, Position, Velocity, config);
        clone.Traits = Traits;
        clone.LifetimeSeconds = LifetimeSeconds;
        clone.AgeSeconds = AgeSeconds;
        clone.LifetimeFromVoid = LifetimeFromVoid;
        foreach (var pegId in _contactedPegIds)
            clone._contactedPegIds.Add(pegId);
        return clone;
    }

    internal void AdvanceAge(float deltaSeconds)
    {
        if (LifetimeSeconds is null || AgeSeconds >= LifetimeSeconds.Value)
            return;
        AgeSeconds = MathF.Min(LifetimeSeconds.Value, AgeSeconds + MathF.Max(0f, deltaSeconds));
    }

    internal bool IsContacting(string pegId) => _contactedPegIds.Contains(pegId);

    internal void RemoveContact(string pegId) => _contactedPegIds.Remove(pegId);
}