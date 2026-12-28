namespace KemoCard.Mod.Combat.Marble;

/// <summary>弹珠盘面的表现 / 调试事件基类：只携带值，不持有 Godot 对象。</summary>
public abstract record MarbleEvent;

/// <summary>钩子 1 事件：撞钉被弹珠物理撞击（不含非弹珠飞行道具）。</summary>
public sealed record MarblePegBallStruckEvent(
    int BallId,
    string PegId,
    MarbleVec Position) : MarbleEvent;

/// <summary>
/// 钩子 2 事件：一次有效撞钉命中（弹珠或星星、水滴等非弹珠飞行道具）。
/// 非弹珠来源的 <see cref="BallId"/> 为 -1；<see cref="Gained"/>、<see cref="TotalCount"/> 与
/// <see cref="TotalHealCount"/> 保留小数（含同色 1.5× 加成）并按 <see cref="int.MaxValue"/> 饱和。
/// </summary>
public sealed record MarblePegHitEvent(
    int BallId,
    string PegId,
    int BallPoints,
    int PegPoints,
    double Gained,
    double TotalCount,
    MarbleVec Position,
    MarblePegHitSourceKind SourceKind = MarblePegHitSourceKind.Ball,
    string? SourceId = null,
    bool IsHeal = false,
    double TotalHealCount = 0d,
    MarbleColor SourceColor = MarbleColor.None,
    MarbleColor PegColor = MarbleColor.None) : MarbleEvent;

/// <summary>
/// 钩子 3 事件：撞钉触发一次记分（既可来自命中，也可来自燃烧等非命中效果）。
/// </summary>
public sealed record MarblePegScoredEvent(
    string PegId,
    int MultiplierPoints,
    int PegPoints,
    double Gained,
    double TotalCount,
    MarbleVec Position,
    MarblePegScoreTriggerKind TriggerKind,
    int? BallId = null,
    string? SourceId = null,
    bool IsHeal = false,
    double TotalHealCount = 0d,
    MarbleColor SourceColor = MarbleColor.None,
    MarbleColor PegColor = MarbleColor.None) : MarbleEvent;

/// <summary>一次墙壁反弹（不计分，仅供表现层绘制撞墙光波与音效）。</summary>
public sealed record MarbleWallHitEvent(
    int BallId,
    MarbleVec Position,
    MarbleVec Normal,
    float ImpactSpeed) : MarbleEvent;

/// <summary>球体完全越过底部出口离盘；已得点数保留在盘面 <c>Count</c> / <c>HealCount</c> 中。</summary>
public sealed record MarbleBallLeftEvent(int BallId, double Count, double HealCount = 0d) : MarbleEvent;

/// <summary>困球回收；已得点数保留在盘面 <c>Count</c> / <c>HealCount</c> 中。</summary>
public sealed record MarbleBallStuckEvent(int BallId, double Count, double HealCount = 0d) : MarbleEvent;

/// <summary>生命周期耗尽回收（虚无状态）；已得点数保留在盘面 <c>Count</c> / <c>HealCount</c> 中。</summary>
public sealed record MarbleBallExpiredEvent(int BallId, double Count, double HealCount = 0d) : MarbleEvent;

/// <summary>虚无 / 地形改造状态变化：底墙开关、高度或弹珠默认生命周期。</summary>
public sealed record MarbleVoidStateChangedEvent(bool Active, float FloorY, float LifetimeSeconds) : MarbleEvent;

/// <summary>弹珠被追加 / 覆盖特殊改造与生命周期。</summary>
public sealed record MarbleBallTraitsAppliedEvent(
    int BallId,
    MarbleBallTraits Traits,
    float? LifetimeSeconds) : MarbleEvent;

/// <summary>特殊碰撞物生成：生成源（父钉 / 弹珠 / 调试附魔）播撒出新的飞行碰撞物。</summary>
public sealed record MarbleSpecialObjectSpawnedEvent(
    int ObjectId,
    string SourceId,
    MarbleVec Position,
    MarbleVec Velocity,
    float Radius,
    int Points,
    MarbleColor Color) : MarbleEvent;

/// <summary>盘面活动体（弹珠 / 特殊碰撞物）离场原因。</summary>
public enum MarbleBodyRemovalReason
{
    LeftBoard = 0,
    Expired = 1,
    Stuck = 2,
}

