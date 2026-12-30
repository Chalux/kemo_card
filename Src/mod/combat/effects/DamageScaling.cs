namespace KemoCard.Mod.Combat.Effects;

using System.Text.Json;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Domain.Gas.Executions;
using KemoCard.Mod.Combat.Gas;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Runtime;

/// <summary>
/// 伤害缩放口径（战斗规格「增伤与受伤增加一律加算」，2026-09-21 决议）：
/// <code>最终伤害 = base × (1 + Σ增伤 + Σ受伤增加) × (1 + 连携加成)</code>
/// </summary>
/// <remarks>
/// 关键点：**所有"增伤"与所有"受到伤害增加"都进同一个加算桶**，不再互相乘算；
/// 只有<b>连携</b>是独立的乘算因子（它是"多人协奏"的档位奖励，语义上不属于单次伤害的增伤）。
/// 这样多条增伤之间的收益是可预期的线性叠加，不会因为同时吃到受伤倍率而指数放大。
/// </remarks>
internal static class DamageScaling
{
    /// <summary>增伤与受伤增加同桶加算后的倍率（下限 0）。</summary>
    public static float CombineBonuses(float dealtBonus, float takenBonus) =>
        MathF.Max(0f, 1f + dealtBonus + takenBonus);

    /// <summary>连携乘算因子（下限 0）。</summary>
    public static float ChainMultiplier(float chainBonus) => MathF.Max(0f, 1f + chainBonus);

    /// <summary>完整口径：<c>(1 + 增伤 + 受伤增加) × (1 + 连携)</c>。</summary>
    public static float Combine(float dealtBonus, float takenBonus, float chainBonus) =>
        CombineBonuses(dealtBonus, takenBonus) * ChainMultiplier(chainBonus);

    /// <summary>
    /// 卡牌专属增伤：结算卡牌时只读实际出牌者；效果 / 动作显式声明 <c>category: "Card"</c> 或
    /// <c>extraCategories: ["Card"]</c>（非卡牌主动技 / C 技）时也读取效果来源本人。
    /// 他人卡牌结算期间的被动触发仍被挡下，避免偷取当前出牌者的卡牌增伤。
    /// </summary>
    public static float ResolveCardDamageBonus(CombatSimulation simulation, CombatTargetRef source)
    {
        if (source.Side != ECombatSide.Player || source.Index < 0)
            return 0f;

        if (simulation.CurrentCardType is not null && source.Index != simulation.CurrentCardSourceIndex)
            return 0f;

        return CombatGasBridge.ResolveSourceAsc(simulation, source)?.GetCurrentValue(AttributeIds.CardDamageDealtScale) ?? 0f;
    }

    /// <summary>按伤害类别取源侧类别增伤（卡牌 / 技能 / 反击 / 持续伤害），与全伤害增加同桶加算。</summary>
    public static float ResolveCategoryDealtBonus(
        CombatSimulation simulation,
        CombatTargetRef source,
        EDamageCategory category)
    {
        if (category == EDamageCategory.Card)
            return ResolveCardDamageBonus(simulation, source);

        var sourceAsc = CombatGasBridge.ResolveSourceAsc(simulation, source);
        return category switch
        {
            EDamageCategory.Skill => (sourceAsc?.GetCurrentValue(AttributeIds.SkillDamageDealtScale) ?? 0f) +
                simulation.TurnTeamSkillDamageBonus,
            EDamageCategory.Counter => sourceAsc?.GetCurrentValue(AttributeIds.CounterDamageDealtScale) ?? 0f,
            EDamageCategory.Dot => sourceAsc?.GetCurrentValue(AttributeIds.DotDamageDealtScale) ?? 0f,
            _ => 0f,
        };
    }

    /// <summary>按去重后的伤害类别列表累加源侧类别增伤，避免同一类别重复计入加算桶。</summary>
    public static float ResolveCategoriesDealtBonus(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<EDamageCategory> categories)
    {
        var bonus = 0f;
        for (var i = 0; i < categories.Count; i++)
            bonus += ResolveCategoryDealtBonus(simulation, source, categories[i]);
        return bonus;
    }

