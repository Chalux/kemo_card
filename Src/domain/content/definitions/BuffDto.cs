using KemoCard.Frame.Content;
using System.Text.Json.Serialization;

namespace KemoCard.Domain.Content.Definitions;

/// <summary>
/// Buff tag 约定：类别（被动/主动/队长技）与机制 tag 统一走 <see cref="BuffDto.Tags"/>，
/// 不设独立字段。驱散与"被动无效/沉默"类效果按这些 tag 筛选目标。
/// </summary>
public static class BuiltinBuffTags
{
    /// <summary>免疫伤害；伤害管线在生命写入前检查。</summary>
    public const string TraitImmuneDamage = "trait.immune_damage";

    /// <summary>被动来源（角色被动等）；"被动无效"类效果按此筛选。</summary>
    public const string Passive = "buff.passive";

    /// <summary>主动技来源的增益。</summary>
    public const string Active = "buff.active";

    /// <summary>队长技来源（预留）。</summary>
    public const string Leader = "buff.leader";

    /// <summary>不可驱散：任何清除增益的效果都不移除带此 tag 的 buff。</summary>
    public const string Undispellable = "buff.undispellable";

    /// <summary>角色负面效果的公共分类，封印兼容既有 combat.state 标签。</summary>
    public static bool IsDebuffTag(string tag) => tag == "debuff" ||
        tag.StartsWith("debuff.", StringComparison.Ordinal) || tag == "combat.state.sealed";

    /// <summary>槽位伤害效果：该槽打出卡牌时，打出者受到参数伤害（结算前触发）。</summary>
    public const string SlotDamage = "slot.damage";

    /// <summary>充能：该槽打出卡牌时计数递减，归零触发载荷并重置。</summary>
    public const string SlotCharge = "slot.charge";

    /// <summary>定时：回合末倒计时归零后造成伤害，并扩散到左右相邻手牌槽。</summary>
    public const string SlotTimer = "slot.timer";
    public const string TraitImmuneSlotTimer = "trait.immune_slot_timer";
    /// <summary>敌方标记；存在判定只查询存活敌人的有效 Buff。</summary>
    public const string Marked = "debuff.marked";

    /// <summary>
    /// 暴风（2026-09-23）：该槽打出卡牌时，把附近手牌槽的牌吹散（弃置）。
    /// 与"手牌槽伤害"同属槽位减益，但惩罚是手牌而非血量：槽位定义声明载荷效果与
    /// <c>adjacentSlots</c>（向外扩散几个槽），由 <c>BuffRuntime.FireSlotCardPlayed</c> 逐槽触发。
    /// </summary>
    public const string SlotStorm = "slot.storm";

    /// <summary>特征：免疫手牌槽伤害效果（chalux 被动1）。</summary>
    public const string TraitImmuneSlotDamage = "trait.immune_slot_damage";

    /// <summary>特征：免疫手牌槽暴风效果（冯·诺依曼 被动1）——自己的手牌不会被暴风吹散。</summary>
    public const string TraitImmuneSlotStorm = "trait.immune_slot_storm";

    /// <summary>
    /// 追打（2026-09-21；2026-12-08 修订）：角色参与普通攻击的能力。
    /// 非轮值角色持有时以 <c>params.percent</c>%（缺省 100）参与普攻；
    /// 轮值角色自身持有超过 100% 的追打比例时，普攻改用该追打比例代替默认 100%。
    /// </summary>
    public const string TraitFollowUp = "trait.follow_up";

    /// <summary>特征：免疫手牌槽封印（封印以 <c>combat.state.sealed</c> 标签承载）。</summary>
    public const string TraitImmuneSeal = "trait.immune_seal";

    /// <summary>仅槽位 buff：该槽当前牌的费用视为 0（<c>CardCostCalculator</c> 读它）。</summary>
    public const string SlotFreeCost = "slot.free_cost";

    /// <summary>特征：免疫中毒（带 <c>debuff.poison</c> 标签的效果对该角色无效）。</summary>
    public const string TraitImmunePoison = "trait.immune_poison";

    /// <summary>特征：免疫带 debuff.virus 标签的病毒效果。</summary>
    public const string TraitImmuneVirus = "trait.immune_virus";

    /// <summary>持续伤害（DOT）标记：用于幻想种族及持续伤害引爆/增伤筛选。</summary>
    public const string Dot = "debuff.dot";
}

