using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Domain.Gas.Executions;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Gas;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;

namespace KemoCard.Mod.Combat.Effects;

public sealed class GameplayEffectApplicator
{
    private readonly GameDefinitionRegistry _registry;

    public GameplayEffectApplicator(GameDefinitionRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _registry = registry;
    }

    public bool ApplyToTargets(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        string gameplayEffectId,
        IReadOnlyDictionary<string, object>? parameters = null) =>
        TryApplyToTargets(simulation, source, targets, gameplayEffectId, parameters, out _);

    internal bool TryApplyToTargets(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        string gameplayEffectId,
        IReadOnlyDictionary<string, object>? parameters,
        out bool suppressFallback)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        ArgumentNullException.ThrowIfNull(targets);
        suppressFallback = false;
        if (!_registry.Store.TryGetGameplayEffect(gameplayEffectId, out var def))
            return false;
        using var scope = simulation.EffectBudget.TryEnter();
        if (scope is null)
        {
            suppressFallback = true;
            return false;
        }

        var sourceAsc = CombatGasBridge.ResolveSourceAsc(simulation, source);
        var setByCaller = ContentParameters.ToSetByCaller(parameters) ?? new Dictionary<string, float>(StringComparer.Ordinal);
        var categories = DamageScaling.ResolveDamageCategories(simulation, parameters);
        // 新增的 DOT / 动态增伤键同样不能由内容参数伪造：
        // 先剥离，再按宿主口径写回（DOT 类别取来源 DotDamageDealtScale，动态增伤由高费参数重算）。
        // Skill/Counter 键保留既有行为——ApplyDynamicDamageParams 会把 perDiscardedBonus 等
        // 宿主计算结果写进 SkillDamageBonus，不能在类别不匹配时一刀切丢弃。
        setByCaller.Remove(DamageExecution.SetByCallerDotDamageBonus);
        setByCaller.Remove(DamageExecution.SetByCallerDynamicDealtBonus);
        // 两条卡牌载荷通道共用，宿主覆盖类别增伤与连携加成，内容参数不能伪造。
        setByCaller[DamageExecution.SetByCallerCardDamageBonus] =
            categories.Contains(EDamageCategory.Card) ? DamageScaling.ResolveCardDamageBonus(simulation, source) : 0f;
        if (categories.Contains(EDamageCategory.Skill))
        {
            var existingSkillBonus = setByCaller.GetValueOrDefault(DamageExecution.SetByCallerSkillDamageBonus);
            setByCaller[DamageExecution.SetByCallerSkillDamageBonus] = existingSkillBonus +
                (sourceAsc?.GetCurrentValue(AttributeIds.SkillDamageDealtScale) ?? 0f) + simulation.TurnTeamSkillDamageBonus;
        }
        if (categories.Contains(EDamageCategory.Counter))
        {
            setByCaller[DamageExecution.SetByCallerCounterDamageBonus] =
                sourceAsc?.GetCurrentValue(AttributeIds.CounterDamageDealtScale) ?? 0f;
        }
        if (categories.Contains(EDamageCategory.Dot))
        {
            setByCaller[DamageExecution.SetByCallerDotDamageBonus] =
                sourceAsc?.GetCurrentValue(AttributeIds.DotDamageDealtScale) ?? 0f;
        }
        // 高费溢价等动态增伤由宿主按参数重新计算，不接受内容直接写入 DynamicDealtBonus。
        var dynamicDealtBonus = DamageScaling.ResolveExcessCostDamageBonus(simulation, parameters);
        if (dynamicDealtBonus != 0f)
            setByCaller[DamageExecution.SetByCallerDynamicDealtBonus] = dynamicDealtBonus;
        setByCaller[DamageExecution.SetByCallerChainBonusScale] = simulation.CurrentChainBonus;
        var descriptor = ResolveDamageDescriptor(def);
        var perEnemyDebuffBonus = parameters is not null ? ContentParameters.ReadFloat(parameters, "perEnemyDebuffBonus", 0f) : 0f;
        var perEnemyDebuffCap = parameters is not null ? ContentParameters.ReadFloat(parameters, "perEnemyDebuffCap", 0f) : 0f;
        var bonusIfMarked = parameters is not null ? ContentParameters.ReadFloat(parameters, "bonusDamageScaleIfMarked", 0f) : 0f;
        var lifestealCap = parameters is not null ? ContentParameters.ReadFloat(parameters, "lifestealCap", 0f) : 0f;

