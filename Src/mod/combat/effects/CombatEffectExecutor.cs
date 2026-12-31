using System.Text.Json;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Condition;
using KemoCard.Domain.Condition;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Domain.Gas.Executions;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Condition;
using KemoCard.Mod.Combat.Gas;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Runtime;

namespace KemoCard.Mod.Combat.Effects;

public sealed class CombatEffectExecutor
{
    /// <summary>
    /// 链式引用最大展开深度。内容准入（<c>ContentDefinitionValidator.ValidateReferenceCycles</c>）
    /// 已拒绝环，这里是兜底绕过校验的内容，避免无限递归导致 StackOverflow。
    /// </summary>
    private const int MaxChainDepth = 32;

    private readonly GameDefinitionRegistry _registry;
    private readonly GameplayEffectApplicator _gameplayEffectApplicator;
    private readonly SkillActionExecutor _skillActionExecutor;

    /// <summary>由 <see cref="CombatSimulation"/> 构造后回填（二者互相依赖，避免构造环）。</summary>
    internal BuffRuntime? BuffRuntime { get; private set; }

    internal void AttachBuffRuntime(BuffRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        BuffRuntime = runtime;
    }

    /// <summary>
    /// 伤害规则一律经 <c>simulation.Rules</c> 分发（<see cref="DamagePipeline"/>），
    /// 因此执行器不再持有独立的规则引擎实例。
    /// </summary>
    public CombatEffectExecutor(GameDefinitionRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _registry = registry;
        _gameplayEffectApplicator = new GameplayEffectApplicator(registry);
        _skillActionExecutor = new SkillActionExecutor(
            registry,
            _gameplayEffectApplicator,
            (effectRef, simulation, source, targets, payloadOverrides, depth) =>
                ExecuteEffectRefCore(effectRef, simulation, source, targets, depth, payloadOverrides));
    }

    public void ExecuteEffectRef(
        EffectRefDto effectRef,
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object>? payloadOverrides = null)
    {
        ExecuteEffectRefCore(effectRef, simulation, source, targets, depth: 0, payloadOverrides);
    }

    /// <summary>钩子次数门闩在条件和执行预算通过之后登记，在载荷开始之前阻断重入。</summary>
    internal void ExecuteEffectRefWhen(
        EffectRefDto effectRef, CombatSimulation simulation, CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets, Func<bool> beforeExecution) =>
        ExecuteEffectRefCore(effectRef, simulation, source, targets, depth: 0, beforeExecution: beforeExecution);

    private void ExecuteEffectRefCore(
        EffectRefDto effectRef,
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        int depth,
        IReadOnlyDictionary<string, object>? payloadOverrides = null,
        Func<bool>? beforeExecution = null)
    {
        ArgumentNullException.ThrowIfNull(effectRef);
        ArgumentNullException.ThrowIfNull(simulation);
        ArgumentNullException.ThrowIfNull(targets);

        if (depth > MaxChainDepth)
            return;

        if (!_registry.Store.TryGetEffect(effectRef.EffectId, out var effect))
            return;

        // 效果级条件（EffectDto.conditions）：战斗域求值，不通过则整条效果不执行。
        // 主动技的选牌弃置在计划阶段（玩家选牌前）已经按当时条件生成了计划；执行期间
        // 前置动作可能改变条件（例如刚挂上 buff）。此时以计划为唯一权威：
        //   - 计划里没有的弃置效果 → 跳过，避免"条件后来满足"时静默弃 0 张；
        //   - 计划里有的弃置效果（含链式父节点）→ 不再用执行中的条件拦截，
        //     保证玩家已选的手牌按计划被消耗，不留下未使用的必选框。
        if (simulation.PlannedDiscards is { Count: > 0 } plannedDiscards)
        {
            var planned = ContainsPlannedDiscard(
                effect, effectRef, plannedDiscards, new HashSet<string>(StringComparer.Ordinal), 0);
            if (!planned)
            {
                if (effect.Kind == EEffectKind.Discard)
                {
                    // 随机弃牌不进选牌计划；钩子触发的随机弃牌仍按条件正常执行。
                    var discardParams = ContentParameters.Merge(effect.Params, effectRef.Params, payloadOverrides);
                    if (!DiscardSelection.ReadFlag(discardParams, "random"))
                        return;
                }

                if (!TryResolveEffectTargets(
                        effect, simulation, source, targets, effectRef.Params, payloadOverrides, out var resolvedTargets))
                    return;
                targets = resolvedTargets;
            }
        }
        else
        {
            if (!TryResolveEffectTargets(
                    effect, simulation, source, targets, effectRef.Params, payloadOverrides, out var resolvedTargets))
                return;
            targets = resolvedTargets;
        }

        var mergedParams = ContentParameters.Merge(effect.Params, effectRef.Params, payloadOverrides);
        if (simulation.Phase == StateMachine.ECombatPhase.Marble && IsFilteredInMarblePhase(effect.Kind, mergedParams))
            return;

        using var scope = simulation.EffectBudget.TryEnter();
        if (scope is null || (beforeExecution is not null && !beforeExecution()))
            return;

        ExecuteKind(effect.Kind, mergedParams, effect, effectRef, simulation, source, targets, depth, payloadOverrides);
    }