/// <summary>buff 的投放范围：被动等团队型 buff 声明挂到每个队友。</summary>
public enum EBuffApplyScope
{
    Self,
    AllAllies,
}

/// <summary>
/// 连携属性注入的一条规则（2026-09-26 参数化，取代 <c>trait.chain_inject_red</c> /
/// <c>trait.chain_yellow_counts_blue</c>）：打出 <see cref="From"/> 中任一属性的卡时，
/// 该卡在连携统计里额外计入 <see cref="Add"/> 的属性；<see cref="From"/> 为空 = 任意卡。
/// 配 <c>applyScope: AllAllies</c> 即全队生效。
/// </summary>
public sealed class ChainElementInjectDto
{
    [JsonPropertyName("from")]
    public List<EElement> From { get; init; } = [];

    [JsonPropertyName("add")]
    public List<EElement> Add { get; init; } = [];
}

public sealed class BuffEffectHooksDto
{
    [JsonPropertyName("onApply")]
    public List<EffectRefDto> OnApply { get; init; } = [];

    [JsonPropertyName("onTurnStart")]
    public List<EffectRefDto> OnTurnStart { get; init; } = [];

    [JsonPropertyName("onTurnEnd")]
    public List<EffectRefDto> OnTurnEnd { get; init; } = [];

    [JsonPropertyName("onStackChanged")]
    public List<EffectRefDto> OnStackChanged { get; init; } = [];

    [JsonPropertyName("onRemove")]
    public List<EffectRefDto> OnRemove { get; init; } = [];

    /// <summary>每个战斗波次（阶层）开始时触发。</summary>
    [JsonPropertyName("onWaveStart")]
    public List<EffectRefDto> OnWaveStart { get; init; } = [];

    /// <summary>持有者释放主动技后触发。</summary>
    [JsonPropertyName("onActiveSkillCast")]
    public List<EffectRefDto> OnActiveSkillCast { get; init; } = [];

    /// <summary>仅槽位 buff：该槽打出卡牌时触发（结算前）。目标由效果参数 <c>hookTargets</c> 决定。</summary>
    [JsonPropertyName("onSlotCardPlayed")]
    public List<EffectRefDto> OnSlotCardPlayed { get; init; } = [];

    /// <summary>持有者自身手牌槽充能归零并结算载荷后触发一次；未完成充能不触发。</summary>
    [JsonPropertyName("onSlotChargeTriggered")]
    public List<EffectRefDto> OnSlotChargeTriggered { get; init; } = [];

    /// <summary>每名敌人完成入场初始化后，向玩家角色分发；默认目标为该入场敌人。</summary>
    [JsonPropertyName("onEnemyEntered")]
    public List<EffectRefDto> OnEnemyEntered { get; init; } = [];

    /// <summary>持有者打出的卡牌<b>结算完成后</b>触发（逐张，本回合内累计；2026-09-21 新增）。</summary>
    [JsonPropertyName("onCardSettled")]
    public List<EffectRefDto> OnCardSettled { get; init; } = [];

    /// <summary>充能球整批自动触发结算后，对全队角色各触发一次。</summary>
    [JsonPropertyName("onOrbAutoTriggered")]
    public List<EffectRefDto> OnOrbAutoTriggered { get; init; } = [];

    /// <summary>星爆：充能球队列充满后、执行充能球效果之前，对全队角色各触发一次。</summary>
    [JsonPropertyName("onStarburst")]
    public List<EffectRefDto> OnStarburst { get; init; } = [];

    /// <summary>持有者最终护盾值由正数降至零时触发。</summary>
    [JsonPropertyName("onShieldDepleted")]
    public List<EffectRefDto> OnShieldDepleted { get; init; } = [];

    /// <summary>任意友方护盾值由正数降至零时触发（全队监听；默认目标为碎盾角色）。</summary>
    [JsonPropertyName("onAnyAllyShieldDepleted")]
    public List<EffectRefDto> OnAnyAllyShieldDepleted { get; init; } = [];

    /// <summary>渐弱序列重置为 1 时触发（全队监听；防重入）。</summary>
    [JsonPropertyName("onDecrescendoReset")]
    public List<EffectRefDto> OnDecrescendoReset { get; init; } = [];

    /// <summary>渐弱等级上升达到新值时触发（全队监听）。</summary>
    [JsonPropertyName("onDecrescendoReached")]
    public List<EffectRefDto> OnDecrescendoReached { get; init; } = [];