    /// <summary>计算当前结算卡牌超出 <c>costThreshold</c> 费用时的溢价增伤（每多 1 费增加 <c>perExcessCostDamageScale</c>）。</summary>
    public static float ResolveExcessCostDamageBonus(
        CombatSimulation simulation,
        IReadOnlyDictionary<string, object>? parameters)
    {
        if (parameters is null || !parameters.ContainsKey("perExcessCostDamageScale"))
            return 0f;

        var threshold = ContentParameters.ReadInt(parameters, "costThreshold", 0);
        if (simulation.CurrentCardPaidCost < threshold)
            return 0f;

        var perExcess = ContentParameters.ReadFloat(parameters, "perExcessCostDamageScale", 0f);
        var excess = Math.Max(0, simulation.CurrentCardPaidCost - threshold);
        return excess * perExcess;
    }

    /// <summary>
    /// 叠层缩放 C 技攻击系数：同时声明 <c>scaleBuffId</c> 与 <c>perCCountPerBuffStackAttackScale</c> 时返回
    /// <c>C-Count × 来源角色身上该 Buff 的生效（非休眠）层数 × 每层系数</c>，否则返回 0。
    /// 与 <c>perCCountAttackScale</c> 叠加（克鲁克斯 C 技：0.10 + 0.01 × 层数，再乘 C-Count）。
    /// </summary>
    public static float ResolvePerCCountBuffStackAttackScaleBonus(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyDictionary<string, object>? parameters)
    {
        if (parameters is null ||
            !parameters.ContainsKey("perCCountPerBuffStackAttackScale") ||
            !parameters.TryGetValue("scaleBuffId", out var buffIdValue) ||
            buffIdValue is null)
        {
            return 0f;
        }

        var buffId = buffIdValue.ToString();
        if (string.IsNullOrWhiteSpace(buffId))
            return 0f;

        var perStack = ContentParameters.ReadFloat(parameters, "perCCountPerBuffStackAttackScale", 0f);
        if (perStack == 0f || simulation.CurrentCCount == 0)
            return 0f;

        var stacks = CountActiveBuffStacks(simulation, source, buffId);
        return stacks > 0 ? simulation.CurrentCCount * stacks * perStack : 0f;
    }

    /// <summary>来源角色（玩家槽位）身上指定 Buff 的生效（非休眠）层数之和；无模拟/非玩家来源返回 0。</summary>
    public static int CountActiveBuffStacks(CombatSimulation simulation, CombatTargetRef source, string buffId)
    {
        if (string.IsNullOrWhiteSpace(buffId) ||
            source.Side != ECombatSide.Player ||
            source.Index < 0 ||
            source.Index >= simulation.PlayerTeam.Characters.Count)
        {
            return 0;
        }

        var total = 0;
        foreach (var instance in simulation.PlayerTeam.Characters[source.Index].Buffs.All)
        {
            if (!instance.IsDormant && string.Equals(instance.Def.Id, buffId, StringComparison.Ordinal))
                total += instance.Stacks;
        }

        return total;
    }

    /// <summary>
    /// [祝福] / [轻盈] 类治疗的费用阈值倍率：<c>params.blessingCostThreshold &gt; 0</c> 且
    /// 实际支付费用（或预览费用）≥ 阈值时返回 <c>max(0, params.blessingMultiplier)</c>（缺省 2 = 治疗翻倍），
    /// 否则返回 1。执行（<c>CombatEffectExecutor.ApplyHeal</c>）与预览（<c>CombatSkillValuePreview.PreviewHeal</c>）共用。
    /// </summary>
    public static float ResolveBlessingHealMultiplier(
        CombatSimulation simulation,
        IReadOnlyDictionary<string, object>? parameters,
        int? paidCost = null)
    {
        if (parameters is null)
            return 1f;

        var threshold = ContentParameters.ReadInt(parameters, "blessingCostThreshold", 0);
        if (threshold <= 0)
            return 1f;

        var cost = paidCost ?? simulation.CurrentCardPaidCost;
        if (cost < threshold)
            return 1f;

        return MathF.Max(0f, ContentParameters.ReadFloat(parameters, "blessingMultiplier", 2f));
    }