    private static bool IsFilteredInMarblePhase(EEffectKind kind, IReadOnlyDictionary<string, object> mergedParams)
    {
        if (kind is EEffectKind.Draw or EEffectKind.Discard or EEffectKind.ModifyDrawCount or EEffectKind.ModifyDrawCountByDiscard)
            return true;
        if (kind == EEffectKind.GainResource)
        {
            var resource = mergedParams.TryGetValue("resource", out var value) && value is not null
                ? (value.ToString() ?? string.Empty).Trim().ToLowerInvariant()
                : "energy";
            return resource == "energy";
        }

        return false;
    }

    /// <summary>
    /// 计划中是否包含该效果引用下的弃置叶子（自身即弃置，或链式效果的后代中包含弃置）。
    /// 与 <c>DiscardSelection.EnumerateEffectDiscards</c> 的展开口径一致：只沿 ChainEffects 向下。
    /// </summary>
    private bool ContainsPlannedDiscard(
        EffectDto effect,
        EffectRefDto effectRef,
        IReadOnlyList<AssignedDiscard> planned,
        HashSet<string> path,
        int depth)
    {
        if (depth > MaxChainDepth)
            return false;

        if (effect.Kind == EEffectKind.Discard)
            return planned.Any(group => ReferenceEquals(group.Requirement.Reference, effectRef));

        if (effect.Kind != EEffectKind.ChainEffects)
            return false;

        if (!path.Add(effect.Id))
            return false;

        try
        {
            foreach (var childRef in effect.EffectRefs)
            {
                if (_registry.Store.TryGetEffect(childRef.EffectId, out var child) &&
                    ContainsPlannedDiscard(child, childRef, planned, path, depth + 1))
                    return true;
            }

            return false;
        }
        finally
        {
            path.Remove(effect.Id);
        }
    }

    /// <summary>
    /// 求值效果的全部 <c>conditions</c>（AND）。未知 CondType / 参数非法 = 不通过：
    /// 运行期保守失败，内容准入阶段由 <c>ContentDefinitionValidator</c> 提前拦下。
    /// 条件主体缺省 = 来源角色（身份类条件用）。
    /// </summary>
    internal static bool ConditionsPass(
        EffectDto effect,
        CombatSimulation simulation,
        CombatTargetRef source) =>
        ConditionsPass(effect.Conditions, simulation, source, $"effect:{effect.Id}:conditions");

    /// <summary>
    /// 分阶段载荷展开链式容器时复用效果级条件与目标解析（含 targetFilter / hookTargets），
    /// 保证父 ChainEffects 的条件/筛选与整条执行通道一致。
    /// </summary>
    internal bool TryResolvePhaseContainerTargets(
        EffectDto effect,
        EffectRefDto effectRef,
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object>? payloadOverrides,
        out IReadOnlyList<CombatTargetRef> resolvedTargets) =>
        TryResolveEffectTargets(effect, simulation, source, targets, effectRef.Params, payloadOverrides, out resolvedTargets);

    internal static bool ConditionsPass(
        IReadOnlyList<ConditionRefDto> conditions,
        CombatSimulation simulation,
        CombatTargetRef source,
        string sourcePath)
    {
        if (conditions.Count == 0)
            return true;

        var (elementFlags, raceFlags) = CombatIdentity.Resolve(simulation, source);
        var context = new CombatCondContext(simulation, source, elementFlags, raceFlags);
        return CombatConditionEvaluator.Pass(conditions, context, sourcePath);
    }