    /// <summary>充能球触发结算后触发（每个参与产球的角色各一次；2026-09-21 新增）。</summary>
    [JsonPropertyName("onOrbTriggered")]
    public List<EffectRefDto> OnOrbTriggered { get; init; } = [];

    /// <summary>获得充能球时触发（传给全队玩家角色；防止复制球死循环需配合次数上限或来源门闩）。</summary>
    [JsonPropertyName("onOrbGranted")]
    public List<EffectRefDto> OnOrbGranted { get; init; } = [];

    /// <summary>
    /// 持有者<b>受到一次敌方来源伤害</b>后触发（2026-09-25 新增）。
    /// 同一批次（一次敌方技能）内的全部伤害先结算完，再按受击次数逐次触发——
    /// 中毒 / 手牌槽伤害等由持有者自身结算的来源不计入（见战斗规格「受击钩子」）。
    /// </summary>
    [JsonPropertyName("onDamaged")]
    public List<EffectRefDto> OnDamaged { get; init; } = [];

    /// <summary>规则与护盾结算后、致命伤害写入前触发。</summary>
    [JsonPropertyName("onBeforeFatalDamage")]
    public List<EffectRefDto> OnBeforeFatalDamage { get; init; } = [];

    /// <summary>任意友方释放主动技后触发（全队监听）。</summary>
    [JsonPropertyName("onAnyAllyActiveSkillCast")]
    public List<EffectRefDto> OnAnyAllyActiveSkillCast { get; init; } = [];

    /// <summary>任意友方打出的卡牌结算完成后触发（全队监听）。</summary>
    [JsonPropertyName("onAnyAllyCardSettled")]
    public List<EffectRefDto> OnAnyAllyCardSettled { get; init; } = [];

    /// <summary>任意友方触发反击后触发（全队监听）。</summary>
    [JsonPropertyName("onAnyAllyCounterattack")]
    public List<EffectRefDto> OnAnyAllyCounterattack { get; init; } = [];

    /// <summary>任意友方获得护盾后触发（全队监听）。</summary>
    [JsonPropertyName("onAnyAllyShieldGained")]
    public List<EffectRefDto> OnAnyAllyShieldGained { get; init; } = [];

    /// <summary>敌方被施加负面状态或行动推迟时触发。</summary>
    [JsonPropertyName("onDebuffAppliedToEnemy")]
    public List<EffectRefDto> OnDebuffAppliedToEnemy { get; init; } = [];

    /// <summary>击杀存活敌人时触发。</summary>
    [JsonPropertyName("onEnemyKilled")]
    public List<EffectRefDto> OnEnemyKilled { get; init; } = [];

    /// <summary>弹珠轮值普攻结算前触发（供 Count 转化为蓝球/技能进度等）。</summary>
    [JsonPropertyName("onBeforeMarbleAttackSettle")]
    public List<EffectRefDto> OnBeforeMarbleAttackSettle { get; init; } = [];

    /// <summary>弹珠轮值普攻结算完成后触发（供 Count 转护盾等）。</summary>
    [JsonPropertyName("onMarbleSettled")]
    public List<EffectRefDto> OnMarbleSettled { get; init; } = [];

    /// <summary>单颗弹珠离场结算完成后触发（离盘 / 生命周期耗尽 / 困球回收，全队角色各一次）。</summary>
    [JsonPropertyName("onMarbleBallSettled")]
    public List<EffectRefDto> OnMarbleBallSettled { get; init; } = [];

    /// <summary>玩家成功发射一颗弹珠后触发（全队角色各一次）。</summary>
    [JsonPropertyName("onMarbleLaunched")]
    public List<EffectRefDto> OnMarbleLaunched { get; init; } = [];

    /// <summary>任意队友 C 技结算完成后触发。</summary>
    [JsonPropertyName("onCSkillSettled")]
    public List<EffectRefDto> OnCSkillSettled { get; init; } = [];

    /// <summary>手牌被弃置时触发。</summary>
    [JsonPropertyName("onCardDiscarded")]
    public List<EffectRefDto> OnCardDiscarded { get; init; } = [];

    /// <summary>弹珠累计 Count 跨越里程碑步长（默认 15）时触发。</summary>
    [JsonPropertyName("onMarbleCountMilestone")]
    public List<EffectRefDto> OnMarbleCountMilestone { get; init; } = [];