/// <summary>特殊碰撞物离场 / 生命周期耗尽 / 困住回收。</summary>
public sealed record MarbleSpecialObjectRemovedEvent(
    int ObjectId,
    MarbleVec Position,
    MarbleBodyRemovalReason Reason) : MarbleEvent;

/// <summary>重叠撞钉合并事件（规格 §12.5）：包含参与合并的原钉 ID 与稳定后的新钉状态。</summary>
public sealed record MarblePegMergedEvent(
    IReadOnlyList<string> SourcePegIds,
    string ResultPegId,
    MarbleVec Position,
    float Radius,
    int Points,
    MarbleColor ResultColor = MarbleColor.None) : MarbleEvent;

/// <summary>爆弹爆炸事件（§3.1）。</summary>
public sealed record MarbleBombExplodedEvent(
    MarbleVec Position,
    EMarbleBombSize Size,
    float EffectiveRadius,
    IReadOnlyList<string> HitPegIds,
    int? SourceBallId = null) : MarbleEvent;

/// <summary>镭射发射事件（§3.4）。</summary>
public sealed record MarbleLaserFiredEvent(
    EMarbleLaserDirection Direction,
    EMarbleLaserWidth Width,
    MarbleColor Color,
    MarbleVec Start,
    MarbleVec End,
    IReadOnlyList<string> HitPegIds) : MarbleEvent;

/// <summary>连锁触发事件（§3.5）。</summary>
public sealed record MarbleChainTriggeredEvent(
    string SourcePegId,
    IReadOnlyList<string> TargetPegIds,
    int? SourceBallId = null) : MarbleEvent;

/// <summary>CP 阈值触发获得 C-Count 事件（§3.2）。</summary>
public sealed record MarbleCpGainedEvent(
    int BallId,
    int TriggerNumber,
    int GainedCCount,
    int TotalCCount) : MarbleEvent;

/// <summary>充能撞钉触发事件（§3.7）。</summary>
public sealed record MarbleChargePegTriggeredEvent(
    string PegId,
    string EffectId,
    int? BallId) : MarbleEvent;

/// <summary>扇形浪潮生成事件（水族机制）。</summary>
public sealed record MarbleWaveSpawnedEvent(
    int WaveId,
    EMarbleWaveSize Size,
    MarbleVec Origin,
    MarbleVec Direction,
    float HalfAngleRadians,
    float MaxDistance) : MarbleEvent;

/// <summary>扇形浪潮碰墙反弹事件（水族机制）。</summary>
public sealed record MarbleWaveBouncedEvent(
    int WaveId,
    MarbleVec Position,
    MarbleVec NewDirection,
    int BounceCount) : MarbleEvent;

/// <summary>扇形浪潮结束时的总传播半径，供表现层在跨多个物理步时仍能定位浪花。</summary>
public sealed record MarbleWaveEndedEvent(int WaveId, float? FinalRadius = null) : MarbleEvent;

/// <summary>一个固定物理步的结果。</summary>
public sealed record MarbleStepResult(
    IReadOnlyList<MarbleEvent> Events,
    double Count,
    int ActiveBallCount,
    double HealCount = 0d,
    int CCount = 0);

/// <summary>
/// 瞄准预测结果。
/// </summary>
/// <param name="Points">
/// 逐物理步的球心终点采样（首点为发射口；被路径上限截断的那一步不计入），用于实弹一致性检查。
/// </param>
/// <param name="PathLength">已展示路径的累计长度，不会超过预览上限。</param>
/// <param name="FirstCollisionPoint">首次碰撞点；只有落在已展示路径内时才返回，否则为 null。</param>
/// <param name="LeftBoard">预测是否推进到球体完全越过底部出口。</param>
public sealed record MarbleTrajectory(
    IReadOnlyList<MarbleVec> Points,
    float PathLength,
    MarbleVec? FirstCollisionPoint,
    bool LeftBoard)
{
    /// <summary>
    /// 逐段折线点（绘制用）：首点为发射口，之后是每个物理步内实际各段位移的终点
    /// （同一步内的撞击折返会产生多个顶点），末点为按路径上限精确裁剪后的位置。
    /// </summary>
    public IReadOnlyList<MarbleVec> PathPoints { get; init; } = Array.Empty<MarbleVec>();
}
