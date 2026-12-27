using KemoCard.Frame.Content;
using System.Globalization;
using System.Text.Json;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Gas.Executions;

namespace KemoCard.Domain.Content;

/// <summary>技能文案占位符所引用的数值类型。</summary>
public enum ESkillValueKind
{
    Damage = 0,
    Heal = 1,
}

/// <summary>在某条伤害/治疗载荷之前执行的 Buff 投放记录（用于预览前置自增益与目标减益）。</summary>
public sealed record SkillPrecedingBuff(
    string BuffId,
    IReadOnlyDictionary<string, object> Params);

/// <summary>技能中一条可被 <c>{dmg}</c> / <c>{heal}</c> 占位符引用的载荷条目。</summary>
public sealed record SkillValueEntry(
    ESkillValueKind Kind,
    string EntryId,
    IReadOnlyDictionary<string, object> Params,
    GameplayEffectDefDto? GameplayEffect,
    IReadOnlyList<SkillPrecedingBuff> PrecedingBuffs,
    bool IsDetonate = false);

/// <summary>
/// 从 <see cref="SkillDto"/> 按执行顺序提取伤害/治疗载荷及前置 Buff，
/// 供战斗外公式展开（<c>SkillDescFormatter</c>）与战斗内实时数值预览（<c>CombatSkillValuePreview</c>）共用，
/// 保证两处对索引与 ID 的解析严格一致。
/// </summary>
public static class SkillPayloadInspector
{
    private const int MaxChainDepth = 32;

    public static IReadOnlyList<SkillValueEntry> CollectEntries(
        GameDefinitionStore store,
        SkillDto skill,
        IReadOnlyDictionary<string, object>? skillParams = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(skill);

        var entries = new List<SkillValueEntry>();
        var precedingBuffs = new List<SkillPrecedingBuff>();

        // 与 SkillPayloadExecutor 同口径：ActionRefs 优先于兼容 EffectRefs。
        if (skill.ActionRefs.Count > 0)
        {
            foreach (var actionRef in skill.ActionRefs)
                CollectFromAction(store, actionRef, skillParams, entries, precedingBuffs, 0);
        }
        else
        {
            foreach (var effectRef in skill.EffectRefs)
                CollectFromEffect(store, effectRef, skillParams, entries, precedingBuffs, 0);
        }

        return entries;
    }

    public static bool TryResolve(
        IReadOnlyList<SkillValueEntry> entries,
        ESkillValueKind kind,
        string? selector,
        out SkillValueEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var key = selector?.Trim() ?? string.Empty;
        if (key.Length == 0)
            return TryGetByIndex(entries, kind, 0, out entry);

        if (int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) && index >= 0)
            return TryGetByIndex(entries, kind, index, out entry);

        for (var i = 0; i < entries.Count; i++)
        {
            var candidate = entries[i];
            if (candidate.Kind == kind && string.Equals(candidate.EntryId, key, StringComparison.Ordinal))
            {
                entry = candidate;
                return true;
            }
        }

