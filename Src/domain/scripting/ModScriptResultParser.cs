using KemoCard.Frame.Scripting;
using System.Collections;
using System.Globalization;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using Puerts;

namespace KemoCard.Domain.Scripting;

/// <summary>
/// 解析 Mod 脚本返回值。
/// </summary>
/// <remarks>
/// <see cref="ModScriptRuntime.Invoke"/> 已在锁内把 JS 返回值经 JSON 物化为托管字典 / 列表 / 基元
/// （见 <see cref="ModScriptRuntime"/>），本类按该托管结构解析；同时兼容直接传入 PuerTS
/// <see cref="ScriptObject"/> 的旧调用：属性通过 <c>Get&lt;object&gt;</c> 逐个读取，数组通过
/// <c>length</c> 判断（空数组合法），不再假设 JS 数组/对象会封送成 <see cref="IList"/> /
/// <see cref="IDictionary{TKey,TValue}"/>，也不再用 0..31 越界探测。
/// </remarks>
public static class ModScriptResultParser
{
    public static bool TryParseProposedEffects(
        object? raw,
        out IReadOnlyList<Dictionary<string, object>> proposedEffects,
        out string? error)
    {
        proposedEffects = Array.Empty<Dictionary<string, object>>();
        error = null;
        if (!TryGetObjectArgument(raw, reportNullSeparately: true, out error))
        {
            return false;
        }

        if (!TryGetProperty(raw!, "proposedEffects", out var effectsValue) || effectsValue is null)
        {
            error = "Missing proposedEffects array.";
            return false;
        }

        if (!TryGetArray(effectsValue, out var effectItems))
        {
            error = "proposedEffects is not an array.";
            return false;
        }

        var parsed = new List<Dictionary<string, object>>(effectItems.Count);
        for (var i = 0; i < effectItems.Count; i++)
        {
            var item = effectItems[i];
            if (item is null || !IsObjectContainer(item))
            {
                error = $"proposedEffects[{i}] is not an object.";
                return false;
            }

            var dict = new Dictionary<string, object>(StringComparer.Ordinal);
            if (!TryReadOptionalString(item, "kind", out var kind, out var fieldError))
            {
                error = $"proposedEffects[{i}].{fieldError}";
                return false;
            }

            if (!TryReadOptionalString(item, "effectId", out var effectId, out fieldError))
            {
                error = $"proposedEffects[{i}].{fieldError}";
                return false;
            }

            if (!TryReadOptionalString(item, "actionId", out var actionId, out fieldError))
            {
                error = $"proposedEffects[{i}].{fieldError}";
                return false;
            }

            if (!TryReadOptionalString(item, "scriptPath", out var scriptPath, out fieldError))
            {
                error = $"proposedEffects[{i}].{fieldError}";
                return false;
            }

            if (!TryReadOptionalString(item, "scriptEntry", out var scriptEntry, out fieldError))
            {
                error = $"proposedEffects[{i}].{fieldError}";
                return false;
            }

            // 消费端（SkillActionExecutor.ExecuteProposedEffects）支持 kind 内联动作、
            // effectId / actionId 引用三种提案；三者全缺才是非法项。
            var hasDiscriminator = false;
            if (kind is not null)
            {
                dict["kind"] = kind;
                hasDiscriminator = true;
            }

            if (effectId is not null)
            {
                dict["effectId"] = effectId;
                hasDiscriminator = true;
            }

            if (actionId is not null)
            {
                dict["actionId"] = actionId;
                hasDiscriminator = true;
            }

            if (!hasDiscriminator)
            {
                error = $"proposedEffects[{i}] missing kind/effectId/actionId.";
                return false;
            }

            if (scriptPath is not null)
            {
                dict["scriptPath"] = scriptPath;
            }

            if (scriptEntry is not null)
            {
                dict["scriptEntry"] = scriptEntry;
            }

            if (TryGetProperty(item, "params", out var paramsValue) && paramsValue is not null)
            {
                if (!TryConvertToDictionary(paramsValue, out var paramsDictionary))
                {
                    error = $"proposedEffects[{i}].params is not an object.";
                    return false;
                }

                dict["params"] = paramsDictionary;
            }

            parsed.Add(dict);
        }

        proposedEffects = parsed;
        return true;
    }

