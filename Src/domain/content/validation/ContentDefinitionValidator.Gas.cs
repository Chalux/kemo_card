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
    private static void ValidateGameplayTags(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        foreach (var gameplayTag in store.GameplayTags.Values.OrderBy(static tag => tag.Id, StringComparer.Ordinal))
        {
            if (!IsValidGameplayTagString(gameplayTag.Id))
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.GameplayTag,
                    gameplayTag.Id,
                    $"Invalid gameplay tag id '{gameplayTag.Id}'."));
            }

            if (!string.IsNullOrWhiteSpace(gameplayTag.Parent))
            {
                if (!IsValidGameplayTagString(gameplayTag.Parent!))
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.GameplayTag,
                        gameplayTag.Id,
                        $"Invalid gameplay tag parent '{gameplayTag.Parent}'."));
                }
                else if (!store.TryGetGameplayTag(gameplayTag.Parent!, out _))
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.GameplayTag,
                        gameplayTag.Id,
                        $"Unknown gameplay tag parent '{gameplayTag.Parent}'."));
                }
                else
                {
                    var seen = new HashSet<string>(StringComparer.Ordinal) { gameplayTag.Id };
                    var current = gameplayTag.Parent;
                    while (!string.IsNullOrWhiteSpace(current) &&
                           store.TryGetGameplayTag(current, out var parentTag))
                    {
                        if (!seen.Add(current))
                        {
                            errors.Add(new ContentDefinitionValidationError(
                                EContentCategory.GameplayTag,
                                gameplayTag.Id,
                                $"Gameplay tag parent cycle detected at '{current}'."));
                            break;
                        }

                        current = parentTag.Parent;
                    }
                }
            }
        }
    }

    private static void ValidateGameplayEffects(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        foreach (var gameplayEffect in store.GameplayEffects.Values)
        {
            if (!float.IsFinite(gameplayEffect.LifestealScale) || gameplayEffect.LifestealScale < 0f)
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.GameplayEffect,
                    gameplayEffect.Id,
                    "lifestealScale must be finite and not negative."));
            }

            ValidateDamageExecutions(gameplayEffect, store, errors);
            ValidateBuffRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.DomainBuffRefs, store, errors);
            foreach (var reference in gameplayEffect.DomainBuffRefs)
                if (store.TryGetBuff(reference.BuffId, out var domainBuff) &&
                    (domainBuff.DurationType != EBuffDurationType.Permanent || domainBuff.ApplyScope != EBuffApplyScope.Self ||
                        domainBuff.EffectiveTags.Any(tag => tag.StartsWith("slot.", StringComparison.Ordinal))))
                    errors.Add(new(EContentCategory.GameplayEffect, gameplayEffect.Id,
                        $"Domain buff '{reference.BuffId}' must be permanent, applyScope Self, and not a slot effect."));

            foreach (var modifier in gameplayEffect.Modifiers)
            {
                if (!store.TryGetAttribute(modifier.AttributeId, out _))
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.GameplayEffect,
                        gameplayEffect.Id,
                        $"Unknown attributeId '{modifier.AttributeId}' in modifier."));
                }

                if (!Enum.IsDefined(modifier.Operation))
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.GameplayEffect,
                        gameplayEffect.Id,
                        $"Unsupported modifier operation '{modifier.Operation}'."));
                }

                if (modifier.Magnitude.Kind is not (EMagnitudeKind.Scalar or EMagnitudeKind.SetByCaller or EMagnitudeKind.AttributeBased))
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.GameplayEffect,
                        gameplayEffect.Id,
                        $"Unsupported gameplay effect magnitude kind '{modifier.Magnitude.Kind}'."));
                }

                if (!AreMagnitudeNumbersFinite(modifier.Magnitude))
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.GameplayEffect,
                        gameplayEffect.Id,
                        $"Modifier on '{modifier.AttributeId}' requires finite scalar/coefficient."));
                }

                if (modifier.Magnitude.Kind == EMagnitudeKind.AttributeBased)
                {
                    if (string.IsNullOrWhiteSpace(modifier.Magnitude.AttributeId))
                    {
                        errors.Add(new ContentDefinitionValidationError(
                            EContentCategory.GameplayEffect,
                            gameplayEffect.Id,
                            "AttributeBased magnitude requires attributeId."));
                    }
                    else if (store.Attributes.Count > 0 && !store.TryGetAttribute(modifier.Magnitude.AttributeId, out _))
                    {
                        errors.Add(new ContentDefinitionValidationError(
                            EContentCategory.GameplayEffect,
                            gameplayEffect.Id,
                            $"Unknown AttributeBased attributeId '{modifier.Magnitude.AttributeId}'."));
                    }
                }
            }

            // Hooks 里的 actionId 此前完全没有校验：悬空引用会静默入库，直到运行期才无声失效。
            ValidateActionRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.Hooks.OnApply, store, errors);
            ValidateActionRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.Hooks.OnTurnStart, store, errors);
            ValidateActionRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.Hooks.OnTurnEnd, store, errors);
            ValidateActionRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.Hooks.OnStackChanged, store, errors);
            ValidateActionRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.Hooks.OnRemove, store, errors);

            // 注意：GameplayTags.Count > 0 这个守卫是「出货内容尚未提供 tags 定义」的临时兼容，
            // 不是正确语义（tag 表为空时任何 tag 引用必然非法）。补齐 tags 内容后才可去掉，
            // 否则会立刻把现有带 grantedTags 的定义全部判非法并剔除。
            if (store.GameplayTags.Count > 0)
            {
                ValidateGameplayTagRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.GrantedTags, store, errors);
                ValidateGameplayTagRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.ApplicationRequiredTags, store, errors);
                ValidateGameplayTagRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.ApplicationBlockedTags, store, errors);
                ValidateGameplayTagRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.OngoingRequiredTags, store, errors);
                ValidateGameplayTagRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.ImmunityTags, store, errors);
                ValidateGameplayTagRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.RemoveEffectsWithTags, store, errors);
            }
        }
    }

    /// <summary>
    /// 伤害执行的 <c>damageType</c> / <c>element</c> 必须可解析：运行期 <c>DamageTypeParser</c> 对未知取值
    /// 是"回落物理无属性"的静默行为，写错一个字母就会让伤害按统一 Attack − Defense 结算，必须在内容准入阶段拦下。
    /// </summary>
    private static void ValidateDamageExecutions(
        GameplayEffectDefDto gameplayEffect,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        foreach (var execution in gameplayEffect.Executions)
        {
            if (!string.Equals(execution.Kind, DamageExecution.DamageKind, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!float.IsFinite(execution.AttackScale))
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.GameplayEffect,
                    gameplayEffect.Id,
                    "Damage execution attackScale must be finite."));
            }

            if (!string.IsNullOrWhiteSpace(execution.AttackAttribute) &&
                store.Attributes.Count > 0 &&
                !store.TryGetAttribute(execution.AttackAttribute, out _))
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.GameplayEffect,
                    gameplayEffect.Id,
                    $"Unknown damage execution attackAttribute '{execution.AttackAttribute}'."));
            }

            if (DamageTypeParser.TryParse(execution.DamageType, execution.Element, out _, out var error))
            {
                continue;
            }

            errors.Add(new ContentDefinitionValidationError(
                EContentCategory.GameplayEffect,
                gameplayEffect.Id,
                error ?? "Invalid damageType/element on Damage execution."));
        }
    }


    private static void ValidateGameplayEffectIdParam(
        EContentCategory category,
        string definitionId,
        string kindName,
        IReadOnlyDictionary<string, object>? parameters,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        var gameplayEffectId = GetStringParam(parameters, "gameplayEffectId");
        if (string.IsNullOrWhiteSpace(gameplayEffectId))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                $"{kindName} requires params.gameplayEffectId."));
        }
        else if (!store.TryGetGameplayEffect(gameplayEffectId, out _))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                $"Unknown gameplayEffectId '{gameplayEffectId}'."));
        }
    }

    private static void ValidateGameplayTagRefs(
        EContentCategory category,
        string definitionId,
        IReadOnlyList<string> tags,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        foreach (var gameplayTag in tags)
        {
            if (!IsValidGameplayTagString(gameplayTag))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    definitionId,
                    $"Invalid gameplay tag '{gameplayTag}'."));
                continue;
            }

            if (!store.TryGetGameplayTag(gameplayTag, out _))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    definitionId,
                    $"Unknown gameplay tag '{gameplayTag}'."));
            }
        }
    }

    private static bool IsValidGameplayTagString(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return false;
        }

        if (tag.StartsWith(".", StringComparison.Ordinal) || tag.EndsWith(".", StringComparison.Ordinal))
        {
            return false;
        }

        if (tag.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var ch in tag)
        {
            if (char.IsLetterOrDigit(ch) || ch == '.' || ch == '_' || ch == '-')
            {
                continue;
            }

            return false;
        }

        return true;
    }


    private static readonly Dictionary<string, string> LegacyStatAttributeAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["hpCap"] = AttributeIds.MaxHealth,
        ["maxHp"] = AttributeIds.MaxHealth,
        ["attack"] = AttributeIds.Attack,
        ["defense"] = AttributeIds.Defense,
        ["physicalAttack"] = AttributeIds.Attack,
        ["magicAttack"] = AttributeIds.Attack,
        ["physicalDefense"] = AttributeIds.Defense,
        ["magicDefense"] = AttributeIds.Defense,
        ["healPower"] = AttributeIds.HealPower,
        ["maxEnergy"] = AttributeIds.MaxEnergy,
        ["initialEnergy"] = AttributeIds.InitialEnergy,
    };

    private static bool IsKnownStatAttribute(GameDefinitionStore store, string attributeId)
    {
        if (store.TryGetAttribute(attributeId, out _))
        {
            return true;
        }

        return LegacyStatAttributeAliases.TryGetValue(attributeId, out var mapped) &&
            store.TryGetAttribute(mapped, out _);
    }
}
