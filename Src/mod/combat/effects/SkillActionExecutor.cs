using System.Globalization;
using System.Text.Json;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Domain.Gas.Executions;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Gas;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Orbs;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;

namespace KemoCard.Mod.Combat.Effects;

public sealed class SkillActionExecutor
{
    /// <summary>
    /// 链式引用最大展开深度。内容准入已拒绝环，这里是兜底手写/热更内容绕过校验的情形，
    /// 避免无限递归把进程打成 StackOverflow（.NET 下不可捕获）。
    /// </summary>
    private const int MaxChainDepth = 32;

    private readonly GameDefinitionRegistry _registry;
    private readonly GameplayEffectApplicator _gameplayEffectApplicator;
    private readonly Action<EffectRefDto, CombatSimulation, CombatTargetRef, IReadOnlyList<CombatTargetRef>, IReadOnlyDictionary<string, object>?, int> _executeLegacyEffectRef;
    private static readonly EMarbleLaserDirection[] LaserDirections = Enum.GetValues<EMarbleLaserDirection>();

    public SkillActionExecutor(
        GameDefinitionRegistry registry,
        GameplayEffectApplicator gameplayEffectApplicator,
        Action<EffectRefDto, CombatSimulation, CombatTargetRef, IReadOnlyList<CombatTargetRef>, int> executeLegacyEffectRef)
        : this(
            registry,
            gameplayEffectApplicator,
            (effectRef, simulation, source, targets, _, depth) =>
                executeLegacyEffectRef(effectRef, simulation, source, targets, depth))
    {
    }

