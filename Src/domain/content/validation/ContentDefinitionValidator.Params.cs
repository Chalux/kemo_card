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
    private static void ValidateScaledRuntimeParams(
        EContentCategory category,
        string definitionId,
        Dictionary<string, object>? parameters,
        List<ContentDefinitionValidationError> errors)
    {
        if (parameters is null || parameters.Count == 0)
        {
            return;
        }

        if (parameters.TryGetValue("perCard", out var perCardRaw) && perCardRaw is null)
        {
            errors.Add(new ContentDefinitionValidationError(category, definitionId, "params.perCard must be an integer."));
        }
        ValidateIntParam(category, definitionId, parameters, "perCard", errors, allowNegative: false);
        ValidateIntParam(category, definitionId, parameters, "offset", errors, allowNegative: true);
        ValidateIntParam(category, definitionId, parameters, "elementMask", errors, allowNegative: false);
        ValidateIntParam(category, definitionId, parameters, "count", errors, allowNegative: false);
        ValidateIntParam(category, definitionId, parameters, "turns", errors, allowNegative: false);
        ValidateIntParam(category, definitionId, parameters, "slotIndex", errors, allowNegative: false);
        ValidateIntParam(category, definitionId, parameters, "adjacentSlots", errors, allowNegative: false);
        // 高费溢价（2026-12-08）：阈值与每超出 1 费的叠层数都必须是非负整数；
        // 拼错阈值会静默回落 0，让所有卡都吃到超额叠层加成。
        ValidateIntParam(category, definitionId, parameters, "costThreshold", errors, allowNegative: false);
        ValidateIntParam(category, definitionId, parameters, "perExcessCostStacks", errors, allowNegative: false, maximum: 100);
        ValidateNumberParam(category, definitionId, parameters, "perExcessCostDamageScale", errors, allowNegative: true);
        // [祝福] 治疗倍率与颜色缩放 C 技系数：非数字 / 组大小非法都只会静默退化。
        ValidateIntParam(category, definitionId, parameters, "blessingCostThreshold", errors, allowNegative: true);
        ValidateNumberParam(category, definitionId, parameters, "blessingMultiplier", errors, allowNegative: false);
        ValidateOptionalIntRange(category, definitionId, parameters, "scalePegGroupSize", minimum: 1, maximum: null,
            "params.scalePegGroupSize must be >= 1.", errors);
        ValidateNumberParam(category, definitionId, parameters, "perCCountPerPegGroupAttackScale", errors, allowNegative: true);
        foreach (var key in new[] { "stacks", "stackMultiplier" })
        {
            if (parameters.TryGetValue(key, out var raw) && raw is null)
            {
                errors.Add(new ContentDefinitionValidationError(category, definitionId, $"{key} must be an integer in 1..100."));
                continue;
            }

            ValidateOptionalIntRange(category, definitionId, parameters, key, minimum: 1, maximum: 100,
                $"{key} must be an integer in 1..100.", errors);
        }
        // 攻击次数（2026-09-27）：固定次数与"基准次数"都必须是 >= 0 的整数，按连携人数取次数必须是布尔。
        ValidateIntParam(category, definitionId, parameters, "AttackCount", errors, allowNegative: false, maximum: DamageExecution.MaxAttackCount);
        ValidateIntParam(category, definitionId, parameters, "AttackCountMinusDiscard", errors, allowNegative: false, maximum: DamageExecution.MaxAttackCount);
        ValidateBoolParam(category, definitionId, parameters, "AttackCountByChain", errors);
        ValidateNumberParam(category, definitionId, parameters, "healPowerScale", errors, allowNegative: false);
        ValidateNumberParam(category, definitionId, parameters, "amountPerPlayedCard", errors, allowNegative: true);
        ValidateNumberParam(category, definitionId, parameters, "amountPerDiscard", errors, allowNegative: true);
        ValidateBoolParam(category, definitionId, parameters, "additive", errors);
        ValidateBoolParam(category, definitionId, parameters, "random", errors);
        ValidateBoolParam(category, definitionId, parameters, "allowFewer", errors);
        ValidateBoolParam(category, definitionId, parameters, "oncePerTurn", errors);
        ValidateBoolParam(category, definitionId, parameters, "anyProducer", errors);
        ValidateIntParam(category, definitionId, parameters, "maxPerTurn", errors, allowNegative: false);
        ValidateOptionalIntRange(category, definitionId, parameters, "triggerInterval", minimum: 1, maximum: null,
            "params.triggerInterval must be >= 1.", errors);
        ValidateIntParam(category, definitionId, parameters, "maxTriggersPerTurn", errors, allowNegative: false);
        ValidateIntParam(category, definitionId, parameters, "chainCharges", errors, allowNegative: false);
        ValidateIntParam(category, definitionId, parameters, "chainTargets", errors, allowNegative: false);
        ValidateBoolParam(category, definitionId, parameters, "oncePerWave", errors);
        ValidateBoolParam(category, definitionId, parameters, "oncePerCombat", errors);
        ValidateBoolParam(category, definitionId, parameters, "eternal", errors);
        ValidateBoolParam(category, definitionId, parameters, "nonSpecialOnly", errors);
        ValidateNumberParam(category, definitionId, parameters, "flatDamage", errors, allowNegative: false);
        ValidateNumberParam(category, definitionId, parameters, "baseAttackScale", errors, allowNegative: false);
        ValidateNumberParam(category, definitionId, parameters, "damagePerStack", errors, allowNegative: false);
        ValidateNumberParam(category, definitionId, parameters, "attackScalePerStack", errors, allowNegative: false);
        ValidateDamageCategoryParams(category, definitionId, parameters, errors);
        ValidateOrbTiers(category, definitionId, parameters, errors);
        ValidateAttackScaleFromOrbs(category, definitionId, parameters, errors);
    }

    /// <summary>[献祭]：<c>params.percent</c> 必须是 0..100 的有限数值（缺失 / 非法时运行期只能按 0 处理而仍扣 1 点）。</summary>
    private static void ValidateSacrificeParams(
        EContentCategory category,
        string definitionId,
        IReadOnlyDictionary<string, object>? parameters,
        List<ContentDefinitionValidationError> errors,
        string kindName = "Sacrifice")
    {
        if (parameters is null ||
            !parameters.TryGetValue("percent", out var value) ||
            value is null ||
            !ContentParameters.TryFloat(value, out var percent) ||
            !float.IsFinite(percent) ||
            percent < 0f ||
            percent > 100f)
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, $"{kindName} requires params.percent as a finite number in 0..100."));
        }
    }

    private static void ValidateDamageCategoryParams(
        EContentCategory category,
        string definitionId,
        Dictionary<string, object> parameters,
        List<ContentDefinitionValidationError> errors)
    {
        if (parameters.TryGetValue("category", out var rawCategory) && rawCategory is not null)
        {
            var text = rawCategory is JsonElement { ValueKind: JsonValueKind.String } el ? el.GetString() : rawCategory.ToString();
            if (!TryParseDamageCategoryName(text, out _))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category, definitionId, $"params.category '{rawCategory}' is not a valid EDamageCategory."));
            }
        }

        if (!parameters.TryGetValue("extraCategories", out var rawExtras) || rawExtras is null)
            return;

        var items = new List<string?>();
        switch (rawExtras)
        {
            case JsonElement { ValueKind: JsonValueKind.Array } array:
                foreach (var item in array.EnumerateArray())
                    items.Add(item.ValueKind == JsonValueKind.String ? item.GetString() : null);
                break;
            case IEnumerable<object> enumerable:
                foreach (var item in enumerable)
                    items.Add(item as string);
                break;
            default:
                errors.Add(new ContentDefinitionValidationError(
                    category, definitionId, "params.extraCategories must be a non-empty array of EDamageCategory names."));
                return;
        }

        if (items.Count == 0)
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, "params.extraCategories must not be empty."));
            return;
        }

        foreach (var item in items)
        {
            if (!TryParseDamageCategoryName(item, out var parsed) ||
                parsed == EDamageCategory.Generic)
            {
                errors.Add(new ContentDefinitionValidationError(
                    category, definitionId,
                    $"params.extraCategories entry '{item}' must be a valid non-Generic EDamageCategory."));
            }
        }
    }

    /// <summary>
    /// 只接受已定义的 <see cref="EDamageCategory"/> 枚举名；拒绝纯数字字符串
    /// （<c>Enum.TryParse</c> 会把任意数字当成未定义枚举值放行）。
    /// </summary>
    private static bool TryParseDamageCategoryName(string? text, out EDamageCategory category)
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
    /// 浮点参数校验（<c>healPowerScale</c> 等）：非数字 ⇒ 运行期静默回落缺省，
    /// 与整数参数同口径必须在内容准入阶段拦下。
    /// </summary>
    private static void ValidateNumberParam(
        EContentCategory category,
        string definitionId,
        IReadOnlyDictionary<string, object> parameters,
        string key,
        List<ContentDefinitionValidationError> errors,
        bool allowNegative)
    {
        if (!parameters.TryGetValue(key, out var value) || value is null)
        {
            return;
        }

        if (!ContentParameters.TryFloat(value, out var parsed) || !float.IsFinite(parsed))
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, $"params.{key} must be a finite number."));
            return;
        }

        if (!allowNegative && parsed < 0f)
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, $"params.{key} must be >= 0."));
        }
    }

    private static void ValidateRequiredIntParam(
        EContentCategory category,
        string definitionId,
        IReadOnlyDictionary<string, object>? parameters,
        string key,
        bool allowNegative,
        string requirementMessage,
        List<ContentDefinitionValidationError> errors)
    {
        if (parameters is null || !parameters.TryGetValue(key, out var raw) || raw is null)
        {
            errors.Add(new ContentDefinitionValidationError(category, definitionId, requirementMessage));
            return;
        }

        if (!ContentParameters.TryInt(raw, out var value))
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, $"params.{key} must be an integer."));
            return;
        }

        if (!allowNegative && value < 0)
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, $"params.{key} must be >= 0."));
        }
    }

    private static void ValidateOptionalIntRange(
        EContentCategory category,
        string definitionId,
        IReadOnlyDictionary<string, object> parameters,
        string key,
        int minimum,
        int? maximum,
        string rangeMessage,
        List<ContentDefinitionValidationError> errors)
    {
        if (!parameters.TryGetValue(key, out var raw) || raw is null)
        {
            return;
        }

        if (!ContentParameters.TryInt(raw, out var value))
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, $"params.{key} must be an integer."));
            return;
        }

        if (value < minimum || (maximum is { } max && value > max))
        {
            errors.Add(new ContentDefinitionValidationError(category, definitionId, rangeMessage));
        }
    }

    private static readonly string[] GainShieldDynamicSourceKeys =
    [
        "teamMaxHealthRatio",
        "perCCount",
        "perCrescendo",
        "perMarbleCount",
        "perOrbTriggered",
        "perExtraCostAbove",
        "perMarbleCountStep",
    ];

    private static void ValidateGainShieldParams(
        EContentCategory category,
        string definitionId,
        IReadOnlyDictionary<string, object>? parameters,
        List<ContentDefinitionValidationError> errors)
    {
        if (parameters is not null && parameters.TryGetValue("amount", out var rawAmount))
        {
            if (rawAmount is null || !ContentParameters.TryInt(rawAmount, out var amount))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category, definitionId, "params.amount must be an integer."));
                return;
            }

            if (amount < 0)
            {
                errors.Add(new ContentDefinitionValidationError(
                    category, definitionId, "params.amount must be >= 0."));
            }

            return;
        }

        if (parameters is not null)
        {
            var hasDynamicSource = false;
            foreach (var key in GainShieldDynamicSourceKeys)
            {
                if (!parameters.TryGetValue(key, out var value) || value is null)
                    continue;
                hasDynamicSource = true;
                if (!ContentParameters.TryFloat(value, out var num) || !float.IsFinite(num))
                {
                    errors.Add(new ContentDefinitionValidationError(
                        category, definitionId, $"params.{key} must be a finite number."));
                }
            }
            if (hasDynamicSource)
                return;
        }

        errors.Add(new ContentDefinitionValidationError(
            category, definitionId, "GainShield requires params.amount."));
    }

    private static void ValidateIntParam(
        EContentCategory category,
        string definitionId,
        IReadOnlyDictionary<string, object> parameters,
        string key,
        List<ContentDefinitionValidationError> errors,
        bool allowNegative,
        int? maximum = null)
    {
        if (!parameters.ContainsKey(key) || parameters[key] is null)
        {
            return;
        }

        if (GetIntParam(parameters, key) is not { } parsed)
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, $"params.{key} must be an integer."));
            return;
        }

        if (!allowNegative && parsed < 0)
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, $"params.{key} must be >= 0."));
        }
        if (maximum is { } limit && parsed > limit)
            errors.Add(new(category, definitionId, $"params.{key} must be <= {limit}."));
    }

    private static void ValidateBoolParam(
        EContentCategory category,
        string definitionId,
        IReadOnlyDictionary<string, object> parameters,
        string key,
        List<ContentDefinitionValidationError> errors)
    {
        if (!parameters.TryGetValue(key, out var value) || value is null)
        {
            return;
        }

        var valid = value switch
        {
            bool => true,
            JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False } => true,
            JsonElement { ValueKind: JsonValueKind.String } element =>
                bool.TryParse(element.GetString(), out _),
            string text => bool.TryParse(text, out _),
            _ => false,
        };
        if (!valid)
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, $"params.{key} must be a boolean."));
        }
    }

    /// <summary><c>params.tiers</c>：非空的 <c>[最小张数, 球数]</c> 整数对列表（写成别的一律不发球）。</summary>
    private static void ValidateOrbTiers(
        EContentCategory category,
        string definitionId,
        Dictionary<string, object> parameters,
        List<ContentDefinitionValidationError> errors)
    {
        if (!parameters.TryGetValue("tiers", out var value) || value is null)
        {
            return;
        }

        if (!TryGetParamItems(value, out var tiers) || tiers.Count == 0)
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                "params.tiers must be a non-empty array of [minCount, orbCount] pairs."));
            return;
        }

        foreach (var tier in tiers)
        {
            if (!TryGetParamItems(tier, out var pair) || pair.Count != 2 ||
                !TryGetIntValue(pair[0], out var minCount) ||
                !TryGetIntValue(pair[1], out var orbCount))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    definitionId,
                    "each params.tiers entry must be [minCount, orbCount] with integers."));
                return;
            }

            if (minCount < 0 || orbCount < 0)
            {
                errors.Add(new ContentDefinitionValidationError(
                    category, definitionId, "params.tiers values must be >= 0."));
                return;
            }
        }
    }

    /// <summary>
    /// <c>params.attackScaleFromOrbs</c>：<c>{ elementMask, perOrb, maxBonus }</c>。
    /// <c>maxBonus</c> 必须为正——它同时是"是否启用"的开关（<c>min(maxBonus, perOrb × 球数)</c>），
    /// 缺省 0 会让这个参数静默变成「永远 +0%」。
    /// </summary>
    private static void ValidateAttackScaleFromOrbs(
        EContentCategory category,
        string definitionId,
        Dictionary<string, object> parameters,
        List<ContentDefinitionValidationError> errors)
    {
        if (!parameters.TryGetValue("attackScaleFromOrbs", out var value) || value is null)
        {
            return;
        }

        if (!TryGetParamMembers(value, out var members))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                "params.attackScaleFromOrbs must be an object { elementMask, perOrb, maxBonus }."));
            return;
        }

        if (!TryGetFloatMember(members, "maxBonus", out var maxBonus) || !float.IsFinite(maxBonus) || maxBonus <= 0f)
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                "params.attackScaleFromOrbs.maxBonus must be a finite positive number"
                + " (missing/0 makes attackScale stay 1, i.e. the parameter does nothing)."));
        }

        if (members.ContainsKey("perOrb") && (!TryGetFloatMember(members, "perOrb", out var perOrb) || !float.IsFinite(perOrb)))
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, "params.attackScaleFromOrbs.perOrb must be a finite number."));
        }

        if (members.ContainsKey("elementMask") && !TryGetIntValue(members["elementMask"], out _))
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, "params.attackScaleFromOrbs.elementMask must be an integer."));
        }
    }

    /// <summary>参数值 → 数组元素（接受 JSON 反序列化来的 <see cref="JsonElement"/> 与程序化构造的列表）。</summary>
    private static bool TryGetParamItems(object value, out IReadOnlyList<object> items)
    {
        if (value is JsonElement { ValueKind: JsonValueKind.Array } element)
        {
            items = element.EnumerateArray().Select(item => (object)item).ToArray();
            return true;
        }

        if (value is IEnumerable<object> list)
        {
            items = list.ToArray();
            return true;
        }

        items = [];
        return false;
    }

    /// <summary>参数值 → 对象成员（同样的两种来源）。</summary>
    private static bool TryGetParamMembers(object value, out IReadOnlyDictionary<string, object> members)
    {
        if (value is JsonElement { ValueKind: JsonValueKind.Object } element)
        {
            members = element.EnumerateObject().ToDictionary(
                property => property.Name,
                property => (object)property.Value,
                StringComparer.Ordinal);
            return true;
        }

        if (value is IReadOnlyDictionary<string, object> readOnly)
        {
            members = readOnly;
            return true;
        }

        if (value is IDictionary<string, object> dictionary)
        {
            members = new Dictionary<string, object>(dictionary, StringComparer.Ordinal);
            return true;
        }

        members = new Dictionary<string, object>(StringComparer.Ordinal);
        return false;
    }

    private static bool TryGetIntValue(object value, out int parsed) =>
        ContentParameters.TryInt(value, out parsed);

    private static bool TryGetFloatMember(IReadOnlyDictionary<string, object> members, string key, out float parsed)
    {
        parsed = 0f;
        return members.TryGetValue(key, out var value) &&
            value is not null &&
            ContentParameters.TryFloat(value, out parsed) &&
            float.IsFinite(parsed);
    }

    /// <summary>
    /// 槽位 buff 挂载（同名技能动作与效果共用）：<c>buffId</c> 必填且必须存在；
    /// 槽位三选一——非负 <c>slotIndex</c>、<c>slotSelection: "randomNonEmpty"</c>（随机一张手牌）、
    /// <c>slotSelection: "all"</c>（全部手牌槽）。
    /// </summary>

    private static string? GetStringParam(IReadOnlyDictionary<string, object>? parameters, string key)
    {
        if (parameters is null || !parameters.TryGetValue(key, out var value) || value is null)
        {
            return null;
        }

        if (value is string text)
        {
            return text;
        }

        if (value is System.Text.Json.JsonElement element)
        {
            return element.ValueKind == System.Text.Json.JsonValueKind.String
                ? element.GetString()
                : null;
        }

        return Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static int? GetIntParam(IReadOnlyDictionary<string, object>? parameters, string key)
    {
        if (parameters is null || !parameters.TryGetValue(key, out var value) || value is null)
        {
            return null;
        }

        return ContentParameters.TryInt(value, out var parsed) ? parsed : null;
    }

    private static IReadOnlyList<string>? GetStringListParam(IReadOnlyDictionary<string, object>? parameters, string key)
    {
        if (parameters is null || !parameters.TryGetValue(key, out var value) || value is null)
        {
            return null;
        }

        if (value is System.Text.Json.JsonElement element && element.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            var result = new List<string>();
            foreach (var item in element.EnumerateArray())
            {
                if (item.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    var text = item.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        result.Add(text);
                    }
                }
            }

            return result;
        }

        // 程序化构造的 store（测试 / 工具）传内存列表，与 JSON 反序列化路径同语义。
        if (value is IEnumerable<object> list)
        {
            var result = new List<string>();
            foreach (var item in list)
            {
                var text = item switch
                {
                    null => null,
                    string direct => direct,
                    System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.String } json =>
                        json.GetString(),
                    _ => item.ToString(),
                };
                if (!string.IsNullOrWhiteSpace(text))
                {
                    result.Add(text);
                }
            }

            return result;
        }

        return null;
    }

}