    /// <summary>弹珠阶段开始、全部额外弹珠入队后触发。</summary>
    [JsonPropertyName("onMarblePhaseStart")]
    public List<EffectRefDto> OnMarblePhaseStart { get; init; } = [];

    /// <summary>弹珠连锁成功触发（至少命中 1 枚撞钉）后触发。</summary>
    [JsonPropertyName("onMarbleChainTriggered")]
    public List<EffectRefDto> OnMarbleChainTriggered { get; init; } = [];

    /// <summary>任意充能撞钉触发后触发（全队监听；配合 oncePerTurn / maxPerTurn 限制次数）。</summary>
    [JsonPropertyName("onChargePegTriggered")]
    public List<EffectRefDto> OnChargePegTriggered { get; init; } = [];

    /// <summary>毁灭（<c>Destruction</c> 非治疗）触发后触发（全队监听，作用于各角色自身被动）。</summary>
    [JsonPropertyName("onDestructionTriggered")]
    public List<EffectRefDto> OnDestructionTriggered { get; init; } = [];

    /// <summary>治疗毁灭（<c>Destruction</c> 且 <c>heal: true</c>）触发后触发（全队监听）。</summary>
    [JsonPropertyName("onHealDestructionTriggered")]
    public List<EffectRefDto> OnHealDestructionTriggered { get; init; } = [];

    /// <summary>
    /// 枚举全部钩子列表（新增钩子字段时只在此处接线，校验 / 循环图 / 调试面板不必重复列举）。
    /// </summary>
    public IEnumerable<(string Name, List<EffectRefDto> Refs)> EnumerateAll()
    {
        yield return ("onApply", OnApply);
        yield return ("onTurnStart", OnTurnStart);
        yield return ("onTurnEnd", OnTurnEnd);
        yield return ("onStackChanged", OnStackChanged);
        yield return ("onRemove", OnRemove);
        yield return ("onWaveStart", OnWaveStart);
        yield return ("onActiveSkillCast", OnActiveSkillCast);
        yield return ("onSlotCardPlayed", OnSlotCardPlayed);
        yield return ("onSlotChargeTriggered", OnSlotChargeTriggered);
        yield return ("onEnemyEntered", OnEnemyEntered);
        yield return ("onCardSettled", OnCardSettled);
        yield return ("onOrbAutoTriggered", OnOrbAutoTriggered);
        yield return ("onStarburst", OnStarburst);
        yield return ("onShieldDepleted", OnShieldDepleted);
        yield return ("onAnyAllyShieldDepleted", OnAnyAllyShieldDepleted);
        yield return ("onDecrescendoReset", OnDecrescendoReset);
        yield return ("onDecrescendoReached", OnDecrescendoReached);
        yield return ("onOrbTriggered", OnOrbTriggered);
        yield return ("onOrbGranted", OnOrbGranted);
        yield return ("onDamaged", OnDamaged);
        yield return ("onBeforeFatalDamage", OnBeforeFatalDamage);
        yield return ("onAnyAllyActiveSkillCast", OnAnyAllyActiveSkillCast);
        yield return ("onAnyAllyCardSettled", OnAnyAllyCardSettled);
        yield return ("onAnyAllyCounterattack", OnAnyAllyCounterattack);
        yield return ("onAnyAllyShieldGained", OnAnyAllyShieldGained);
        yield return ("onDebuffAppliedToEnemy", OnDebuffAppliedToEnemy);
        yield return ("onEnemyKilled", OnEnemyKilled);
        yield return ("onBeforeMarbleAttackSettle", OnBeforeMarbleAttackSettle);
        yield return ("onMarbleSettled", OnMarbleSettled);
        yield return ("onMarbleBallSettled", OnMarbleBallSettled);
        yield return ("onMarbleLaunched", OnMarbleLaunched);
        yield return ("onCSkillSettled", OnCSkillSettled);
        yield return ("onCardDiscarded", OnCardDiscarded);
        yield return ("onMarbleCountMilestone", OnMarbleCountMilestone);
        yield return ("onMarblePhaseStart", OnMarblePhaseStart);
        yield return ("onMarbleChainTriggered", OnMarbleChainTriggered);
        yield return ("onChargePegTriggered", OnChargePegTriggered);
        yield return ("onDestructionTriggered", OnDestructionTriggered);
        yield return ("onHealDestructionTriggered", OnHealDestructionTriggered);
    }
}

