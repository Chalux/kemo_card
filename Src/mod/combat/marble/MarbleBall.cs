namespace KemoCard.Mod.Combat.Marble;

/// <summary>
/// 场上的一颗活跃弹珠：位置 / 速度 / 半径 / 点数 / 已接触撞钉集合 / 困球观察窗口。
/// 各活跃球之间默认互不碰撞（相互穿透），只与墙壁和撞钉碰撞。
/// </summary>
public sealed class MarbleBall
{
    private readonly HashSet<string> _contactedPegIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _triggeredChargePegIds = new(StringComparer.Ordinal);
    private readonly List<MarbleChainSpec> _chains = [];

    internal MarbleBall(int id, MarbleBallSpec spec, MarbleVec position, MarbleVec velocity, MarblePhysicsConfig config)
    {
        Id = id;
        Spec = spec;
        Position = position;
        Velocity = velocity;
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

    internal bool TryRegisterContact(string pegId) => _contactedPegIds.Add(pegId);

    /// <summary>
    /// 预测用的无副作用副本：位置 / 速度 / 已接触集合与本体一致。
    /// 计数器与困球窗口不复制——预测只关心「下一枚新接触的撞钉」，判定阈值时读本体计数。
    /// </summary>
    internal MarbleBall CloneForPrediction(MarblePhysicsConfig config)
    {
        var clone = new MarbleBall(Id, Spec, Position, Velocity, config);
        foreach (var pegId in _contactedPegIds)
            clone._contactedPegIds.Add(pegId);
        return clone;
    }

    internal bool IsContacting(string pegId) => _contactedPegIds.Contains(pegId);

    internal void RemoveContact(string pegId) => _contactedPegIds.Remove(pegId);
}