        var applied = false;
        // 吸血（2026-09-24）：统计本 GE 对**非玩家侧**目标造成的实际生命损失，结算完再按系数回一次队伍账本。
        var damageDealt = 0f;
        foreach (var target in targets)
        {
            // 多目标 / 后续载荷可能已被前置钩子击杀；已阵亡敌人不再吃效果（待换条目标仍保留存活判定）。
            if (target.Side == ECombatSide.Enemy && target.Index >= 0 &&
                target.Index < simulation.EnemyTeam.Enemies.Count &&
                !simulation.EnemyTeam.Enemies[target.Index].IsAlive)
            {
                continue;
            }
            var targetAsc = CombatGasBridge.ResolveTargetAsc(simulation, target);
            if (targetAsc is null)
                continue;

            // 免疫在投放前拒绝整条对应效果，不执行即时修饰、标签和应用/移除钩子。
            if (IsImmuneToEffect(simulation, target, def))
            {
                // 合法效果已被免疫处理，不能让调用方再回落到无标签的直伤/治疗载荷。
                applied = true;
                suppressFallback = true;
                continue;
            }

            if ((def.ApplicationBlockedTags.Count > 0 && targetAsc.Tags.HasAny(def.ApplicationBlockedTags)) ||
                def.ImmunityTags.Any(targetAsc.Tags.HasImmunityTo))
            {
                suppressFallback = true;
                continue;
            }

            var targetSetByCaller = new Dictionary<string, float>(setByCaller, StringComparer.Ordinal);
            var rawTaken = targetAsc.GetCurrentValue(AttributeIds.DamageTakenScale);
            var effectiveTaken = DamagePipeline.ResolveTakenScale(simulation, target, descriptor.Kind, categories);
            var extraTaken = effectiveTaken - rawTaken;

            if (perEnemyDebuffBonus > 0f && target.Side == ECombatSide.Enemy &&
                target.Index >= 0 && target.Index < simulation.EnemyTeam.Enemies.Count)
            {
                var enemy = simulation.EnemyTeam.Enemies[target.Index];
                var debuffs = 0;
                foreach (var inst in enemy.Buffs.All)
                {
                    if (inst.Def.EffectiveTags.Any(BuiltinBuffTags.IsDebuffTag))
                        debuffs++;
                }

                var bonus = debuffs * perEnemyDebuffBonus;
                if (perEnemyDebuffCap > 0f)
                    bonus = MathF.Min(bonus, perEnemyDebuffCap);
                extraTaken += bonus;
            }

            if (bonusIfMarked > 0f && CombatTargetQueries.IsMarkedEnemy(simulation, target))
            {
                extraTaken += bonusIfMarked;
            }

            if (extraTaken != 0f)
                targetSetByCaller[DamageExecution.SetByCallerExtraDamageTakenBonus] = extraTaken;

            var ownHealthLoss = 0f;
            var damage = new List<(ExecutionDefDto Execution, float Amount)>();

            // 玩家侧目标的 Health 变化在此被转到共享账本（规格 §1.2 的「应用后转移」）；
            // 扣血变化量统一过伤害规则管线（DamagePipeline），并带上该 GE 声明的伤害维度
            // （damageType/element → 物理/元素 + 属性标签），否则规则只能看到"物理无属性"。
            var result = targetAsc.ApplyGameplayEffect(new GameplayEffectSpec(def, sourceAsc, targetAsc, targetSetByCaller,
                damageReceiver: (execution, amount) => damage.Add((execution, amount)),
                instantExecutionScope: apply =>
                {
                    ownHealthLoss += SharedHpSettlement.RunTransferred(simulation, source, target, apply, gameplayEffectId, descriptor.Kind, descriptor.Element);
                    foreach (var (execution, amount) in damage)
                    {
                        var damageType = DamageTypeParser.Parse(execution.DamageType, execution.Element);
                        var scaledAmount = simulation.IsInCSkillContext
                            ? amount * MathF.Max(0f, simulation.CurrentCSkillPowerScale)
                            : amount;
                        ownHealthLoss += DamagePipeline.Settle(
                            simulation,
                            source,
                            target,
                            scaledAmount,
                            gameplayEffectId,
                            damageType.Kind,
                            damageType.Element,
                            category: categories.Contains(EDamageCategory.Counter) ? EDamageCategory.Counter : categories[0]).HealthLoss;
                    }
                }));
            applied |= result.Success;

            if (target.Side != ECombatSide.Player)
            {
                damageDealt += ownHealthLoss;
            }

        }