        entry = null!;
        return false;
    }

    private static bool TryGetByIndex(
        IReadOnlyList<SkillValueEntry> entries,
        ESkillValueKind kind,
        int targetIndex,
        out SkillValueEntry entry)
    {
        var seen = 0;
        for (var i = 0; i < entries.Count; i++)
        {
            var candidate = entries[i];
            if (candidate.Kind != kind)
                continue;

            if (seen == targetIndex)
            {
                entry = candidate;
                return true;
            }

            seen++;
        }

        entry = null!;
        return false;
    }

    private static void CollectFromAction(
        GameDefinitionStore store,
        SkillActionRefDto actionRef,
        IReadOnlyDictionary<string, object>? payloadOverrides,
        List<SkillValueEntry> entries,
        List<SkillPrecedingBuff> precedingBuffs,
        int depth)
    {
        if (depth > MaxChainDepth || !store.TryGetSkillAction(actionRef.ActionId, out var action))
            return;

        var merged = ContentParameters.Merge(action.Params, actionRef.Params, payloadOverrides);
        switch (action.Kind)
        {
            case ESkillActionKind.ChainActions:
                // 与运行时一致：链式容器自身的参数只作用于本节点，不向子动作下传覆盖。
                foreach (var child in action.ActionRefs)
                    CollectFromAction(store, child, payloadOverrides, entries, precedingBuffs, depth + 1);
                break;

            case ESkillActionKind.ApplyBuff:
                if (TryReadNonEmptyString(merged, "buffId", out var buffId))
                    precedingBuffs.Add(new SkillPrecedingBuff(buffId, merged));
                break;

            case ESkillActionKind.ApplyGameplayEffect:
                if (TryReadNonEmptyString(merged, "gameplayEffectId", out var geId) &&
                    store.TryGetGameplayEffect(geId, out var ge) &&
                    HasDamageExecution(ge))
                {
                    entries.Add(new SkillValueEntry(
                        ESkillValueKind.Damage,
                        action.Id,
                        merged,
                        ge,
                        precedingBuffs.ToArray()));
                }
                break;

            case ESkillActionKind.DetonateBuff:
                if (HasDetonateTarget(merged))
                {
                    entries.Add(new SkillValueEntry(
                        ESkillValueKind.Damage,
                        action.Id,
                        merged,
                        null,
                        precedingBuffs.ToArray(),
                        IsDetonate: true));
                }
                break;
        }
    }

    private static void CollectFromEffect(
        GameDefinitionStore store,
        EffectRefDto effectRef,
        IReadOnlyDictionary<string, object>? payloadOverrides,
        List<SkillValueEntry> entries,
        List<SkillPrecedingBuff> precedingBuffs,
        int depth)
    {
        if (depth > MaxChainDepth || !store.TryGetEffect(effectRef.EffectId, out var effect))
            return;

        var merged = ContentParameters.Merge(effect.Params, effectRef.Params, payloadOverrides);
        switch (effect.Kind)
        {
            case EEffectKind.ChainEffects:
                // 与运行时一致：链式容器自身的参数只作用于本节点，不向子效果下传覆盖。
                foreach (var child in effect.EffectRefs)
                    CollectFromEffect(store, child, payloadOverrides, entries, precedingBuffs, depth + 1);
                break;

            case EEffectKind.ApplyBuff:
                if (TryReadNonEmptyString(merged, "buffId", out var buffId))
                    precedingBuffs.Add(new SkillPrecedingBuff(buffId, merged));
                break;

            case EEffectKind.Damage:
                GameplayEffectDefDto? ge = null;
                if (TryReadNonEmptyString(merged, "damageGameplayEffectId", out var geId))
                    store.TryGetGameplayEffect(geId, out ge);
                entries.Add(new SkillValueEntry(
                    ESkillValueKind.Damage,
                    effect.Id,
                    merged,
                    ge,
                    precedingBuffs.ToArray()));
                break;

            case EEffectKind.DetonateBuff:
                if (HasDetonateTarget(merged))
                {
                    entries.Add(new SkillValueEntry(
                        ESkillValueKind.Damage,
                        effect.Id,
                        merged,
                        null,
                        precedingBuffs.ToArray(),
                        IsDetonate: true));
                }
                break;

            case EEffectKind.Heal:
                entries.Add(new SkillValueEntry(
                    ESkillValueKind.Heal,
                    effect.Id,
                    merged,
                    null,
                    precedingBuffs.ToArray()));
                break;
        }
    }

    private static bool HasDetonateTarget(IReadOnlyDictionary<string, object> parameters) =>
        TryReadNonEmptyString(parameters, "buffId", out _) ||
        TryReadNonEmptyString(parameters, "buffTag", out _);

    private static bool HasDamageExecution(GameplayEffectDefDto ge)
    {
        foreach (var execution in ge.Executions)
        {
            if (string.Equals(execution.Kind, DamageExecution.DamageKind, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static bool TryReadNonEmptyString(IReadOnlyDictionary<string, object> parameters, string key, out string value)
    {
        value = string.Empty;
        if (!parameters.TryGetValue(key, out var raw) || raw is null)
            return false;

        switch (raw)
        {
            case string text:
                value = text;
                break;
            case JsonElement { ValueKind: JsonValueKind.String } element:
                value = element.GetString() ?? string.Empty;
                break;
            default:
                return false;
        }

        return !string.IsNullOrWhiteSpace(value);
    }
}