    public SkillActionExecutor(
        GameDefinitionRegistry registry,
        GameplayEffectApplicator gameplayEffectApplicator,
        Action<EffectRefDto, CombatSimulation, CombatTargetRef, IReadOnlyList<CombatTargetRef>, IReadOnlyDictionary<string, object>?, int> executeLegacyEffectRef)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(gameplayEffectApplicator);
        ArgumentNullException.ThrowIfNull(executeLegacyEffectRef);
        _registry = registry;
        _gameplayEffectApplicator = gameplayEffectApplicator;
        _executeLegacyEffectRef = executeLegacyEffectRef;
    }

    public void ExecuteSkillActionRef(
        SkillActionRefDto actionRef,
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object>? payloadOverrides = null)
    {
        ExecuteSkillActionRefCore(actionRef, simulation, source, targets, depth: 0, payloadOverrides);
    }

    private void ExecuteSkillActionRefCore(
        SkillActionRefDto actionRef,
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        int depth,
        IReadOnlyDictionary<string, object>? payloadOverrides = null)
    {
        ArgumentNullException.ThrowIfNull(actionRef);
        ArgumentNullException.ThrowIfNull(simulation);
        ArgumentNullException.ThrowIfNull(targets);

        // 防御性上限：内容准入（ContentDefinitionValidator.ValidateReferenceCycles）已拒绝环，
        // 这里兜底手写/热更内容绕过校验的情形，避免 StackOverflow 直接杀掉进程。
        if (depth > MaxChainDepth)
            return;

        if (!_registry.Store.TryGetSkillAction(actionRef.ActionId, out var action))
            return;

        var mergedParams = ContentParameters.Merge(action.Params, actionRef.Params, payloadOverrides);
        ExecuteAction(action, mergedParams, simulation, source, targets, depth, discardReference: actionRef, payloadOverrides: payloadOverrides);
    }

    public void ExecuteLegacyAction(
        EEffectKind kind,
        EffectDto effect,
        EffectRefDto effectRef,
        IReadOnlyDictionary<string, object> mergedParams,
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        int depth,
        IReadOnlyDictionary<string, object>? payloadOverrides = null)
    {
        var legacyAction = new SkillActionDto
        {
            Id = effect.Id,
            Kind = kind switch
            {
                EEffectKind.Draw => ESkillActionKind.Draw,
                EEffectKind.Discard => ESkillActionKind.Discard,
                EEffectKind.GainResource => ESkillActionKind.GainResource,
                EEffectKind.ExecuteScript => ESkillActionKind.ExecuteScript,
                EEffectKind.ChainEffects => ESkillActionKind.ChainActions,
                EEffectKind.AttachSlotBuff => ESkillActionKind.AttachSlotBuff,
                EEffectKind.SetActionCount => ESkillActionKind.SetActionCount,
                EEffectKind.SetDomain => ESkillActionKind.SetDomain,
                EEffectKind.DiscardSlot => ESkillActionKind.DiscardSlot,
                EEffectKind.ModifyDrawCount => ESkillActionKind.ModifyDrawCount,
                EEffectKind.GainShield => ESkillActionKind.GainShield,
                EEffectKind.ModifyDrawCountByDiscard => ESkillActionKind.ModifyDrawCountByDiscard,
                EEffectKind.DispelDebuffs => ESkillActionKind.DispelDebuffs,
                EEffectKind.Destruction => ESkillActionKind.Destruction,
                EEffectKind.FireLaser => ESkillActionKind.FireLaser,
                EEffectKind.EnqueueMarbleBall => ESkillActionKind.EnqueueMarbleBall,
                EEffectKind.ModifyMarbleBoard => ESkillActionKind.ModifyMarbleBoard,
                EEffectKind.ModifyCardCost => ESkillActionKind.ModifyCardCost,
                EEffectKind.ModifyCrescendo => ESkillActionKind.ModifyCrescendo,
                EEffectKind.DetonateBuff => ESkillActionKind.DetonateBuff,
                EEffectKind.Sacrifice => ESkillActionKind.Sacrifice,
                EEffectKind.DevourLife => ESkillActionKind.DevourLife,
                EEffectKind.ConsumeBuffStacks => ESkillActionKind.ConsumeBuffStacks,
                EEffectKind.QueueTurnStartDiscard => ESkillActionKind.QueueTurnStartDiscard,
                EEffectKind.RepeatLastCard => ESkillActionKind.RepeatLastCard,
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
            },
            ScriptPath = effect.ScriptPath,
            ScriptEntry = effect.ScriptEntry,
        };

        if (kind == EEffectKind.ChainEffects)
        {
            foreach (var child in effect.EffectRefs)
                _executeLegacyEffectRef(child, simulation, source, targets, payloadOverrides, depth + 1);
            return;
        }

        ExecuteAction(legacyAction, mergedParams, simulation, source, targets, depth, EContentCategory.Effect, discardReference: effectRef, consumeBudget: false, payloadOverrides: payloadOverrides);
    }

    private void ExecuteAction(
        SkillActionDto action,
        IReadOnlyDictionary<string, object> mergedParams,
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        int depth,
        EContentCategory originCategory = EContentCategory.SkillAction,
        string? inheritedOwner = null,
        object? discardReference = null,
        bool consumeBudget = true,
        IReadOnlyDictionary<string, object>? payloadOverrides = null)
    {
        using var scope = consumeBudget ? simulation.EffectBudget.TryEnter() : null;
        if (consumeBudget && scope is null)
            return;
        if (simulation.Phase == ECombatPhase.Marble)
        {
            if (action.Kind == ESkillActionKind.DiscardAndRecord)
            {
                simulation.SetLastDiscardCount(0);
                return;
            }
            if (action.Kind is ESkillActionKind.Draw or ESkillActionKind.Discard or ESkillActionKind.DrawByDiscard
                or ESkillActionKind.FillHand or ESkillActionKind.ModifyDrawCount or ESkillActionKind.ModifyDrawCountByDiscard ||
                action.Kind == ESkillActionKind.GainResource && ReadResourceName(mergedParams) == "energy")
                return;
        }
        switch (action.Kind)
        {
            case ESkillActionKind.SummonEnemy:
                if (BuffActionParams.TryGetString(mergedParams, "enemyId", out var summonEnemyId))
                    simulation.EnemySummons.Summon(source, summonEnemyId,
                        ContentParameters.ReadInt(mergedParams, "count", 1),
                        ContentParameters.ReadInt(mergedParams, "maxAlive", 1),
                        ContentParameters.ReadInt(mergedParams, "maxSummons", 0),
                        mergedParams.TryGetValue("trackLifeBarSummons", out var trackSummonsValue) &&
                        bool.TryParse(trackSummonsValue?.ToString(), out var trackSummonsEnabled) && trackSummonsEnabled);
                break;
            case ESkillActionKind.Draw:
                ApplyDraw(simulation, source, targets, mergedParams);
                break;
            case ESkillActionKind.Discard:
                {
                    // 实际弃置张数只有 DiscardAndRecord 需要；同时记录本回合弃牌计数供被动/C技读取。
                    var discarded = ApplyDiscard(simulation, source, targets, ContentParameters.ReadInt(mergedParams, "count", 1), mergedParams, discardReference);
                    if (discarded > 0)
                        simulation.RecordDiscardedCards(Math.Max(0, source.Index), discarded);
                    simulation.FlushLeapPlays();
                    break;
                }
            case ESkillActionKind.DiscardAndRecord:
                {
                    var discarded = ApplyDiscard(simulation, source, targets, ContentParameters.ReadInt(mergedParams, "count", 1), mergedParams, discardReference);
                    simulation.SetLastDiscardCount(discarded);
                    if (discarded > 0)
                        simulation.RecordDiscardedCards(Math.Max(0, source.Index), discarded);
                    simulation.FlushLeapPlays();
                    break;
                }
            case ESkillActionKind.GainResource:
                ApplyGainResource(simulation, source, targets, mergedParams);
                break;
            case ESkillActionKind.ModifyDrawCount:
                ApplyModifyDrawCount(simulation, source, targets, mergedParams, ContentParameters.ReadInt(mergedParams, "amount", 0));
                break;
            case ESkillActionKind.ModifyDrawCountByDiscard:
                ApplyModifyDrawCountByDiscard(simulation, source, targets, mergedParams);
                break;
            case ESkillActionKind.DrawByDiscard:
                ApplyDrawByDiscard(simulation, source, targets, mergedParams);
                break;
            case ESkillActionKind.FillHand:
                ApplyFillHand(simulation, source, targets, mergedParams);
                break;
            case ESkillActionKind.GainShield:
                ApplyGainShield(simulation, source, targets, mergedParams, ContentParameters.ReadInt(mergedParams, "amount", 0));
                break;
            case ESkillActionKind.ExecuteScript:
                ApplyExecuteScript(action, mergedParams, simulation, source, targets, depth, originCategory, inheritedOwner);
                break;
            case ESkillActionKind.ChainActions:
                // 链式容器自身的参数只作用于本节点，不向子动作下传；技能级 payloadOverrides 继续透传。
                foreach (var child in action.ActionRefs)
                    ExecuteSkillActionRefCore(child, simulation, source, targets, depth + 1, payloadOverrides);
                break;
            case ESkillActionKind.ApplyGameplayEffect:
                ApplyGameplayEffect(simulation, source, targets, mergedParams);
                break;
            case ESkillActionKind.RemoveGameplayEffect:
                RemoveGameplayEffect(simulation, targets, mergedParams);
                break;
            case ESkillActionKind.ApplyBuff:
                ApplyBuff(simulation, source, targets, mergedParams);
                break;
            case ESkillActionKind.RemoveBuff:
                RemoveBuff(simulation, targets, mergedParams);
                break;
            case ESkillActionKind.DispelDebuffs:
                var cleanseTargets = BuffActionParams.HasTargetSelector(mergedParams)
                    ? CombatTargetSelector.Resolve(simulation, source, mergedParams) : targets;
                foreach (var target in cleanseTargets.Distinct())
                    simulation.Buffs.DispelDebuffs(simulation, target);
                break;
            case ESkillActionKind.AttachSlotBuff:
            case ESkillActionKind.DiscardSlot:
                // 固定手牌槽效果已停用。引用它们的旧技能仍按原时机施放。
                break;
            case ESkillActionKind.GainOrb:
                GainOrb(simulation, source, mergedParams);
                break;
            case ESkillActionKind.SetActionCount:
                SetActionCount(simulation, source, targets, mergedParams);
                break;
            case ESkillActionKind.SetDomain:
                SetDomain(simulation, source, mergedParams);
                break;
            case ESkillActionKind.Destruction:
                ExecuteDestruction(simulation, source, mergedParams);
                break;
            case ESkillActionKind.FireLaser:
                ExecuteFireLaser(simulation, source, mergedParams,
                    allowSpawn: simulation.Phase == ECombatPhase.Marble);
                break;
            case ESkillActionKind.EnqueueMarbleBall:
                ExecuteEnqueueMarbleBall(simulation, mergedParams);
                break;
            case ESkillActionKind.ModifyMarbleBoard:
                ExecuteModifyMarbleBoard(simulation, source, mergedParams);
                break;
            case ESkillActionKind.ModifyCardCost:
                ExecuteModifyCardCost(simulation, source, targets, mergedParams);
                break;
            case ESkillActionKind.ModifyCrescendo:
                ExecuteModifyCrescendo(simulation, mergedParams);
                break;
            case ESkillActionKind.DetonateBuff:
                ExecuteDetonateBuff(simulation, source, targets, mergedParams);
                break;
            case ESkillActionKind.Sacrifice:
                ExecuteSacrifice(simulation, source, mergedParams, action.Id);
                break;
            case ESkillActionKind.DevourLife:
                ExecuteDevourLife(simulation, source, mergedParams, action.Id);
                break;
            case ESkillActionKind.ConsumeBuffStacks:
                ExecuteConsumeBuffStacks(simulation, source, targets, mergedParams);
                break;
            case ESkillActionKind.QueueTurnStartDiscard:
                ExecuteQueueTurnStartDiscard(simulation, source, mergedParams);
                break;
            case ESkillActionKind.RepeatLastCard:
                CombatStateMachine.ResolveRepeatedCard(simulation);
                break;
        }
    }

    private static void ExecuteConsumeBuffStacks(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object> parameters)
    {
        if (!BuffActionParams.TryGetBuffId(parameters, out var buffId))
            return;

        var stacks = Math.Max(1, ContentParameters.ReadInt(parameters, "stacks", 1));
        var resolvedTargets = BuffActionParams.HasTargetSelector(parameters)
            ? CombatTargetSelector.Resolve(simulation, source, parameters)
            : targets;
        foreach (var target in resolvedTargets)
            simulation.Buffs.ConsumeStacks(simulation, target, buffId, stacks);
    }

    private static void ExecuteQueueTurnStartDiscard(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyDictionary<string, object> parameters)
    {
        var minCount = Math.Max(0, ContentParameters.ReadInt(parameters, "minCount", 0));
        var maxCount = Math.Max(minCount, ContentParameters.ReadInt(parameters, "maxCount", 99));
        var drawMultiplier = Math.Max(1, ContentParameters.ReadInt(parameters, "drawMultiplier", 2));
        simulation.QueueTurnStartDiscard(source.Index, minCount, maxCount, drawMultiplier);
    }

    private static void SetActionCount(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object> parameters)
    {
        var cooldownTurns = ContentParameters.ReadInt(parameters, "cooldownTurns", 0);
        var onlyMarked = parameters.TryGetValue("onlyMarkedEnemies", out var mVal) &&
                         bool.TryParse(mVal?.ToString(), out var markedFlag) && markedFlag;

        // 目标解析优先用 hookTargets / targetFilter（"随机敌方单体"这类钩子载荷），
        // 与伤害、挂 buff 同口径；没配选择器时用调用方给的 targets。
        var resolved = BuffActionParams.HasTargetSelector(parameters)
            ? CombatTargetSelector.Resolve(simulation, source, parameters)
            : targets;

        foreach (var target in resolved)
        {
            if (target.Side != ECombatSide.Enemy ||
                target.Index < 0 ||
                target.Index >= simulation.EnemyTeam.Enemies.Count)
            {
                continue;
            }

            if (onlyMarked && !CombatTargetQueries.IsMarkedEnemy(simulation, target))
                continue;

            if (!simulation.CanApplyActionDelay(target.Index, cooldownTurns))
                continue;

            var delayCount = ContentParameters.ReadInt(parameters, "count", 2);
            var delta = ContentParameters.ReadInt(parameters, "delta", 0);
            var enemy = simulation.EnemyTeam.Enemies[target.Index];
            enemy.ApplyActionDelay(delta > 0 ? Math.Max(1, enemy.ActionCount + delta) : delayCount);
            simulation.RecordActionDelayApplied(target.Index);
            simulation.Buffs.FireDebuffAppliedToEnemy(simulation, target);
        }
    }

    /// <summary>
    /// 展开队伍领域：<c>params.gameplayEffectId</c> 必填、<c>params.turns</c> 可选（&gt; 0 = 持续回合数，
    /// 到期由 <see cref="TeamDomainManager"/> 在回合结束自动收起）。按来源阵营路由玩家/敌方领域，旧领域被顶替。
    /// </summary>
    private static void SetDomain(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyDictionary<string, object> parameters)
    {
        if (!BuffActionParams.TryGetString(parameters, "gameplayEffectId", out var gameplayEffectId))
            return;

        // gameplayEffectId / turns 是控制键（不是 SetByCaller 取值），不进领域实例参数。
        var instanceParams = parameters
            .Where(pair => pair.Key is not ("gameplayEffectId" or "turns"))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        int? turns = null;
        if (parameters.ContainsKey("turns"))
        {
            var parsedTurns = ContentParameters.ReadInt(parameters, "turns", 0);
            if (parsedTurns <= 0)
                return;
            turns = parsedTurns;
        }
        var resolvedParams = instanceParams.Count > 0 ? instanceParams : null;

        if (source.Side == ECombatSide.Enemy)
            simulation.DomainManager.TrySetEnemyDomain(gameplayEffectId, resolvedParams, turns);
        else
            simulation.DomainManager.TrySetPlayerDomain(gameplayEffectId, resolvedParams, turns);
    }

    /// <summary>
    /// 弃置来源角色指定手牌槽的牌（<c>params.slotIndex</c>，0 起）：只弃未标记的牌，
    /// 已入队/已确认的牌不动（规格 §2.2"其它通道"不得借钩子回滚确认态）。
    /// </summary>
    private void ApplyExecuteScript(
        SkillActionDto action,
        IReadOnlyDictionary<string, object> mergedParams,
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        int depth,
        EContentCategory originCategory,
        string? inheritedOwner)
    {
        if (string.IsNullOrWhiteSpace(action.ScriptPath))
            return;

        var context = BuildScriptContext(mergedParams, simulation, source);
        var entry = string.IsNullOrWhiteSpace(action.ScriptEntry) ? "execute" : action.ScriptEntry;
        var owner = inheritedOwner ?? (_registry.TryGetOwnerModId(originCategory, action.Id, out var ownerModId)
            ? ownerModId : simulation.ModId);
        if (!simulation.ScriptHost.TryExecute(
                owner,
                action.ScriptPath,
                entry,
                context,
                out var proposedEffects))
        {
            return;
        }

        ExecuteProposedEffects(proposedEffects, simulation, source, targets, depth + 1, owner);
    }

    private void ExecuteProposedEffects(
        IReadOnlyList<Dictionary<string, object>> proposedEffects,
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        int depth,
        string owner)
    {
        foreach (var proposed in proposedEffects)
        {
            if (TryGetString(proposed, "effectId", out var effectId))
            {
                _executeLegacyEffectRef(
                    new EffectRefDto
                    {
                        EffectId = effectId,
                        Params = ExtractParamsDictionary(proposed),
                    },
                    simulation,
                    source,
                    targets,
                    null,
                    depth);
                continue;
            }

            if (TryGetString(proposed, "actionId", out var actionId))
            {
                ExecuteSkillActionRefCore(
                    new SkillActionRefDto
                    {
                        ActionId = actionId,
                        Params = ExtractParamsDictionary(proposed),
                    },
                    simulation,
                    source,
                    targets,
                    depth);
                continue;
            }

            if (!TryGetString(proposed, "kind", out var kindText) ||
                !Enum.TryParse<ESkillActionKind>(kindText, ignoreCase: true, out var kind))
            {
                continue;
            }

            var inlineParams = ExtractParamsDictionary(proposed) ?? new Dictionary<string, object>(StringComparer.Ordinal);
            var inlineAction = new SkillActionDto
            {
                Id = kindText,
                Kind = kind,
                Params = inlineParams,
                ScriptPath = TryGetString(proposed, "scriptPath", out var scriptPath) ? scriptPath : null,
                ScriptEntry = TryGetString(proposed, "scriptEntry", out var scriptEntry) ? scriptEntry : null,
            };
            ExecuteAction(inlineAction, inlineParams, simulation, source, targets, depth, inheritedOwner: owner);
        }
    }

    private void ApplyGameplayEffect(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object> parameters)
    {
        if (!TryGetString(parameters, "gameplayEffectId", out var gameplayEffectId))
            return;

        // 动态攻击系数（"本回合每触发 1 个绿球 +100% 攻击"）在两条通道上必须同口径，
        // 因此把覆盖值并进 SetByCaller 后再交给应用器；攻击次数（AttackCount / AttackCountByChain /
        // AttackCountMinusDiscard）同理——它声明的是"打几次"，由 DamageExecution 逐次结算。
        var setByCaller = new Dictionary<string, object>(parameters, StringComparer.Ordinal);
        DamageScaling.ApplyAttackScaleOverride(simulation, parameters, setByCaller);
        DamageScaling.ApplyAttackCountOverride(simulation, source, parameters, setByCaller);
        DamageScaling.ApplyDynamicDamageParams(simulation, source, parameters, setByCaller);

        var resolvedTargets = BuffActionParams.HasTargetSelector(parameters)
            ? CombatTargetSelector.Resolve(simulation, source, parameters)
            : targets;
        if (resolvedTargets.Count == 0)
            return;

        _gameplayEffectApplicator.ApplyToTargets(simulation, source, resolvedTargets, gameplayEffectId, setByCaller);
    }

    private void RemoveGameplayEffect(
        CombatSimulation simulation,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object> parameters)
    {
        if (!TryGetString(parameters, "gameplayEffectId", out var gameplayEffectId))
            return;

        _gameplayEffectApplicator.RemoveFromTargets(simulation, targets, gameplayEffectId);
    }

    /// <summary>
    /// 对每个目标挂 buff：params.buffId 必填，其余参数进入实例参数。
    /// 带 <c>hookTargets</c> / <c>targetFilter</c> 时按目标选择器重解析（"伤害敌方全体 + 增益自身"这类卡用）。
    /// </summary>
    private static void ApplyBuff(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object> parameters) =>
        ApplyBuffAction(simulation, source, targets, parameters);

    internal static void ApplyBuffAction(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object> parameters)
    {
        if (!BuffActionParams.TryGetBuffId(parameters, out var buffId))
            return;

        var resolvedTargets = BuffActionParams.HasTargetSelector(parameters)
            ? CombatTargetSelector.Resolve(simulation, source, parameters)
            : targets;
        // AllAllies Buff 由 BuffRuntime.Apply 展开到全员；多目标载荷只触发一次展开，避免 N×N 重复投放。
        var allAllies = simulation.Definitions.Store.TryGetBuff(buffId, out var buffDef) &&
            buffDef.ApplyScope == EBuffApplyScope.AllAllies;
        var allAlliesApplied = false;
        var instanceParams = BuffActionParams.BuildScaledInstanceParams(simulation, source, parameters,
            "buffId", "stacks", "stackMultiplier", "stackScalePercent", "requiredEnemyTag", "perCCountDivisor", "perMarbleCountStep",
            "pegColor", "perPegColorStep", "stacksPerStep",
            "perBatchOrbElement", "perBatchOrbTypeId", "perBatchOrbStacks",
            "minStacks", "maxStacks", "setByCallerPerCCount", "costThreshold", "perExcessCostStacks");
        if (parameters.TryGetValue("skipIfAmountZero", out var skipRaw) && skipRaw is not null &&
            bool.TryParse(skipRaw.ToString(), out var skipFlag) && skipFlag &&
            (instanceParams is null || !instanceParams.TryGetValue("amount", out var amtObj) ||
             !ContentParameters.TryFloat(amtObj, out var amtVal) || amtVal <= 0f))
        {
            return;
        }
        var divisor = ContentParameters.ReadInt(parameters, "perCCountDivisor", 0);
        var marbleStep = ContentParameters.ReadInt(parameters, "perMarbleCountStep", 0);
        var pegColorStep = ContentParameters.ReadInt(parameters, "perPegColorStep", 0);
        var perBatchOrbStacks = ContentParameters.ReadInt(parameters, "perBatchOrbStacks", 0);
        var stacksPerStep = Math.Max(1, ContentParameters.ReadInt(parameters, "stacksPerStep", 1));
        var minStacks = ContentParameters.ReadInt(parameters, "minStacks", 1);
        var maxStacks = ContentParameters.ReadInt(parameters, "maxStacks", 1000);
        if (parameters.ContainsKey("setByCallerPerCCount"))
        {
            var dict = instanceParams is not null
                ? new Dictionary<string, object>(instanceParams, StringComparer.Ordinal)
                : new Dictionary<string, object>(StringComparer.Ordinal);
            var perC = ContentParameters.ReadFloat(parameters, "setByCallerPerCCount", 0f);
            var rawVal = ContentParameters.ReadFloat(parameters, "Amount", 0f) + simulation.CurrentCCount * perC;
            if (parameters.TryGetValue("setByCallerFloor", out var flObj) &&
                bool.TryParse(flObj?.ToString(), out var fl) && fl)
            {
                rawVal = MathF.Floor(rawVal);
            }
            dict["Amount"] = rawVal;
            instanceParams = dict;
        }
        foreach (var target in resolvedTargets)
        {
            // 多段 / AoE 前置伤害可能已击杀目标：阵亡敌人不再吃后续 Buff。
            if (target.Side == ECombatSide.Enemy && target.Index >= 0 &&
                target.Index < simulation.EnemyTeam.Enemies.Count &&
                !simulation.EnemyTeam.Enemies[target.Index].IsAlive)
            {
                continue;
            }
            if (BuffActionParams.TryGetString(parameters, "requiredEnemyTag", out var tag) &&
                (target.Side != ECombatSide.Enemy || target.Index < 0 || target.Index >= simulation.EnemyTeam.Enemies.Count ||
                 !simulation.Definitions.Store.TryGetEnemy(simulation.EnemyTeam.Enemies[target.Index].DefinitionId, out var definition) ||
                 !definition.Tags.Contains(tag)))
                continue;
            var count = Math.Clamp(ContentParameters.ReadInt(parameters, "stacks", 1), 1, 1000);
            if (divisor > 0)
            {
                count = Math.Clamp((simulation.CurrentCCount / divisor) * stacksPerStep, Math.Max(0, minStacks), Math.Min(1000, maxStacks));
                if (count <= 0)
                    continue;
            }
            else if (marbleStep > 0)
            {
                count = Math.Clamp(((int)simulation.Marble.Count / marbleStep) * stacksPerStep, Math.Max(0, minStacks), Math.Min(1000, maxStacks));
                if (count <= 0)
                    continue;
            }
            else if (pegColorStep > 0)
            {
                var pegColor = ParseEnumParam(parameters, "pegColor", MarbleColor.None);
                count = Math.Clamp((simulation.Marble.CountPegsByColor(pegColor) / pegColorStep) * stacksPerStep, Math.Max(0, minStacks), Math.Min(1000, maxStacks));
                if (count <= 0)
                    continue;
            }
            else if (perBatchOrbStacks > 0)
            {
                var orbElementMask = BuffActionParams.TryGetString(parameters, "perBatchOrbElement", out var orbElemText) &&
                                     Enum.TryParse<EElement>(orbElemText.Trim(), ignoreCase: true, out var parsedElem)
                    ? (int)parsedElem
                    : 0;
                var batchOrbId = BuffActionParams.TryGetString(parameters, "perBatchOrbTypeId", out var tmpOrbId)
                    ? tmpOrbId
                    : null;
                var matchedOrbs = simulation.CountOrbBatchMatches(orbElementMask, batchOrbId);
                var effectiveMin = parameters.ContainsKey("minStacks") ? Math.Max(0, minStacks) : 0;
                count = Math.Clamp(matchedOrbs * perBatchOrbStacks, effectiveMin, Math.Min(1000, maxStacks));
                if (count <= 0)
                    continue;
            }
            var perExcessCostStacks = ContentParameters.ReadInt(parameters, "perExcessCostStacks", 0);
            if (perExcessCostStacks > 0)
            {
                var costThreshold = ContentParameters.ReadInt(parameters, "costThreshold", 0);
                if (simulation.CurrentCardPaidCost >= costThreshold)
                {
                    var excess = Math.Max(0, simulation.CurrentCardPaidCost - costThreshold);
                    count = Math.Clamp(count + excess * perExcessCostStacks, 1, 1000);
                }
            }
            if (parameters.ContainsKey("stackMultiplier"))
            {
                var current = target.Side == ECombatSide.Enemy && target.Index >= 0 && target.Index < simulation.EnemyTeam.Enemies.Count
                    ? simulation.EnemyTeam.Enemies[target.Index].Buffs.Find(buffId)?.Stacks ?? 0
                    : target.Side == ECombatSide.Player && target.Index >= 0 && target.Index < simulation.PlayerTeam.Characters.Count
                        ? simulation.PlayerTeam.Characters[target.Index].Buffs.Find(buffId)?.Stacks ?? 0 : 0;
                count = (int)Math.Min(100, (long)current * (Math.Clamp(ContentParameters.ReadInt(parameters, "stackMultiplier", 1), 1, 100) - 1));
            }
            if (parameters.ContainsKey("stackScalePercent"))
            {
                var current = target.Side == ECombatSide.Enemy && target.Index >= 0 && target.Index < simulation.EnemyTeam.Enemies.Count
                    ? simulation.EnemyTeam.Enemies[target.Index].Buffs.Find(buffId)?.Stacks ?? 0
                    : target.Side == ECombatSide.Player && target.Index >= 0 && target.Index < simulation.PlayerTeam.Characters.Count
                        ? simulation.PlayerTeam.Characters[target.Index].Buffs.Find(buffId)?.Stacks ?? 0 : 0;
                var scale = MathF.Max(0f, ContentParameters.ReadFloat(parameters, "stackScalePercent", 0f));
                count = current > 0 ? Math.Min(1000, (int)MathF.Floor(current * scale)) : 0;
                if (count <= 0)
                    continue;
            }
            if (count > 0 && buffDef is not null && buffDef.EffectiveTags.Contains(CombatConstants.PoisonTag, StringComparer.Ordinal))
            {
                var srcAsc = CombatGasBridge.ResolveSourceAsc(simulation, source);
                var bonusStacks = srcAsc?.GetCurrentValue(AttributeIds.PoisonApplyBonusStacks) ?? 0f;
                if (float.IsFinite(bonusStacks) && bonusStacks > 0f)
                    count = Math.Min(1000, count + (int)MathF.Floor(bonusStacks));
            }
            if (allAllies && target.Side == ECombatSide.Player)
            {
                if (allAlliesApplied)
                    continue;
                if (count <= 0)
                    continue;
                allAlliesApplied = true;
            }
            for (var stack = 0; stack < count; stack++)
                simulation.Buffs.Apply(simulation, target, buffId, instanceParams, source);
        }
    }

    /// <summary>授予充能球：支持固定 orbTypeId、fillToCap、perCCountDivisor、perMarbleCountStep、randomElement。</summary>
    internal static void GainOrbAction(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyDictionary<string, object> parameters)
    {
        if (!BuffActionParams.TryGetString(parameters, "orbTypeId", out var orbTypeId))
            return;

        var count = ContentParameters.ReadInt(parameters, "count", 1);
        var minCount = ContentParameters.ReadInt(parameters, "minCount", 0);
        var maxCount = ContentParameters.ReadInt(parameters, "maxCount", 99);
        var divisor = ContentParameters.ReadInt(parameters, "perCCountDivisor", 0);
        if (divisor > 0)
        {
            count = parameters.ContainsKey("baseCount")
                ? Math.Clamp(ContentParameters.ReadInt(parameters, "baseCount", 0) + simulation.CurrentCCount / divisor, minCount, maxCount)
                : Math.Clamp(simulation.CurrentCCount / divisor, minCount, maxCount);
        }
        var marbleStep = ContentParameters.ReadInt(parameters, "perMarbleCountStep", 0);
        if (marbleStep > 0)
            count = Math.Clamp((int)simulation.Marble.Count / marbleStep, 0, maxCount);

        var fillToCap = parameters.TryGetValue("fillToCap", out var fillVal) &&
                        bool.TryParse(fillVal?.ToString(), out var fillFlag) && fillFlag;
        var randomElement = parameters.TryGetValue("randomElement", out var randVal) &&
                            bool.TryParse(randVal?.ToString(), out var randFlag) && randFlag;
        bool? eternalOverride = parameters.TryGetValue("eternal", out var etVal) &&
                                bool.TryParse(etVal?.ToString(), out var etFlag)
            ? etFlag
            : null;
        var producer = BuffActionParams.ResolveProducerIndex(source);

        if (fillToCap)
        {
            // 以实际队列容量为准补满：逐个授予以应对授予途中钩子加球触发的满球爆发；
            // 一旦本批补球触发清空（队列未按预期增长）即结束，避免爆发后继续补充。
            var queue = simulation.Orbs.Queue;
            var remaining = Math.Max(0, queue.MaxCapacity - queue.Count);
            for (var i = 0; i < remaining; i++)
            {
                var before = queue.Count;
                var picked = randomElement
                    ? BuiltinOrbTypes.ElementOrbs[simulation.OrbRng.NextInt(0, BuiltinOrbTypes.ElementOrbs.Count)].OrbTypeId
                    : orbTypeId;
                if (!simulation.Orbs.Grant(simulation, picked, producer, 1, eternalOverride))
                    break;
                if (queue.Count < before + 1)
                    break;
            }
            return;
        }

        if (count <= 0)
            return;

        if (!randomElement)
        {
            simulation.Orbs.Grant(simulation, orbTypeId, producer, count, eternalOverride);
            return;
        }

        for (var i = 0; i < count; i++)
        {
            var picked = BuiltinOrbTypes.ElementOrbs[simulation.OrbRng.NextInt(0, BuiltinOrbTypes.ElementOrbs.Count)].OrbTypeId;
            simulation.Orbs.Grant(simulation, picked, producer, 1, eternalOverride);
        }
    }

    private static void GainOrb(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyDictionary<string, object> parameters) =>
        GainOrbAction(simulation, source, parameters);

    /// <summary>驱散目标 buff（params.buffId 或 params.withTags）；不可驱散 tag 自动跳过。</summary>
    private static void RemoveBuff(
        CombatSimulation simulation,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object> parameters)
    {
        BuffActionParams.TryGetBuffId(parameters, out var buffId);
        var withTags = BuffActionParams.TryGetTagList(parameters, "withTags");
        if (string.IsNullOrWhiteSpace(buffId) && withTags is null)
            return;

        foreach (var target in targets)
            simulation.Buffs.Dispel(simulation, target, buffId, withTags);
    }

    private static Dictionary<string, object>? BuildScriptContext(
        IReadOnlyDictionary<string, object> mergedParams,
        CombatSimulation simulation,
        CombatTargetRef source)
    {
        var context = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["runSeed"] = simulation.RunSeed,
            ["sourceSide"] = source.Side.ToString(),
            ["sourceIndex"] = source.Index,
        };

        foreach (var (key, value) in mergedParams)
            context[key] = value;

        return context;
    }

    private static void ApplyDraw(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object> parameters)
    {
        // 渐强缩放（「渐强(X)：抽2*X张牌」）：声明 perCrescendo 时基础 count 缺省为 0，
        // 实际张数 = count + round(CrescendoLevel × perCrescendo)；未声明时保持历史默认 count = 1。
        var count = parameters.ContainsKey("perCrescendo")
            ? ContentParameters.ReadInt(parameters, "count", 0) +
              (int)MathF.Round(simulation.CrescendoLevel * ContentParameters.ReadFloat(parameters, "perCrescendo", 0f))
            : ContentParameters.ReadInt(parameters, "count", 1);
        var hasSelector = BuffActionParams.HasTargetSelector(parameters);
        var resolved = hasSelector ? CombatTargetSelector.Resolve(simulation, source, parameters) : targets;
        DrawForPlayerTargets(simulation, resolved, hasSelector, count);
    }

    /// <summary>规格 §4.3：将受影响角色的手牌补到上限（仅主动技通道允许）。</summary>
    private static void ApplyFillHand(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object> parameters)
    {
        if (simulation.CurrentDiscardChannel != EDiscardChannel.ActiveSkill)
            return;

        var hasSelector = BuffActionParams.HasTargetSelector(parameters);
        var resolved = hasSelector ? CombatTargetSelector.Resolve(simulation, source, parameters) : targets;
        if (hasSelector && resolved.Count == 0)
            return;

        foreach (var character in ResolvePlayerCharacters(simulation, source, resolved, allowSourceFallback: !hasSelector))
            PresentationEmitter.DrawAndEmit(simulation, IndexOfCharacter(simulation, character),
                simulation.PlayerTeam.CardPiles.RemainingHandSpace);
    }

    /// <summary>规格 §4.3：按实际弃牌数即时补抽，保留弃牌记录供后续伤害读取。</summary>
    private static void ApplyDrawByDiscard(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object> parameters)
    {
        var amount = (int)Math.Min(int.MaxValue,
            (long)simulation.LastDiscardCount * Math.Max(0, ContentParameters.ReadInt(parameters, "perCard", 1)));
        if (amount <= 0)
            return;

        var hasSelector = BuffActionParams.HasTargetSelector(parameters);
        var resolvedTargets = hasSelector
            ? CombatTargetSelector.Resolve(simulation, source, parameters)
            : targets;

        DrawForPlayerTargets(simulation, resolvedTargets, hasSelector, amount);
    }

    /// <summary>
    /// 按技能的显式目标抽牌：每个被点名的角色各抽 <paramref name="count"/> 张，并只取该角色归属的牌；
    /// 没有显式玩家目标时（队伍抽牌 / 仅敌方目标）从共享牌堆抽一次，不限定归属。
    /// 选择器显式筛选但未命中玩家时绝不回落到来源，避免把 AoE / 敌方技能误奖励给施法者。
    /// </summary>
    private static void DrawForPlayerTargets(
        CombatSimulation simulation,
        IReadOnlyList<CombatTargetRef> resolved,
        bool hasSelector,
        int count)
    {
        if (count <= 0)
            return;

        var characterCount = simulation.PlayerTeam.Characters.Count;
        var playerIndices = resolved
            .Where(target => target.Side == ECombatSide.Player && target.Index >= 0 && target.Index < characterCount)
            .Select(target => target.Index)
            .Distinct()
            .Order()
            .ToArray();
        if (playerIndices.Length > 0)
        {
            foreach (var index in playerIndices)
                PresentationEmitter.DrawTeamAndEmit(simulation, count, requiredOwner: index);
            return;
        }

        if (hasSelector)
        {
            if (resolved.Any(target => target.Side == ECombatSide.Player && target.Index < 0))
                PresentationEmitter.DrawTeamAndEmit(simulation, count, requiredOwner: null);
            return;
        }

        PresentationEmitter.DrawTeamAndEmit(simulation, count, requiredOwner: null);
    }

    /// <summary>规格 §4.6：按 <see cref="CombatSimulation.CurrentDiscardChannel"/> 分流弃牌。</summary>
    /// <returns>
    /// 实际移入弃牌堆的总张数（可弃池不足时小于 <paramref name="count"/>，目标多名角色时为各角色之和）。
    /// <see cref="ESkillActionKind.Discard"/> 忽略它，<see cref="ESkillActionKind.DiscardAndRecord"/> 用它记账。
    /// </returns>
    private static int ApplyDiscard(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        int count,
        IReadOnlyDictionary<string, object> parameters,
        object? reference)
    {
        if (count <= 0)
            return 0;

        var random = DiscardSelection.ReadFlag(parameters, "random");
        if (!random && (simulation.CurrentDiscardChannel != EDiscardChannel.ActiveSkill ||
            simulation.SelectedDiscardCards is null && simulation.PlannedDiscards is null))
        {
            simulation.CountBlockedUnselectedDiscard();
            return 0;
        }

        return DiscardSelection.ResolvePools(simulation, source, targets, parameters)
            .Sum(owners => DiscardFromPool(simulation, owners, count, random, reference));
    }

    private static int IndexOfCharacter(CombatSimulation simulation, CharacterBattleInstance character)
    {
        var characters = simulation.PlayerTeam.Characters;
        for (var i = 0; i < characters.Count; i++)
        {
            if (ReferenceEquals(characters[i], character))
                return i;
        }

        return -1;
    }

    private static int DiscardFromPool(CombatSimulation simulation, IReadOnlyList<int> owners, int count, bool random, object? reference)
    {
        var characters = simulation.PlayerTeam.Characters;
        IReadOnlyList<HandCardChoice>? selected = simulation.SelectedDiscardCards;
        if (!random && simulation.PlannedDiscards is { } plan)
        {
            var index = plan.FindIndex(group => ReferenceEquals(group.Requirement.Reference, reference) &&
                group.Requirement.Owners.SequenceEqual(owners));
            if (index < 0)
                return 0;
            selected = plan[index].Cards;
            plan.RemoveAt(index);
        }
        var pool = owners.SelectMany(owner => characters[owner].HandSlots
            .Where(slot => !slot.IsEmpty)
            .Select(slot => new HandCardChoice(owner, slot.RuntimeInstanceId!))).ToList();
        if (random && simulation.PlannedDiscards is { Count: > 0 } remaining)
        {
            var reserved = remaining.SelectMany(group => group.Cards).ToHashSet();
            pool.RemoveAll(reserved.Contains);
        }
        var discarded = 0;
        while (discarded < count && pool.Count > 0)
        {
            var index = random
                ? simulation.DiscardRng.NextInt(0, pool.Count)
                : pool.IndexOf(selected!.FirstOrDefault(pool.Contains));
            if (index < 0)
                break;

            var card = pool[index];
            pool.RemoveAt(index);
            if (DiscardHandCard(simulation, card))
            {
                simulation.SelectedDiscardCards?.Remove(card);
                discarded++;
            }
        }

        return discarded;
    }

    internal static bool DiscardHandCard(CombatSimulation simulation, HandCardChoice card)
    {
        var character = simulation.PlayerTeam.Characters[card.CharacterIndex];
        var slot = character.HandSlots.FirstOrDefault(s => !s.IsEmpty && s.RuntimeInstanceId == card.RuntimeInstanceId);
        if (slot?.CardId is not { } cardId || !character.MoveHandCardToGraveyard(card.RuntimeInstanceId))
            return false;

        simulation.Presentation.Emit(new CardDiscardedEvent(
            card.CharacterIndex, slot.SlotIndex, cardId, simulation.CurrentDiscardChannel, card.RuntimeInstanceId));
        // [跃迁] 在整批弃牌归账之后统一结算。
        if (simulation.Definitions.Store.TryGetCard(cardId, out var discardedCard) && IsLeapCard(discardedCard))
            simulation.EnqueueLeapPlay(card.CharacterIndex, discardedCard, slot.SlotIndex, card.RuntimeInstanceId);
        else
            simulation.TakeMirror(card.RuntimeInstanceId);
        return true;
    }

    /// <summary>卡牌是否带 [跃迁] 词条（<c>CardDto.Tags</c> 含 <c>kw.leap</c>，忽略大小写与首尾空白）。</summary>
    internal static bool IsLeapCard(CardDto card) =>
        card.Tags.Any(tag => string.Equals(tag?.Trim(), "kw.leap", StringComparison.OrdinalIgnoreCase));

    /// <summary>规格 §4.3：投放抽牌数量修正，供阶段开始公式取最大 ±N。</summary>
    /// <remarks>
    /// 带 <c>hookTargets</c> / <c>targetFilter</c> 时按目标选择器重解析（<c>hookTargets: "allies"</c>
    /// = 己方全体逐个投放，2026-09-25 参宿四的「己方全体抽卡 +N」用它）；
    /// 缺省沿用卡牌/技能解析出的目标。
    /// </remarks>
    private static void ApplyModifyDrawCount(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object> parameters,
        int amount)
    {
        if (amount == 0)
            return;

        var resolvedTargets = BuffActionParams.HasTargetSelector(parameters)
            ? CombatTargetSelector.Resolve(simulation, source, parameters)
            : targets;

        foreach (var character in ResolvePlayerCharacters(simulation, source, resolvedTargets,
                     allowSourceFallback: !BuffActionParams.HasTargetSelector(parameters)))
            character.AddDrawModifier(amount);
    }

    /// <summary>
    /// 按"最近一次 <see cref="ESkillActionKind.DiscardAndRecord"/> 实际弃置的张数"投放抽牌数量修正
    /// （2026-09-27「弃 X 张，则下次抽牌 +X」）：增量 = <see cref="CombatSimulation.LastDiscardCount"/> ×
    /// <c>params.perCard</c>（缺省 1，负值按 0）；<c>additive: true</c> 则与其他抽牌效果累加。
    /// </summary>
    /// <remarks>
    /// 目标解析与 <see cref="ApplyModifyDrawCount"/> 同口径：带 <c>hookTargets</c> / <c>targetFilter</c> 时按
    /// 目标选择器重解析，显式筛选未命中时不生效；缺省沿用卡牌/技能解析出的目标（无玩家目标时回退到来源角色）。
    /// 读取<b>不清账</b>——同一回合内的其它读取方（如按弃牌数扣减行动次数）仍能看到同一数值；
    /// 弃牌记录由 <c>PlayerPhasePipeline</c> 在每个玩家阶段开始时清零，弃 0 张 / 本回合没弃过牌时零操作。
    /// </remarks>
    private static void ApplyModifyDrawCountByDiscard(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object> parameters)
    {
        var amount = (int)Math.Min(int.MaxValue, (long)simulation.LastDiscardCount * Math.Max(0, ContentParameters.ReadInt(parameters, "perCard", 1)));
        if (amount <= 0)
            return;

        var resolvedTargets = BuffActionParams.HasTargetSelector(parameters)
            ? CombatTargetSelector.Resolve(simulation, source, parameters)
            : targets;

        var additive = parameters.TryGetValue("additive", out var value) && bool.TryParse(value?.ToString(), out var flag) && flag;
        foreach (var character in ResolvePlayerCharacters(simulation, source, resolvedTargets,
                     allowSourceFallback: !BuffActionParams.HasTargetSelector(parameters)))
        {
            if (additive)
                character.AddExtraDrawModifier(amount);
            else
                character.AddDrawModifier(amount);
        }
    }

    /// <summary>
    /// 授予护盾（2026-09-26）：<c>params.amount</c> 加到目标玩家角色的护盾属性上（可叠加、无上限）。
    /// 带 <c>hookTargets</c> / <c>targetFilter</c> 时按目标选择器重解析（「己方 1 人获得 100 点护盾」用卡牌
    /// 点选出的目标；buff 钩子缺省落在持有者自身）。
    /// </summary>
    /// <remarks>
    /// 写属性 <b>base</b> 值（<see cref="KemoCard.Domain.Gas.AbilitySystemComponent.SetBaseValue"/>）：
    /// 增加基础授予量，聚合后的可用余额由 Aggregator 的消耗记录扣减；不能把 current 的修饰值再写入 base。
    /// </remarks>
    private static void ApplyGainShield(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object> parameters,
        int amount)
    {
        var total = (float)amount;
        if (parameters.ContainsKey("teamMaxHealthRatio"))
            total += simulation.PlayerTeam.MaxHp * ContentParameters.ReadFloat(parameters, "teamMaxHealthRatio", 0f);
        if (parameters.ContainsKey("perCCount"))
            total += simulation.CurrentCCount * ContentParameters.ReadFloat(parameters, "perCCount", 0f);
        if (parameters.ContainsKey("perCrescendo"))
            total += simulation.CrescendoLevel * ContentParameters.ReadFloat(parameters, "perCrescendo", 0f);
        if (parameters.ContainsKey("perMarbleCount"))
            total += (float)simulation.Marble.Count * ContentParameters.ReadFloat(parameters, "perMarbleCount", 0f);
        var shieldMarbleStep = ContentParameters.ReadInt(parameters, "perMarbleCountStep", 0);
        if (shieldMarbleStep > 0)
            total += ((int)simulation.Marble.Count / shieldMarbleStep) * ContentParameters.ReadFloat(parameters, "amountPerStep", 1f);
        if (parameters.ContainsKey("perOrbTriggered"))
            total += simulation.CountOrbsTriggeredThisTurn(0) * ContentParameters.ReadFloat(parameters, "perOrbTriggered", 0f);
        if (parameters.ContainsKey("perExtraCostAbove"))
        {
            var threshold = ContentParameters.ReadInt(parameters, "perExtraCostAboveThreshold", 0);
            var extra = Math.Max(0, simulation.CurrentCardPaidCost - threshold);
            total += extra * ContentParameters.ReadFloat(parameters, "perExtraCostAbove", 0f);
        }

        total *= DamageScaling.ResolveBlessingHealMultiplier(simulation, parameters);
        var sourceAsc = CombatGasBridge.ResolveTargetAsc(simulation, source);
        var shieldScale = 1f + (sourceAsc?.GetCurrentValue(AttributeIds.ShieldDealtScale) ?? 0f);
        total *= MathF.Max(0f, shieldScale);
        if (simulation.IsInCSkillContext)
            total *= MathF.Max(0f, simulation.CurrentCSkillPowerScale);
        var cap = ContentParameters.ReadFloat(parameters, "cap", 0f);
        if (cap > 0f)
            total = MathF.Min(total, cap);

        var useFloor = parameters.TryGetValue("floor", out var floorVal) &&
                       bool.TryParse(floorVal?.ToString(), out var floorFlag) && floorFlag;
        var finalAmount = useFloor ? (int)MathF.Floor(total) : (int)MathF.Round(total);
        if (finalAmount <= 0)
            return;

        var resolvedTargets = BuffActionParams.HasTargetSelector(parameters)
            ? CombatTargetSelector.Resolve(simulation, source, parameters)
            : targets;

        foreach (var character in ResolvePlayerCharacters(simulation, source, resolvedTargets,
                     allowSourceFallback: !BuffActionParams.HasTargetSelector(parameters)))
        {
            var asc = character.Asc;
            asc.SetBaseValue(AttributeIds.Shield, asc.GetBaseValue(AttributeIds.Shield) + finalAmount);
            simulation.Buffs.FireAnyAllyShieldGained(simulation, IndexOfCharacter(simulation, character));
        }
    }

    /// <summary>
    /// 资源给到「当前可用能量」（规格 §3.2），或按 <c>resource: "SkillCounter"</c> 显式加技能计数器
    /// <c>S</c>（规格 §5.3 连发）；<c>CurrentEnergy</c> 的负数减少每回合能量额度与可用余额。
    /// </summary>
    private static void ApplyGainResource(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object> parameters)
    {
        var amount = ContentParameters.ReadInt(parameters, "amount", 0);
        var step = ContentParameters.ReadInt(parameters, "perMarbleCountStep", 0);
        if (step > 0)
        {
            var perStep = ContentParameters.ReadInt(parameters, "amountPerStep", 1);
            amount += ((int)simulation.Marble.Count / step) * perStep;
        }
        if (parameters.ContainsKey("perExtraCostAbove"))
        {
            var threshold = ContentParameters.ReadInt(parameters, "perExtraCostAboveThreshold", 0);
            var extra = Math.Max(0, simulation.CurrentCardPaidCost - threshold);
            amount += extra * ContentParameters.ReadInt(parameters, "perExtraCostAbove", 0);
        }
        var cThreshold = ContentParameters.ReadInt(parameters, "cCountThreshold", 0);
        if (cThreshold > 0 && simulation.CurrentCCount >= cThreshold)
            amount = ContentParameters.ReadInt(parameters, "amountIfCCountAtLeast", amount);
        if (parameters.ContainsKey("perCardPlayed"))
            amount += simulation.PlayedThisTurn.Count * ContentParameters.ReadInt(parameters, "perCardPlayed", 1);
        var cap = ContentParameters.ReadInt(parameters, "cap", 0);
        if (cap > 0)
            amount = Math.Min(amount, cap);
        if (amount == 0)
            return;

        var resource = ReadResourceName(parameters);
        if (resource == "ccount")
        {
            simulation.Marble.AddCCountForSource(source, amount);
            return;
        }

        var hasSelector = BuffActionParams.HasTargetSelector(parameters);
        var resolvedTargets = hasSelector ? CombatTargetSelector.Resolve(simulation, source, parameters) : targets;
        // 显式筛选未命中时不能回落到来源，否则属性/种族充能会错误奖励施法者。
        if (hasSelector && resolvedTargets.Count == 0)
            return;

        switch (resource)
        {
            case "energy":
                foreach (var character in ResolvePlayerCharacters(simulation, source, resolvedTargets, allowSourceFallback: !hasSelector))
                {
                    if (amount <= 0)
                        continue;
                    var before = character.AvailableEnergy;
                    character.GainAvailableEnergy(amount);
                    if (character.AvailableEnergy != before)
                        PresentationEmitter.EmitEnergy(simulation, IndexOfCharacter(simulation, character));
                }
                break;
            case "currentenergy":
                foreach (var character in ResolvePlayerCharacters(simulation, source, resolvedTargets, allowSourceFallback: !hasSelector))
                {
                    var beforeCurrent = character.CurrentEnergy;
                    var beforeAvailable = character.AvailableEnergy;
                    character.ReduceCurrentEnergy(amount < 0 ? (int)Math.Min(int.MaxValue, -(long)amount) : 0);
                    if (character.CurrentEnergy != beforeCurrent || character.AvailableEnergy != beforeAvailable)
                        PresentationEmitter.EmitEnergy(simulation, IndexOfCharacter(simulation, character));
                }
                break;
            case "skillcounter":
                if (amount == 0)
                    break;
                foreach (var character in ResolvePlayerCharacters(simulation, source, resolvedTargets, allowSourceFallback: !hasSelector))
                {
                    if (amount > 0)
                        character.GainSkillCounter(amount);
                    else
                        character.PaySkillCounter(-amount);
                }
                break;
        }
    }

    private static IEnumerable<CharacterBattleInstance> ResolvePlayerCharacters(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        bool allowSourceFallback = true)
    {
        var indices = new SortedSet<int>();
        foreach (var target in targets)
        {
            if (target.Side == ECombatSide.Player && target.Index >= 0)
                indices.Add(target.Index);
        }

        if (allowSourceFallback && indices.Count == 0 && source.Side == ECombatSide.Player && source.Index >= 0)
            indices.Add(source.Index);

        foreach (var index in indices)
        {
            if (index < simulation.PlayerTeam.Characters.Count)
                yield return simulation.PlayerTeam.Characters[index];
        }
    }

    /// <summary>缺省资源为 Energy（保持既有内容不写 <c>resource</c> 时的行为）。</summary>
    private static string ReadResourceName(IReadOnlyDictionary<string, object> parameters)
    {
        if (!parameters.TryGetValue("resource", out var value) || value is null)
            return "energy";

        return (value.ToString() ?? string.Empty).Trim().ToLowerInvariant();
    }

    private static Dictionary<string, object>? ExtractParamsDictionary(IReadOnlyDictionary<string, object> proposed)
    {
        if (!proposed.TryGetValue("params", out var value) || value is null)
            return null;

        return value switch
        {
            Dictionary<string, object> dict => new Dictionary<string, object>(dict, StringComparer.Ordinal),
            IReadOnlyDictionary<string, object> readOnly =>
                new Dictionary<string, object>(readOnly, StringComparer.Ordinal),
            _ => null,
        };
    }

    private static bool TryGetString(IReadOnlyDictionary<string, object> values, string key, out string result)
    {
        result = string.Empty;
        if (!values.TryGetValue(key, out var value) || value is null)
            return false;

        result = value.ToString() ?? string.Empty;
        return !string.IsNullOrWhiteSpace(result);
    }

    #region 新增弹珠 / 渐强 / 费用 / 引爆动作（2026-12-07 重构）

    private static void ExecuteDestruction(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyDictionary<string, object> parameters)
    {
        var amount = ContentParameters.ReadFloat(parameters, "amount", 0f);
        amount += simulation.CurrentCCount * ContentParameters.ReadFloat(parameters, "perCCount", 0f);
        if (parameters.ContainsKey("perOrbTriggered"))
            amount += simulation.CountOrbsTriggeredThisTurn(0) * ContentParameters.ReadFloat(parameters, "perOrbTriggered", 0f);
        if (simulation.IsInCSkillContext)
            amount *= MathF.Max(0f, simulation.CurrentCSkillPowerScale);

        var addCCount = ContentParameters.ReadInt(parameters, "addCCount", 0);
        if (addCCount > 0)
            simulation.Marble.AddCCountForSource(source, addCCount);

        if (amount <= 0f)
            return;

        var isHeal = parameters.TryGetValue("heal", out var hVal) &&
                     bool.TryParse(hVal?.ToString(), out var hFlag) && hFlag;
        if (isHeal)
        {
            simulation.Marble.AddDestructionHealCount(amount);
            simulation.Buffs.FireHealDestructionTriggered(simulation);
        }
        else
        {
            simulation.Marble.AddDestructionCount(amount);
            simulation.Buffs.FireDestructionTriggered(simulation);
        }
    }

    /// <summary>
    /// [献祭]：直接扣除队伍剩余生命的 <c>params.percent</c>%（向下取整，至少 1 点），
    /// 绕过护盾 / 伤害规则 / 受击钩子（<c>onDamaged</c> / 反击），只写队伍共享账本并做终局检查。
    /// </summary>
    private static void ExecuteSacrifice(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyDictionary<string, object> parameters,
        string? effectId = null)
    {
        var team = simulation.PlayerTeam;
        var teamHp = team.SharedHpExact;
        if (teamHp <= 0f)
            return;

        var percent = ContentParameters.ReadFloat(parameters, "percent", 0f);
        var rawLoss = Math.Max(1, (int)MathF.Floor(teamHp * percent / 100f));
        var amount = MathF.Min(rawLoss, teamHp);
        var before = teamHp;
        team.ApplySharedDamage(amount);
        var loss = MathF.Max(0f, before - team.SharedHpExact);
        if (loss > 0f)
            PresentationEmitter.EmitDamage(simulation, source, CombatTargetRef.PlayerTeam, loss,
                EDamageKind.Elemental, EElement.None, effectId);
        simulation.CheckEndConditions();
    }

    /// <summary>
    /// [噬命]：直接扣除队伍最大生命上限的 <c>params.percent</c>%（向下取整，至少 1 点），
    /// 绕过护盾 / 伤害规则 / 受击钩子（<c>onDamaged</c> / 反击），允许生命归零并直接战败。
    /// </summary>
    private static void ExecuteDevourLife(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyDictionary<string, object> parameters,
        string? effectId = null)
    {
        var team = simulation.PlayerTeam;
        var teamHp = team.SharedHpExact;
        var maxHp = team.Asc.GetCurrentValue(AttributeIds.MaxHealth);
        if (teamHp <= 0f || maxHp <= 0f)
            return;

        var percent = ContentParameters.ReadFloat(parameters, "percent", 0f);
        if (percent <= 0f)
            return;

        var rawLoss = Math.Max(1, (int)MathF.Floor(maxHp * percent / 100f));
        var amount = MathF.Min(rawLoss, teamHp);
        var before = teamHp;
        team.ApplySharedDamage(amount);
        var loss = MathF.Max(0f, before - team.SharedHpExact);
        if (loss > 0f)
            PresentationEmitter.EmitDamage(simulation, source, CombatTargetRef.PlayerTeam, loss,
                EDamageKind.Elemental, EElement.None, effectId);
        simulation.CheckEndConditions();
    }

    private const string DeferUntilMarblePhaseEndParam = "deferUntilMarblePhaseEnd";

    internal static void ExecuteFireLaser(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyDictionary<string, object> parameters,
        bool ignoreDeferral = false,
        bool allowSpawn = true)
    {
        if (!ignoreDeferral &&
            parameters.TryGetValue(DeferUntilMarblePhaseEndParam, out var deferValue) &&
            bool.TryParse(deferValue?.ToString(), out var defer) && defer &&
            simulation.Phase is ECombatPhase.Player or ECombatPhase.Marble)
        {
            simulation.EnqueueDeferredFireLaser(source, parameters);
            return;
        }

        var width = ResolveLaserWidth(simulation, source, ParseEnumParam(parameters, "width", EMarbleLaserWidth.Normal));
        var color = ParseEnumParam(parameters, "color", MarbleColor.None);
        var multiplierPoints = ContentParameters.ReadInt(parameters, "multiplierPoints", 1);
        EMarbleLaserDirection? originAnchor =
            parameters.TryGetValue("originAnchor", out var anchorObj) && anchorObj is not null &&
            TryParseLaserDirection(anchorObj.ToString(), out var parsedAnchor)
                ? parsedAnchor
                : null;
        var events = new List<MarbleEvent>();

        if (parameters.TryGetValue("directions", out var dirsObj) && TryReadLaserDirections(dirsObj, out var directions))
        {
            foreach (var d in directions)
                simulation.Marble.FireLaser(d, width, color, multiplierPoints, events, allowSpawn, originAnchor);

            EmitMarbleFx(simulation, events);
            return;
        }

        var count = Math.Max(1, ContentParameters.ReadInt(parameters, "count", 1));
        if (parameters.TryGetValue("direction", out var dirObj) && dirObj is not null && TryParseLaserDirection(dirObj.ToString(), out var dir))
        {
            for (var i = 0; i < count; i++)
                simulation.Marble.FireLaser(dir, width, color, multiplierPoints, events, allowSpawn, originAnchor);
            EmitMarbleFx(simulation, events);
            return;
        }

        for (var i = 0; i < count; i++)
        {
            var randomDir = LaserDirections[simulation.Marble.NextRandomInt(0, LaserDirections.Length)];
            simulation.Marble.FireLaser(randomDir, width, color, multiplierPoints, events, allowSpawn, originAnchor);
        }

        EmitMarbleFx(simulation, events);
    }

    private static bool TryReadLaserDirections(object? raw, out List<EMarbleLaserDirection> directions)
    {
        directions = [];
        if (raw is null)
            return false;

        if (raw is JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Array)
                return false;
            foreach (var item in element.EnumerateArray())
            {
                if (TryParseLaserDirection(item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString(), out var dir))
                    directions.Add(dir);
            }

            return directions.Count > 0;
        }

        // PuerTS 物化为 List<object?>：与 JSON 数组同口径读取，避免 directions 被静默忽略。
        if (raw is System.Collections.IEnumerable sequence and not string)
        {
            foreach (var item in sequence)
            {
                if (item is not null && TryParseLaserDirection(item.ToString(), out var dir))
                    directions.Add(dir);
            }

            return directions.Count > 0;
        }

        return false;
    }

    /// <summary>
    /// 镭射宽度档位结算：基础档位 + 来源角色 <see cref="AttributeIds.LaserWidthBonus"/> 的整数级数平移，
    /// 钳制在极细（0）～极大（全屏）之间；非有限值按 0 处理。
    /// </summary>
    private static EMarbleLaserWidth ResolveLaserWidth(
        CombatSimulation simulation,
        CombatTargetRef source,
        EMarbleLaserWidth baseWidth)
    {
        var bonus = CombatGasBridge.ResolveSourceAsc(simulation, source)?.GetCurrentValue(AttributeIds.LaserWidthBonus) ?? 0f;
        if (!float.IsFinite(bonus) || MathF.Abs(bonus) < 0.5f)
            return baseWidth;

        var level = (int)baseWidth + (int)MathF.Round(bonus, MidpointRounding.AwayFromZero);
        return (EMarbleLaserWidth)Math.Clamp(level,
            (int)EMarbleLaserWidth.UltraThin,
            (int)EMarbleLaserWidth.XXLarge);
    }

    private static void ExecuteEnqueueMarbleBall(
        CombatSimulation simulation,
        IReadOnlyDictionary<string, object> parameters)
    {
        var count = Math.Max(1, ContentParameters.ReadInt(parameters, "count", 1));
        var color = ParseEnumParam(parameters, "color", MarbleColor.None);
        var points = ContentParameters.ReadInt(parameters, "points", simulation.Marble.Config.BaseBallPoints);
        var radiusScale = MathF.Max(0.25f, ContentParameters.ReadFloat(parameters, "radiusScale", 1f));
        EMarbleBombSize? bombOnHit = parameters.TryGetValue("bombOnHit", out var bVal) && bVal is not null &&
                                     Enum.TryParse<EMarbleBombSize>(bVal.ToString(), true, out var bombParsed)
            ? bombParsed
            : null;
        var chainCharges = ContentParameters.ReadInt(parameters, "chainCharges", 0);
        MarbleChainSpec? chain = chainCharges > 0
            ? new MarbleChainSpec(
                chainCharges,
                Math.Max(1, ContentParameters.ReadInt(parameters, "chainTargets", 1)),
                ParseEnumParam(parameters, "chainFilter", EMarbleChainTargetFilter.Random),
                parameters.TryGetValue("chainColor", out var ccVal) && ccVal is not null &&
                Enum.TryParse<MarbleColor>(ccVal.ToString(), true, out var ccParsed) ? ccParsed : null)
            : null;

        var traits = ParseMarbleBallTraits(parameters, "traits");
        var lifetimeSeconds = ParseOptionalPositiveFloat(parameters, "lifetimeSeconds");
        List<IMarbleBallEffect>? effects = null;
        if (bombOnHit is { } bomb)
            (effects ??= []).Add(new MarbleBallBombEffect(bomb));
        if (chain is not null)
            (effects ??= []).Add(new MarbleBallChainEffect(chain));

        var spec = new MarbleBallSpec(
            points,
            simulation.Marble.Config.BallRadius * radiusScale,
            color,
            traits: traits,
            lifetimeSeconds: lifetimeSeconds,
            effects: effects);
        for (var i = 0; i < count; i++)
            simulation.Marble.EnqueueBall(spec);
    }

    private static void ExecuteModifyMarbleBoard(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyDictionary<string, object> parameters)
    {
        if (!TryGetString(parameters, "op", out var op))
            return;

        var count = Math.Max(1, ContentParameters.ReadInt(parameters, "count", 1));
        var color = ParseEnumParam(parameters, "color", MarbleColor.None);
        var events = new List<MarbleEvent>();
        switch (op.Trim().ToLowerInvariant())
        {
            case "spawnorreplacepegs":
                {
                    var points = ContentParameters.ReadInt(parameters, "points", 1);
                    var effect = TryReadPegEffect(parameters, source);
                    var anchors = ParseStringList(parameters, "positions");
                    simulation.Marble.SpawnOrReplacePegsAtAnchors(anchors, color, points, effect, events);
                    break;
                }
            case "spawnpeg":
                {
                    var points = ContentParameters.ReadInt(parameters, "points", 1);
                    var effect = TryReadPegEffect(parameters, source);
                    for (var i = 0; i < count; i++)
                        simulation.Marble.TrySpawnRandomPeg(color, points, effect, events);
                    break;
                }
            case "absorbpegs":
                simulation.LastAbsorbedPegCount = MarbleColorRules.IsValid(color)
                    ? simulation.Marble.AbsorbPegs(color, ContentParameters.ReadInt(parameters, "count", int.MaxValue))
                    : 0;
                break;
            case "recolorallpegs":
                if (color != MarbleColor.None && MarbleColorRules.IsValid(color))
                    simulation.Marble.RecolorAllPegs(color);
                break;
            case "recolorpegs":
                simulation.Marble.RecolorRandomPegs(count, color, ContentParameters.ReadInt(parameters, "bonusPoints", 0));
                break;
            case "boostpegpoints":
                simulation.Marble.BoostRandomPegPoints(count, ContentParameters.ReadInt(parameters, "deltaPoints", 1));
                break;
            case "convertpegstoeffect":
                {
                    var effect = TryReadPegEffect(parameters, source);
                    var nonSpecialOnly = parameters.TryGetValue("nonSpecialOnly", out var nsVal) &&
                                         bool.TryParse(nsVal?.ToString(), out var nsFlag) && nsFlag;
                    if (effect is not null)
                        simulation.Marble.ConvertRandomPegsToEffect(count, effect, nonSpecialOnly, color);
                    break;
                }
            case "recolorballs":
                {
                    var onlyColorless = parameters.TryGetValue("onlyColorless", out var ocVal) &&
                                        bool.TryParse(ocVal?.ToString(), out var ocFlag) && ocFlag;
                    simulation.Marble.RecolorQueuedBalls(color, onlyColorless);
                    break;
                }
            case "modifynextballpoints":
                simulation.Marble.ModifyNextQueuedBallPoints(ContentParameters.ReadInt(parameters, "deltaPoints", 1));
                break;
            case "nextturnfirstballpointsbonus":
                {
                    var step = ContentParameters.ReadInt(parameters, "perMarbleCountStep", 0);
                    var pts = ContentParameters.ReadInt(parameters, "deltaPoints", 1);
                    var delta = step > 0 ? ((int)simulation.Marble.Count / step) * pts : pts;
                    simulation.AddNextTurnFirstBallPointsBonus(delta);
                    break;
                }
            case "addchaintoballs":
                {
                    var charges = Math.Max(1, ContentParameters.ReadInt(parameters, "chainCharges", 1));
                    var targets = Math.Max(1, ContentParameters.ReadInt(parameters, "chainTargets", 1));
                    var filter = ParseEnumParam(parameters, "chainFilter", EMarbleChainTargetFilter.Random);
                    var requiredColor = parameters.TryGetValue("chainColor", out var chainColorValue) &&
                                        chainColorValue is not null &&
                                        Enum.TryParse<MarbleColor>(chainColorValue.ToString(), true, out var chainColorParsed)
                        ? chainColorParsed
                        : (MarbleColor?)null;
                    var all = parameters.TryGetValue("all", out var allVal) && bool.TryParse(allVal?.ToString(), out var allFlag) && allFlag;
                    var countMultiplier = Math.Max(1, ContentParameters.ReadInt(parameters, "chainCountMultiplier", 1));
                    simulation.Marble.AddChainToQueuedBalls(new MarbleChainSpec(charges, targets, filter, requiredColor, countMultiplier), all);
                    break;
                }
            case "triggerbomb":
                {
                    var size = ParseEnumParam(parameters, "size", EMarbleBombSize.Normal);
                    var pegs = simulation.Marble.Pegs;
                    if (pegs.Count > 0)
                    {
                        var peg = pegs[simulation.Marble.NextRandomInt(0, pegs.Count)];
                        simulation.Marble.TriggerBomb(peg.Position, size, multiplierPoints: ContentParameters.ReadInt(parameters, "multiplierPoints", 1), sourceColor: color, events: events);
                    }
                    break;
                }
            case "setvoidfield":
                {
                    var enabled = !parameters.TryGetValue("enabled", out var voidVal) ||
                                  voidVal is null ||
                                  !bool.TryParse(voidVal.ToString(), out var voidFlag) ||
                                  voidFlag;
                    var floorRatio = ContentParameters.ReadFloat(parameters, "floorRatio", 0.92f);
                    var floorY = parameters.TryGetValue("floorY", out var fyVal) &&
                                 fyVal is not null &&
                                 float.TryParse(fyVal.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var fyParsed) &&
                                 float.IsFinite(fyParsed)
                        ? fyParsed
                        : simulation.Marble.Config.Height * Math.Clamp(floorRatio, 0.1f, 0.99f);
                    floorY = Math.Clamp(
                        floorY,
                        simulation.Marble.Config.MaxBallRadius * 2f,
                        simulation.Marble.Config.Height);
                    var lifetime = MathF.Max(0.1f, ContentParameters.ReadFloat(parameters, "lifetimeSeconds", 6f));
                    simulation.Marble.SetVoidField(enabled, floorY, lifetime, events);
                    break;
                }
            case "movevoidfloor":
                {
                    var floorRatio = ContentParameters.ReadFloat(parameters, "floorRatio", 0.92f);
                    var floorY = parameters.TryGetValue("floorY", out var fyVal) &&
                                 fyVal is not null &&
                                 float.TryParse(fyVal.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var fyParsed) &&
                                 float.IsFinite(fyParsed)
                        ? fyParsed
                        : simulation.Marble.Config.Height * Math.Clamp(floorRatio, 0.1f, 0.99f);
                    floorY = Math.Clamp(
                        floorY,
                        simulation.Marble.Config.MaxBallRadius * 2f,
                        simulation.Marble.Config.Height);
                    if (simulation.Marble.VoidActive)
                        simulation.Marble.MoveVoidFloor(floorY, events);
                    break;
                }
            case "applyballtraits":
                {
                    var traits = ParseMarbleBallTraits(parameters, "traits");
                    var lifetime = ParseOptionalPositiveFloat(parameters, "lifetimeSeconds");
                    var scope = TryGetString(parameters, "scope", out var sc)
                        ? sc.Trim().ToLowerInvariant()
                        : "all";
                    var includeQueued = scope is "all" or "queued" or "balls";
                    var includeActive = scope is "all" or "active" or "balls";
                    var replace = parameters.TryGetValue("replace", out var repVal) &&
                                  bool.TryParse(repVal?.ToString(), out var repFlag) && repFlag;
                    var maxQueuedCount = parameters.ContainsKey("count")
                        ? Math.Max(1, ContentParameters.ReadInt(parameters, "count", 1))
                        : (int?)null;
                    simulation.Marble.ApplyBallTraits(traits, lifetime, includeQueued, includeActive, replace, events, maxQueuedCount);
                    break;
                }
            case "setpeggrowth":
                simulation.Marble.SetPegGrowth(
                    Math.Max(0, ContentParameters.ReadInt(parameters, "pointsOnHit", 0)),
                    Math.Max(0, ContentParameters.ReadInt(parameters, "pointsPerTurn", 0)),
                    MathF.Max(0f, ContentParameters.ReadFloat(parameters, "radiusPerTurn", 0f)));
                break;
            case "spawnspecialpeg":
                {
                    var special = (TryGetString(parameters, "special", out var sp)
                            ? sp
                            : TryGetString(parameters, "kind", out var kindText) ? kindText : "corn")
                        .Trim().ToLowerInvariant();
                    var preset = special switch
                    {
                        "pomegranate" or "石榴" or "石榴籽" => MarblePegSpawnSpec.Pomegranate(),
                        _ => MarblePegSpawnSpec.Corn(),
                    };
                    var charges = Math.Max(1, ContentParameters.ReadInt(parameters, "charges", 1));
                    var spawnSpec = new MarblePegSpawnSpec(
                        Count: Math.Clamp(ContentParameters.ReadInt(parameters, "spawnCount", preset.Count), 1, MarblePegSpawnSpec.MaxCount),
                        Points: Math.Max(0, ContentParameters.ReadInt(parameters, "childPoints", preset.Points)),
                        RadiusScale: Math.Clamp(ContentParameters.ReadFloat(parameters, "radiusScale", preset.RadiusScale), 0.1f, 1.5f),
                        SpreadRadius: MathF.Max(0f, ContentParameters.ReadFloat(parameters, "spreadRadius", preset.SpreadRadius)),
                        Speed: MathF.Max(0f, ContentParameters.ReadFloat(parameters, "speed", preset.Speed)),
                        LifetimeSeconds: MathF.Max(0.1f, ContentParameters.ReadFloat(parameters, "lifetimeSeconds", preset.LifetimeSeconds)),
                        InheritColor: !parameters.TryGetValue("inheritColor", out var icVal) ||
                                      icVal is null ||
                                      !bool.TryParse(icVal.ToString(), out var icFlag) ||
                                      icFlag);
                    var points = Math.Max(0, ContentParameters.ReadInt(parameters, "points", 1));
                    var effect = new MarblePegEffect(
                        $"peg.spawn.{special}",
                        RemainingTriggers: charges,
                        Kind: EMarblePegEffectKind.Spawn,
                        SpawnSpec: spawnSpec);
                    for (var i = 0; i < count; i++)
                        simulation.Marble.TrySpawnRandomPeg(color, points, effect, events);
                    break;
                }
            case "expandonbluehit":
                simulation.Marble.ExpandPegOnBlueHit = !parameters.TryGetValue("enabled", out var enVal) ||
                    !bool.TryParse(enVal?.ToString(), out var enFlag) || enFlag;
                break;
            case "grantnextballvoidorcountscale":
                {
                    var lifetime = ParseOptionalPositiveFloat(parameters, "lifetimeSeconds") ?? 6f;
                    var countMult = ParseOptionalPositiveFloat(parameters, "countMultiplier") ?? 1.5f;
                    var queue = simulation.Marble.Queue;
                    var alreadyVoid = simulation.Marble.VoidActive ||
                        (queue.Count > 0 && MarbleBallTraitsRules.Has(queue[0].Traits, MarbleBallTraits.VoidBound));
                    if (alreadyVoid)
                        queue.MultiplyFirstBallCountScale(countMult);
                    else
                        queue.ApplyTraitsToFirst(MarbleBallTraits.VoidBound, lifetime);
                    break;
                }
            case "addwavetoballs":
                {
                    var charges = Math.Max(1, ContentParameters.ReadInt(parameters, "charges", 1));
                    var waveSize = ParseEnumParam(parameters, "size", EMarbleWaveSize.Small);
                    var all = parameters.TryGetValue("all", out var allWaveVal) &&
                              bool.TryParse(allWaveVal?.ToString(), out var allWaveFlag) && allWaveFlag;
                    simulation.Marble.AddWaveToQueuedBalls(new MarbleWaveSpec(charges, waveSize), all);
                    break;
                }
        }

        EmitMarbleFx(simulation, events);
        // 盘面撞钉增删 / 染色 / 转换后刷新依赖盘面计数的动态 Buff 修正（如 PegColorCountScaled）。
        foreach (var character in simulation.PlayerTeam.Characters)
            character.Buffs.RefreshDynamicMagnitudeModifiers();
    }

    private static void ExecuteModifyCardCost(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object> parameters)
    {
        var grantMirror = parameters.TryGetValue("grantMirror", out var gmVal) &&
                          bool.TryParse(gmVal?.ToString(), out var gmFlag) && gmFlag;
        var hasDelta = parameters.ContainsKey("delta");
        var delta = ContentParameters.ReadInt(parameters, "delta", -1);
        var expiresTurnEnd = !parameters.TryGetValue("expiresTurnEnd", out var expVal) ||
                             !bool.TryParse(expVal?.ToString(), out var expFlag) || expFlag;
        var onPlayCpDelta = ContentParameters.ReadInt(parameters, "onPlayCpDelta", 0);
        var onPlaySkillBonus = ContentParameters.ReadFloat(parameters, "onPlayTeamSkillDamageBonus", 0f);
        var modifier = new CombatSimulation.TempCardModifier(delta, expiresTurnEnd, onPlayCpDelta, onPlaySkillBonus);
        var hasMinCost = parameters.ContainsKey("minCost");
        var minCost = ContentParameters.ReadInt(parameters, "minCost", int.MinValue);
        var scope = TryGetString(parameters, "scope", out var s) ? s.Trim().ToLowerInvariant() : "handall";

        bool IsEligibleSlot(int charIdx, HandSlot slot)
        {
            if (slot.IsEmpty || slot.RuntimeInstanceId is null)
                return false;
            if (grantMirror && simulation.HasMirror(slot.RuntimeInstanceId))
                return false;
            if (grantMirror || hasMinCost)
            {
                if (slot.CardId is null || !simulation.Definitions.Store.TryGetCard(slot.CardId, out var cardDef))
                    return false;
                if (grantMirror && cardDef.CostType != ECostType.Energy)
                    return false;
                if (hasMinCost && CardCostCalculator.Compute(simulation, charIdx, slot, cardDef) < minCost)
                    return false;
            }
            return true;
        }

        void ApplyToSlot(HandSlot slot)
        {
            var runtimeId = slot.RuntimeInstanceId!;
            if (grantMirror)
                simulation.TryGrantMirror(runtimeId);
            if (!grantMirror || hasDelta)
                simulation.AddTempCardModifier(runtimeId, modifier);
        }

        switch (scope)
        {
            case "nextcard":
                {
                    var elementMask = 0;
                    if (parameters.TryGetValue("element", out var elVal) && elVal is not null &&
                        Enum.TryParse<EElement>(elVal.ToString(), true, out var parsedEl))
                    {
                        elementMask = (int)parsedEl;
                    }

                    var resolved = BuffActionParams.HasTargetSelector(parameters)
                        ? CombatTargetSelector.Resolve(simulation, source, parameters)
                        : targets;
                    foreach (var character in ResolvePlayerCharacters(simulation, source, resolved))
                        character.AddPendingCostModifier(delta, elementMask, uses: ContentParameters.ReadInt(parameters, "uses", 1), expiresTurnEnd: expiresTurnEnd);
                    break;
                }
            case "handrandom":
                {
                    var candidates = new List<HandSlot>();
                    for (var charIdx = 0; charIdx < simulation.PlayerTeam.Characters.Count; charIdx++)
                    {
                        foreach (var slot in simulation.PlayerTeam.Characters[charIdx].HandSlots)
                        {
                            if (IsEligibleSlot(charIdx, slot))
                                candidates.Add(slot);
                        }
                    }
                    if (candidates.Count == 0)
                        return;
                    var count = Math.Min(candidates.Count, Math.Max(1, ContentParameters.ReadInt(parameters, "count", 1)));
                    for (var i = 0; i < count && candidates.Count > 0; i++)
                    {
                        var idx = simulation.DiscardRng.NextInt(0, candidates.Count);
                        ApplyToSlot(candidates[idx]);
                        candidates.RemoveAt(idx);
                    }
                    break;
                }
            case "handcharacter":
                {
                    var resolved = BuffActionParams.HasTargetSelector(parameters)
                        ? CombatTargetSelector.Resolve(simulation, source, parameters)
                        : targets;
                    foreach (var character in ResolvePlayerCharacters(simulation, source, resolved))
                    {
                        var charIdx = IndexOfCharacter(simulation, character);
                        foreach (var slot in character.HandSlots)
                        {
                            if (IsEligibleSlot(charIdx, slot))
                                ApplyToSlot(slot);
                        }
                    }
                    break;
                }
            default:
                for (var charIdx = 0; charIdx < simulation.PlayerTeam.Characters.Count; charIdx++)
                {
                    foreach (var slot in simulation.PlayerTeam.Characters[charIdx].HandSlots)
                    {
                        if (IsEligibleSlot(charIdx, slot))
                            ApplyToSlot(slot);
                    }
                }
                break;
        }
    }

    private static void ExecuteModifyCrescendo(
        CombatSimulation simulation,
        IReadOnlyDictionary<string, object> parameters)
    {
        var hasDecrescendo = parameters.ContainsKey("decrescendoDelta");
        if (hasDecrescendo)
        {
            var decrescendoDelta = ContentParameters.ReadInt(parameters, "decrescendoDelta", 0);
            if (decrescendoDelta != 0)
                simulation.AdvanceDecrescendo(decrescendoDelta);
        }

        if (parameters.ContainsKey("delta") || !hasDecrescendo)
        {
            var delta = ContentParameters.ReadInt(parameters, "delta", 1);
            if (delta != 0)
                simulation.AdvanceCrescendo(delta);
        }
    }

    private static void ExecuteDetonateBuff(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object> parameters)
    {
        var hasBuffId = BuffActionParams.TryGetBuffId(parameters, out var buffId);
        var hasBuffTag = BuffActionParams.TryGetString(parameters, "buffTag", out var buffTag);
        if (!hasBuffId && !hasBuffTag)
            return;

        var resolvedTargets = BuffActionParams.HasTargetSelector(parameters)
            ? CombatTargetSelector.Resolve(simulation, source, parameters)
            : targets;
        var flatDamage = ContentParameters.ReadFloat(parameters, "flatDamage", 0f);
        var baseAttackScale = ContentParameters.ReadFloat(parameters, "baseAttackScale", 0f);
        var damagePerStack = ContentParameters.ReadFloat(parameters, "damagePerStack", 0f);
        var attackScalePerStack = ContentParameters.ReadFloat(parameters, "attackScalePerStack", 0f);
        var consume = !parameters.TryGetValue("consume", out var cVal) ||
                      !bool.TryParse(cVal?.ToString(), out var cFlag) || cFlag;
        var consumeMode = TryGetString(parameters, "consumeMode", out var cmRaw)
            ? cmRaw.Trim().ToLowerInvariant()
            : "all";
        if (!consume)
            consumeMode = "none";
        var kind = ParseEnumParam(parameters, "damageKind", EDamageKind.Elemental);
        var element = ParseEnumParam(parameters, "element", EElement.None);
        // 只有按 DOT 标签引爆时才默认归入持续伤害类别；任意 buffTag 都强制 Dot
        // 会让非 DOT 标签的引爆错误地吃到 DotDamageDealtScale / DotDamageTakenScale。
        var primaryCategory = !parameters.ContainsKey("category") && hasBuffTag &&
                              string.Equals(buffTag, BuiltinBuffTags.Dot, StringComparison.Ordinal)
            ? EDamageCategory.Dot
            : DamageScaling.ResolveDamageCategory(simulation, parameters);
        var categories = DamageScaling.ResolveDamageCategories(simulation, parameters, primaryCategory);
        var settleCategory = categories.Contains(EDamageCategory.Counter) ? EDamageCategory.Counter : categories[0];
        var chainMult = DamageScaling.ChainMultiplier(simulation.CurrentChainBonus);

        foreach (var target in resolvedTargets)
        {
            BuffContainer? container = target.Side == ECombatSide.Enemy && target.Index >= 0 && target.Index < simulation.EnemyTeam.Enemies.Count
                ? simulation.EnemyTeam.Enemies[target.Index].Buffs
                : target.Side == ECombatSide.Player && target.Index >= 0 && target.Index < simulation.PlayerTeam.Characters.Count
                    ? simulation.PlayerTeam.Characters[target.Index].Buffs
                    : null;
            if (container is null)
                continue;

            // 休眠实例不参与引爆：与 BuffContainer.HasTag/FindByTag、钩子派发保持同一口径。
            var matched = container.All
                .Where(instance => instance.Stacks > 0 && !instance.IsDormant &&
                    (!hasBuffId || string.Equals(instance.Def.Id, buffId, StringComparison.Ordinal)) &&
                    (!hasBuffTag || instance.Def.EffectiveTags.Contains(buffTag, StringComparer.Ordinal)))
                .ToArray();
            if (matched.Length == 0)
                continue;

            HashSet<string>? consumedIds = consumeMode == "all" ? new HashSet<string>(StringComparer.Ordinal) : null;
            List<(string BuffId, int RemoveCount)>? halveList = consumeMode == "halve" ? [] : null;
            foreach (var instance in matched)
            {
                var stacks = instance.Stacks;
                // 回合结束等"持有者自触发"的钩子把持有者当作效果来源；此时 DOT 伤害应归属
                // 施加者（记录在实例上），否则 DotDamageDealtScale 会从承伤方读取，
                // 施加者的持续伤害增伤与 onEnemyKilled 击杀归属都会丢失。
                // 主动引爆时来源是引爆者而非持有者，保持引爆者口径。
                var effectSource = instance.Applier is { } applier && source == target ? applier : source;
                var effectAsc = CombatGasBridge.ResolveTargetAsc(simulation, effectSource);
                var effectAttack = effectAsc?.GetCurrentValue(AttributeIds.Attack) ?? 0f;
                var effectDealtScale = (effectAsc?.GetCurrentValue(AttributeIds.DamageDealtScale) ?? 0f) +
                    DamageScaling.ResolveCategoriesDealtBonus(simulation, effectSource, categories);
                var baseDamage = flatDamage + (effectAttack * baseAttackScale) +
                    (stacks * (damagePerStack + (effectAttack * attackScalePerStack)));
                if (baseDamage > 0f)
                {
                    var takenScale = DamagePipeline.ResolveTakenScale(simulation, target, kind, categories);
                    var dealt = baseDamage * DamageScaling.CombineBonuses(effectDealtScale, takenScale) * chainMult;
                    if (simulation.IsInCSkillContext)
                        dealt *= MathF.Max(0f, simulation.CurrentCSkillPowerScale);
                    DamagePipeline.Settle(simulation, effectSource, target, dealt, instance.Def.Id, kind, element, category: settleCategory);
                }

                consumedIds?.Add(instance.Def.Id);
                if (halveList is not null)
                {
                    var keep = stacks / 2;
                    var removeCount = Math.Max(1, stacks - keep);
                    halveList.Add((instance.Def.Id, removeCount));
                }
            }

            if (consumedIds is not null)
            {
                foreach (var consumedId in consumedIds)
                    simulation.Buffs.Dispel(simulation, target, consumedId, null);
            }
            if (halveList is not null)
            {
                foreach (var (halveId, removeCount) in halveList)
                    simulation.Buffs.ConsumeStacks(simulation, target, halveId, removeCount);
            }
        }
    }

    /// <summary>把技能动作直接产生的弹珠事件写入表现队列（不参与物理步进）。</summary>
    private static void EmitMarbleFx(CombatSimulation simulation, IReadOnlyList<MarbleEvent> events) =>
        simulation.Presentation.EmitMarbleFx(events);

    private static MarblePegEffect? TryReadPegEffect(
        IReadOnlyDictionary<string, object> parameters,
        CombatTargetRef source)
    {
        if (!parameters.TryGetValue("pegEffectKind", out var kindObj) || kindObj is null ||
            !Enum.TryParse<EMarblePegEffectKind>(kindObj.ToString(), true, out var kind) ||
            kind == EMarblePegEffectKind.Standard)
        {
            return null;
        }

        var remaining = ContentParameters.ReadInt(parameters, "remainingTurns", 0);
        var combatEffectId = TryGetString(parameters, "combatEffectId", out var eid) ? eid : null;
        var effectId = TryGetString(parameters, "effectId", out var pid)
            ? pid
            : $"peg.{kind.ToString().ToLowerInvariant()}";
        var owner = source.Side == ECombatSide.Player ? source.Index : -1;
        EMarbleBombSize? bombSize = parameters.TryGetValue("bombSize", out var bVal) && bVal is not null &&
                                    Enum.TryParse<EMarbleBombSize>(bVal.ToString(), true, out var parsedBomb)
            ? parsedBomb
            : null;
        var maxTriggersPerTurn = ContentParameters.ReadInt(parameters, "maxTriggersPerTurn", 0);
        var chainCharges = ContentParameters.ReadInt(parameters, "chainCharges", 0);
        MarbleChainSpec? chain = null;
        if (chainCharges > 0)
        {
            var filter = ParseEnumParam(parameters, "chainFilter", EMarbleChainTargetFilter.Random);
            MarbleColor? requiredColor = parameters.TryGetValue("chainColor", out var colorValue) &&
                                         colorValue is not null &&
                                         Enum.TryParse<MarbleColor>(colorValue.ToString(), true, out var parsedColor)
                ? parsedColor
                : null;
            chain = new MarbleChainSpec(
                chainCharges,
                Math.Max(1, ContentParameters.ReadInt(parameters, "chainTargets", 1)),
                filter,
                requiredColor,
                Math.Max(1, ContentParameters.ReadInt(parameters, "chainCountMultiplier", 1)));
        }

        MarblePegSpawnSpec? spawnSpec = null;
        var spawnCharges = 1;
        if (kind == EMarblePegEffectKind.Spawn)
        {
            spawnCharges = Math.Max(1, ContentParameters.ReadInt(parameters, "spawnCharges", 1));
            spawnSpec = new MarblePegSpawnSpec(
                Count: Math.Clamp(ContentParameters.ReadInt(parameters, "spawnCount", 2), 1, MarblePegSpawnSpec.MaxCount),
                Points: Math.Max(0, ContentParameters.ReadInt(parameters, "spawnPoints", 1)),
                RadiusScale: Math.Clamp(ContentParameters.ReadFloat(parameters, "spawnRadiusScale", 0.6f), 0.1f, 1.5f),
                SpreadRadius: MathF.Max(0f, ContentParameters.ReadFloat(parameters, "spawnSpread", 18f)),
                Speed: MathF.Max(0f, ContentParameters.ReadFloat(parameters, "spawnSpeed", 420f)),
                LifetimeSeconds: MathF.Max(0.1f, ContentParameters.ReadFloat(parameters, "spawnLifetimeSeconds", 4f)),
                InheritColor: !parameters.TryGetValue("spawnInheritColor", out var sicVal) ||
                              sicVal is null ||
                              !bool.TryParse(sicVal.ToString(), out var sicFlag) ||
                              sicFlag);
        }

        var defaultPersistent = remaining <= 0 && !(kind == EMarblePegEffectKind.Chain && chain is not null);
        var persistent = parameters.TryGetValue("persistent", out var pVal) && pVal is not null &&
                         bool.TryParse(pVal.ToString(), out var pFlag)
            ? pFlag
            : defaultPersistent;

        return new MarblePegEffect(
            effectId,
            RemainingTriggers: spawnSpec is null ? null : spawnCharges,
            RemainingTurns: remaining > 0 ? remaining : null,
            Persistent: persistent,
            Kind: kind,
            OwnerCharacterIndex: owner,
            CombatEffectId: combatEffectId,
            MaxTriggersPerTurn: Math.Max(0, maxTriggersPerTurn),
            BombSize: bombSize,
            ChainSpec: chain,
            SpawnSpec: spawnSpec);
    }

    private static bool TryParseLaserDirection(string? raw, out EMarbleLaserDirection direction)
    {
        direction = EMarbleLaserDirection.Bottom;
        if (string.IsNullOrWhiteSpace(raw))
            return false;
        if (int.TryParse(raw.Trim(), out var num) && Enum.IsDefined(typeof(EMarbleLaserDirection), num))
        {
            direction = (EMarbleLaserDirection)num;
            return true;
        }

        return Enum.TryParse(raw.Trim(), true, out direction);
    }

    private static TEnum ParseEnumParam<TEnum>(IReadOnlyDictionary<string, object> parameters, string key, TEnum defaultValue)
        where TEnum : struct, Enum
    {
        if (parameters.TryGetValue(key, out var val) && val is not null &&
            Enum.TryParse<TEnum>(val.ToString(), true, out var parsed))
        {
            return parsed;
        }

        return defaultValue;
    }

    /// <summary>解析弹珠特殊改造参数：支持枚举名、逗号分隔名、JSON 数组与中文别名。</summary>
    private static MarbleBallTraits ParseMarbleBallTraits(
        IReadOnlyDictionary<string, object> parameters,
        string key)
    {
        if (!parameters.TryGetValue(key, out var raw) || raw is null)
            return MarbleBallTraits.None;

        var traits = MarbleBallTraits.None;
        if (raw is JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray())
                    traits |= ParseMarbleBallTraitToken(item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString());
                return traits;
            }

            traits |= ParseMarbleBallTraitToken(element.ValueKind == JsonValueKind.String ? element.GetString() : element.ToString());
            return traits;
        }

        if (raw is System.Collections.IEnumerable sequence && raw is not string)
        {
            foreach (var item in sequence)
                traits |= ParseMarbleBallTraitToken(item?.ToString());
            return traits;
        }

        foreach (var token in raw.ToString()?.Split([',', '|', ';'], StringSplitOptions.RemoveEmptyEntries) ?? [])
            traits |= ParseMarbleBallTraitToken(token);
        return traits;
    }

    private static MarbleBallTraits ParseMarbleBallTraitToken(string? raw)
    {
        var token = raw?.Trim();
        if (string.IsNullOrEmpty(token))
            return MarbleBallTraits.None;

        return token.ToLowerInvariant() switch
        {
            "ignoregravity" or "nogravity" or "无重力" or "移除重力" => MarbleBallTraits.IgnoreGravity,
            "ghostthroughpegs" or "ghost" or "幽体" or "穿钉" or "幽体穿钉" => MarbleBallTraits.GhostThroughPegs,
            "voidbound" or "void" or "单球虚无" or "虚无" => MarbleBallTraits.VoidBound,
            _ => Enum.TryParse<MarbleBallTraits>(token, true, out var parsed) ? parsed : MarbleBallTraits.None,
        };
    }

    /// <summary>读取字符串数组或逗号分隔字符串参数（如锚点列表 <c>["topleft","topright"]</c>）。</summary>
    private static List<string> ParseStringList(IReadOnlyDictionary<string, object> parameters, string key)
    {
        var result = new List<string>();
        if (!parameters.TryGetValue(key, out var raw) || raw is null)
            return result;
        if (raw is JsonElement element && element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                    continue;
                var str = item.GetString();
                if (!string.IsNullOrWhiteSpace(str))
                    result.Add(str.Trim());
            }
            return result;
        }
        if (raw is IEnumerable<string> seq)
        {
            foreach (var item in seq)
                if (!string.IsNullOrWhiteSpace(item))
                    result.Add(item.Trim());
            return result;
        }
        foreach (var part in (raw.ToString() ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            result.Add(part);
        return result;
    }

    /// <summary>读取可选正浮点参数；缺失 / 非正 / 非有限时返回 <c>null</c>。</summary>
    private static float? ParseOptionalPositiveFloat(
        IReadOnlyDictionary<string, object> parameters,
        string key)
    {
        if (!parameters.TryGetValue(key, out var raw) || raw is null)
            return null;

        if (raw is JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Number || !element.TryGetDouble(out var jsonValue) ||
                !double.IsFinite(jsonValue) || jsonValue <= 0d)
            {
                return null;
            }
            return (float)jsonValue;
        }

        if (!float.TryParse(raw.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            !float.IsFinite(value) || value <= 0f)
        {
            return null;
        }
        return value;
    }

    #endregion
}