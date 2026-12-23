using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Frame.Gas.Executions;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Condition;
using KemoCard.Mod.Combat.Gas;
using KemoCard.Mod.Combat.Runtime;

namespace KemoCard.Mod.Combat.Effects;

/// <summary>
/// 战斗内卡牌与主动技的实时伤害 / 治疗数值预览器。
/// 计算口径与 <see cref="DamageExecution"/>、<see cref="GameplayEffectApplicator"/>、
/// <see cref="CombatEffectExecutor"/> 与 <see cref="DamagePipeline"/> 保持一致，
/// 并在技能包含前置 <c>ApplyBuff</c>（如阿努比斯主动技先 +10 攻再造成伤害）或瞄准单体敌人时计入全部修正。
/// </summary>
public static class CombatSkillValuePreview
{
    private readonly record struct BuffDeltas(
        Dictionary<string, float> Attributes,
        int DebuffCount,
        bool AppliedMarked)
    {
        public float Get(string attributeId) => Attributes.GetValueOrDefault(attributeId);
    }

    public static Func<SkillDto, string, string, string?> CreateCardResolver(
        CombatSimulation simulation,
        int casterIndex,
        CardDto card,
        int? effectiveCost = null,
        CombatTargetRef? target = null)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        ArgumentNullException.ThrowIfNull(card);