public sealed class BuffDto
{
    [JsonPropertyName("persistAcrossLifeBars")]
    public bool PersistAcrossLifeBars { get; init; }

    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    [JsonPropertyName("displayNameId")]
    public string DisplayNameId { get; init; } = "";

    [JsonPropertyName("descId")]
    public string DescId { get; init; } = "";

    [JsonPropertyName("iconPath")]
    public string IconPath { get; init; } = "";

    [JsonPropertyName("maxStacks")]
    public int MaxStacks { get; init; } = 1;

    [JsonPropertyName("stackRule")]
    public EBuffStackRule StackRule { get; init; }

    [JsonPropertyName("durationType")]
    public EBuffDurationType DurationType { get; init; }

    /// <summary>跳过新建/刷新后第一次回合结束的时长递减，供敌方行动施加的完整后续回合效果。</summary>
    [JsonPropertyName("deferFirstTurnEnd")]
    public bool DeferFirstTurnEnd { get; init; }

    [JsonPropertyName("duration")]
    public int Duration { get; init; }

    /// <summary>
    /// 旧布尔写法的兼容通道：<c>dispellable: false</c> 在读取时归一为 <see cref="BuiltinBuffTags.Undispellable"/> tag。
    /// 新内容一律直接写 tag。
    /// </summary>
    [JsonPropertyName("dispellable")]
    public bool? LegacyDispellable { get; init; }

    [JsonPropertyName("exclusiveGroup")]
    public string? ExclusiveGroup { get; init; }

    [JsonPropertyName("hidden")]
    public bool Hidden { get; init; }

    /// <summary>属性修正：镜像 GameplayEffect 的 modifier 结构；休眠 buff 不参与聚合。</summary>
    [JsonPropertyName("modifiers")]
    public List<AttributeModifierDefDto> Modifiers { get; init; } = [];

    /// <summary>
    /// 持有者条件（2026-09-26 统一为战斗条件列表）：空列表 = 无条件常驻；
    /// 不满足时 buff 休眠（不参与属性聚合、不显示图标、不触发钩子）但不移除，
    /// 条件随战斗中种族/属性变化自动激活/休眠。主体 = 持有者。
    /// </summary>
    [JsonPropertyName("conditions")]
    public List<ConditionRefDto> Conditions { get; init; } = [];

    /// <summary>
    /// 连携属性注入（2026-09-26 参数化）：打出 <c>from</c> 中任一属性的卡时，
    /// 该卡在连携统计里额外计入 <c>add</c> 的属性；<c>from</c> 缺省 = 任意卡。
    /// 典型：<c>[{ "add": ["Red"] }]</c>（红卡计入红）、<c>[{ "from": ["Yellow"], "add": ["Blue"] }]</c>。
    /// </summary>
    [JsonPropertyName("chainElementInject")]
    public List<ChainElementInjectDto> ChainElementInject { get; init; } = [];

    [JsonPropertyName("applyScope")]
    public EBuffApplyScope ApplyScope { get; init; }

    [JsonPropertyName("hooks")]
    public BuffEffectHooksDto Hooks { get; init; } = new();

    [JsonPropertyName("scriptPath")]
    public string? ScriptPath { get; init; }

    /// <summary>定义级默认参数（如 <c>trait.follow_up</c> 的 <c>percent</c>），投放参数可覆盖。</summary>
    [JsonPropertyName("params")]
    public Dictionary<string, object>? Params { get; init; }

    [JsonPropertyName("tags")]
    public List<string> Tags { get; init; } = [];

    private IReadOnlyList<string>? _effectiveTags;

    /// <summary>
    /// 归一后的 tag 集（含旧 dispellable 布尔转换），运行时一律读这里。
    /// 结果按定义缓存（定义不可变），连携统计等热路径反复读取不再每次分配新列表。
    /// </summary>
    public IReadOnlyList<string> EffectiveTags => _effectiveTags ??= BuildEffectiveTags();

    private IReadOnlyList<string> BuildEffectiveTags()
    {
        // tags: null（JSON 显式空值）按空集处理。
        var tags = Tags ?? [];
        return LegacyDispellable == false && !tags.Contains(BuiltinBuffTags.Undispellable)
            ? [.. tags, BuiltinBuffTags.Undispellable]
            : tags;
    }
}