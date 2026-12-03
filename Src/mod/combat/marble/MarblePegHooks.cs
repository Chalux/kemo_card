namespace KemoCard.Mod.Combat.Marble;

/// <summary>撞钉被命中的来源类别：区分弹珠本体与非弹珠飞行道具（星星、水滴等）。</summary>
public enum MarblePegHitSourceKind
{
    Ball = 0,
    Projectile = 1,
    Other = 2,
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
    int TotalCount = 0,
    int TotalHealCount = 0);

/// <summary>钩子 3 上下文：撞钉触发一次记分（命中计分或燃烧等非命中状态效果计分均会触发）。</summary>
public readonly record struct MarblePegScoreContext(
    MarbleBoard Board,
    MarblePeg Peg,
    MarblePegScoreTriggerKind TriggerKind,
    int MultiplierPoints,
    int PegPoints,
    int Gained,
    int TotalCount,
    MarbleVec Position,
    int? BallId = null,
    string? SourceId = null,
    MarbleColor SourceColor = MarbleColor.None,
    bool IsHeal = false,
    int TotalHealCount = 0);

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
}