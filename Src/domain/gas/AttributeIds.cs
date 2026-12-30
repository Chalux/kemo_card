using KemoCard.Frame.Gas;
namespace KemoCard.Domain.Gas;

public static class AttributeIds
{
    public const string Health = "Health";
    public const string MaxHealth = "MaxHealth";
    /// <summary>攻击（2026-12-02 起物攻/魔攻合并为唯一攻击属性）。</summary>
    public const string Attack = "Attack";

    /// <summary>防御（2026-12-02 起物防/魔防合并为唯一防御属性）。</summary>
    public const string Defense = "Defense";
    public const string HealPower = "HealPower";
    public const string MaxEnergy = "MaxEnergy";
    public const string InitialEnergy = "InitialEnergy";
    public const string Damage = "Damage";
    public const string Healing = "Healing";
    public const string DamageTakenScale = "DamageTakenScale";

    /// <summary>
    /// 治疗输出增加（2026-10-06 新增）：治疗量额外 <c>×(1 + 本属性)</c>，
    /// 与 <see cref="DamageDealtScale"/> 对伤害的关系同构。
    /// 「队伍获得绿属性的恢复的效果 +50%」这类增益用它表达。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="Healing"/>（历史遗留、当前无任何读取路径）区分：本键才是治疗结算真正读的那一份。
    /// 作用域 = 施疗者（与 <see cref="HealPower"/> 同侧）；多个来源同桶加算后一次性乘算。
    /// </remarks>
    public const string HealingDealtScale = "HealingDealtScale";

    /// <summary>
    /// 嘲讽值（2026-09-25 新增）：敌方<b>单体 / 随机</b>攻击优先选中嘲讽值最高的友方角色
    /// （见战斗规格「嘲讽」）；0 = 不嘲讽。范围/全体攻击不受影响。
    /// </summary>
    public const string Taunt = "Taunt";

    /// <summary>
    /// 护盾（2026-09-26 新增）：点名该角色槽位、且来源为敌方的伤害先按 <b>1 点护盾抵 1 点伤害</b>抵扣，
    /// 抵扣量从护盾里扣掉，余额再落到队伍共享账本（见战斗规格「护盾」）。
    /// </summary>
    /// <remarks>
    /// 护盾是<b>可消耗资源</b>而非修饰符：授予走 <c>GainShield</c>（写属性 base 值），
    /// 受击抵扣时同样写 base 值，因此聚合重算不会把它抹掉。0 = 无护盾，无上限，战斗内永久。
    /// 队伍账本（<c>scope: Team</c>）与自身结算的伤害（中毒 / 手牌槽伤害）不抵扣——与受击钩子同口径。
    /// </remarks>
    public const string Shield = "Shield";

    /// <summary>
    /// 全伤害增加：与受伤增加同桶加算，连携单独乘算——
    /// <c>伤害 × (1 + 本属性 + Σ受伤增加) × (1 + 连携加成)</c>（战斗规格 §1.3）。
    /// </summary>
    public const string DamageDealtScale = "DamageDealtScale";

    /// <summary>只对来源角色当前结算的卡牌伤害生效，与全伤害增加同桶加算。</summary>
    public const string CardDamageDealtScale = "CardDamageDealtScale";

    /// <summary>
    /// 只对<b>普通攻击</b>生效的目标受伤倍率（2026-09-21 新增）：
    /// 普攻伤害额外 × (1 + 本属性)，与 <see cref="DamageTakenScale"/> 同桶加算。
    /// 卡牌伤害不受影响——「受到的普通攻击伤害 +25%」这类弱化用它表达。
    /// </summary>
    public const string NormalAttackDamageTakenScale = "NormalAttackDamageTakenScale";

    /// <summary>
    /// 普通攻击的<b>额外</b>次数（2026-09-21 新增）：本回合普攻执行次数 = <c>1 + max(0, 本属性)</c>。
    /// 卡牌用 <c>Add</c> 叠加（<c>maxStacks</c> 控制上限），默认 0 = 只有一次普攻。
    /// </summary>
    public const string NormalAttackCount = "NormalAttackCount";