    /// <summary>
    /// 效果条件求值：目标限定条件（<c>TargetHasBuffTag</c> / <c>TargetDebuffCountAtLeast</c>）
    /// 逐目标求值并过滤 <paramref name="targets"/>；其余条件仍按来源/全局求值一次。
    /// 返回 false 表示整条效果不执行。
    /// </summary>
    private static bool TryResolveEffectTargets(
        EffectDto effect,
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object>? effectRefParams,
        IReadOnlyDictionary<string, object>? payloadOverrides,
        out IReadOnlyList<CombatTargetRef> resolvedTargets)
    {
        resolvedTargets = targets;
        if (effect.Conditions.Count == 0)
            return true;

        var targetScoped = effect.Conditions
            .Where(condition => ConditionDomains.Combat.IsTargetScoped(condition.Kind))
            .ToArray();
        if (targetScoped.Length == 0)
            return ConditionsPass(effect, simulation, source);

        var sourceScoped = effect.Conditions
            .Where(condition => !ConditionDomains.Combat.IsTargetScoped(condition.Kind))
            .ToArray();
        if (sourceScoped.Length > 0 &&
            !ConditionsPass(sourceScoped, simulation, source, $"effect:{effect.Id}:sourceConditions"))
        {
            return false;
        }

        var conditionParams = ContentParameters.Merge(effect.Params, effectRefParams, payloadOverrides);
        var candidates = BuffActionParams.HasTargetSelector(conditionParams)
            ? CombatTargetSelector.Resolve(simulation, source, conditionParams)
            : targets;

        var matched = new List<CombatTargetRef>(candidates.Count);
        foreach (var target in candidates)
        {
            // 主体保持来源（身份类条件语义不变），目标单独通过 Target* 条件读取。
            var context = new CombatCondContext(simulation, source, target: target);
            if (CombatConditionEvaluator.Pass(
                targetScoped,
                context,
                $"effect:{effect.Id}:targetConditions"))
            {
                matched.Add(target);
            }
        }

        if (matched.Count == 0)
            return false;

        resolvedTargets = matched;
        return true;
    }

    public void ExecuteSkillActionRef(
        SkillActionRefDto actionRef,
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object>? payloadOverrides = null)
    {
        _skillActionExecutor.ExecuteSkillActionRef(actionRef, simulation, source, targets, payloadOverrides);
    }

