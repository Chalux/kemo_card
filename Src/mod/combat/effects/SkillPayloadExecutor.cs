using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Gas.Executions;
using KemoCard.Mod.Combat.Runtime;

namespace KemoCard.Mod.Combat.Effects;

/// <summary>技能载荷执行与引用参数覆盖；Action 载荷优先于兼容 Effect 载荷。</summary>
internal static class SkillPayloadExecutor
{
    /// <summary>链式载荷展开的防御性深度上限；内容准入已拒绝环，这里兜底热更 / 手写内容。</summary>
    private const int MaxPayloadChainDepth = 32;

    public static void Execute(
        CombatSimulation simulation,
        SkillDto skill,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object>? skillParams = null) =>
        ExecuteCore(simulation, skill, source, targets, skillParams, phase: null);

    /// <summary>
    /// 分阶段执行技能：<see cref="EPayloadPhase.Support"/> 先于 <see cref="EPayloadPhase.Damage"/>。
    /// C 技结算用两段调用，保证所有 C 技的 Buff / 护盾 / 资源先生效，再统一结算伤害。
    /// </summary>
    public static void ExecutePhase(
        CombatSimulation simulation,
        SkillDto skill,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        bool damagePhase,
        IReadOnlyDictionary<string, object>? skillParams = null) =>
        ExecuteCore(
            simulation,
            skill,
            source,
            targets,
            skillParams,
            damagePhase ? EPayloadPhase.Damage : EPayloadPhase.Support);

    /// <summary>
    /// 统一执行入口：<paramref name="phase"/> 为 null 时按原顺序执行全部载荷；
    /// 否则只执行解析到该阶段的载荷，并递归展开链式动作 / 效果。
    /// </summary>
    private static void ExecuteCore(
        CombatSimulation simulation,
        SkillDto skill,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object>? skillParams,
        EPayloadPhase? phase)
    {
        using var scope = simulation.EffectBudget.TryEnter();
        if (scope is null)
            return;
        var repeats = source.Side == ECombatSide.Enemy ? Math.Clamp(skill.EnemyRandomTargetRepeats, 1, 100) : 1;
        var previousAbsorbed = simulation.LastAbsorbedPegCount;
        try
        {
            for (var repeat = 0; repeat < repeats; repeat++)
            {
                simulation.LastAbsorbedPegCount = 0;
                if (repeat > 0)
                    targets = CombatTargetResolver.ResolveEnemySkillTargets(simulation, skill, source.Index);
                if (skill.ActionRefs.Count > 0)
                {
                    foreach (var actionRef in skill.ActionRefs)
                        ExecuteActionRef(simulation, actionRef, source, targets, skillParams, phase, depth: 0);
                }
                else
                {
                    foreach (var effectRef in skill.EffectRefs)
                        ExecuteEffectRef(simulation, effectRef, source, targets, skillParams, phase, depth: 0);
                }
            }
        }
        finally
        {
            simulation.LastAbsorbedPegCount = previousAbsorbed;
        }
    }

    private static void ExecuteActionRef(
        CombatSimulation simulation,
        SkillActionRefDto actionRef,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object>? skillParams,
        EPayloadPhase? phase,
        int depth)
    {
        if (depth > MaxPayloadChainDepth ||
            !simulation.Definitions.Store.TryGetSkillAction(actionRef.ActionId, out var action))
        {
            return;
        }

        if (phase is null)
        {
            simulation.EffectExecutor.ExecuteSkillActionRef(actionRef, simulation, source, targets, skillParams);
            return;
        }

        var resolved = ResolveActionPhase(simulation, action, actionRef, skillParams);
        if (resolved is null)
        {
            // 链式动作不整体分相：逐子动作展开，保证 Buff 与伤害不会被绑在同一阶段。
            foreach (var child in action.ActionRefs)
                ExecuteActionRef(simulation, child, source, targets, skillParams, phase, depth + 1);
            return;
        }

        if (resolved == phase)
            simulation.EffectExecutor.ExecuteSkillActionRef(actionRef, simulation, source, targets, skillParams);
    }

    private static void ExecuteEffectRef(
        CombatSimulation simulation,
        EffectRefDto effectRef,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets,
        IReadOnlyDictionary<string, object>? skillParams,
        EPayloadPhase? phase,
        int depth)
    {
        if (depth > MaxPayloadChainDepth ||
            !simulation.Definitions.Store.TryGetEffect(effectRef.EffectId, out var effect))
        {
            return;
        }

        if (phase is null)
        {
            simulation.EffectExecutor.ExecuteEffectRef(effectRef, simulation, source, targets, skillParams);
            return;
        }

        var resolved = ResolveEffectPhase(effect, effectRef, skillParams);
        if (resolved is null)
        {
            // 链式容器自身也要过条件与目标筛选（与整条 ExecuteEffectRef 通道一致），再按阶段展开子效果。
            if (!simulation.EffectExecutor.TryResolvePhaseContainerTargets(
                    effect, effectRef, simulation, source, targets, skillParams, out var containerTargets))
            {
                return;
            }

            foreach (var child in effect.EffectRefs)
                ExecuteEffectRef(simulation, child, source, containerTargets, skillParams, phase, depth + 1);
            return;
        }

        if (resolved == phase)
            simulation.EffectExecutor.ExecuteEffectRef(effectRef, simulation, source, targets, skillParams);
    }

