using KemoCard.Frame.Condition;
namespace KemoCard.Domain.Condition;

/// <summary>
/// Combat 域的条件上下文（2026-09-21 启用）：效果 <c>conditions</c> 在<b>战斗内</b>求值时可用。
/// </summary>
/// <remarks>
/// 刻意只暴露基础类型（<see cref="int"/> 位标志），避免 <c>Frame.Condition</c> 反向依赖内容层枚举
/// （内容是 <c>Frame.Content</c> → <c>Frame.Condition</c> 的调用方向）。
/// 属性/种族位标志的口径与 <c>CardDto.Element</c>、<c>CharacterDto.Race</c> 一致。
/// </remarks>
public interface ICombatCondContext
{
    /// <summary>全场累计回合数（换波不清零）。</summary>
    int TurnNumber { get; }

    /// <summary>波内回合计数（换波清零）。</summary>
    int TurnsIntoWave { get; }

    /// <summary>当前输出来源的角色槽位索引（-1 = 非角色来源）。</summary>
    int SourceCharacterIndex { get; }

    /// <summary>
    /// 条件主体（身份类条件用）的属性/种族位标志（2026-09-26 新增）：效果条件缺省 = 来源角色；
    /// 目标筛选时逐候选设置；buff 持有者条件 = 持有者。未设置时为 0（<c>None</c>）。
    /// </summary>
    int SubjectElementFlags { get; }

    /// <summary>条件主体的种族位标志（与 <see cref="SubjectElementFlags"/> 同口径）。</summary>
    int SubjectRaceFlags { get; }

    /// <summary>
    /// 本回合该角色打出的卡牌张数：只统计属性与 <paramref name="elementFlags"/> 有交集的卡
    /// （<paramref name="elementFlags"/> 为 0 时不筛属性）。含空放——牌离开手牌即算打出。
    /// </summary>
    int CountCardsPlayedThisTurn(int characterIndex, int elementFlags);

    /// <summary>当前完整标记队列中该角色的卡牌张数；0 元素掩码不筛属性，无模拟上下文时为 0。</summary>
    int CountCardsQueuedForExecution(int characterIndex, int elementFlags) => 0;

    /// <summary>
    /// 本回合连携定档的参与人数（不同角色数）：<paramref name="elementFlags"/> 为 0 时取
    /// <b>当前正在结算的卡牌</b>的属性；取这些属性里人头数的最大值（多属性卡取最优）。
    /// 结算区间之外返回 0（"这张牌够不够 N 连携档"类条件读它）。
    /// </summary>
    int CountChainParticipants(int elementFlags);

    /// <summary>
    /// 上阵名单中同时命中 (elementFlags, raceFlags) 的角色数（0 掩码 = 不筛该维度）：
    /// 两个维度都配置时默认取"或"，<paramref name="matchAll"/> 取"且"（与目标筛选同口径）。
    /// 非玩家侧上下文（槽位等）返回 0。
    /// </summary>
    int CountPartyIdentityMatches(int elementFlags, int raceFlags, bool matchAll);

    /// <summary>
    /// 当前正在结算的充能球<b>触发批次</b>里是否有匹配的球（2026-09-26 新增，供 <c>OrbTriggered</c> 条件用）：
    /// <paramref name="elementMask"/> 为 0 时不筛属性、<paramref name="orbTypeId"/> 为空时不筛球类型，
    /// 两者都给出时须同时命中。
    /// </summary>
    /// <remarks>
    /// 批次区间只在 <c>onOrbTriggered</c> 钩子的效果求值期间有效（逐球触发效果与区间之外一律 false）；
    /// 无模拟上下文（buff 持有者 / 槽位容器）恒为 false。
    /// </remarks>
    bool OrbTriggeredInBatch(int elementMask, string? orbTypeId);

    /// <summary>
    /// 该槽位角色<b>上一回合</b>是否受到过伤害（2026-09-26 新增，供 <c>TookDamageLastTurn</c> 条件用）。
    /// </summary>
    /// <remarks>
    /// 上下文保留主体身份，只有玩家角色可读该账本；目标筛选读取候选，效果条件读取来源。
    /// 无模拟上下文与越界主体恒为 false。
    /// </remarks>
    bool SubjectTookDamageLastTurn();

    /// <summary>存活敌人中是否存在持有指定有效 Buff 标签的目标。</summary>
    bool AnyLivingEnemyHasBuffTag(string tag) => false;

    /// <summary>扩展版出牌计数（支持种族筛选、全队范围与不同出牌角色数统计）。</summary>
    /// <remarks>
    /// 默认实现仅当扩展筛选均为空（无种族筛选、非全队、非去重计数）时退回
    /// <see cref="CountCardsPlayedThisTurn(int, int)"/>；使用任何扩展筛选时返回 0，
    /// 不再静默忽略参数。需要真正支持扩展筛选的实现必须覆写本方法。
    /// </remarks>
    int CountCardsPlayedThisTurn(
        int characterIndex,
        int elementFlags,
        int raceFlags,
        bool teamWide,
        bool distinctActors,
        bool matchAll = false) =>
        raceFlags == 0 && !teamWide && !distinctActors
            ? CountCardsPlayedThisTurn(characterIndex, elementFlags)
            : 0;

    int CrescendoLevel => 0;

    int DecrescendoLevel => 0;

    int? LastPlayedCardCost => null;

    int? PreviousCardPaidCostThisTurn => null;

    int CurrentCardPaidCost => 0;

    /// <summary>当前正在结算卡牌是否带有 [镜面] 词条。</summary>
    bool CurrentCardHasMirror => false;

    /// <summary>本轮弹珠累计 Count（向下取整）；无模拟上下文时为 0。</summary>
    int MarbleCount => 0;

    /// <summary>队伍当前生命占最大生命上限的比例（[0, 1]）；无模拟上下文时为 1。</summary>
    float TeamHpRatio => 1f;

    int OrbQueueCount => 0;

    bool HasChargePeg => false;

    /// <summary>
    /// 是否存在指定 CombatEffectId 前缀的充能撞钉；前缀为空等价于 <see cref="HasChargePeg"/>。
    /// 默认实现只在未指定前缀时退回 <see cref="HasChargePeg"/>，带前缀查询返回 false（不静默忽略前缀）。
    /// </summary>
    bool HasChargePegMatching(string? combatEffectPrefix) =>
        string.IsNullOrWhiteSpace(combatEffectPrefix) && HasChargePeg;

    bool ChargePegTriggeredLastTurn => false;

    bool SubjectHasShieldOrTaunt() => false;

    /// <summary>条件主体当前嘲讽属性值是否大于 0（供 <c>HasTaunt</c> 条件用）。</summary>
    bool SubjectHasTaunt() => false;

    bool ActiveSkillCastThisTurn(bool selfOnly) => false;

    int GetBuffStacks(string buffId, bool teamWide) => 0;

    int MaxLivingEnemyDebuffCount => 0;

    bool CounteredLastTurn => false;

    int CurrentCCount => 0;

    bool SubjectHasFollowUp() => false;

    bool TargetEnemyHasDebuffCountAtLeast(int minCount) => false;

    /// <summary>效果目标是否持有指定有效 Buff 标签（目标限定条件；无目标时为 false）。</summary>
    bool TargetHasBuffTag(string tag, bool expected = true) => false;

    /// <summary>效果目标身上的负面 Buff 数量（目标限定条件；无目标时为 0）。</summary>
    int TargetDebuffCount => 0;

    bool LastSettledCardMatches(int elementFlags, int raceFlags, IReadOnlyCollection<string>? cardTypeNames) => false;
}