    private void ExecuteKind(
        EEffectKind kind,
        IReadOnlyDictionary<string, object> mergedParams,
        EffectDto effect,
        EffectRefDto effectRef,
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        int depth,
        IReadOnlyDictionary<string, object>? payloadOverrides)
    {
        switch (kind)
        {
            case EEffectKind.Damage:
                ApplyDamage(simulation, source, targets, mergedParams, effect.Id);
                break;
            case EEffectKind.Heal:
                ApplyHeal(simulation, source, targets, mergedParams);
                break;
            case EEffectKind.Draw:
            case EEffectKind.Discard:
            case EEffectKind.GainResource:
            case EEffectKind.ExecuteScript:
            case EEffectKind.ChainEffects:
            case EEffectKind.AttachSlotBuff:
            case EEffectKind.SetActionCount:
            case EEffectKind.SetDomain:
            case EEffectKind.DiscardSlot:
            case EEffectKind.ModifyDrawCount:
            case EEffectKind.GainShield:
            case EEffectKind.ModifyDrawCountByDiscard:
            case EEffectKind.DispelDebuffs:
            case EEffectKind.Destruction:
            case EEffectKind.FireLaser:
            case EEffectKind.EnqueueMarbleBall:
            case EEffectKind.ModifyMarbleBoard:
            case EEffectKind.ModifyCardCost:
            case EEffectKind.ModifyCrescendo:
            case EEffectKind.DetonateBuff:
            case EEffectKind.Sacrifice:
            case EEffectKind.DevourLife:
            case EEffectKind.ConsumeBuffStacks:
            case EEffectKind.QueueTurnStartDiscard:
            case EEffectKind.RepeatLastCard:
                _skillActionExecutor.ExecuteLegacyAction(kind, effect, effectRef, mergedParams, simulation, source, targets, depth, payloadOverrides);
                break;
            case EEffectKind.ApplyBuff:
                ApplyBuffEffect(simulation, source, targets, mergedParams);
                break;
            case EEffectKind.RemoveBuff:
                RemoveBuffEffect(simulation, targets, mergedParams);
                break;
            case EEffectKind.GainOrb:
                ApplyGainOrb(simulation, source, mergedParams);
                break;
            case EEffectKind.GainOrbPerPlayedCard:
                ApplyGainOrbPerPlayedCard(simulation, source, mergedParams);
                break;
            case EEffectKind.GainOrbByDeckCount:
                ApplyGainOrbByDeckCount(simulation, source, mergedParams);
                break;
            case EEffectKind.ModifyStat:
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// 对每个目标挂 buff：与 <see cref="SkillActionExecutor.ApplyBuffAction"/> 共用统一口径
    /// （支持 <c>stacks</c>、<c>stackMultiplier</c>、<c>requiredEnemyTag</c> 与 <c>hookTargets</c>/<c>targetFilter</c>）。
    /// </summary>
    private void ApplyBuffEffect(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object> parameters)
    {
        if (BuffRuntime is null)
            return;

        SkillActionExecutor.ApplyBuffAction(simulation, source, targets, parameters);
    }

    /// <summary>授予充能球：与 <see cref="SkillActionExecutor.GainOrbAction"/> 共用统一口径。</summary>
    private static void ApplyGainOrb(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyDictionary<string, object> parameters) =>
        SkillActionExecutor.GainOrbAction(simulation, source, parameters);

    /// <summary>
    /// 按本回合出牌数授予充能球：数量 = <c>max(0, 出牌数 × perCard + offset)</c>（缺省 perCard 1 / offset 0）。
    /// </summary>
    private static void ApplyGainOrbPerPlayedCard(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyDictionary<string, object> parameters)
    {
        if (!BuffActionParams.TryGetString(parameters, "orbTypeId", out var orbTypeId))
            return;
        if (source.Side != ECombatSide.Player ||
            source.Index < 0 ||
            source.Index >= simulation.PlayerTeam.Characters.Count)
        {
            return;
        }

        var perCard = BuffActionParams.ReadInt(parameters, "perCard", 1);
        var offset = BuffActionParams.ReadInt(parameters, "offset", 0);
        var played = simulation.CountCardsPlayedThisTurn(source.Index, 0);
        var count = Math.Max(0, (played * perCard) + offset);
        if (count == 0)
            return;

        simulation.Orbs.Grant(simulation, orbTypeId, BuffActionParams.ResolveProducerIndex(source), count);
    }

    /// <summary>
    /// 按"自身卡组内命中筛选项的卡牌数"分档授予充能球：
    /// 取 <c>params.tiers</c>（<c>[[最小张数, 球数], …]</c>）中满足条件的最高档，没有命中则不发球。
    /// </summary>
    private void ApplyGainOrbByDeckCount(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyDictionary<string, object> parameters)
    {
        if (!BuffActionParams.TryGetString(parameters, "orbTypeId", out var orbTypeId))
            return;
        if (source.Side != ECombatSide.Player ||
            source.Index < 0 ||
            source.Index >= simulation.PlayerTeam.Characters.Count)
        {
            return;
        }

        var tiers = ReadTiers(parameters);
        if (tiers.Count == 0)
            return;

        var elementMask = BuffActionParams.ReadInt(parameters, "elementMask", 0);
        var character = simulation.PlayerTeam.Characters[source.Index];
        var cardCount = 0;
        foreach (var cardId in character.OwnedCardIds)
        {
            if (!_registry.Store.TryGetCard(cardId, out var card))
                continue;
            if (elementMask == 0 || (card.Element & elementMask) != 0)
                cardCount++;
        }

        var orbCount = 0;
        foreach (var (minCount, count) in tiers)
        {
            if (cardCount >= minCount && count > orbCount)
                orbCount = count;
        }

        if (orbCount <= 0)
            return;

        simulation.Orbs.Grant(simulation, orbTypeId, BuffActionParams.ResolveProducerIndex(source), orbCount);
    }

    /// <summary>解析 <c>params.tiers</c>：形如 <c>[[0,2],[4,3]]</c> 的 [最小张数, 球数] 列表。</summary>
    private static List<(int MinCount, int OrbCount)> ReadTiers(IReadOnlyDictionary<string, object> parameters)
    {
        var tiers = new List<(int, int)>();
        if (!parameters.TryGetValue("tiers", out var value) || value is null)
            return tiers;

        if (value is JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Array)
                return tiers;

            foreach (var item in element.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() != 2)
                    continue;
                if (!item[0].TryGetInt32(out var minCount) || !item[1].TryGetInt32(out var orbCount))
                    continue;

                tiers.Add((minCount, orbCount));
            }

            return tiers;
        }

        // PuerTS 物化后的脚本参数是 List<object?>，与 JsonElement 参数走同一解析口径。
        if (value is System.Collections.IEnumerable sequence and not string)
        {
            foreach (var item in sequence)
            {
                if (item is null or string or JsonElement || item is not System.Collections.IEnumerable pair)
                    continue;
                var values = new List<object?>();
                foreach (var entry in pair)
                    values.Add(entry);
                if (values.Count != 2
                    || !ContentParameters.TryInt(values[0], out var minCount)
                    || !ContentParameters.TryInt(values[1], out var orbCount))
                {
                    continue;
                }

                tiers.Add((minCount, orbCount));
            }
        }

        return tiers;
    }

