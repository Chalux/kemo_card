using System.Text.Json;
using KemoCard.Domain.Condition;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Gas;
using KemoCard.Domain.Gas.Executions;
using KemoCard.Frame.Condition;
using KemoCard.Frame.Content;
using KemoCard.Frame.Gas;

namespace KemoCard.Domain.Content;
public sealed partial class ContentDefinitionValidator
{
    private static void ValidateCards(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        foreach (var card in store.Cards.Values)
        {
            if (card.Cost < 0)
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.Card,
                    card.Id,
                    "cost must be >= 0."));
            }

            if (card.TargetCount < 1)
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.Card,
                    card.Id,
                    "targetCount must be >= 1."));
            }

            const int knownElementMask =
                (int)(EElement.Red | EElement.Blue | EElement.Green | EElement.Yellow);
            if ((card.Element & ~knownElementMask) != 0)
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.Card,
                    card.Id,
                    $"element ({card.Element}) must be a bitmask of defined EElement values."));
            }

            if (card.Stats is { Attributes: { } statsAttributes })
            {
                foreach (var (attributeId, value) in statsAttributes)
                {
                    if (!float.IsFinite(value))
                    {
                        errors.Add(new ContentDefinitionValidationError(
                            EContentCategory.Card,
                            card.Id,
                            $"stats.attributes.{attributeId} must be finite."));
                    }

                    if (store.Attributes.Count > 0 && !IsKnownStatAttribute(store, attributeId))
                    {
                        errors.Add(new ContentDefinitionValidationError(
                            EContentCategory.Card,
                            card.Id,
                            $"Unknown attributeId '{attributeId}' in stats.attributes."));
                    }
                }
            }

            ValidateSkillRefs(EContentCategory.Card, card.Id, card.SkillRefs, store, errors);
            ValidateCombatConditions(EContentCategory.Card, card.Id, card.PlayConditions, errors);
            foreach (var mod in card.CostModifiers)
                ValidateCombatConditions(EContentCategory.Card, card.Id, mod.Conditions, errors);
        }
    }

    private static void ValidateSkills(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        var cSkillIds = store.Characters.Values
            .Select(character => character.CSkillId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.Ordinal);

        foreach (var skill in store.Skills.Values)
        {
            if (skill.EnemyRandomTargetRepeats < 1 || skill.EnemyRandomTargetRepeats > 100 ||
                (skill.EnemyRandomTargetRepeats > 1 && (skill.TargetOverride?.Scope != ETargetScope.RandomN ||
                 skill.TargetOverride.TargetCount != 1 || skill.TargetOverride.Side != ETargetSide.Enemy)))
                errors.Add(new(EContentCategory.Skill, skill.Id, "enemyRandomTargetRepeats requires 1..100 repeats and an Enemy RandomN target with targetCount 1."));
            if (skill.ActionRefs.Count > 0)
            {
                ValidateActionRefs(EContentCategory.Skill, skill.Id, skill.ActionRefs, store, errors);
                if (cSkillIds.Contains(skill.Id))
                    ValidateCSkillPayloadPhases(EContentCategory.Skill, skill.Id, skill.ActionRefs, store, errors);
            }
            else
            {
                ValidateEffectRefs(
                    EContentCategory.Skill,
                    skill.Id,
                    skill.EffectRefs,
                    store,
                    errors);
            }
        }
    }


    private static void ValidateSkillActions(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        foreach (var action in store.SkillActions.Values)
        {
            if (action.Kind == ESkillActionKind.ExecuteScript && string.IsNullOrWhiteSpace(action.ScriptPath))
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.SkillAction,
                    action.Id,
                    "ExecuteScript requires scriptPath."));
            }

            if (action.Kind == ESkillActionKind.ChainActions)
            {
                ValidateActionRefs(EContentCategory.SkillAction, action.Id, action.ActionRefs, store, errors);
            }

            ValidateSkillActionKindParams(EContentCategory.SkillAction, action.Id, action.Kind, action.Params, store, errors);

            ValidateScaledRuntimeParams(EContentCategory.SkillAction, action.Id, action.Params, errors);
            ValidateTargetFilterCondition(EContentCategory.SkillAction, action.Id, action.Params, errors);
        }
    }

    private static void ValidateSkillActionKindParams(
        EContentCategory category,
        string definitionId,
        ESkillActionKind kind,
        IReadOnlyDictionary<string, object>? parameters,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        switch (kind)
        {
            case ESkillActionKind.ApplyBuff:
                ValidateApplyBuffParams(category, definitionId, parameters, store, errors);
                break;
            case ESkillActionKind.DetonateBuff:
                ValidateDetonateBuffParams(category, definitionId, parameters, store, errors);
                break;
            case ESkillActionKind.RemoveBuff:
                ValidateBuffRemovalParams(category, definitionId, parameters, store, errors);
                break;
            case ESkillActionKind.GainOrb:
                ValidateOrbTypeIdInParams(category, definitionId, parameters, store, errors);
                break;
            case ESkillActionKind.AttachSlotBuff:
                ValidateAttachSlotParams(category, definitionId, parameters, store, errors);
                break;
            case ESkillActionKind.ApplyGameplayEffect:
            case ESkillActionKind.RemoveGameplayEffect:
            case ESkillActionKind.SetDomain:
                ValidateGameplayEffectIdParam(category, definitionId, kind.ToString(), parameters, store, errors);
                if (kind == ESkillActionKind.SetDomain && parameters is not null && parameters.ContainsKey("turns"))
                {
                    ValidateOptionalIntRange(
                        category, definitionId, parameters, "turns", minimum: 1, maximum: null,
                        "SetDomain params.turns must be an integer >= 1 (omit for permanent domain).", errors);
                }
                break;
            case ESkillActionKind.SummonEnemy:
                ValidateSummonParams(category, definitionId, parameters, store, errors);
                break;
            case ESkillActionKind.ModifyDrawCount:
                ValidateRequiredIntParam(
                    category, definitionId, parameters, "amount",
                    allowNegative: true, "ModifyDrawCount requires integer params.amount.", errors);
                break;
            case ESkillActionKind.GainShield:
                ValidateGainShieldParams(category, definitionId, parameters, errors);
                break;
            case ESkillActionKind.Sacrifice:
            case ESkillActionKind.DevourLife:
                ValidateSacrificeParams(category, definitionId, parameters, errors, kind.ToString());
                break;
        }
    }

    /// <summary>
    /// 2026-09-21 新增的"参数化机制"取值校验。这些参数在运行期对非法 / 缺失一律<b>静默退化</b>：
    /// <list type="bullet">
    /// <item><c>attackScaleFromOrbs</c> 漏写或写错 <c>maxBonus</c> ⇒ <c>attackScale</c> 恒为 1（参数完全无效，卡面伤害静默变低）；</item>
    /// <item><c>tiers</c> 结构写错 ⇒ 一个球都不发；</item>
    /// <item><c>perCard</c> / <c>offset</c> / <c>elementMask</c> 非数字 ⇒ 回落缺省；</item>
    /// <item><c>oncePerTurn</c> 非布尔 ⇒ 恒为 false（"每回合仅 1 次"失效，被动每张牌都触发）。</item>
    /// <item><c>oncePerWave</c> 非布尔 ⇒ 恒为 false（"每阶层仅 1 次"失效）。</item>
    /// <item><c>count</c>（SetActionCount）非整数 ⇒ 回落 2；<c>turns</c>（SetDomain）非整数 ⇒ 领域不自动收起。</item>
    /// <item><c>slotIndex</c>（DiscardSlot / 暴风载荷）非整数 ⇒ 弃不掉任何牌；<c>adjacentSlots</c> 同理。</item>
    /// <item><c>AttackCount</c> / <c>AttackCountMinusDiscard</c> 非整数 ⇒ 次数回落 1（"打 N 次"静默变成打 1 次）；
    /// <c>AttackCountByChain</c> 非布尔 ⇒ 恒为 false（"按连携人数打"静默变成固定 1 次）。</item>
    /// <item><c>costThreshold</c> / <c>perExcessCostStacks</c> 非整数 ⇒ 高阶溢价静默失效或全卡生效；
    /// <c>perExcessCostDamageScale</c> 非数字 ⇒ 高费增伤恒为 0。</item>
    /// </list>
    /// 与 <c>damageType</c> / 效果条件的校验同口径：这类"静默失败"必须在内容准入阶段拦下。
    /// </summary>

    private static void ValidateSkillRefs(
        EContentCategory category,
        string definitionId,
        IReadOnlyList<SkillRefDto> skillRefs,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        foreach (var skillRef in skillRefs)
        {
            if (!store.TryGetSkill(skillRef.SkillId, out _))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    definitionId,
                    $"Unknown skillId '{skillRef.SkillId}'."));
            }
        }
    }


    private static void ValidateActionRefs(
        EContentCategory category,
        string definitionId,
        IReadOnlyList<SkillActionRefDto> actionRefs,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        foreach (var actionRef in actionRefs)
        {
            if (!store.TryGetSkillAction(actionRef.ActionId, out var referencedAction))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    definitionId,
                    $"Unknown actionId '{actionRef.ActionId}'."));
            }
            else if (actionRef.Params is { Count: > 0 })
            {
                var merged = ContentParameters.Merge(referencedAction.Params, actionRef.Params);
                ValidateSkillActionKindParams(category, definitionId, referencedAction.Kind, merged, store, errors);
            }

            ValidateTargetFilterCondition(category, definitionId, actionRef.Params, errors);
            ValidateScaledRuntimeParams(category, definitionId, actionRef.Params, errors);
        }
    }

    /// <summary>
    /// C 技两段结算要求每个载荷能明确落到 Support / Damage。链式动作按子动作展开；
    /// 复合 GE（伤害 + Modifier / 领域 Buff / 非伤害执行）无法安全分相，必须显式声明 payloadPhase。
    /// </summary>
    private static void ValidateCSkillPayloadPhases(
        EContentCategory category,
        string definitionId,
        IReadOnlyList<SkillActionRefDto> actionRefs,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors,
        int depth = 0)
    {
        if (depth > 32)
            return;

        foreach (var actionRef in actionRefs)
        {
            if (actionRef.PayloadPhase != EPayloadPhase.Auto ||
                !store.TryGetSkillAction(actionRef.ActionId, out var action))
            {
                continue;
            }

            if (action.Kind == ESkillActionKind.ChainActions)
            {
                ValidateCSkillPayloadPhases(category, definitionId, action.ActionRefs, store, errors, depth + 1);
                continue;
            }

            if (action.Kind != ESkillActionKind.ApplyGameplayEffect)
                continue;

            if (TryGetMergedGameplayEffect(action.Params, actionRef.Params, store, out var gameplayEffect) &&
                HasMixedExecutions(gameplayEffect))
            {
                errors.Add(new(
                    category,
                    definitionId,
                    $"C-skill payload GE '{gameplayEffect.Id}' mixes damage and support; set payloadPhase on the actionRef."));
            }
        }
    }

    /// <summary>合并动作定义与引用参数后解析 GE；供分相 / 引用校验共用。</summary>
    private static bool TryGetMergedGameplayEffect(
        Dictionary<string, object>? actionParams,
        Dictionary<string, object>? refParams,
        GameDefinitionStore store,
        out GameplayEffectDefDto gameplayEffect)
    {
        var merged = ContentParameters.Merge(actionParams, refParams);
        var gameplayEffectId = merged.TryGetValue("gameplayEffectId", out var rawValue)
            ? rawValue?.ToString()
            : null;
        gameplayEffect = null!;
        return !string.IsNullOrWhiteSpace(gameplayEffectId) &&
            store.TryGetGameplayEffect(gameplayEffectId, out gameplayEffect);
    }

    /// <summary>GE 是否同时包含伤害与非伤害载荷（运行期无法安全分相）。</summary>
    private static bool HasMixedExecutions(GameplayEffectDefDto gameplayEffect)
    {
        var hasDamage = gameplayEffect.Executions.Any(execution =>
            string.Equals(execution.Kind, DamageExecution.DamageKind, StringComparison.OrdinalIgnoreCase));
        var hasSupport = gameplayEffect.Modifiers.Count > 0 ||
            gameplayEffect.DomainBuffRefs.Count > 0 ||
            gameplayEffect.Executions.Any(execution =>
                !string.Equals(execution.Kind, DamageExecution.DamageKind, StringComparison.OrdinalIgnoreCase));
        return hasDamage && hasSupport;
    }

}