    public static bool TryParseStoryOptions(
        object? raw,
        out IReadOnlyList<StoryScriptOption> options,
        out string? error)
    {
        options = Array.Empty<StoryScriptOption>();
        error = null;
        if (!TryGetObjectArgument(raw, reportNullSeparately: false, out error))
        {
            return false;
        }

        if (!TryGetProperty(raw!, "options", out var optionsValue) || optionsValue is null)
        {
            error = "Missing options array.";
            return false;
        }

        if (!TryGetArray(optionsValue, out var optionItems))
        {
            error = "options is not an array.";
            return false;
        }

        var parsed = new List<StoryScriptOption>(optionItems.Count);
        foreach (var item in optionItems)
        {
            if (item is null || !IsObjectContainer(item))
            {
                error = "options item is not an object.";
                return false;
            }

            if (!TryReadRequiredString(item, "optionId", out var optionId, out var fieldError))
            {
                error = $"options item {fieldError}";
                return false;
            }

            if (!TryReadRequiredString(item, "labelId", out var labelId, out fieldError))
            {
                error = $"options item {fieldError}";
                return false;
            }

            string? nextNodeType = null;
            string? nextNodeId = null;
            if (TryGetProperty(item, "next", out var nextValue)
                && nextValue is not null
                && IsObjectContainer(nextValue))
            {
                nextNodeType = ReadStringLikeOrNull(nextValue, "nodeType");
                nextNodeId = ReadStringLikeOrNull(nextValue, "nodeId");
            }

            parsed.Add(new StoryScriptOption(optionId, labelId, nextNodeType, nextNodeId));
        }

        options = parsed;
        return true;
    }

    public static bool TryParseEventResult(
        object? raw,
        out EventScriptResult result,
        out string? error)
    {
        result = EventScriptResult.Empty;
        error = null;
        if (!TryGetObjectArgument(raw, reportNullSeparately: false, out error))
        {
            return false;
        }

        var pages = ReadStringList(raw!, "pages");
        var options = new List<EventScriptOption>();
        if (TryGetProperty(raw!, "options", out var optionsValue)
            && optionsValue is not null
            && TryGetArray(optionsValue, out var optionItems))
        {
            foreach (var item in optionItems)
            {
                if (item is null || !IsObjectContainer(item))
                {
                    continue;
                }

                var optionId = ReadStringLike(item, "optionId");
                var labelId = ReadStringLike(item, "labelId");
                if (string.IsNullOrWhiteSpace(optionId) || string.IsNullOrWhiteSpace(labelId))
                {
                    continue;
                }

                options.Add(new EventScriptOption(optionId, labelId));
            }
        }

        result = new EventScriptResult(pages, options);
        return true;
    }

    public static bool TryParseBattleResult(
        object? raw,
        out BattleScriptResult result,
        out string? error)
    {
        result = BattleScriptResult.Empty;
        error = null;
        if (!TryGetObjectArgument(raw, reportNullSeparately: false, out error))
        {
            return false;
        }

        var phase = TryGetProperty(raw!, "phase", out var phaseValue)
            ? ConvertToString(phaseValue)
            : null;
        var hooks = ReadStringList(raw!, "hooks");
        result = new BattleScriptResult(phase, hooks);
        return true;
    }

