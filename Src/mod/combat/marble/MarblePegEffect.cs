namespace KemoCard.Mod.Combat.Marble;

/// <summary>
/// 撞钉附加效果（规格 §12.5）：单钉至多持有 1 份，合并后优先保留主钉效果；
/// 命中时可触发膨胀（<see cref="ExpandRadiusOnHit"/>）、额外加点（<see cref="BonusPointsOnHit"/>）、
/// 爆弹 / 连锁，或按 <see cref="SpawnSpec"/> 播撒特殊碰撞物。
/// </summary>
public sealed record MarblePegEffect(
    string EffectId,
    int? RemainingTriggers = null,
    int? RemainingTurns = null,
    bool Persistent = false,
    float ExpandRadiusOnHit = 0f,
    int BonusPointsOnHit = 0,
    EMarblePegEffectKind Kind = EMarblePegEffectKind.Standard,
    int OwnerCharacterIndex = -1,
    string? CombatEffectId = null,
    int MaxTriggersPerTurn = 0,
    EMarbleBombSize? BombSize = null,
    MarbleChainSpec? ChainSpec = null,
    MarblePegSpawnSpec? SpawnSpec = null);