    /// <summary>
    /// 弹珠颜色缩放的 C 技攻击系数：同时声明 <c>scalePegColor</c> 与 <c>perCCountPerPegGroupAttackScale</c> 时返回
    /// <c>CurrentCCount × floor(盘面该颜色撞钉数 / scalePegGroupSize) × 每档系数</c>，否则返回 0。
    /// 与 <c>perCCountAttackScale</c> 加算叠加（恩尼格玛 C 技：10% + 1% × 红钉数/2）。
    /// </summary>
    public static float ResolvePerCCountPegColorAttackScaleBonus(
        CombatSimulation simulation,
        IReadOnlyDictionary<string, object>? parameters)
    {
        if (parameters is null ||
            !parameters.ContainsKey("perCCountPerPegGroupAttackScale") ||
            !parameters.TryGetValue("scalePegColor", out var colorValue) ||
            colorValue is null)
        {
            return 0f;
        }

        var colorText = colorValue.ToString();
        if (string.IsNullOrWhiteSpace(colorText) ||
            !Enum.TryParse<MarbleColor>(colorText.Trim(), ignoreCase: true, out var color) ||
            color == MarbleColor.None)
        {
            return 0f;
        }

        var perGroup = ContentParameters.ReadFloat(parameters, "perCCountPerPegGroupAttackScale", 0f);
        if (perGroup == 0f || simulation.CurrentCCount == 0)
            return 0f;

        var groupSize = Math.Max(1, ContentParameters.ReadInt(parameters, "scalePegGroupSize", 1));
        var groups = simulation.Marble.CountPegsByColor(color) / groupSize;
        return groups > 0 ? simulation.CurrentCCount * groups * perGroup : 0f;
    }

    public static EDamageCategory ResolveDamageCategory(CombatSimulation simulation, IReadOnlyDictionary<string, object>? parameters)
    {
        if (parameters is not null &&
            parameters.TryGetValue("category", out var raw) &&
            raw is not null &&
            TryParseDamageCategory(raw.ToString(), out var parsed))
        {
            return parsed;
        }

        if (simulation.IsInCSkillContext)
            return EDamageCategory.CSkill;

        if (simulation.CurrentCardType is not null)
            return EDamageCategory.Card;

        return EDamageCategory.Skill;
    }

    /// <summary>
    /// 只接受已定义的 <see cref="EDamageCategory"/> 枚举名；拒绝纯数字字符串
    /// （<c>Enum.TryParse</c> 会把任意数字当成未定义枚举值放行）。
    /// </summary>
    public static bool TryParseDamageCategory(string? text, out EDamageCategory category)
    {
        category = EDamageCategory.Generic;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var trimmed = text.Trim();
        if (char.IsDigit(trimmed[0]) || trimmed[0] is '-' or '+')
            return false;

        return Enum.TryParse(trimmed, ignoreCase: true, out category) && Enum.IsDefined(category);
    }

    /// <summary>
    /// 解析本次伤害的全部生效类别（主类别 + <c>extraCategories</c>），并按出现顺序去重。
    /// </summary>
    public static EDamageCategory[] ResolveDamageCategories(
        CombatSimulation simulation,
        IReadOnlyDictionary<string, object>? parameters,
        EDamageCategory? primaryOverride = null)
    {
        var primary = primaryOverride ?? ResolveDamageCategory(simulation, parameters);
        if (parameters is null || !parameters.TryGetValue("extraCategories", out var raw) || raw is null)
            return [primary];

        var list = new List<EDamageCategory> { primary };
        switch (raw)
        {
            case JsonElement { ValueKind: JsonValueKind.Array } element:
                foreach (var item in element.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String &&
                        TryParseDamageCategory(item.GetString(), out var parsed) &&
                        parsed != EDamageCategory.Generic &&
                        !list.Contains(parsed))
                    {
                        list.Add(parsed);
                    }
                }
                break;
            case IEnumerable<object> enumerable:
                foreach (var item in enumerable)
                {
                    if (item is not null &&
                        TryParseDamageCategory(item.ToString(), out var parsed) &&
                        parsed != EDamageCategory.Generic &&
                        !list.Contains(parsed))
                    {
                        list.Add(parsed);
                    }
                }
                break;
        }