    /// <summary>驱散：params.buffId 精确匹配或 params.withTags 列表匹配；不可驱散 tag 自动跳过。</summary>
    private void RemoveBuffEffect(
        CombatSimulation simulation,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object> parameters)
    {
        if (BuffRuntime is null)
            return;

        BuffActionParams.TryGetBuffId(parameters, out var buffId);
        var withTags = BuffActionParams.TryGetTagList(parameters, "withTags");
        if (string.IsNullOrWhiteSpace(buffId) && withTags is null)
            return;

        foreach (var target in targets)
            BuffRuntime.Dispel(simulation, target, buffId, withTags);
    }

    private void ApplyDamage(
        CombatSimulation sim,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object> parameters,
        string? effectId)
    {
        var amount = ContentParameters.ReadFloat(parameters, "amount", 0f);
        if (parameters.ContainsKey("amountPerAbsorbedPeg"))
        {
            amount += sim.LastAbsorbedPegCount * ContentParameters.ReadFloat(parameters, "amountPerAbsorbedPeg", 0f);
            if (amount <= 0f)
                return;
        }
        if (parameters.ContainsKey("countThreshold") &&
            sim.Marble.SettledCount < ContentParameters.ReadInt(parameters, "countThreshold", 0))
            amount = ContentParameters.ReadFloat(parameters, "amountBelowThreshold", amount);

        // 攻击次数（2026-09-27）：params 里的 AttackCount / AttackCountByChain / AttackCountMinusDiscard
        // 解析成总次数；两个通道（GAS 公式 / 直伤）都必须同口径，否则同一条效果换条通道次数就变了。
        var attackCount = DamageScaling.ResolveAttackCount(sim, source, parameters);
        if (TryGetGameplayEffectId(parameters, "damageGameplayEffectId", out var gameplayEffectId) &&
            _registry.Store.TryGetGameplayEffect(gameplayEffectId, out _))
        {
            var setByCaller = new Dictionary<string, object>(parameters, StringComparer.Ordinal)
            {
                ["Amount"] = amount,
            };
            // 动态攻击系数（如"本回合每触发 1 个绿球 +100% 攻击，最多 +300%"）：算好后覆盖 GE 的静态 attackScale。
            DamageScaling.ApplyAttackScaleOverride(sim, parameters, setByCaller);
            // 解析后的总次数覆盖同名参数（ByChain / MinusDiscard 声明的是"来源"，不是次数本身）。
            DamageScaling.ApplyAttackCountOverride(sim, source, parameters, setByCaller);
            DamageScaling.ApplyDynamicDamageParams(sim, source, parameters, setByCaller);
            if (_gameplayEffectApplicator.TryApplyToTargets(sim, source, targets, gameplayEffectId, setByCaller, out var suppressFallback) ||
                suppressFallback)
            {
                return;
            }
        }

        // 直伤路径与 GAS 通道同口径（见 DamageScaling）：增伤 + 目标受伤增加同桶加算，连携单独乘算。
        var categories = DamageScaling.ResolveDamageCategories(sim, parameters);
        var settleCategory = categories.Contains(EDamageCategory.Counter) ? EDamageCategory.Counter : categories[0];
        var sourceAsc = CombatGasBridge.ResolveTargetAsc(sim, source);
        var sourceDealtScale = (sourceAsc?.GetCurrentValue(AttributeIds.DamageDealtScale) ?? 0f) +
            DamageScaling.ResolveCategoriesDealtBonus(sim, source, categories) +
            DamageScaling.ResolveExcessCostDamageBonus(sim, parameters);
        var chainMultiplier = DamageScaling.ChainMultiplier(sim.CurrentChainBonus);
        var cSkillScale = sim.IsInCSkillContext ? MathF.Max(0f, sim.CurrentCSkillPowerScale) : 1f;
        // 伤害维度：直伤通道自身不带维度声明，按所引用 GE 的声明取（元素 / 物理）。
        var damageType = ResolveDeclaredDamageType(gameplayEffectId);

        foreach (var target in targets)
        {
            if (!DamagePipeline.IsTargetDamageable(sim, target))
                continue;
            var takenScale = DamagePipeline.ResolveTakenScale(sim, target, damageType.Kind, categories);
            var dealt = amount *
                DamageScaling.CombineBonuses(sourceDealtScale, takenScale) *
                chainMultiplier *
                cSkillScale;

            // 逐次结算（每次都是一次独立的伤害事件；数额逐次相同）。
            for (var hit = 0; hit < attackCount; hit++)
            {
                if (!DamagePipeline.IsTargetDamageable(sim, target))
                    break;
                DamagePipeline.Settle(sim, source, target, dealt, effectId, damageType.Kind, damageType.Element, category: settleCategory);
            }
        }
    }
    /// <summary>
    /// 定值伤害通道（充能球 / 普通攻击等外部系统）：调用方已算好最终数额（含源侧全伤害增加与目标受伤倍率），
    /// 这里只走伤害规则管线与血量写入——不套 GAS 的 <c>Attack − Defense</c> 公式，也不乘连携。
    /// </summary>
    /// <returns>实际写入的总伤害（规则可能改数额或完全抵消；无写入返回 0）。</returns>
    public float ApplyFixedDamage(
        CombatSimulation sim,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        float amount,
        string? effectId = null,
        EDamageKind kind = EDamageKind.Physical,
        EElement element = EElement.None)
    {
        ArgumentNullException.ThrowIfNull(sim);
        ArgumentNullException.ThrowIfNull(targets);
        if (amount <= 0f)
            return 0f;

        using var scope = sim.EffectBudget.TryEnter();
        if (scope is null)
            return 0f;

        var total = 0f;
        foreach (var target in targets)
        {
            if (!DamagePipeline.IsTargetDamageable(sim, target))
                continue;
            total += DamagePipeline.Settle(sim, source, target, amount, effectId, kind, element).HealthLoss;
        }
        return total;
    }

