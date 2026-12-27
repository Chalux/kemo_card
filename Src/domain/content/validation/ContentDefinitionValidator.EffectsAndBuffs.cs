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
    private static void ValidateBuffs(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        foreach (var buff in store.Buffs.Values)
        {
            if (buff.MaxStacks < 1)
            {
                errors.Add(new(EContentCategory.Buff, buff.Id, "maxStacks must be >= 1."));
            }

            if (buff.DurationType == EBuffDurationType.Turns && buff.Duration < 1)
            {
                errors.Add(new(EContentCategory.Buff, buff.Id, "duration must be >= 1 for Turns buffs."));
            }

            if (buff.DeferFirstTurnEnd && (buff.DurationType != EBuffDurationType.Turns || buff.StackRule == EBuffStackRule.Add))
                errors.Add(new(EContentCategory.Buff, buff.Id, "deferFirstTurnEnd requires Turns duration with Independent, Refresh or Replace stacking."));

            foreach (var modifier in buff.Modifiers)
            {
                if (store.Attributes.Count > 0 && !store.TryGetAttribute(modifier.AttributeId, out _))
                {
                    errors.Add(new(EContentCategory.Buff, buff.Id, $"Unknown attributeId '{modifier.AttributeId}' in modifier."));
                }

                if (!Enum.IsDefined(modifier.Operation))
                {
                    errors.Add(new(EContentCategory.Buff, buff.Id, $"Unsupported modifier operation '{modifier.Operation}'."));
                }

                var magnitude = modifier.Magnitude;
                if (magnitude.Kind is not (EMagnitudeKind.Scalar or EMagnitudeKind.SetByCaller or
                    EMagnitudeKind.PartyCountScaled or EMagnitudeKind.TeamMaxHealthScaled or
                    EMagnitudeKind.PegColorCountScaled or EMagnitudeKind.TeamMaxHealthStepScaled or
                    EMagnitudeKind.BuffStacksScaled))
                    errors.Add(new(EContentCategory.Buff, buff.Id, $"Unsupported buff magnitude kind '{magnitude.Kind}'."));

                if (!AreMagnitudeNumbersFinite(magnitude))
                {
                    errors.Add(new(EContentCategory.Buff, buff.Id, $"Modifier on '{modifier.AttributeId}' requires finite magnitude numbers."));
                }

                if (magnitude.Kind == EMagnitudeKind.BuffStacksScaled)
                {
                    if (string.IsNullOrWhiteSpace(magnitude.BuffId) || !store.TryGetBuff(magnitude.BuffId, out _))
                    {
                        errors.Add(new(EContentCategory.Buff, buff.Id, $"BuffStacksScaled references unknown buffId '{magnitude.BuffId}'."));
                    }
                }
                else if (magnitude.Kind == EMagnitudeKind.TeamMaxHealthStepScaled && magnitude.Step <= 0f)
                {
                    errors.Add(new(EContentCategory.Buff, buff.Id, "TeamMaxHealthStepScaled requires step > 0."));
                }
                else if (magnitude.Kind == EMagnitudeKind.PegColorCountScaled && magnitude.PerGroup <= 0 && magnitude.Step <= 0f)
                {
                    errors.Add(new(EContentCategory.Buff, buff.Id, "PegColorCountScaled requires perGroup > 0 (or step alias > 0)."));
                }
            }

            foreach (var (_, refs) in buff.Hooks.EnumerateAll())
            {
                ValidateEffectRefs(EContentCategory.Buff, buff.Id, refs, store, errors);
            }

            // 持有者条件（2026-09-26 统一为战斗条件列表）与连携属性注入：
            // 条件写错 = buff 永远休眠，注入写错 = 连携统计静默缺属性，都必须拦下。
            ValidateCombatConditions(EContentCategory.Buff, buff.Id, buff.Conditions, errors);
            foreach (var inject in buff.ChainElementInject)
            {
                if (inject.Add.Count == 0)
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.Buff,
                        buff.Id,
                        "chainElementInject.add 不能为空。"));
                }
            }
        }
    }

    private static bool AreMagnitudeNumbersFinite(MagnitudeDefDto magnitude) =>
        float.IsFinite(magnitude.Scalar) &&
        float.IsFinite(magnitude.Coefficient) &&
        float.IsFinite(magnitude.PerCount) &&
        float.IsFinite(magnitude.Ratio) &&
        float.IsFinite(magnitude.Flat) &&
        float.IsFinite(magnitude.ValuePerStep) &&
        float.IsFinite(magnitude.MaxValue) &&
        float.IsFinite(magnitude.Cap) &&
        float.IsFinite(magnitude.Step) &&
        float.IsFinite(magnitude.ValuePerStack);

    private static void ValidateEffects(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        foreach (var effect in store.Effects.Values)
        {
            if (effect.Kind == EEffectKind.ModifyStat)
                errors.Add(new(EContentCategory.Effect, effect.Id, "ModifyStat is not implemented; use buff modifiers or ApplyGameplayEffect."));
            if (effect.Kind == EEffectKind.ExecuteScript && string.IsNullOrWhiteSpace(effect.ScriptPath))
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.Effect,
                    effect.Id,
                    "ExecuteScript requires scriptPath."));
            }

            if (effect.Kind == EEffectKind.ChainEffects)
            {
                ValidateEffectRefs(EContentCategory.Effect, effect.Id, effect.EffectRefs, store, errors);
            }

            ValidateEffectKindParams(EContentCategory.Effect, effect.Id, effect.Kind, effect.Params, store, errors);

            ValidateCombatConditions(EContentCategory.Effect, effect.Id, effect.Conditions, errors);
            ValidateTargetFilterCondition(EContentCategory.Effect, effect.Id, effect.Params, errors);
            ValidateScaledRuntimeParams(EContentCategory.Effect, effect.Id, effect.Params, errors);
        }
    }

    /// <summary>按效果类型校验该类型在运行期会静默失效的必填参数（定义本体与引用参数覆写共用）。</summary>
    private static void ValidateEffectKindParams(
        EContentCategory category,
        string definitionId,
        EEffectKind kind,
        IReadOnlyDictionary<string, object>? parameters,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        switch (kind)
        {
            case EEffectKind.ApplyBuff:
                ValidateApplyBuffParams(category, definitionId, parameters, store, errors);
                break;
            case EEffectKind.DetonateBuff:
                ValidateDetonateBuffParams(category, definitionId, parameters, store, errors);
                break;
            case EEffectKind.RemoveBuff:
                ValidateBuffRemovalParams(category, definitionId, parameters, store, errors);
                break;
            case EEffectKind.GainOrb:
            case EEffectKind.GainOrbPerPlayedCard:
            case EEffectKind.GainOrbByDeckCount:
                ValidateOrbTypeIdInParams(category, definitionId, parameters, store, errors);
                break;
            case EEffectKind.AttachSlotBuff:
                ValidateAttachSlotParams(category, definitionId, parameters, store, errors);
                break;
            case EEffectKind.SetDomain:
                ValidateGameplayEffectIdParam(category, definitionId, kind.ToString(), parameters, store, errors);
                if (parameters is not null && parameters.ContainsKey("turns"))
                    ValidateOptionalIntRange(category, definitionId, parameters, "turns", minimum: 1, maximum: null, "SetDomain params.turns must be an integer >= 1 (omit for permanent domain).", errors);
                break;
            case EEffectKind.ModifyDrawCount:
                ValidateRequiredIntParam(
                    category, definitionId, parameters, "amount",
                    allowNegative: true, "ModifyDrawCount requires integer params.amount.", errors);
                break;
            case EEffectKind.GainShield:
                ValidateGainShieldParams(category, definitionId, parameters, errors);
                break;
            case EEffectKind.Sacrifice:
                ValidateSacrificeParams(category, definitionId, parameters, errors, kind.ToString());
                break;
            case EEffectKind.DevourLife:
                ValidateSacrificeParams(category, definitionId, parameters, errors, kind.ToString());
                break;
        }
    }

    /// <summary>
    /// 战斗条件（<c>EffectDto.conditions</c> / <c>BuffDto.conditions</c>）必须能在 Combat 域解析：
    /// 运行期对未知 CondType / 非法参数是"条件不通过"的静默失败，写错类型键会让效果永远不触发，
    /// 必须在内容准入阶段拦下。
    /// </summary>
    private static void ValidateCombatConditions(
        EContentCategory category,
        string ownerId,
        IReadOnlyList<ConditionRefDto> conditions,
        List<ContentDefinitionValidationError> errors)
    {
        foreach (var condition in conditions)
        {
            var sourcePath = $"{category}:{ownerId}:conditions.{condition.Kind}";
            if (!ConditionDomains.Combat.TryGet(condition.Kind, out var handler) || handler is null)
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    ownerId,
                    $"Unknown condition kind '{condition.Kind}'."));
                continue;
            }

            var args = JsonSerializer.SerializeToElement(
                condition.Params ?? new Dictionary<string, object>(StringComparer.Ordinal));
            if (!handler.TryParse(args, sourcePath, out _, out var conditionError))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    ownerId,
                    conditionError ?? $"Invalid params for condition '{condition.Kind}'."));
            }
        }
    }

    /// <summary>
    /// 目标筛选（<c>params.targetFilter</c>，2026-09-26 统一）：只允许 <c>self</c> / <c>excludeSelf</c> /
    /// <c>condition</c> 三个键。旧扁平写法（<c>elementAny</c> / <c>raceAny</c> / <c>raceAll</c> / <c>matchAll</c>）
    /// 已删除：运行期遇到未知键会保守回退到 [来源]（旧实现会静默命中全队），必须在准入阶段拒绝，
    /// 否则"筛选子集"会静默失效。
    /// <c>condition</c> 写错在运行期只会让候选全部落选（静默空放），同样必须拦下。
    /// </summary>
    private static void ValidateTargetFilterCondition(
        EContentCategory category,
        string ownerId,
        IReadOnlyDictionary<string, object>? parameters,
        List<ContentDefinitionValidationError> errors)
    {
        if (parameters is null || !parameters.TryGetValue("targetFilter", out var filterValue) || filterValue is null)
            return;

        if (!TryEnumerateObjectProperties(filterValue, out var properties))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                ownerId,
                "params.targetFilter 不是合法对象。"));
            return;
        }

        ConditionRefDto? condition = null;
        foreach (var (name, value) in properties)
        {
            switch (name)
            {
                case "self":
                case "excludeSelf":
                    if (value is not (bool or JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False }))
                    {
                        errors.Add(new ContentDefinitionValidationError(category, ownerId, $"params.targetFilter.{name} 必须是布尔值。"));
                    }
                    break;
                case "condition":
                    condition = TryParseConditionRef(value);
                    if (condition is null)
                    {
                        errors.Add(new ContentDefinitionValidationError(
                            category,
                            ownerId,
                            "params.targetFilter.condition 不是合法对象。"));
                    }

                    break;
                default:
                    errors.Add(new ContentDefinitionValidationError(
                        category,
                        ownerId,
                        $"params.targetFilter 未知参数 '{name}'（可用：self / excludeSelf / condition）。"));
                    break;
            }
        }

        if (condition is null)
            return;

        if (string.IsNullOrWhiteSpace(condition.Kind))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                ownerId,
                "params.targetFilter.condition.kind 不能为空。"));
            return;
        }

        ValidateCombatConditions(category, ownerId, [condition], errors);
    }

    /// <summary>把 <c>targetFilter</c> 的两种形态（JSON 对象 / 程序化字典）统一枚举成 (键, 值)。</summary>
    private static bool TryEnumerateObjectProperties(
        object value,
        out List<(string Name, object Value)> properties)
    {
        switch (value)
        {
            case JsonElement { ValueKind: JsonValueKind.Object } element:
                properties = [.. element.EnumerateObject().Select(property => (property.Name, (object)property.Value))];
                return true;
            case IReadOnlyDictionary<string, object> readOnly:
                properties = [.. readOnly.Select(pair => (pair.Key, pair.Value))];
                return true;
            case IDictionary<string, object> dict:
                properties = [.. dict.Select(pair => (pair.Key, pair.Value))];
                return true;
            default:
                properties = [];
                return false;
        }
    }

    /// <summary>解析单条 <c>condition</c>（对象形态原样序列化再读）；非法 JSON 返回 null。</summary>
    private static ConditionRefDto? TryParseConditionRef(object value)
    {
        try
        {
            var json = value is JsonElement element ? element.GetRawText() : JsonSerializer.Serialize(value);
            return JsonSerializer.Deserialize<ConditionRefDto>(json, ContentDefinitionJson.Options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return null;
        }
    }


    private static void ValidateAttachSlotParams(
        EContentCategory category,
        string definitionId,
        IReadOnlyDictionary<string, object>? parameters,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        var buffId = GetStringParam(parameters, "buffId");
        if (string.IsNullOrWhiteSpace(buffId))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                "AttachSlotBuff requires params.buffId."));
        }
        else if (!store.TryGetBuff(buffId, out _))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                $"Unknown buffId '{buffId}'."));
        }

        var hasExplicitSlot = GetIntParam(parameters, "slotIndex") is >= 0;
        if (!hasExplicitSlot && !IsKnownSlotSelection(parameters))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                "AttachSlotBuff requires a non-negative params.slotIndex or params.slotSelection = \"randomNonEmpty\"/\"random\"/\"all\"."));
        }
        if (parameters is not null && parameters.ContainsKey("timerTurns") && GetIntParam(parameters, "timerTurns") is not > 0)
            errors.Add(new ContentDefinitionValidationError(category, definitionId, "timerTurns must be a positive integer."));
        if (parameters is not null && !string.IsNullOrWhiteSpace(buffId) && store.TryGetBuff(buffId, out var buff) && buff.EffectiveTags.Contains(BuiltinBuffTags.SlotTimer) &&
            (!TryGetFloatMember(parameters, "amount", out var timerDamage) || !float.IsFinite(timerDamage) || timerDamage < 0))
            errors.Add(new ContentDefinitionValidationError(category, definitionId, "Slot timer amount must be finite and non-negative."));
    }

    /// <summary><c>params.slotSelection</c> 取值判定（AttachSlotBuff 的槽位选择写法）。</summary>
    private static bool IsKnownSlotSelection(IReadOnlyDictionary<string, object>? parameters)
    {
        var selection = GetStringParam(parameters, "slotSelection");
        return string.Equals(selection, "randomNonEmpty", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(selection, "random", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(selection, "all", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>充能球授予（效果 / 技能动作）：<c>orbTypeId</c> 必填且必须存在，否则静默不发球。</summary>
    private static void ValidateOrbTypeIdInParams(
        EContentCategory category,
        string definitionId,
        IReadOnlyDictionary<string, object>? parameters,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        var orbTypeId = GetStringParam(parameters, "orbTypeId");
        if (string.IsNullOrWhiteSpace(orbTypeId))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                "GainOrb requires params.orbTypeId."));
            return;
        }

        if (!store.TryGetOrbType(orbTypeId, out _))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                $"Unknown orbTypeId '{orbTypeId}'."));
        }
    }

    /// <summary>驱散类参数校验：<c>buffId</c> 或非空 <c>withTags</c> 至少其一，且 buffId 必须存在。</summary>
    private static void ValidateBuffRemovalParams(
        EContentCategory category,
        string definitionId,
        IReadOnlyDictionary<string, object>? parameters,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        var buffId = GetStringParam(parameters, "buffId");
        var hasTags = GetStringListParam(parameters, "withTags") is { Count: > 0 };

        if (string.IsNullOrWhiteSpace(buffId) && !hasTags)
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                "RemoveBuff requires params.buffId or a non-empty params.withTags."));
            return;
        }

        if (!string.IsNullOrWhiteSpace(buffId) && !store.TryGetBuff(buffId, out _))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                $"Unknown buffId '{buffId}'."));
        }
    }


    private static void ValidateBuffRefs(
        EContentCategory category,
        string definitionId,
        IReadOnlyList<BuffRefDto> buffRefs,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        foreach (var buffRef in buffRefs)
        {
            if (!store.TryGetBuff(buffRef.BuffId, out _))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    definitionId,
                    $"Unknown buffId '{buffRef.BuffId}'."));
            }
        }
    }

    private static void ValidateDetonateBuffParams(
        EContentCategory category,
        string definitionId,
        IReadOnlyDictionary<string, object>? parameters,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        var buffId = GetStringParam(parameters, "buffId");
        var buffTag = GetStringParam(parameters, "buffTag");
        if (string.IsNullOrWhiteSpace(buffId) && string.IsNullOrWhiteSpace(buffTag))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                "DetonateBuff requires params.buffId or params.buffTag."));
            return;
        }

        if (!string.IsNullOrWhiteSpace(buffId) && !store.TryGetBuff(buffId, out _))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                $"Unknown buffId '{buffId}'."));
        }

        if (!string.IsNullOrWhiteSpace(buffTag))
        {
            // 按标签引爆匹配的是 Buff 的 EffectiveTags；标签不存在时整条效果静默空转。
            if (!IsValidGameplayTagString(buffTag))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    definitionId,
                    $"Invalid buffTag '{buffTag}'."));
            }
            else if (!store.Buffs.Values.Any(buff => buff.EffectiveTags.Contains(buffTag, StringComparer.Ordinal)))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    definitionId,
                    $"Unknown buffTag '{buffTag}'."));
            }
        }
    }

    private static void ValidateApplyBuffParams(
        EContentCategory category,
        string definitionId,
        IReadOnlyDictionary<string, object>? parameters,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        var buffId = GetStringParam(parameters, "buffId");
        if (string.IsNullOrWhiteSpace(buffId))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                "ApplyBuff requires params.buffId."));
            return;
        }

        if (!store.TryGetBuff(buffId, out _))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                $"Unknown buffId '{buffId}'."));
        }
    }

    private static void ValidateEffectRefs(
        EContentCategory category,
        string definitionId,
        IReadOnlyList<EffectRefDto> effectRefs,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        foreach (var effectRef in effectRefs)
        {
            if (!store.TryGetEffect(effectRef.EffectId, out var referencedEffect))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    definitionId,
                    $"Unknown effectId '{effectRef.EffectId}'."));
            }
            else if (effectRef.Params is { Count: > 0 })
            {
                // 引用级参数覆写会改写 buffId / withTags / orbTypeId / percent 等关键参数，
                // 必须按合并后的有效参数重新做一次类型校验，避免绕过定义本体的校验。
                var merged = ContentParameters.Merge(referencedEffect.Params, effectRef.Params);
                ValidateEffectKindParams(category, definitionId, referencedEffect.Kind, merged, store, errors);
            }

            // 钩子 ref 的 targetFilter 与运行时参数覆盖同样在准入阶段校验。
            ValidateTargetFilterCondition(category, definitionId, effectRef.Params, errors);
            ValidateScaledRuntimeParams(category, definitionId, effectRef.Params, errors);
        }
    }
}
