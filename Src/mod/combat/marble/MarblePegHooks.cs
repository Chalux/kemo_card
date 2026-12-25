namespace KemoCard.Mod.Combat.Marble;

/// <summary>撞钉被命中的来源类别：区分弹珠本体、非弹珠飞行道具与派生机制（爆弹/镭射/连锁）。</summary>
public enum MarblePegHitSourceKind
{
    Ball = 0,
    Projectile = 1,
    Other = 2,
    Bomb = 3,
    Laser = 4,
    Chain = 5,
    Wave = 6,
}

/// <summary>撞钉触发一次记分的来源类别：区分命中计分与燃烧等非命中效果计分。</summary>
public enum MarblePegScoreTriggerKind
{
    Hit = 0,
    Effect = 1,
}

/// <summary>钩子 1 上下文：撞钉被弹珠物理撞击（仅限弹珠本体，不含非弹珠飞行道具）。</summary>
public readonly record struct MarblePegBallStrikeContext(
    MarbleBoard Board,
    MarbleBall Ball,
    MarblePeg Peg,
    MarbleVec Position);

/// <summary>钩子 2 上下文：撞钉被命中（弹珠或星星、水滴等非弹珠飞行道具均会触发）。</summary>
public readonly record struct MarblePegHitContext(
    MarbleBoard Board,
    MarblePeg Peg,
    MarblePegHitSourceKind SourceKind,
    int MultiplierPoints,
    MarbleVec Position,
    int? BallId = null,
    string? SourceId = null,
    MarbleColor SourceColor = MarbleColor.None,
    bool IsHeal = false,
    double TotalCount = 0d,
    double TotalHealCount = 0d);

/// <summary>钩子 3 上下文：撞钉触发一次记分（命中计分或燃烧等非命中状态效果计分均会触发）。</summary>
public readonly record struct MarblePegScoreContext(
    MarbleBoard Board,
    MarblePeg Peg,
    MarblePegScoreTriggerKind TriggerKind,
    int MultiplierPoints,
    int PegPoints,
    double Gained,
    double TotalCount,
    MarbleVec Position,
    int? BallId = null,
    string? SourceId = null,
    MarbleColor SourceColor = MarbleColor.None,
    bool IsHeal = false,
    double TotalHealCount = 0d);

/// <summary>充能撞钉触发上下文（§3.7，每颗弹珠单次在场最多触发 1 次）。</summary>
public readonly record struct MarbleChargePegTriggerContext(
    MarbleBoard Board,
    MarbleBall? Ball,
    MarblePeg Peg,
    MarblePegEffect Effect,
    MarbleVec Position);

/// <summary>灾变燃烧撞钉回合末触发上下文。</summary>
public readonly record struct MarbleBurningPegContext(
    MarbleBoard Board,
    MarblePeg Peg,
    MarblePegEffect Effect);

/// <summary>弹珠连锁成功触发（至少命中 1 枚撞钉）上下文。</summary>
public readonly record struct MarbleChainTriggerContext(
    MarbleBoard Board,
    MarblePeg SourcePeg,
    IReadOnlyList<string> HitPegIds,
    int? SourceBallId);

/// <summary>单颗弹珠离场结算上下文（离盘 / 生命周期耗尽 / 困球回收，不含特殊碰撞物）。</summary>
public readonly record struct MarbleBallSettledContext(
    MarbleBoard Board,
    MarbleBall Ball,
    MarbleBodyRemovalReason Reason);

/// <summary>
/// 撞钉三段式钩子接口：
/// 1) <see cref="OnPegStruckByBall"/>：撞钉被球撞击；
/// 2) <see cref="OnPegHit"/>：撞钉被命中（含非弹珠飞行道具，默认触发表观与半径膨胀）；
/// 3) <see cref="OnPegScored"/>：撞钉触发一次记分（含燃烧等非命中计分）。
/// </summary>
public interface IMarblePegHook
{
    /// <summary>钩子 1：撞钉被弹珠物理撞击。</summary>
    void OnPegStruckByBall(in MarblePegBallStrikeContext context) { }

    /// <summary>钩子 2：撞钉被命中（弹珠或非弹珠飞行道具）。</summary>
    void OnPegHit(in MarblePegHitContext context) { }

    /// <summary>钩子 3：撞钉触发一次记分（命中或燃烧等效果触发）。</summary>
    void OnPegScored(in MarblePegScoreContext context) { }

    /// <summary>充能撞钉被弹珠首次物理触发。</summary>
    void OnChargePegTriggered(in MarbleChargePegTriggerContext context) { }

    /// <summary>灾变燃烧撞钉在回合结束时触发额外效果。</summary>
    void OnBurningPegTurnEnd(in MarbleBurningPegContext context) { }

    /// <summary>本轮累计普攻 Count 发生变化（供「每累计 X 点 Count 触发」类被动监听）。</summary>
    void OnCountChanged(MarbleBoard board, double oldCount, double newCount) { }

    /// <summary>弹珠连锁成功触发（至少命中 1 枚撞钉）后回调。</summary>
    void OnChainTriggered(in MarbleChainTriggerContext context) { }

    /// <summary>单颗弹珠离场结算完成后回调（于当步撞钉结算与合并完成后统一派发）。</summary>
    void OnBallSettled(in MarbleBallSettledContext context) { }
}