    /// <summary>
    /// 物理攻击<b>卡牌</b>的额外攻击次数（2026-10-06 新增）：卡牌结算时若该牌是
    /// <c>ECardType.Physics</c>，本次伤害的总段数 = 卡牌自身声明的段数 + <c>max(0, 本属性)</c>。
    /// 「物理攻击的卡牌攻击次数 +1」用它表达。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="NormalAttackCount"/> 的区别：后者只加<b>普通攻击</b>的轮数，
    /// 本键只加<b>物理卡牌</b>的伤害段数，两者互不影响（对应「物理攻击的卡牌·普攻的攻击次数 +1」的两半）。
    /// 只对 <c>CardType == Physics</c> 的卡生效——魔法 / 支援 / 治疗等卡牌不吃；
    /// 卡牌未声明任何次数参数时基准为 1 段，加成后同样至少 1 段。
    /// 判定依赖当前结算卡牌的类型（<c>CombatSimulation.CurrentCardType</c>），卡牌结算区间之外不生效。
    /// </remarks>
    public const string PhysicalCardAttackCount = "PhysicalCardAttackCount";

    /// <summary>
    /// 只对<b>普通攻击</b>生效的伤害增加（2026-09-21 新增）：普攻伤害额外 × (1 + 本属性)，
    /// 与 <see cref="DamageDealtScale"/> 同桶加算。卡牌伤害不受影响——「自身普通攻击伤害 +50%」用它表达。
    /// </summary>
    public const string NormalAttackDamageDealtScale = "NormalAttackDamageDealtScale";

    /// <summary>普通攻击（含追打）实际造成的生命损失按此比例额外授予攻击者护盾，默认 0。</summary>
    public const string NormalAttackShieldGainScale = "NormalAttackShieldGainScale";

    /// <summary>持有者产出的充能球恢复量增加，与其他恢复量加成加算。</summary>
    public const string OrbHealingScale = "OrbHealingScale";

    /// <summary>全队充能球自动触发时，整批球的伤害与恢复量增加。</summary>
    public const string AutoOrbPowerScale = "AutoOrbPowerScale";

    /// <summary>回合结束每次产球时额外复制的数量，复制球的产球者为属性持有者。</summary>
    public const string TurnEndOrbBonusCount = "TurnEndOrbBonusCount";

    /// <summary>
    /// 充能球伤害增加（2026-09-21 新增）：球伤害额外 <c>×(1 + 本属性)</c>，与 <see cref="DamageDealtScale"/>
    /// 按"加算"口径并入同一桶（见战斗规格「增伤与受伤增加一律加算」）。
    /// </summary>
    /// <remarks>
    /// 带元素掩码的修正（<c>AttributeModifierDefDto.elementMask</c>）不写在本键上，而是按元素拆到
    /// <see cref="OrbDamageScaleFor"/>；球结算时读「本键 + 该球元素对应键」之和。
    /// </remarks>
    public const string OrbDamageScale = "OrbDamageScale";

    /// <summary>某元素专属的球伤害增加键（由带掩码的修正写入，形如 <c>OrbDamageScale:Green</c>）。</summary>
    public static string OrbDamageScaleFor(KemoCard.Domain.Content.Definitions.EElement element) =>
        $"{OrbDamageScale}:{element}";

    /// <summary>技能伤害增加（主动技炮 / 阶层炮 / 技能类伤害），与全伤害增加同桶加算。</summary>
    public const string SkillDamageDealtScale = "SkillDamageDealtScale";

    /// <summary>反击伤害增加（受击反击与反击弹幕），与全伤害增加同桶加算。</summary>
    public const string CounterDamageDealtScale = "CounterDamageDealtScale";

    /// <summary>C 技能效果增幅（放大 C 技的伤害与附带治疗/护盾）。</summary>
    public const string CSkillPowerScale = "CSkillPowerScale";

    /// <summary>授予护盾效果增幅（1 + ShieldDealtScale）。</summary>
    public const string ShieldDealtScale = "ShieldDealtScale";

    /// <summary>弹珠 CP 阈值偏移（负数为降低阈值，如 -1 / -2）。</summary>
    public const string CpThresholdOffset = "CpThresholdOffset";

    /// <summary>弹珠 SCP 阈值偏移（负数为降低阈值）。</summary>
    public const string ScpThresholdOffset = "ScpThresholdOffset";

    /// <summary>目标受到卡牌伤害倍率增加。</summary>
    public const string CardDamageTakenScale = "CardDamageTakenScale";