        return [.. list];
    }

    public static void ApplyDynamicDamageParams(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyDictionary<string, object>? parameters,
        IDictionary<string, object> setByCaller)
    {
        if (parameters is null)
            return;

        if (parameters.ContainsKey("attackScale") && !setByCaller.ContainsKey(DamageExecution.SetByCallerAttackScale))
            setByCaller[DamageExecution.SetByCallerAttackScale] = ContentParameters.ReadFloat(parameters, "attackScale", 1f);

        if (parameters.TryGetValue("perCCount", out _))
        {
            var perC = ContentParameters.ReadFloat(parameters, "perCCount", 0f);
            var existingFlat = ContentParameters.ReadFloat(setByCaller as IReadOnlyDictionary<string, object> ?? new Dictionary<string, object>(), DamageExecution.SetByCallerFlatDamageBonus, 0f);
            setByCaller[DamageExecution.SetByCallerFlatDamageBonus] = existingFlat + simulation.CurrentCCount * perC;
        }

        if (parameters.TryGetValue("teamMaxHealthScale", out _))
        {
            var scale = ContentParameters.ReadFloat(parameters, "teamMaxHealthScale", 0f);
            var bonus = simulation.PlayerTeam.MaxHp * scale;
            var cap = ContentParameters.ReadFloat(parameters, "teamMaxHealthCap", 0f);
            if (cap > 0f)
                bonus = MathF.Min(bonus, cap);
            var existingFlat = setByCaller.TryGetValue(DamageExecution.SetByCallerFlatDamageBonus, out var fbObj)
                ? Convert.ToSingle(fbObj)
                : 0f;
            setByCaller[DamageExecution.SetByCallerFlatDamageBonus] = existingFlat + bonus;
        }

        if (parameters.TryGetValue("ignoreDefenseRatio", out _))
        {
            var ratio = Math.Clamp(ContentParameters.ReadFloat(parameters, "ignoreDefenseRatio", 0f), 0f, 1f);
            setByCaller[DamageExecution.SetByCallerIgnoreDefenseRatio] = ratio;
        }

        if (parameters.TryGetValue("perCCountAttackScale", out _))
        {
            var perCScale = ContentParameters.ReadFloat(parameters, "perCCountAttackScale", 0f);
            var baseScale = setByCaller.TryGetValue(DamageExecution.SetByCallerAttackScale, out var cur)
                ? Convert.ToSingle(cur)
                : ContentParameters.ReadFloat(parameters, "attackScale", 1f);
            setByCaller[DamageExecution.SetByCallerAttackScale] = baseScale + simulation.CurrentCCount * perCScale;
        }

        // 叠层缩放 C 技系数：attackScale += C-Count × 指定 Buff 生效层数 × perCCountPerBuffStackAttackScale
        // （如克鲁克斯 C 技「(10% + 1% × [极寒龙威] 层数) × C-Count」）。
        var buffStackScaleBonus = ResolvePerCCountBuffStackAttackScaleBonus(simulation, source, parameters);
        if (buffStackScaleBonus != 0f)
        {
            var baseScale = setByCaller.TryGetValue(DamageExecution.SetByCallerAttackScale, out var cur)
                ? Convert.ToSingle(cur)
                : ContentParameters.ReadFloat(parameters, "attackScale", 1f);
            setByCaller[DamageExecution.SetByCallerAttackScale] = baseScale + buffStackScaleBonus;
        }

        // 弹珠颜色缩放 C 技系数：attackScale += C-Count × floor(盘面该颜色撞钉数 / groupSize) × perCCountPerPegGroupAttackScale
        // （如恩尼格玛 C 技「(10% + 1% × 红元素撞钉数/2) × C-Count」）。
        var pegColorScaleBonus = ResolvePerCCountPegColorAttackScaleBonus(simulation, parameters);
        if (pegColorScaleBonus != 0f)
        {
            var baseScale = setByCaller.TryGetValue(DamageExecution.SetByCallerAttackScale, out var cur)
                ? Convert.ToSingle(cur)
                : ContentParameters.ReadFloat(parameters, "attackScale", 1f);
            setByCaller[DamageExecution.SetByCallerAttackScale] = baseScale + pegColorScaleBonus;
        }

        if (parameters.TryGetValue("perDiscardedBonus", out _))
        {
            var perD = ContentParameters.ReadFloat(parameters, "perDiscardedBonus", 0f);
            var bonus = simulation.DiscardedCountThisTurn * perD;
            var cap = ContentParameters.ReadFloat(parameters, "perDiscardedCap", 0f);
            if (cap > 0f)
                bonus = MathF.Min(bonus, cap);
            var existing = setByCaller.TryGetValue(DamageExecution.SetByCallerSkillDamageBonus, out var cur)
                ? Convert.ToSingle(cur)
                : 0f;
            setByCaller[DamageExecution.SetByCallerSkillDamageBonus] = existing + bonus;
        }

        // 高费溢价增伤由 GameplayEffectApplicator 按同一公式写入 SetByCallerDynamicDealtBonus，
        // 这里不再重复计算以免被覆盖。
    }

    /// <summary>
    /// 动态攻击系数：参数 <c>attackScaleFromOrbs = { elementMask, perOrb, maxBonus }</c> →
    /// <c>attackScale = 1 + min(maxBonus, perOrb × 本回合已触发的命中球数)</c>。
    /// 「直到此卡打出前，本回合每触发 1 个绿球 +100% 攻击（最多 +300%）」即 <c>{4, 1, 3}</c>。
    /// </summary>
    /// <returns>参数存在且可解析时返回 true（结果写进 <paramref name="attackScale"/>）。</returns>
    public static bool TryResolveOrbScaledAttackScale(
        CombatSimulation simulation,
        IReadOnlyDictionary<string, object> parameters,
        out float attackScale)
    {
        attackScale = 1f;
        if (!parameters.TryGetValue("attackScaleFromOrbs", out var value) || value is null)
            return false;

        var elementMask = 0;
        var perOrb = 1f;
        var maxBonus = 0f;
        if (value is JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object)
                return false;
            foreach (var property in element.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "elementMask" when property.Value.TryGetInt32(out var mask):
                        elementMask = mask;
                        break;
                    case "perOrb" when property.Value.TryGetSingle(out var per):
                        perOrb = per;
                        break;
                    case "maxBonus" when property.Value.TryGetSingle(out var max):
                        maxBonus = max;
                        break;
                }
            }
        }
        else if (value is IReadOnlyDictionary<string, object> dictionary)
        {
            // PuerTS 物化的 Dictionary 参数与 JsonElement 参数同口径。
            foreach (var (key, raw) in dictionary)
            {
                switch (key)
                {
                    case "elementMask" when ContentParameters.TryInt(raw, out var mask):
                        elementMask = mask;
                        break;
                    case "perOrb" when ContentParameters.TryFloat(raw, out var per):
                        perOrb = per;
                        break;
                    case "maxBonus" when ContentParameters.TryFloat(raw, out var max):
                        maxBonus = max;
                        break;
                }
            }
        }
        else
        {
            return false;
        }

        var triggered = simulation.CountOrbsTriggeredThisTurn(elementMask);
        attackScale = 1f + MathF.Min(MathF.Max(0f, maxBonus), perOrb * triggered);
        return true;
    }

    /// <summary>
    /// 把动态攻击系数写进 SetByCaller 覆盖键（<see cref="DamageExecution.SetByCallerAttackScale"/>）。
    /// 两个执行器（效果 / 技能动作）共用，避免两条通道对同一参数有不同解释。
    /// </summary>
    public static void ApplyAttackScaleOverride(
        CombatSimulation simulation,
        IReadOnlyDictionary<string, object> parameters,
        IDictionary<string, object> setByCaller)
    {
        if (TryResolveOrbScaledAttackScale(simulation, parameters, out var attackScale))
            setByCaller[DamageExecution.SetByCallerAttackScale] = attackScale;
    }

    /// <summary>固定次数参数（整数，总次数）。</summary>
    public const string AttackCountParam = "AttackCount";

    /// <summary>按连携人头数取次数参数（布尔 true 启用）。</summary>
    public const string AttackCountByChainParam = "AttackCountByChain";

    /// <summary>按"基准次数 − 已弃牌数"取次数参数（整数 = 基准次数）。</summary>
    public const string AttackCountMinusDiscardParam = "AttackCountMinusDiscard";

    /// <summary>本回合队伍打出指定元素卡牌达到阈值时额外增加攻击次数。</summary>
    public const string BonusAttackCountElementParam = "bonusAttackCountTeamElement";
    public const string BonusAttackCountMinCardsParam = "bonusAttackCountMinCards";
    public const string BonusAttackCountAmountParam = "bonusAttackCount";
    /// <summary>
    /// 攻击次数（2026-09-27 新增）：<c>params</c> 里三选一，解析成本次执行的**总次数**——
    /// <list type="bullet">
    /// <item><c>AttackCount</c>（整数，缺省 1）= 固定次数，<c>0</c> 表示本次执行不造成伤害；</item>
    /// <item><c>AttackCountByChain</c>（布尔）= 当前连携参与人数（<see cref="CombatSimulation.CountChainParticipants"/>，
    /// 结算区间之外为 0 → 下限 1）；</item>
    /// <item><c>AttackCountMinusDiscard</c>（整数 = 基准次数）= <c>基准 − <see cref="CombatSimulation.LastDiscardCount"/></c>，
    /// 下限 1（弃得越多打得越少，但至少 1 次）。</item>
    /// </list>
    /// 优先级 <c>AttackCount</c> &gt; <c>AttackCountByChain</c> &gt; <c>AttackCountMinusDiscard</c>：
    /// 固定次数最具体，动态口径只在没有显式固定值时参与（内容只应声明一个）。
    /// 次数对每个目标分别生效，每次都是一次独立的伤害事件。
    /// </summary>
    /// <remarks>
    /// 物理卡牌加成（2026-10-06）：卡牌自身声明的次数之外，若当前结算卡是
    /// <c>ECardType.Physics</c>，再叠加 <see cref="AttributeIds.PhysicalCardAttackCount"/>
    /// （「物理攻击的卡牌攻击次数 +1」）。加成加在"下限 1"之后，因此未声明次数参数的物理卡
    /// 也能从 1 段变 2 段；非物理卡牌与卡牌结算区间之外不受影响。
    /// </remarks>
    public static int ResolveAttackCount(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyDictionary<string, object> parameters)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        ArgumentNullException.ThrowIfNull(parameters);

        var declared = ResolveDeclaredAttackCount(simulation, parameters);
        // 显式声明 0 次 = 本次执行不造成伤害：物理卡牌加成也不该把它拉回 1 段。
        if (declared <= 0)
            return 0;

        var bonus = ResolveConditionalTeamElementBonus(simulation, parameters);
        return (int)Math.Clamp((long)declared + bonus + ResolvePhysicalCardBonus(simulation, source), 1, DamageExecution.MaxAttackCount);
    }

    private static int ResolveConditionalTeamElementBonus(
        CombatSimulation simulation,
        IReadOnlyDictionary<string, object> parameters)
    {
        if (!parameters.TryGetValue(BonusAttackCountElementParam, out var raw) || raw is null)
            return 0;
        if (!Enum.TryParse<EElement>(raw.ToString(), ignoreCase: true, out var element) || element == EElement.None)
            return 0;
        var minCards = Math.Max(0, ContentParameters.ReadInt(parameters, BonusAttackCountMinCardsParam, 3));
        var bonus = Math.Max(0, ContentParameters.ReadInt(parameters, BonusAttackCountAmountParam, 1));
        return simulation.CountTeamCardsPlayedThisTurn((int)element) >= minCards ? bonus : 0;
    }

    /// <summary>卡牌自身声明的总次数（不含物理卡牌加成）；未声明任何参数时基准 1。</summary>
    private static int ResolveDeclaredAttackCount(
        CombatSimulation simulation,
        IReadOnlyDictionary<string, object> parameters)
    {
        if (parameters.ContainsKey(AttackCountParam))
            return Math.Max(0, ContentParameters.ReadInt(parameters, AttackCountParam, 1));

        // 连携人头数按"当前结算卡"的属性位取（0 = 用 CurrentChainCardElementFlags）；
        // 卡牌结算区间之外连携是空的 → 0 → 下限 1（规格：没有连携时照常打一次）。
        if (IsTrueFlag(parameters, AttackCountByChainParam))
            return Math.Max(1, simulation.CountChainParticipants(0));

        if (parameters.ContainsKey(AttackCountMinusDiscardParam))
        {
            var baseCount = ContentParameters.ReadInt(parameters, AttackCountMinusDiscardParam, 1);
            var minCount = Math.Max(1, ContentParameters.ReadInt(parameters, "AttackCountMin", 1));
            return (int)Math.Clamp((long)baseCount - simulation.LastDiscardCount, minCount, DamageExecution.MaxAttackCount);
        }

        return 1;
    }

    /// <summary>
    /// 物理卡牌加成：仅当"当前结算卡是物理卡"且执行来源即当前出牌者本人、并带有
    /// <see cref="AttributeIds.PhysicalCardAttackCount"/> 时返回其非负整数值，否则 0。
    /// </summary>
    public static int ResolvePhysicalCardBonus(CombatSimulation simulation, CombatTargetRef source)
    {
        ArgumentNullException.ThrowIfNull(simulation);

        if (simulation.CurrentCardType != ECardType.Physics ||
            source.Side != ECombatSide.Player ||
            source.Index < 0 ||
            source.Index != simulation.CurrentCardSourceIndex)
        {
            return 0;
        }

        var sourceAsc = CombatGasBridge.ResolveSourceAsc(simulation, source);
        var raw = sourceAsc?.GetCurrentValue(AttributeIds.PhysicalCardAttackCount) ?? 0f;
        return float.IsFinite(raw) && raw > 0f
            ? (int)MathF.Floor(Math.Min(raw, DamageExecution.MaxAttackCount)) : 0;
    }

    /// <summary>
    /// 把解析好的总次数写进 SetByCaller（<see cref="DamageExecution.SetByCallerAttackCount"/>）。
    /// </summary>
    /// <remarks>
    /// 三个次数参数都没声明、且当前结算卡不是"带物理卡牌加成的物理卡"时<b>不写</b>，
    /// 单次结算路径与历史行为逐字节一致。
    /// </remarks>
    public static void ApplyAttackCountOverride(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyDictionary<string, object> parameters,
        IDictionary<string, object> setByCaller)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(setByCaller);
        if (!HasAttackCountParam(parameters) && ResolvePhysicalCardBonus(simulation, source) <= 0)
            return;

        setByCaller[DamageExecution.SetByCallerAttackCount] = ResolveAttackCount(simulation, source, parameters);
    }

    /// <summary>是否声明了任意一个攻击次数参数（内容只应声明一个，这里只做"有没有"判断）。</summary>
    private static bool HasAttackCountParam(IReadOnlyDictionary<string, object> parameters) =>
        parameters.ContainsKey(AttackCountParam) ||
        parameters.ContainsKey(AttackCountByChainParam) ||
        parameters.ContainsKey(AttackCountMinusDiscardParam) ||
        parameters.ContainsKey(BonusAttackCountElementParam);

    /// <summary>布尔参数判定（JSON 载入后是 JsonElement 布尔，程序化构造时是 <c>bool</c>）。</summary>
    private static bool IsTrueFlag(IReadOnlyDictionary<string, object> parameters, string key)
    {
        if (!parameters.TryGetValue(key, out var value) || value is null)
            return false;

        return value is bool flag
            ? flag
            : string.Equals(value.ToString(), "true", StringComparison.OrdinalIgnoreCase);
    }
}