        return (skill, kind, selector) =>
            ResolvePlaceholder(simulation, casterIndex, card, skill, kind, selector, effectiveCost, target);
    }

    public static Func<SkillDto, string, string, string?> CreateActiveSkillResolver(
        CombatSimulation simulation,
        int casterIndex,
        CombatTargetRef? target = null)
    {
        ArgumentNullException.ThrowIfNull(simulation);

        return (skill, kind, selector) =>
            ResolvePlaceholder(simulation, casterIndex, card: null, skill, kind, selector, effectiveCost: null, target);
    }

    public static int PreviewDamage(
        CombatSimulation simulation,
        int casterIndex,
        CardDto? card,
        SkillDto skill,
        SkillValueEntry entry,
        int? effectiveCost = null,
        CombatTargetRef? target = null)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        ArgumentNullException.ThrowIfNull(skill);
        ArgumentNullException.ThrowIfNull(entry);

        if (casterIndex < 0 || casterIndex >= simulation.PlayerTeam.Characters.Count)
            return 0;

        var caster = simulation.PlayerTeam.Characters[casterIndex];
        var source = new CombatTargetRef(ECombatSide.Player, casterIndex);
        var sourceAsc = caster.Asc;

        CombatTargetRef? enemyTarget = target is { Side: ECombatSide.Enemy } enemyRef &&
            enemyRef.Index >= 0 &&
            enemyRef.Index < simulation.EnemyTeam.Enemies.Count &&
            simulation.EnemyTeam.Enemies[enemyRef.Index].IsAlive
                ? enemyRef
                : null;
        var targetEnemy = enemyTarget is { } eRef ? simulation.EnemyTeam.Enemies[eRef.Index] : null;
        var targetAsc = targetEnemy?.Asc;

        var defaultSelfSide = card is not null
            ? card.TargetSide is ETargetSide.Self or ETargetSide.Ally
            : skill.TargetOverride?.Side is ETargetSide.Self or ETargetSide.Ally;
        var (selfDeltas, targetDeltas) = CollectPrecedingBuffDeltas(
            simulation, casterIndex, source, enemyTarget, entry.PrecedingBuffs, defaultSelfSide);

        if (entry.IsDetonate)
        {
            return PreviewDetonateDamage(
                simulation, card, source, sourceAsc, selfDeltas, targetDeltas,
                enemyTarget, targetEnemy, targetAsc, entry);
        }

        var execution = FindDamageExecution(entry.GameplayEffect);
        var damageType = execution is not null
            ? DamageTypeParser.Parse(execution.DamageType, execution.Element)
            : DamageTypeSpec.Default;

        var amount = ReadFloatAny(entry.Params, 0f, "Amount", "amount");
        var attackScale = execution?.AttackScale ?? 1f;
        if (TryReadFloatAny(entry.Params, out var explicitScale, "AttackScale", "attackScale"))
            attackScale = explicitScale;
        if (DamageScaling.TryResolveOrbScaledAttackScale(simulation, entry.Params, out var orbScale))
            attackScale = orbScale;
        if (entry.Params.ContainsKey("perCCountAttackScale"))
            attackScale += simulation.CurrentCCount * ContentParameters.ReadFloat(entry.Params, "perCCountAttackScale", 0f);
        attackScale += DamageScaling.ResolvePerCCountBuffStackAttackScaleBonus(simulation, source, entry.Params);
        attackScale += DamageScaling.ResolvePerCCountPegColorAttackScaleBonus(simulation, entry.Params);
        attackScale = MathF.Max(0f, attackScale);

        var flatBonus = 0f;
        if (entry.Params.TryGetValue("perCCount", out _))
            flatBonus += simulation.CurrentCCount * ContentParameters.ReadFloat(entry.Params, "perCCount", 0f);
        if (entry.Params.TryGetValue("teamMaxHealthScale", out _))
        {
            var scale = ContentParameters.ReadFloat(entry.Params, "teamMaxHealthScale", 0f);
            var hpBonus = simulation.PlayerTeam.MaxHp * scale;
            var cap = ContentParameters.ReadFloat(entry.Params, "teamMaxHealthCap", 0f);
            if (cap > 0f)
                hpBonus = MathF.Min(hpBonus, cap);
            flatBonus += hpBonus;
        }

        // 攻击力来源属性覆盖（如 HealPower / Defense）优先于伤害类型：与 DamageExecution 一致，
        // 即使 Elemental 不吃默认攻防，显式覆盖仍计入该属性。
        var attackAttribute = !string.IsNullOrWhiteSpace(execution?.AttackAttribute)
            ? execution!.AttackAttribute
            : null;
        var sourceAttack = 0f;
        if (attackAttribute is not null)
        {
            sourceAttack = (sourceAsc.GetCurrentValue(attackAttribute) + selfDeltas.Get(attackAttribute)) * attackScale;
        }
        else if (damageType.Kind != EDamageKind.Elemental)
        {
            sourceAttack = (sourceAsc.GetCurrentValue(AttributeIds.Attack) + selfDeltas.Get(AttributeIds.Attack)) * attackScale;
        }

        var sourceDamageBonus = sourceAsc.GetCurrentValue(AttributeIds.Damage) + selfDeltas.Get(AttributeIds.Damage);

        var primaryCategory = ResolvePreviewPrimaryCategory(simulation, card, entry.Params);
        var categories = DamageScaling.ResolveDamageCategories(simulation, entry.Params, primaryCategory);

        var sourceDealtScale = ResolveSourceDealtScale(simulation, sourceAsc, selfDeltas, card, categories);

        if (entry.Params.TryGetValue("perDiscardedBonus", out _))
        {
            var perD = ContentParameters.ReadFloat(entry.Params, "perDiscardedBonus", 0f);
            var discardBonus = simulation.DiscardedCountThisTurn * perD;
            var cap = ContentParameters.ReadFloat(entry.Params, "perDiscardedCap", 0f);
            if (cap > 0f)
                discardBonus = MathF.Min(discardBonus, cap);
            sourceDealtScale += discardBonus;
        }

        if (entry.Params.ContainsKey("perExcessCostDamageScale"))
        {
            var paidCost = effectiveCost ?? card?.Cost ?? simulation.CurrentCardPaidCost;
            var threshold = ContentParameters.ReadInt(entry.Params, "costThreshold", 0);
            if (paidCost >= threshold)
            {
                var perExcess = ContentParameters.ReadFloat(entry.Params, "perExcessCostDamageScale", 0f);
                sourceDealtScale += Math.Max(0, paidCost - threshold) * perExcess;
            }
        }

        var targetDefense = 0f;
        var takenScale = 0f;
        if (enemyTarget is { } resolvedEnemy && targetEnemy is not null && targetAsc is not null)
        {
            if (damageType.Kind != EDamageKind.Elemental)
            {
                var ignoreDefRatio = entry.Params.ContainsKey("ignoreDefenseRatio")
                    ? Math.Clamp(ContentParameters.ReadFloat(entry.Params, "ignoreDefenseRatio", 0f), 0f, 1f)
                    : 0f;
                targetDefense = (targetAsc.GetCurrentValue(AttributeIds.Defense) + targetDeltas.Get(AttributeIds.Defense)) *
                    (1f - ignoreDefRatio);
            }

            takenScale = DamagePipeline.ResolveTakenScale(simulation, resolvedEnemy, damageType.Kind, categories) +
                targetDeltas.Get(AttributeIds.DamageTakenScale) +
                ResolveCategoryTakenDeltas(targetDeltas, categories);

            var perEnemyDebuffBonus = ContentParameters.ReadFloat(entry.Params, "perEnemyDebuffBonus", 0f);
            if (perEnemyDebuffBonus > 0f)
            {
                var debuffs = targetDeltas.DebuffCount;
                foreach (var inst in targetEnemy.Buffs.All)
                {
                    // 与 GameplayEffectApplicator 同口径：按实例计数（含休眠实例）。
                    if (inst.Def.EffectiveTags.Any(BuiltinBuffTags.IsDebuffTag))
                        debuffs++;
                }

                var bonus = debuffs * perEnemyDebuffBonus;
                var cap = ContentParameters.ReadFloat(entry.Params, "perEnemyDebuffCap", 0f);
                if (cap > 0f)
                    bonus = MathF.Min(bonus, cap);
                takenScale += bonus;
            }

            var bonusIfMarked = ContentParameters.ReadFloat(entry.Params, "bonusDamageScaleIfMarked", 0f);
            if (bonusIfMarked > 0f && (targetDeltas.AppliedMarked || CombatTargetQueries.IsMarkedEnemy(simulation, resolvedEnemy)))
                takenScale += bonusIfMarked;
        }

        var baseDamage = MathF.Max(0f, amount + flatBonus + sourceAttack + sourceDamageBonus - targetDefense);
        var rawDamage = MathF.Max(0f, baseDamage * DamageScaling.Combine(sourceDealtScale, takenScale, 0f));

        var finalDamage = enemyTarget is { } finalTarget
            ? DamagePipeline.PreviewPacketAmount(simulation, source, finalTarget, rawDamage, damageType.Kind, damageType.Element)
            : rawDamage;

        return (int)MathF.Round(MathF.Max(0f, finalDamage));
    }

    public static int PreviewHeal(
        CombatSimulation simulation,
        int casterIndex,
        SkillDto skill,
        SkillValueEntry entry,
        int? effectiveCost = null)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        ArgumentNullException.ThrowIfNull(skill);
        ArgumentNullException.ThrowIfNull(entry);

        if (casterIndex < 0 || casterIndex >= simulation.PlayerTeam.Characters.Count)
            return 0;

        var caster = simulation.PlayerTeam.Characters[casterIndex];
        var source = new CombatTargetRef(ECombatSide.Player, casterIndex);
        var (selfDeltas, _) = CollectPrecedingBuffDeltas(
            simulation, casterIndex, source, targetEnemy: null, entry.PrecedingBuffs, defaultSelfSide: true);

        var amount = ReadFloatAny(entry.Params, 0f, "amount", "Amount");
        amount += simulation.CurrentCCount * ContentParameters.ReadFloat(entry.Params, "perCCount", 0f);
        amount += simulation.DiscardedCountThisTurn * ContentParameters.ReadFloat(entry.Params, "perDiscarded", 0f);
        if (entry.Params.ContainsKey("perOrbTriggered"))
            amount += simulation.CountOrbsTriggeredThisTurn(0) * ContentParameters.ReadFloat(entry.Params, "perOrbTriggered", 0f);

        var healPowerScale = MathF.Max(0f,
            ContentParameters.ReadFloat(entry.Params, "healPowerScale", 1f) +
            simulation.CurrentCCount * ContentParameters.ReadFloat(entry.Params, "perCCountHealPowerScale", 0f));
        var sourceHealPower = caster.Asc.GetCurrentValue(AttributeIds.HealPower) + selfDeltas.Get(AttributeIds.HealPower);
        amount = MathF.Max(0f, amount + sourceHealPower * healPowerScale);
        // [祝福]：实际打出的卡牌费用达到阈值时治疗倍率（与 ApplyHeal 共用同一 helper）。
        amount *= DamageScaling.ResolveBlessingHealMultiplier(simulation, entry.Params, effectiveCost);

        var healingDealtScale = caster.Asc.GetCurrentValue(AttributeIds.HealingDealtScale) +
            selfDeltas.Get(AttributeIds.HealingDealtScale);
        amount *= MathF.Max(0f, 1f + healingDealtScale + simulation.CurrentOrbHealingBonus);
        var crescendoPerLevel = ContentParameters.ReadFloat(entry.Params, "crescendoMultiplierPerLevel", 0f);
        if (crescendoPerLevel > 0f && simulation.CrescendoLevel > 0)
            amount *= 1f + (simulation.CrescendoLevel * crescendoPerLevel);
        var roundUp = entry.Params.TryGetValue("roundUp", out var roundVal) &&
                      roundVal is not null &&
                      bool.TryParse(roundVal.ToString(), out var roundFlag) && roundFlag;
        if (roundUp)
            amount = MathF.Ceiling(amount);
        var cap = ContentParameters.ReadFloat(entry.Params, "cap", 0f);
        if (cap > 0f)
            amount = MathF.Min(amount, cap);

        return (int)MathF.Round(MathF.Max(0f, amount));
    }

    private static string? ResolvePlaceholder(
        CombatSimulation simulation,
        int casterIndex,
        CardDto? card,
        SkillDto skill,
        string kind,
        string selector,
        int? effectiveCost,
        CombatTargetRef? target)
    {
        var valueKind = string.Equals(kind, "heal", StringComparison.OrdinalIgnoreCase)
            ? ESkillValueKind.Heal
            : ESkillValueKind.Damage;
        var entries = SkillPayloadInspector.CollectEntries(simulation.Definitions.Store, skill);
        if (!SkillPayloadInspector.TryResolve(entries, valueKind, selector, out var entry))
            return null;

        return valueKind == ESkillValueKind.Heal
            ? PreviewHeal(simulation, casterIndex, skill, entry, effectiveCost).ToString()
            : PreviewDamage(simulation, casterIndex, card, skill, entry, effectiveCost, target).ToString();
    }

    private static (BuffDeltas Self, BuffDeltas Target) CollectPrecedingBuffDeltas(
        CombatSimulation simulation,
        int casterIndex,
        CombatTargetRef source,
        CombatTargetRef? targetEnemy,
        IReadOnlyList<SkillPrecedingBuff> precedingBuffs,
        bool defaultSelfSide)
    {
        var selfAttrs = new Dictionary<string, float>(StringComparer.Ordinal);
        var targetAttrs = new Dictionary<string, float>(StringComparer.Ordinal);
        var targetDebuffCount = 0;
        var targetAppliedMarked = false;

        if (precedingBuffs.Count == 0)
            return (new BuffDeltas(selfAttrs, 0, false), new BuffDeltas(targetAttrs, 0, false));

        var caster = simulation.PlayerTeam.Characters[casterIndex];
        var enemy = targetEnemy is { } eRef ? simulation.EnemyTeam.Enemies[eRef.Index] : null;
        var store = simulation.Definitions.Store;

        for (var i = 0; i < precedingBuffs.Count; i++)
        {
            var pre = precedingBuffs[i];
            if (!store.TryGetBuff(pre.BuffId, out var buffDef))
                continue;

            var hookTargets = pre.Params.TryGetValue("hookTargets", out var htRaw) ? htRaw?.ToString() : null;
            var targetsSelf = buffDef.ApplyScope == EBuffApplyScope.AllAllies ||
                string.Equals(hookTargets, "self", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(hookTargets, "allies", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(hookTargets, "team", StringComparison.OrdinalIgnoreCase) ||
                (string.IsNullOrWhiteSpace(hookTargets) && defaultSelfSide);

            if (targetsSelf)
            {
                if (!ConditionsPassFor(simulation, source, buffDef))
                    continue;
                var delta = ResolvePrecedingBuffDelta(caster.Buffs, buffDef);
                if (delta <= 0f)
                    continue;
                AccumulateScalarAddModifiers(buffDef, selfAttrs, delta);
            }
            else if (enemy is not null && targetEnemy is { } enemyRef)
            {
                if (!ConditionsPassFor(simulation, enemyRef, buffDef))
                    continue;
                var delta = ResolvePrecedingBuffDelta(enemy.Buffs, buffDef);
                if (delta <= 0f)
                    continue;
                AccumulateScalarAddModifiers(buffDef, targetAttrs, delta);
                if (PrecedingBuffCreatesNewInstance(enemy.Buffs, buffDef) &&
                    buffDef.EffectiveTags.Any(BuiltinBuffTags.IsDebuffTag))
                {
                    targetDebuffCount++;
                }
                if (buffDef.EffectiveTags.Contains(BuiltinBuffTags.Marked, StringComparer.Ordinal))
                    targetAppliedMarked = true;
            }
        }

        return (new BuffDeltas(selfAttrs, 0, false), new BuffDeltas(targetAttrs, targetDebuffCount, targetAppliedMarked));
    }

    /// <summary>
    /// 本次前置投放会给聚合属性带来多少"一份修正"的增量（0 = 不改变已有修正）。
    /// 与 <see cref="BuffRuntime"/> 的 <c>StackOrAdd</c> 叠层规则对齐：
    /// Replace 替换同名实例（旧实例仍生效时修正不变）、Refresh 只刷新时长、
    /// Add/AddAndRefresh 满层或休眠时不重注册、Independent 达实例上限时不再新建。
    /// </summary>
    private static float ResolvePrecedingBuffDelta(BuffContainer container, BuffDto buffDef)
    {
        var existing = container.All.FirstOrDefault(instance =>
            !instance.IsDomainOwned && string.Equals(instance.Def.Id, buffDef.Id, StringComparison.Ordinal));
        switch (buffDef.StackRule)
        {
            case EBuffStackRule.Replace:
                return existing is not null && !existing.IsDormant ? 0f : 1f;
            case EBuffStackRule.Refresh:
                return existing is not null ? 0f : 1f;
            case EBuffStackRule.Add:
            case EBuffStackRule.AddAndRefresh:
                if (existing is null)
                    return 1f;
                return !existing.IsDormant && existing.Stacks < Math.Max(1, buffDef.MaxStacks) ? 1f : 0f;
            case EBuffStackRule.Independent:
                var count = container.All.Count(instance =>
                    !instance.IsDomainOwned && string.Equals(instance.Def.Id, buffDef.Id, StringComparison.Ordinal));
                return count < Math.Max(1, buffDef.MaxStacks) ? 1f : 0f;
            default:
                return 1f;
        }
    }

    /// <summary>
    /// 本次前置投放是否会新建一个 Buff 实例（用于 debuff 计数；叠层/刷新/替换同名实例不算新增）。
    /// </summary>
    private static bool PrecedingBuffCreatesNewInstance(BuffContainer container, BuffDto buffDef)
    {
        if (buffDef.StackRule == EBuffStackRule.Independent)
        {
            var count = container.All.Count(instance =>
                !instance.IsDomainOwned && string.Equals(instance.Def.Id, buffDef.Id, StringComparison.Ordinal));
            return count < Math.Max(1, buffDef.MaxStacks);
        }

        return !container.All.Any(instance =>
            !instance.IsDomainOwned && string.Equals(instance.Def.Id, buffDef.Id, StringComparison.Ordinal));
    }

    private static bool ConditionsPassFor(CombatSimulation simulation, CombatTargetRef holder, BuffDto buffDef)
    {
        if (buffDef.Conditions.Count == 0)
            return true;

        var (elementFlags, raceFlags) = CombatIdentity.Resolve(simulation, holder);
        var context = new CombatCondContext(simulation, holder, elementFlags, raceFlags);
        foreach (var condition in buffDef.Conditions)
        {
            if (!CombatConditionEvaluator.Pass(condition, context, $"preview.buff.{buffDef.Id}"))
                return false;
        }

        return true;
    }

    private static void AccumulateScalarAddModifiers(BuffDto buffDef, Dictionary<string, float> target, float delta)
    {
        foreach (var mod in buffDef.Modifiers)
        {
            if (string.IsNullOrWhiteSpace(mod.AttributeId) ||
                mod.Operation != EAttributeModifierOp.Add ||
                mod.Magnitude.Kind != EMagnitudeKind.Scalar)
            {
                continue;
            }

            target[mod.AttributeId] = target.GetValueOrDefault(mod.AttributeId) + mod.Magnitude.Scalar * delta;
        }
    }

    private static EDamageCategory ResolvePreviewPrimaryCategory(
        CombatSimulation simulation,
        CardDto? card,
        IReadOnlyDictionary<string, object> parameters)
    {
        if (parameters.TryGetValue("category", out var raw) && raw is not null &&
            DamageScaling.TryParseDamageCategory(raw.ToString(), out var parsed))
        {
            return parsed;
        }

        if (simulation.IsInCSkillContext)
            return EDamageCategory.CSkill;

        return card is not null ? EDamageCategory.Card : EDamageCategory.Skill;
    }

    private static float ResolveSourceDealtScale(
        CombatSimulation simulation,
        AbilitySystemComponent sourceAsc,
        BuffDeltas selfDeltas,
        CardDto? card,
        IReadOnlyList<EDamageCategory> categories)
    {
        var scale = sourceAsc.GetCurrentValue(AttributeIds.DamageDealtScale) + selfDeltas.Get(AttributeIds.DamageDealtScale);
        for (var i = 0; i < categories.Count; i++)
        {
            switch (categories[i])
            {
                case EDamageCategory.Card:
                    // 显式声明 category: "Card" / extraCategories: ["Card"] 的主动技 / C 技同样读取卡牌增伤
                    // （执行侧 ResolveCardDamageBonus 同口径；预览的类别列表已由 card / 显式参数决定）。
                    scale += sourceAsc.GetCurrentValue(AttributeIds.CardDamageDealtScale) +
                        selfDeltas.Get(AttributeIds.CardDamageDealtScale);
                    break;
                case EDamageCategory.Skill:
                    scale += sourceAsc.GetCurrentValue(AttributeIds.SkillDamageDealtScale) +
                        selfDeltas.Get(AttributeIds.SkillDamageDealtScale) +
                        simulation.TurnTeamSkillDamageBonus;
                    break;
                case EDamageCategory.Counter:
                    scale += sourceAsc.GetCurrentValue(AttributeIds.CounterDamageDealtScale) +
                        selfDeltas.Get(AttributeIds.CounterDamageDealtScale);
                    break;
                case EDamageCategory.Dot:
                    scale += sourceAsc.GetCurrentValue(AttributeIds.DotDamageDealtScale) +
                        selfDeltas.Get(AttributeIds.DotDamageDealtScale);
                    break;
            }
        }

        return scale;
    }

    private static float ResolveCategoryTakenDeltas(BuffDeltas targetDeltas, IReadOnlyList<EDamageCategory> categories)
    {
        var scale = 0f;
        for (var i = 0; i < categories.Count; i++)
        {
            var attr = categories[i] switch
            {
                EDamageCategory.Card => AttributeIds.CardDamageTakenScale,
                EDamageCategory.Skill => AttributeIds.SkillDamageTakenScale,
                EDamageCategory.Normal => AttributeIds.NormalAttackDamageTakenScale,
                EDamageCategory.Counter => AttributeIds.CounterDamageTakenScale,
                EDamageCategory.Orb => AttributeIds.OrbDamageTakenScale,
                EDamageCategory.Dot => AttributeIds.DotDamageTakenScale,
                _ => null,
            };
            if (attr is not null)
                scale += targetDeltas.Get(attr);
        }

        return scale;
    }

    /// <summary>
    /// <c>DetonateBuff</c> 载荷预览：与 <see cref="SkillActionExecutor.ExecuteDetonateBuff"/> 同口径，
    /// 对目标匹配到的每个 Buff 实例计算
    /// <c>flatDamage + attack × baseAttackScale + stacks × (damagePerStack + attack × attackScalePerStack)</c>。
    /// 无目标（未瞄准）时读不到层数，只展示 0 层的基础部分；有目标但没有匹配实例时实际不结算，预览为 0。
    /// </summary>
    private static int PreviewDetonateDamage(
        CombatSimulation simulation,
        CardDto? card,
        CombatTargetRef source,
        AbilitySystemComponent sourceAsc,
        BuffDeltas selfDeltas,
        BuffDeltas targetDeltas,
        CombatTargetRef? enemyTarget,
        EnemyUnit? targetEnemy,
        AbilitySystemComponent? targetAsc,
        SkillValueEntry entry)
    {
        var hasBuffId = TryReadNonEmptyString(entry.Params, "buffId", out var buffId);
        var hasBuffTag = TryReadNonEmptyString(entry.Params, "buffTag", out var buffTag);
        if (!hasBuffId && !hasBuffTag)
            return 0;

        var kindText = TryReadNonEmptyString(entry.Params, "damageKind", out var damageKind)
            ? damageKind
            : nameof(EDamageKind.Elemental);
        var elementText = TryReadNonEmptyString(entry.Params, "element", out var element)
            ? element
            : string.Empty;
        var damageType = DamageTypeParser.Parse(kindText, elementText);

        var flatDamage = ContentParameters.ReadFloat(entry.Params, "flatDamage", 0f);
        var baseAttackScale = ContentParameters.ReadFloat(entry.Params, "baseAttackScale", 0f);
        var damagePerStack = ContentParameters.ReadFloat(entry.Params, "damagePerStack", 0f);
        var attackScalePerStack = ContentParameters.ReadFloat(entry.Params, "attackScalePerStack", 0f);
        var attack = sourceAsc.GetCurrentValue(AttributeIds.Attack) + selfDeltas.Get(AttributeIds.Attack);

        var primaryCategory = !entry.Params.ContainsKey("category") && hasBuffTag &&
                              string.Equals(buffTag, BuiltinBuffTags.Dot, StringComparison.Ordinal)
            ? EDamageCategory.Dot
            : ResolvePreviewPrimaryCategory(simulation, card, entry.Params);
        var categories = DamageScaling.ResolveDamageCategories(simulation, entry.Params, primaryCategory);
        var dealtScale = ResolveSourceDealtScale(simulation, sourceAsc, selfDeltas, card, categories);

        var takenScale = 0f;
        if (enemyTarget is { } resolvedEnemy && targetAsc is not null)
        {
            takenScale = DamagePipeline.ResolveTakenScale(simulation, resolvedEnemy, damageType.Kind, categories) +
                targetDeltas.Get(AttributeIds.DamageTakenScale) +
                ResolveCategoryTakenDeltas(targetDeltas, categories);
        }

        if (targetEnemy is null || enemyTarget is not { } targetRef)
        {
            var baseDamage = flatDamage + attack * baseAttackScale;
            if (baseDamage <= 0f)
                return 0;
            var raw = baseDamage * DamageScaling.CombineBonuses(dealtScale, takenScale);
            return (int)MathF.Round(MathF.Max(0f, raw));
        }

        var matched = false;
        var total = 0f;
        foreach (var instance in targetEnemy.Buffs.All)
        {
            if (instance.Stacks <= 0 || instance.IsDormant)
                continue;
            if (hasBuffId && !string.Equals(instance.Def.Id, buffId, StringComparison.Ordinal))
                continue;
            if (hasBuffTag && !instance.Def.EffectiveTags.Contains(buffTag, StringComparer.Ordinal))
                continue;

            matched = true;
            var baseDamage = flatDamage + attack * baseAttackScale +
                instance.Stacks * (damagePerStack + attack * attackScalePerStack);
            if (baseDamage <= 0f)
                continue;

            var raw = baseDamage * DamageScaling.CombineBonuses(dealtScale, takenScale);
            total += DamagePipeline.PreviewPacketAmount(
                simulation, source, targetRef, raw, damageType.Kind, damageType.Element);
        }

        return matched ? (int)MathF.Round(MathF.Max(0f, total)) : 0;
    }

    private static bool TryReadNonEmptyString(IReadOnlyDictionary<string, object> parameters, string key, out string value)
    {
        value = string.Empty;
        if (!parameters.TryGetValue(key, out var raw) || raw is null)
            return false;

        value = raw.ToString() ?? string.Empty;
        return !string.IsNullOrWhiteSpace(value);
    }

    private static ExecutionDefDto? FindDamageExecution(GameplayEffectDefDto? ge)
    {
        if (ge is null)
            return null;

        foreach (var execution in ge.Executions)
        {
            if (string.Equals(execution.Kind, DamageExecution.DamageKind, StringComparison.OrdinalIgnoreCase))
                return execution;
        }

        return null;
    }

    private static float ReadFloatAny(IReadOnlyDictionary<string, object> parameters, float fallback, params string[] keys) =>
        TryReadFloatAny(parameters, out var value, keys) ? value : fallback;

    private static bool TryReadFloatAny(IReadOnlyDictionary<string, object> parameters, out float value, params string[] keys)
    {
        for (var i = 0; i < keys.Length; i++)
        {
            if (parameters.ContainsKey(keys[i]))
            {
                value = ContentParameters.ReadFloat(parameters, keys[i], 0f);
                return true;
            }
        }

        value = 0f;
        return false;
    }
}