    public static bool TryParseEnemyAiResult(
        object? raw,
        out EnemyAiScriptResult result,
        out string? error)
    {
        result = EnemyAiScriptResult.Empty;
        error = null;
        if (!TryGetObjectArgument(raw, reportNullSeparately: false, out error))
        {
            return false;
        }

        if (TryGetProperty(raw!, "skillId", out var skillIdValue) && skillIdValue is string skillId)
        {
            if (string.IsNullOrWhiteSpace(skillId))
            {
                error = "skillId must not be empty or whitespace.";
                return false;
            }
            result = new EnemyAiScriptResult(skillId, null);
            return true;
        }

        if (TryGetProperty(raw!, "weights", out var weightsValue) && weightsValue is not null)
        {
            if (!TryConvertToDictionary(weightsValue, out var weights))
            {
                error = "weights is not an object.";
                return false;
            }

            var numericWeights = new Dictionary<string, int>(weights.Count, StringComparer.Ordinal);
            var hasPositiveWeight = false;
            foreach (var (skillKey, rawWeight) in weights)
            {
                // 防御性解析：不接受区域文化、NaN、Infinity、负数与溢出值，坏权重返回 false + error。
                if (!ContentParameters.TryInt(rawWeight, out var weight))
                {
                    error = $"weights['{skillKey}'] is not a valid integer.";
                    return false;
                }
                if (weight < 0)
                {
                    error = $"weights['{skillKey}'] must not be negative.";
                    return false;
                }
                if (weight > 0)
                {
                    hasPositiveWeight = true;
                }

                numericWeights[skillKey] = weight;
            }

            if (numericWeights.Count == 0)
            {
                error = "weights must contain at least one entry.";
                return false;
            }
            if (!hasPositiveWeight)
            {
                error = "weights must contain at least one positive value.";
                return false;
            }

            result = new EnemyAiScriptResult(null, numericWeights);
            return true;
        }

        error = "Missing skillId or weights.";
        return false;
    }

    private static bool TryGetObjectArgument(object? raw, bool reportNullSeparately, out string? error)
    {
        error = null;
        if (raw is null)
        {
            error = reportNullSeparately ? "Script returned null." : "Script return is not an object.";
            return false;
        }

        if (IsObjectContainer(raw))
        {
            return true;
        }

        error = reportNullSeparately
            ? $"Unexpected return type: {raw.GetType().FullName}"
            : "Script return is not an object.";
        return false;
    }

    private static bool IsObjectContainer(object value) =>
        value is ScriptObject
            or IReadOnlyDictionary<string, object>
            or IDictionary<string, object>
            or IDictionary;

    private static bool TryGetProperty(object container, string key, out object? value)
    {
        switch (container)
        {
            case ScriptObject scriptObject:
                try
                {
                    value = scriptObject.Get<object>(key);
                    return true;
                }
                catch
                {
                    value = null;
                    return false;
                }

            case IReadOnlyDictionary<string, object> readOnlyDictionary:
                return readOnlyDictionary.TryGetValue(key, out value);

            case IDictionary<string, object> dictionary:
                return dictionary.TryGetValue(key, out value);

            case IDictionary nonGenericDictionary:
                if (nonGenericDictionary.Contains(key))
                {
                    value = nonGenericDictionary[key];
                    return true;
                }

                value = null;
                return false;

            default:
                value = null;
                return false;
        }
    }

    private static bool TryGetArray(object value, out IReadOnlyList<object?> items)
    {
        items = Array.Empty<object?>();
        if (value is string)
        {
            return false;
        }

        if (value is ScriptObject scriptObject)
        {
            try
            {
                // JS 越界索引会返回 undefined/null 而不抛异常，必须以 length 为界且不再探测 0..31。
                if (!TryGetProperty(scriptObject, "length", out var lengthValue)
                    || !ContentParameters.TryInt(lengthValue, out var length)
                    || length < 0)
                {
                    return false;
                }

                const int maxArrayLength = 10_000;
                if (length == 0)
                {
                    return true;
                }
                if (length > maxArrayLength)
                {
                    return false;
                }

                var indexed = new List<object?>(length);
                for (var i = 0; i < length; i++)
                {
                    indexed.Add(scriptObject.Get<object>(i.ToString(CultureInfo.InvariantCulture)));
                }

                items = indexed;
                return true;
            }
            catch
            {
                return false;
            }
        }

        if (value is IReadOnlyDictionary<string, object>
            or IDictionary<string, object>
            or IDictionary)
        {
            return false;
        }

        if (value is IList list)
        {
            var copied = new List<object?>(list.Count);
            for (var i = 0; i < list.Count; i++)
            {
                copied.Add(list[i]);
            }

            items = copied;
            return true;
        }

        if (value is IEnumerable enumerable)
        {
            var copied = new List<object?>();
            foreach (var item in enumerable)
            {
                copied.Add(item);
            }

            items = copied;
            return true;
        }

        return false;
    }