    // 预览和实际结算共用同一套计数与封顶规则。
    internal static float AddHealBonuses(CombatSimulation sim, IReadOnlyDictionary<string, object> parameters, float amount)
    {
        amount += sim.CurrentCCount * ContentParameters.ReadFloat(parameters, "perCCount", 0f);
        amount += sim.DiscardedCountThisTurn * ContentParameters.ReadFloat(parameters, "perDiscarded", 0f);
        if (parameters.ContainsKey("perOrbTriggered"))
            amount += sim.CountOrbsTriggeredThisTurn(0) * ContentParameters.ReadFloat(parameters, "perOrbTriggered", 0f);
        if (BuffActionParams.TryGetString(parameters, "perEnemyBuffTag", out var enemyBuffTag))
        {
            var stackScale = ContentParameters.ReadFloat(parameters, "perEnemyBuffStackScale", 0f);
            if (stackScale != 0f)
            {
                long totalStacks = 0;
                foreach (var enemy in sim.EnemyTeam.Enemies)
                {
                    if (!enemy.IsAlive) continue;
                    foreach (var inst in enemy.Buffs.All)
                        if (!inst.IsDormant && inst.Def.EffectiveTags.Contains(enemyBuffTag, StringComparer.Ordinal))
                            totalStacks += inst.Stacks;
                }
                amount += totalStacks * stackScale;
            }
        }
        return amount;
    }

