namespace KemoCard.Mod.Combat;

public static class CombatConstants
{
    public const int MaxDecksPerCharacter = 10;
    public const int MinCardsPerDeck = 1;
    public const int MaxCardsPerDeck = 10;
    public const int TeamHandLimit = 10;

    /// <summary>第 1 回合开始时在各角色基准抽牌（共 3 张）之上额外抽取的张数（3 + 7 = 10 满手）。</summary>
    public const int FirstTurnExtraDraw = 7;

    /// <summary>玩家队伍的出战人数。</summary>
    public const int SlotCount = 3;

    /// <summary>规格 §2.5：封印以 GAS GrantedTags 约定标签承载。</summary>
    public const string SealedTag = "combat.state.sealed";

    /// <summary>
    /// 中毒（2026-09-21）：以 GAS GrantedTags 约定标签承载；持有 <c>trait.immune_poison</c> 的角色
    /// 免疫带该标签的效果（中毒本体由将来的内容用该标签 + 钩子拼装）。
    /// </summary>
    public const string PoisonTag = "debuff.poison";

    /// <summary>病毒标记：病毒免疫在 Buff / GE 投放前拦截该标签的效果。</summary>
    public const string VirusTag = "debuff.virus";

    /// <summary>持续伤害（DOT）标记：通用持续伤害机制标签（幻想种族以高费用/DOT 为代表特色之一，非该种族独占）。</summary>
    public const string DotTag = "debuff.dot";

    /// <summary>
    /// 普通攻击的伤害系数：1 = 100% 攻击力，再减目标对应防御（见普通攻击规格）。
    /// 调到 0 可临时关闭普攻的伤害（仍会执行并消耗本回合的普攻机会）。
    /// </summary>
    public const float NormalAttackScale = 1.0f;

    /// <summary>
    /// 弹珠治疗的单点回复量缩放系数：1 = 100% 回复量（<c>HealPower</c>）。
    /// </summary>
    public const float MarbleHealScale = 1.0f;
}