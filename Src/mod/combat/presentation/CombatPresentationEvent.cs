using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
// EDiscardChannel 在 Effects；ECombatPhase 在 StateMachine；EDamageKind / EElement 在内容定义。

namespace KemoCard.Mod.Combat.Presentation;

/// <summary>
/// 表现事件基类（战斗规格 §16）：战斗逻辑在编排层记录"发生了什么"，界面事后取走并安排动画。
/// 所有事件只携带<b>值</b>（索引 / id / 数值 / 目标引用），不得持有运行时对象引用，也不得引用 Godot。
/// </summary>
public abstract record CombatPresentationEvent;

/// <summary>相位切换（只在真的变化时发）。</summary>
public sealed record PhaseChangedEvent(ECombatPhase From, ECombatPhase To, int TurnNumber) : CombatPresentationEvent;

/// <summary>BattleStart 管线开始。</summary>
public sealed record BattleStartedEvent : CombatPresentationEvent;

/// <summary>换波完成（敌人已替换，界面应按状态重建敌方舞台）。</summary>
public sealed record WaveStartedEvent(int WaveIndex) : CombatPresentationEvent;

public sealed record EnemySummonedEvent(int EnemyIndex, string DefinitionId, int Hp, int MaxHp) : CombatPresentationEvent;

public sealed record BattleMechanismDamageEvent(string MechanismId, float Amount, int HpAfter, int MaxHp) : CombatPresentationEvent;

/// <summary>敌方意图徽章分类：仅由技能定义推导，不携带任何友方目标信息。</summary>
public enum EEnemyIntentKind
{
    None,
    Attack,
    MultiAttack,
    Defend,
    Heal,
    Buff,
    Debuff,
    Summon,
    LifeBar,
    Special,
}

public sealed record EnemyIntentChangedEvent(
    int EnemyIndex,
    string SkillNameId,
    string SkillDescriptionId,
    int ActionCount,
    bool AwaitingLifeBar,
    EEnemyIntentKind IntentKind = EEnemyIntentKind.None) : CombatPresentationEvent;

public sealed record EnemyLifeBarChangedEvent(int EnemyIndex, int LifeBarIndex, int LifeBarCount, int Hp, int MaxHp)
    : CombatPresentationEvent;

/// <summary>一次抽到的牌：落到哪个手牌槽、是哪张卡。</summary>
public sealed record DrawnCard(int SlotIndex, string CardId, string RuntimeInstanceId);

/// <summary>某角色一次抽牌步骤抽到的全部牌（开局抽满 / 阶段抽牌各发一次）。</summary>
public sealed record CardsDrawnEvent(int CharacterIndex, IReadOnlyList<DrawnCard> Cards) : CombatPresentationEvent;

/// <summary>一张牌离开手牌槽进入弃牌堆。</summary>
public sealed record CardDiscardedEvent(int CharacterIndex, int SlotIndex, string CardId, EDiscardChannel Channel, string RuntimeInstanceId)
    : CombatPresentationEvent;

/// <summary>一张已标记牌开始结算（"角色移动到目标面前攻击"挂这里）。</summary>
public sealed record CardSettleStartedEvent(
    int CharacterIndex,
    int SlotIndex,
    string CardId,
    IReadOnlyList<CombatTargetRef> Targets) : CombatPresentationEvent;

/// <summary>一张牌结算结束（"回到原位"挂这里）。</summary>
public sealed record CardSettleEndedEvent(int CharacterIndex, int SlotIndex, string CardId) : CombatPresentationEvent;

/// <summary>伤害已写入（唯一 choke point：<c>DamagePipeline.NotifyAfter</c>）。</summary>
public sealed record DamageDealtEvent(
    CombatTargetRef Source,
    CombatTargetRef Target,
    float Amount,
    EDamageKind Kind,
    EElement Element,
    string? EffectId,
    int TargetHpAfter,
    int TargetMaxHp,
    bool TargetAlive) : CombatPresentationEvent;

/// <summary>敌方攻击命中玩家：先播飞行特效，再播损血；护盾或减伤完全抵消时也发出。</summary>
public sealed record EnemyAttackHitEvent(int EnemyIndex, CombatTargetRef Target) : CombatPresentationEvent;

/// <summary>治疗已写入（队伍账本或敌方单位）。</summary>
public sealed record HealedEvent(
    CombatTargetRef Source,
    CombatTargetRef Target,
    float Amount,
    int HpAfter,
    int MaxHp) : CombatPresentationEvent;

/// <summary>持有 buff 的角色或敌人。</summary>
public readonly record struct BuffHolderRef(CombatTargetRef Target);

/// <summary>新 buff 实例挂上持有者。</summary>
public sealed record BuffAppliedEvent(BuffHolderRef Holder, string BuffId, int Stacks) : CombatPresentationEvent;

/// <summary>已有 buff 层数变化（叠层或逐层脱落）。</summary>
public sealed record BuffStacksChangedEvent(BuffHolderRef Holder, string BuffId, int Stacks) : CombatPresentationEvent;