    /// <summary>返回 null 表示该引用是链式容器，调用方应展开子引用分相执行。</summary>
    private static EPayloadPhase? ResolveActionPhase(
        CombatSimulation simulation,
        SkillActionDto action,
        SkillActionRefDto actionRef,
        IReadOnlyDictionary<string, object>? skillParams)
    {
        if (actionRef.PayloadPhase != EPayloadPhase.Auto)
            return actionRef.PayloadPhase;
        if (action.Kind == ESkillActionKind.ChainActions)
            return null;

        return action.Kind switch
        {
            ESkillActionKind.ModifyMarbleBoard when IsAbsorb(action.Params, actionRef.Params, skillParams) => EPayloadPhase.Damage,
            ESkillActionKind.FireLaser or ESkillActionKind.DetonateBuff => EPayloadPhase.Damage,
            // 脚本载荷语义不透明：默认按 Support 执行；脚本内含伤害时必须在内容里声明 payloadPhase。
            ESkillActionKind.ExecuteScript => EPayloadPhase.Support,
            ESkillActionKind.ApplyGameplayEffect =>
                ResolveGameplayEffectPhase(simulation, action, actionRef, skillParams),
            _ => EPayloadPhase.Support,
        };
    }

    /// <summary>返回 null 表示该引用是链式容器，调用方应展开子引用分相执行。</summary>
    private static EPayloadPhase? ResolveEffectPhase(
        EffectDto effect, EffectRefDto effectRef, IReadOnlyDictionary<string, object>? skillParams)
    {
        if (effectRef.PayloadPhase != EPayloadPhase.Auto)
            return effectRef.PayloadPhase;
        if (effect.Kind == EEffectKind.ChainEffects)
            return null;

        return effect.Kind switch
        {
            // 吸收与按吸收数量结算的伤害必须处于同一次载荷，不能在 C 技辅助阶段提前消费撞钉。
            EEffectKind.ModifyMarbleBoard when IsAbsorb(effect.Params, effectRef.Params, skillParams) => EPayloadPhase.Damage,
            EEffectKind.Damage or EEffectKind.FireLaser or EEffectKind.DetonateBuff => EPayloadPhase.Damage,
            // 脚本载荷语义不透明：默认按 Support 执行；脚本内含伤害时必须在内容里声明 payloadPhase。
            _ => EPayloadPhase.Support,
        };
    }

    private static bool IsAbsorb(
        IReadOnlyDictionary<string, object>? defaults,
        IReadOnlyDictionary<string, object>? overrides,
        IReadOnlyDictionary<string, object>? skillParams)
    {
        var op = skillParams?.GetValueOrDefault("op") ?? overrides?.GetValueOrDefault("op") ?? defaults?.GetValueOrDefault("op");
        return string.Equals(op?.ToString()?.Trim(), "absorbPegs", StringComparison.OrdinalIgnoreCase);
    }

    private static EPayloadPhase ResolveGameplayEffectPhase(
        CombatSimulation simulation,
        SkillActionDto action,
        SkillActionRefDto actionRef,
        IReadOnlyDictionary<string, object>? skillParams)
    {
        var mergedParams = ContentParameters.Merge(action.Params, actionRef.Params, skillParams);
        var gameplayEffectId = ReadString(mergedParams, "gameplayEffectId");
        if (string.IsNullOrWhiteSpace(gameplayEffectId) ||
            !simulation.Definitions.Store.TryGetGameplayEffect(gameplayEffectId, out var gameplayEffect))
        {
            return EPayloadPhase.Support;
        }

        var hasDamage = false;
        // GE 的 Modifier / 领域 Buff 也属于非伤害载荷；与伤害执行并存时同样无法安全分相。
        var hasSupport = gameplayEffect.Modifiers.Count > 0 || gameplayEffect.DomainBuffRefs.Count > 0;
        foreach (var execution in gameplayEffect.Executions)
        {
            if (string.Equals(execution.Kind, DamageExecution.DamageKind, StringComparison.Ordinal))
                hasDamage = true;
            else
                hasSupport = true;
        }

        // 复合 GE（伤害 + 非伤害执行）无法安全拆分：默认按 Support 执行，
        // 内容应通过 actionRef.payloadPhase 显式声明；校验器会拒绝未声明的复合 GE。
        return hasDamage && !hasSupport ? EPayloadPhase.Damage : EPayloadPhase.Support;
    }

    private static string? ReadString(IReadOnlyDictionary<string, object>? parameters, string key)
    {
        if (parameters is null || !parameters.TryGetValue(key, out var value) || value is null)
            return null;
        var text = value.ToString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }
}