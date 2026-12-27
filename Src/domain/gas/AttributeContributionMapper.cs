using KemoCard.Frame.Gas;
using KemoCard.Domain.Content.Definitions;

namespace KemoCard.Domain.Gas;

public static class AttributeContributionMapper
{
    private static readonly IReadOnlyDictionary<string, string> LegacyToAttributeId =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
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

    public static Dictionary<string, float> MapCardStats(CardStatBlockDto? stats)
    {
        var result = new Dictionary<string, float>(StringComparer.Ordinal);
        if (stats is null)
            return result;

        foreach (var (key, value) in stats.Attributes)
            AddContribution(result, key, value);

        MergeLegacyIfMissing(result, "hpCap", stats.HpCap);
        MergeLegacyIfMissing(result, "attack", stats.Attack);
        MergeLegacyIfMissing(result, "defense", stats.Defense);
        // 旧版顶层 physical/magic 字段仍可能出现在第三方内容里：按"同一来源取最大值"合并，避免加成丢失。
        AddLegacyContribution(result, "physicalAttack", stats.PhysicalAttack);
        AddLegacyContribution(result, "magicAttack", stats.MagicAttack);
        AddLegacyContribution(result, "physicalDefense", stats.PhysicalDefense);
        AddLegacyContribution(result, "magicDefense", stats.MagicDefense);
        MergeLegacyIfMissing(result, "healPower", stats.HealPower);
        MergeLegacyIfMissing(result, "maxEnergy", stats.MaxEnergy);
        MergeLegacyIfMissing(result, "initialEnergy", stats.InitialEnergy);

        return result;
    }

    public static Dictionary<string, float> BuildEnemyBaseAttributes(EnemyDto enemy)
    {
        ArgumentNullException.ThrowIfNull(enemy);

        var result = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var (key, value) in enemy.BaseAttributes)
            AddContribution(result, key, value);

        if (!result.ContainsKey(AttributeIds.MaxHealth))
            result[AttributeIds.MaxHealth] = enemy.MaxHp;

        return result;
    }

    private static void MergeLegacyIfMissing(Dictionary<string, float> result, string legacyKey, int legacyValue)
    {
        if (legacyValue == 0)
            return;

        var normalized = NormalizeAttributeKey(legacyKey);
        if (result.ContainsKey(normalized))
            return;

        result[normalized] = legacyValue;
    }

    /// <summary>旧版字段参与最大收敛：已存在同名统一属性时取较大值（不覆盖、不相加）。</summary>
    private static void AddLegacyContribution(Dictionary<string, float> result, string legacyKey, int legacyValue)
    {
        if (legacyValue == 0)
            return;

        AddContribution(result, legacyKey, legacyValue);
    }

    private static void AddContribution(Dictionary<string, float> target, string rawKey, float value)
    {
        if (string.IsNullOrWhiteSpace(rawKey) || !float.IsFinite(value) || Math.Abs(value) <= float.Epsilon)
            return;

        var key = NormalizeAttributeKey(rawKey);
        if (!target.TryGetValue(key, out var current))
        {
            // 首次写入保留原值：允许负的攻击 / 防御的基础值（max 与隐式 0 比较会把负数吞成 0）。
            target[key] = value;
            return;
        }

        // 攻/防已合并为单一属性：旧内容同时写物理与魔法时按"取最大值"收敛，避免数值翻倍。
        target[key] = key is AttributeIds.Attack or AttributeIds.Defense
            ? MathF.Max(current, value)
            : current + value;
    }

    private static string NormalizeAttributeKey(string key)
    {
        if (LegacyToAttributeId.TryGetValue(key, out var mapped))
            return mapped;

        return key;
    }
}