    internal static float ApplyHealCaps(CombatSimulation sim, IReadOnlyDictionary<string, object> parameters, float amount)
    {
        var cap = ContentParameters.ReadFloat(parameters, "cap", 0f);
        if (cap > 0f)
            amount = MathF.Min(amount, cap);
        var maxTeamMaxHpRatio = ContentParameters.ReadFloat(parameters, "maxTeamMaxHpRatio", 0f);
        if (maxTeamMaxHpRatio > 0f)
            amount = MathF.Min(amount, sim.PlayerTeam.MaxHp * maxTeamMaxHpRatio);
        return amount;
    }

    /// <summary>
    /// 规格 §1.3：治疗只回队伍共享账本。点名玩家槽位的治疗是软失败，
    /// 在应用任何 GameplayEffect 之前就被剔除，避免留下半截副作用。
    /// </summary>
    private void ApplyHeal(
        CombatSimulation sim,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object> parameters)
    {
        var amount = ContentParameters.ReadFloat(parameters, "amount", 0f);
        amount = AddHealBonuses(sim, parameters, amount);
        // 治疗吃源侧治疗强度（与伤害加 100% 源攻击同构），再吃连携加成；DamageDealtScale 不影响治疗。
        // healPowerScale（2026-09-25）：治疗强度占比，缺省 1（全额）；0 = 不吃回复量（「回复 12 + 0% 回复量」）。
        var healPowerScale = MathF.Max(0f,
            ContentParameters.ReadFloat(parameters, "healPowerScale", 1f) +
            sim.CurrentCCount * ContentParameters.ReadFloat(parameters, "perCCountHealPowerScale", 0f));
        var sourceAsc = CombatGasBridge.ResolveTargetAsc(sim, source);
        var sourceHealPower = sourceAsc?.GetCurrentValue(AttributeIds.HealPower) ?? 0f;
        amount = MathF.Max(0f, amount + sourceHealPower * healPowerScale);
        // [祝福]：实际打出的卡牌费用达到阈值时按 blessingMultiplier（缺省 2）放大治疗量。
        amount *= DamageScaling.ResolveBlessingHealMultiplier(sim, parameters);
        // 治疗输出增加（HealingDealtScale，2026-10-06）：与 DamageDealtScale 对伤害的关系同构，
        // 作用域 = 施疗者；「队伍获得绿属性的恢复的效果 +50%」用它表达。
        var healingDealtScale = sourceAsc?.GetCurrentValue(AttributeIds.HealingDealtScale) ?? 0f;
        amount *= MathF.Max(0f, 1f + healingDealtScale + sim.CurrentOrbHealingBonus);
        if (sim.CurrentChainBonus > 0f)
            amount *= 1f + sim.CurrentChainBonus;
        if (sim.IsInCSkillContext)
            amount *= MathF.Max(0f, sim.CurrentCSkillPowerScale);
        var crescendoPerLevel = ContentParameters.ReadFloat(parameters, "crescendoMultiplierPerLevel", 0f);
        if (crescendoPerLevel > 0f && sim.CrescendoLevel > 0)
            amount *= 1f + (sim.CrescendoLevel * crescendoPerLevel);
        var roundUp = parameters.TryGetValue("roundUp", out var roundVal) &&
                      roundVal is not null &&
                      bool.TryParse(roundVal.ToString(), out var roundFlag) && roundFlag;
        if (roundUp)
            amount = MathF.Ceiling(amount);
        amount = ApplyHealCaps(sim, parameters, amount);
        var resolvedTargets = BuffActionParams.HasTargetSelector(parameters)
            ? CombatTargetSelector.Resolve(sim, source, parameters)
            : targets;
        var healableTargets = RejectSlotHealTargets(sim, resolvedTargets);
        if (healableTargets.Count == 0)
            return;

        if (TryGetGameplayEffectId(parameters, "healGameplayEffectId", out var gameplayEffectId) &&
            _registry.Store.TryGetGameplayEffect(gameplayEffectId, out _))
        {
            var setByCaller = new Dictionary<string, object>(parameters, StringComparer.Ordinal)
            {
                ["Amount"] = amount,
            };
            if (_gameplayEffectApplicator.TryApplyToTargets(sim, source, healableTargets, gameplayEffectId, setByCaller, out var suppressFallback) ||
                suppressFallback)
            {
                return;
            }
        }

        foreach (var target in healableTargets)
        {
            if (SharedHpSettlement.IsPlayerTeamLedger(target))
            {
                var before = sim.PlayerTeam.SharedHpExact;
                sim.PlayerTeam.HealShared(amount);
                PresentationEmitter.EmitHeal(sim, source, target, sim.PlayerTeam.SharedHpExact - before);
                continue;
            }

            if (target.Side == ECombatSide.Enemy && target.Index >= 0 && target.Index < sim.EnemyTeam.Enemies.Count)
            {
                var enemy = sim.EnemyTeam.Enemies[target.Index];
                var healed = enemy.HealExact(amount);
                PresentationEmitter.EmitHeal(sim, source, target, healed);
                continue;
            }

            var targetAsc = CombatGasBridge.ResolveTargetAsc(sim, target);
            if (targetAsc is null)
                continue;

            var maxHealth = MathF.Max(0f, targetAsc.GetCurrentValue(AttributeIds.MaxHealth));
            var currentHealth = targetAsc.GetCurrentValue(AttributeIds.Health);
            var updatedHealth = Math.Clamp(currentHealth + amount, 0f, maxHealth);
            var healDelta = updatedHealth - currentHealth;
            targetAsc.SetBaseValue(AttributeIds.Health, targetAsc.GetBaseValue(AttributeIds.Health) + healDelta);
            targetAsc.Attributes.SetCurrentValue(AttributeIds.Health, updatedHealth);
            PresentationEmitter.EmitHeal(sim, source, target, MathF.Max(0f, healDelta));
        }
    }