/// <summary>buff 实例被移除（到期 / 驱散 / 替换 / 互斥覆盖）。</summary>
public sealed record BuffRemovedEvent(BuffHolderRef Holder, string BuffId) : CombatPresentationEvent;

/// <summary>
/// 弹珠阶段结算前的纯计算展示：同时展示本轮普攻 Count 与治疗 Count，持续 1 秒后收起盘面。
/// 该事件只承载计算结果，不绑定任何伤害结算。
/// </summary>
public sealed record MarbleCalculationRevealEvent(
    int TotalCount,
    int TotalHealCount) : CombatPresentationEvent;

/// <summary>
/// 弹珠阶段治疗结算前的 治疗点数 × 回复量 表现事件：
/// 只要治疗点数与有效回复量均大于 0（无视当前是否满血），即发出用于播放粉色 Balatro 风格乘法过场动画。
/// </summary>
public sealed record MarbleHealSettlementRevealEvent(
    int CharacterIndex,
    int TotalHealCount,
    float HealPower,
    float Result) : CombatPresentationEvent;

/// <summary>
/// 弹珠阶段结算前的点数 × 攻击力表现事件：在首包 <see cref="NormalAttackStrikeEvent"/> 之前发出，
/// 界面先等待 1 秒，再把右上角 Count 移到屏幕中间偏左并播放 Balatro 风格的乘法结算动画。
/// </summary>
public sealed record MarbleSettlementRevealEvent(
    int CharacterIndex,
    int TotalCount,
    float Attack,
    EDamageKind Kind,
    EElement Element,
    float Result) : CombatPresentationEvent;

/// <summary>
/// 普通攻击的一次打击开始（本体或追打）：在其后的 <see cref="DamageDealtEvent"/> 之前发出，
/// <see cref="Targets"/> 为本次打击将命中的存活敌人。
/// </summary>
public sealed record NormalAttackStrikeEvent(
    int CharacterIndex,
    EDamageKind Kind,
    EElement Element,
    bool IsOwnerStrike,
    IReadOnlyList<CombatTargetRef> Targets,
    string CharacterId = "") : CombatPresentationEvent;

/// <summary>主动技施放成功（已扣计数、执行载荷前发出）。</summary>
public sealed record ActiveSkillCastEvent(
    int CharacterIndex,
    string CharacterId,
    string SkillId,
    int TierIndex,
    int TierCount,
    IReadOnlyList<CombatTargetRef> Targets,
    string? AnimationId = null,
    string? SfxId = null,
    EElement Element = EElement.None) : CombatPresentationEvent;

/// <summary>领域变更（展开 / 同侧替换合并为单条 / 到期或移除）。</summary>
public sealed record DomainChangedEvent(
    ECombatSide Side,
    string? PreviousDomainId,
    string? CurrentDomainId,
    int Revision,
    string? DisplayDomainId) : CombatPresentationEvent;

/// <summary>敌人开始行动（意图已定）。</summary>
public sealed record EnemyActionStartedEvent(int EnemyIndex, string SkillId) : CombatPresentationEvent;

/// <summary>敌人行动结束。</summary>
public sealed record EnemyActionEndedEvent(int EnemyIndex, string SkillId) : CombatPresentationEvent;

/// <summary>充能球入队。</summary>
public sealed record OrbGainedEvent(
    string OrbTypeId,
    int ProducerIndex,
    int QueueCount,
    bool IsEternal = false) : CombatPresentationEvent;

/// <summary>充能球触发（按入队顺序列出球类型，并附触发后保留的永恒球快照）。</summary>
public sealed record OrbsTriggeredEvent(
    IReadOnlyList<string> OrbTypeIds,
    bool Automatic,
    IReadOnlyList<KemoCard.Mod.Combat.Orbs.OrbInstance>? RetainedOrbs = null) : CombatPresentationEvent;

/// <summary>角色能量变化（当前 / 可用 / 上限）。</summary>
public sealed record EnergyChangedEvent(int CharacterIndex, int Current, int Available, int Max) : CombatPresentationEvent;

/// <summary>弹珠阶段 C 技能触发（§3.2）。</summary>
public sealed record CSkillTriggeredEvent(int CharacterIndex, string SkillId, int CCount) : CombatPresentationEvent;

/// <summary>渐强 / 渐弱等级变化（§3.6）。</summary>
public sealed record CrescendoChangedEvent(int Level, int? LastPlayedCost, int DecrescendoLevel = 0) : CombatPresentationEvent;

/// <summary>
/// 技能动作直接操作弹珠板产生的表现事件（爆弹 / 镭射 / 生钉等）：
/// 这些事件不经过物理步进，需要经表现队列交给当前可见的弹珠面板消费。
/// </summary>
public sealed record MarbleFxEvent(MarbleEvent Event) : CombatPresentationEvent;