        // 吸血只对"玩家来源 → 非玩家目标"成立：账本是玩家侧的血，敌人打自己不该给玩家回血。
        if (def.LifestealScale > 0f && damageDealt > 0f && source.Side == ECombatSide.Player)
        {
            var healAmount = damageDealt * def.LifestealScale;
            if (lifestealCap > 0f)
                healAmount = MathF.Min(healAmount, lifestealCap);
            var before = simulation.PlayerTeam.SharedHpExact;
            simulation.PlayerTeam.HealShared(healAmount);
            PresentationEmitter.EmitHeal(
                simulation,
                source,
                CombatTargetRef.PlayerTeam,
                simulation.PlayerTeam.SharedHpExact - before);
        }

        return applied;
    }

    /// <summary>对应免疫特征拒绝整条 GE，避免先运行载荷再移除的副作用。</summary>
    private static bool IsImmuneToEffect(
        CombatSimulation simulation,
        CombatTargetRef target,
        GameplayEffectDefDto def)
    {
        if (target.Side != ECombatSide.Player ||
            target.Index < 0 ||
            target.Index >= simulation.PlayerTeam.Characters.Count)
        {
            return false;
        }

        var buffs = simulation.PlayerTeam.Characters[target.Index].Buffs;
        return (def.GrantedTags.Contains(CombatConstants.VirusTag, StringComparer.Ordinal) && buffs.HasTag(BuiltinBuffTags.TraitImmuneVirus)) ||
            (def.GrantedTags.Contains(CombatConstants.PoisonTag, StringComparer.Ordinal) && buffs.HasTag(BuiltinBuffTags.TraitImmunePoison)) ||
            (def.GrantedTags.Contains(CombatConstants.SealedTag, StringComparer.Ordinal) && buffs.HasTag(BuiltinBuffTags.TraitImmuneSeal));
    }

    public bool RemoveFromTargets(
        CombatSimulation simulation,
        IReadOnlyList<CombatTargetRef> targets,
        string gameplayEffectId)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        ArgumentNullException.ThrowIfNull(targets);

        var removed = false;
        foreach (var target in targets)
        {
            var targetAsc = CombatGasBridge.ResolveTargetAsc(simulation, target);
            if (targetAsc is null)
                continue;

            var handles = targetAsc.ActiveEffects
                .Where(effect => string.Equals(effect.Def.Id, gameplayEffectId, StringComparison.Ordinal))
                .Select(effect => effect.Handle)
                .ToArray();
            foreach (var handle in handles)
                removed |= targetAsc.RemoveActiveEffect(handle);
        }

        return removed;
    }

    /// <summary>
    /// 取该 Gameplay Effect 的伤害维度声明（第一条 <c>Damage</c> 执行上的 <c>damageType</c>/<c>element</c>）。
    /// 无伤害执行时回落到缺省（物理 + 无属性）——增伤/治疗类 GE 的伤害包语义本就无关紧要。
    /// </summary>
    private static DamageTypeSpec ResolveDamageDescriptor(GameplayEffectDefDto def)
    {
        foreach (var execution in def.Executions)
        {
            if (string.Equals(execution.Kind, DamageExecution.DamageKind, StringComparison.OrdinalIgnoreCase))
                return DamageTypeParser.Parse(execution.DamageType, execution.Element);
        }

        return DamageTypeSpec.Default;
    }
}