    /// <summary>目标受到技能伤害倍率增加。</summary>
    public const string SkillDamageTakenScale = "SkillDamageTakenScale";

    /// <summary>目标受到反击伤害倍率增加。</summary>
    public const string CounterDamageTakenScale = "CounterDamageTakenScale";

    /// <summary>目标受到充能球伤害倍率增加。</summary>
    public const string OrbDamageTakenScale = "OrbDamageTakenScale";

    /// <summary>
    /// 镭射宽度档位加成（2026-12-18 新增）：发射镭射时把 <c>EMarbleLaserWidth</c> 档位向更粗方向平移该整数级数
    /// （四舍五入后累加并钳制在极细～极大之间）。「镭射宽度提高 2 级」即 <c>Add 2</c>。
    /// </summary>
    public const string LaserWidthBonus = "LaserWidthBonus";

    /// <summary>全队基础弹珠发射数加成（按所有友方累加）。</summary>
    public const string TeamBaseBallsBonus = "TeamBaseBallsBonus";

    /// <summary>本回合额外发射的蓝元素弹珠数（轮值角色作用域，在弹珠阶段开始时入队）。</summary>
    public const string ExtraBlueBalls = "ExtraBlueBalls";

    /// <summary>本回合额外发射的红元素弹珠数（轮值角色作用域，在弹珠阶段开始时入队）。</summary>
    public const string ExtraRedBalls = "ExtraRedBalls";

    /// <summary>额外发射的黄元素弹珠数（全队累加，在弹珠阶段开始时入队）。</summary>
    public const string ExtraYellowBalls = "ExtraYellowBalls";

    /// <summary>施加带 <c>debuff.poison</c> 标签的状态时，来源角色额外增加的层数。</summary>
    public const string PoisonApplyBonusStacks = "PoisonApplyBonusStacks";

    /// <summary>本回合额外发射的无元素弹珠数（轮值角色作用域，在弹珠阶段开始时入队）。</summary>
    public const string ExtraColorlessBalls = "ExtraColorlessBalls";

    /// <summary>弹珠发射力度加成倍率偏移（轮值角色作用域；+0.25 = 发射速度 ×1.25）。</summary>
    public const string MarbleLaunchSpeedScale = "MarbleLaunchSpeedScale";

    /// <summary>弹珠大小加成倍率偏移（轮值角色作用域；+0.25 = 弹珠半径 ×1.25，受上限约束）。</summary>
    public const string MarbleBallSizeScale = "MarbleBallSizeScale";

    /// <summary>浪潮档位加成（按全队累加；+1 = 浪潮尺寸提升 1 级）。</summary>
    public const string MarbleWaveTierBonus = "MarbleWaveTierBonus";

    /// <summary>连锁获得 Count 的额外倍率（按全队累加；+1 表示增加 1 倍，即 2 倍）。</summary>
    public const string ChainCountScale = "ChainCountScale";

    /// <summary>红元素撞钉记分数值强化（按轮值角色作用域；+0.5 = 红钉得分 ×1.5）。</summary>
    public const string RedPegScoreScale = "RedPegScoreScale";

    /// <summary>普攻与追打无视目标防御比例（[0, 1]）。</summary>
    public const string NormalAttackIgnoreDefenseRatio = "NormalAttackIgnoreDefenseRatio";

    /// <summary>普攻与追打仅对带 <c>debuff.marked</c> 的目标生效的无视防御比例（[0, 1]）。</summary>
    public const string NormalAttackIgnoreDefenseVsMarked = "NormalAttackIgnoreDefenseVsMarked";

    /// <summary>普攻与追打额外折算队伍最大生命上限的比例（如 0.03）。</summary>
    public const string NormalAttackTeamMaxHpScale = "NormalAttackTeamMaxHpScale";

    /// <summary>普攻转盾单次上限（0 = 无上限，>0 时封顶）。</summary>
    public const string NormalAttackShieldGainCap = "NormalAttackShieldGainCap";

    /// <summary>持续伤害（DOT）增伤，与全伤害增加同桶加算。</summary>
    public const string DotDamageDealtScale = "DotDamageDealtScale";

    /// <summary>目标受到持续伤害（DOT）倍率增加。</summary>
    public const string DotDamageTakenScale = "DotDamageTakenScale";
}