    private static bool TryConvertToDictionary(object? value, out Dictionary<string, object> dictionary)
    {
        dictionary = new Dictionary<string, object>(StringComparer.Ordinal);
        switch (value)
        {
            case null:
                return false;

            case IReadOnlyDictionary<string, object> readOnlyDictionary:
                dictionary = new Dictionary<string, object>(readOnlyDictionary, StringComparer.Ordinal);
                return true;

            case IDictionary<string, object> genericDictionary:
                dictionary = new Dictionary<string, object>(genericDictionary, StringComparer.Ordinal);
                return true;

            case IDictionary nonGenericDictionary:
                foreach (DictionaryEntry entry in nonGenericDictionary)
                {
                    if (entry.Key is string key)
                    {
                        dictionary[key] = entry.Value!;
                    }
                }

                return true;

            // 单个 ScriptObject 无公开键枚举 API，需由 ModScriptRuntime 在锁内物化后传入。
            default:
                return false;
        }
    }

    private static bool TryReadOptionalString(
        object container,
        string key,
        out string? value,
        out string? error)
    {
        value = null;
        error = null;
        if (!TryGetProperty(container, key, out var rawValue) || rawValue is null)
        {
            return true;
        }

        if (rawValue is not string text)
        {
            error = $"{key} must be a string.";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            value = text;
        }

        return true;
    }

    private static bool TryReadRequiredString(
        object container,
        string key,
        out string value,
        out string? error)
    {
        value = string.Empty;
        error = null;
        if (!TryGetProperty(container, key, out var rawValue) || rawValue is null)
        {
            error = $"missing {key}.";
            return false;
        }

        if (rawValue is not string text)
        {
            error = $"{key} must be a string.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            error = $"{key} must not be empty or whitespace.";
            return false;
        }

        value = text;
        return true;
    }

    private static string ReadStringLike(object container, string key) =>
        TryGetProperty(container, key, out var value)
            ? ConvertToString(value) ?? string.Empty
            : string.Empty;

    private static string? ReadStringLikeOrNull(object container, string key) =>
        TryGetProperty(container, key, out var value) ? ConvertToString(value) : null;

    private static string? ConvertToString(object? value) =>
        value is null
            ? null
            : value as string ?? Convert.ToString(value, CultureInfo.InvariantCulture);

    private static IReadOnlyList<string> ReadStringList(object container, string key)
    {
        if (!TryGetProperty(container, key, out var value)
            || value is null
            || !TryGetArray(value, out var items))
        {
            return Array.Empty<string>();
        }

        var result = new List<string>(items.Count);
        foreach (var item in items)
        {
            if (item is string text)
            {
                result.Add(text);
            }
        }

        return result;
    }
}

public sealed record StoryScriptOption(
    string OptionId,
    string LabelId,
    string? NextNodeType,
    string? NextNodeId);

public sealed record EventScriptOption(string OptionId, string LabelId);

public sealed record EventScriptResult(
    IReadOnlyList<string> Pages,
    IReadOnlyList<EventScriptOption> Options)
{
    public static EventScriptResult Empty { get; } = new([], []);
}

public sealed record BattleScriptResult(string? Phase, IReadOnlyList<string> Hooks)
{
    public static BattleScriptResult Empty { get; } = new(null, []);
}

public sealed record EnemyAiScriptResult(
    string? SkillId,
    IReadOnlyDictionary<string, int>? Weights)
{
    public static EnemyAiScriptResult Empty { get; } = new(null, null);
}