    private static List<CombatTargetRef> RejectSlotHealTargets(
        CombatSimulation sim,
        IReadOnlyList<CombatTargetRef> targets)
    {
        var healable = new List<CombatTargetRef>(targets.Count);
        foreach (var target in targets)
        {
            if (SharedHpSettlement.IsPlayerSlot(target))
            {
                sim.PlayerTeam.CountRejectedSlotHeal();
                continue;
            }

            if (target.Side == ECombatSide.Enemy && target.Index >= 0 && target.Index < sim.EnemyTeam.Enemies.Count)
            {
                var enemy = sim.EnemyTeam.Enemies[target.Index];
                if (!enemy.IsAlive || enemy.IsAwaitingLifeBar)
                    continue;
            }

            healable.Add(target);
        }

        return healable;
    }

    private static bool TryGetGameplayEffectId(
        IReadOnlyDictionary<string, object> parameters,
        string preferredKey,
        out string gameplayEffectId)
    {
        if (TryGetString(parameters, preferredKey, out gameplayEffectId))
            return true;
        return TryGetString(parameters, "gameplayEffectId", out gameplayEffectId);
    }

    /// <summary>
    /// 直伤通道的伤害维度：直伤本身不带维度声明，
    /// 按所引用 GE 的第一条 <c>Damage</c> 执行取；无 GE / 无伤害执行时按物理
    /// （与 <c>DamagePipeline.Settle</c> 的缺省一致，也即历史行为）。
    /// </summary>
    /// <remarks>
    /// GE 通道的维度由 <c>DamageExecution</c> 自己解析（那条路径不会走到这里）；
    /// 这里只服务"GE 缺失 / 未能应用时回落到直伤"的兜底，保留 GE 声明的伤害维度。
    /// </remarks>
    private DamageTypeSpec ResolveDeclaredDamageType(string? gameplayEffectId)
    {
        if (string.IsNullOrWhiteSpace(gameplayEffectId) ||
            !_registry.Store.TryGetGameplayEffect(gameplayEffectId, out var definition))
        {
            return DamageTypeSpec.Default;
        }

        foreach (var execution in definition.Executions)
        {
            if (string.Equals(execution.Kind, DamageExecution.DamageKind, StringComparison.OrdinalIgnoreCase))
                return DamageTypeParser.Parse(execution.DamageType, execution.Element);
        }

        return DamageTypeSpec.Default;
    }

    private static bool TryGetString(IReadOnlyDictionary<string, object> values, string key, out string result)
    {
        result = string.Empty;
        if (!values.TryGetValue(key, out var value) || value is null)
            return false;

        result = value.ToString() ?? string.Empty;
        return !string.IsNullOrWhiteSpace(result);
    }

}