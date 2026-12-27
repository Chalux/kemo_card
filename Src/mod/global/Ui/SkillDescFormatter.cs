using System.Globalization;
using System.Text.RegularExpressions;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Domain.Gas.Executions;

namespace KemoCard.Mod.Global.Ui;

/// <summary>
/// 技能与卡牌描述中的 <c>{dmg}</c> / <c>{heal}</c> 占位符格式化器（支持 <c>{dmg:N}</c> 与 <c>{dmg:id}</c>）。
/// <list type="bullet">
/// <item>战斗内传入 <c>valueResolver</c> 时替换为实时计算的整数数值；</item>
/// <item>战斗外未传 <c>valueResolver</c> 但传入 <see cref="GameDefinitionStore"/> 时展开为公式文本（如 <c>6+50%攻击力</c>）。</item>
/// </list>
/// 无占位符的文本零分配直接原样返回，保证未接入角色零影响。
/// </summary>
public static partial class SkillDescFormatter
{
    public const string FormulaAtkKey = "UI_SKILL_FORMULA_ATK";
    public const string FormulaAtkOnlyKey = "UI_SKILL_FORMULA_ATK_ONLY";
    public const string FormulaHealKey = "UI_SKILL_FORMULA_HEAL";
    public const string FormulaHealOnlyKey = "UI_SKILL_FORMULA_HEAL_ONLY";
    public const string FormulaDefKey = "UI_SKILL_FORMULA_DEF";
    public const string FormulaDefOnlyKey = "UI_SKILL_FORMULA_DEF_ONLY";

    [GeneratedRegex(@"\{(?<kind>dmg|heal)(?::(?<sel>[^}]+))?\}", RegexOptions.IgnoreCase)]
    private static partial Regex PlaceholderRegex();

    public static string Format(
        SkillDto skill,
        string template,
        Func<string, string> translate,
        GameDefinitionStore? store = null,
        Func<SkillDto, string, string, string?>? valueResolver = null)
    {
        ArgumentNullException.ThrowIfNull(skill);
        ArgumentNullException.ThrowIfNull(translate);

        if (string.IsNullOrEmpty(template) || !template.Contains('{'))
            return template;

        IReadOnlyList<SkillValueEntry>? entries = null;
        return PlaceholderRegex().Replace(template, match =>
        {
            var kindText = match.Groups["kind"].Value;
            var selector = match.Groups["sel"].Success ? match.Groups["sel"].Value.Trim() : string.Empty;

            if (valueResolver is not null)
            {
                var resolved = valueResolver(skill, kindText, selector);
                if (resolved is not null)
                    return resolved;
            }

            if (store is null)
                return match.Value;

            entries ??= SkillPayloadInspector.CollectEntries(store, skill);
            var valueKind = string.Equals(kindText, "heal", StringComparison.OrdinalIgnoreCase)
                ? ESkillValueKind.Heal
                : ESkillValueKind.Damage;
            if (!SkillPayloadInspector.TryResolve(entries, valueKind, selector, out var entry))
                return match.Value;

            return FormatFormula(entry, translate);
        });
    }

    private static string FormatFormula(SkillValueEntry entry, Func<string, string> translate)
    {
        if (entry.Kind == ESkillValueKind.Heal)
        {
            var flat = ReadFloatAny(entry.Params, 0f, "amount", "Amount");
            var scale = ContentParameters.ReadFloat(entry.Params, "healPowerScale", 1f);
            var flatText = FormatNumber(flat);
            var pctText = FormatNumber(scale * 100f);

            if (scale <= 0f)
                return flatText;
            if (flat <= 0f)
                return string.Format(translate(FormulaHealOnlyKey), pctText);
            return string.Format(translate(FormulaHealKey), flatText, pctText);
        }

        if (entry.IsDetonate)
        {
            var flat = ReadFloatAny(entry.Params, 0f, "flatDamage");
            var scale = ReadFloatAny(entry.Params, 0f, "baseAttackScale");
            // 只有逐层参数（如按 DOT 层数引爆）时退回按单层展示，避免整条公式塌成 0。
            if (flat <= 0f && scale <= 0f)
            {
                flat = ReadFloatAny(entry.Params, 0f, "damagePerStack");
                scale = ReadFloatAny(entry.Params, 0f, "attackScalePerStack");
            }

            // 引爆始终以统一 Attack 作为攻击力来源（不走 AttackAttribute / 元素免攻防规则）。
            return FormatAttackFormula(flat, scale, AttributeIds.Attack, translate);
        }

        var execution = FindDamageExecution(entry.GameplayEffect);
        var isElemental = string.Equals(execution?.DamageType, "Elemental", StringComparison.OrdinalIgnoreCase);
        var attackAttribute = execution is not null && !string.IsNullOrWhiteSpace(execution.AttackAttribute)
            ? execution.AttackAttribute
            : null;
        var dmgFlat = ReadFloatAny(entry.Params, 0f, "Amount", "amount");
        var dmgScale = execution?.AttackScale ?? 1f;
        if (TryReadFloatAny(entry.Params, out var explicitScale, "AttackScale", "attackScale"))
            dmgScale = explicitScale;

        // 元素伤害默认不吃攻击力；显式 attackAttribute 覆盖仍按 DamageExecution 计入。
        if ((isElemental && attackAttribute is null) || dmgScale <= 0f)
            return FormatNumber(dmgFlat);

        return FormatAttackFormula(dmgFlat, dmgScale, attackAttribute ?? AttributeIds.Attack, translate);
    }

    private static string FormatAttackFormula(
        float flat,
        float scale,
        string? attackAttribute,
        Func<string, string> translate)
    {
        var flatText = FormatNumber(flat);
        if (scale <= 0f)
            return flatText;

        var pctText = FormatNumber(scale * 100f);
        var (withFlatKey, onlyKey) = ResolveAttackFormulaKeys(attackAttribute);
        return flat <= 0f
            ? string.Format(translate(onlyKey), pctText)
            : string.Format(translate(withFlatKey), flatText, pctText);
    }

    private static (string WithFlat, string Only) ResolveAttackFormulaKeys(string? attackAttribute)
    {
        if (string.Equals(attackAttribute, AttributeIds.HealPower, StringComparison.OrdinalIgnoreCase))
            return (FormulaHealKey, FormulaHealOnlyKey);
        if (string.Equals(attackAttribute, AttributeIds.Defense, StringComparison.OrdinalIgnoreCase))
            return (FormulaDefKey, FormulaDefOnlyKey);
        return (FormulaAtkKey, FormulaAtkOnlyKey);
    }

    private static ExecutionDefDto? FindDamageExecution(GameplayEffectDefDto? ge)
    {
        if (ge is null)
            return null;

        foreach (var execution in ge.Executions)
        {
            if (string.Equals(execution.Kind, DamageExecution.DamageKind, StringComparison.OrdinalIgnoreCase))
                return execution;
        }

        return null;
    }

    private static string FormatNumber(float value)
    {
        var rounded = MathF.Round(value, 2);
        return rounded.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private static float ReadFloatAny(IReadOnlyDictionary<string, object> parameters, float fallback, params string[] keys) =>
        TryReadFloatAny(parameters, out var value, keys) ? value : fallback;

    private static bool TryReadFloatAny(IReadOnlyDictionary<string, object> parameters, out float value, params string[] keys)
    {
        for (var i = 0; i < keys.Length; i++)
        {
            if (parameters.ContainsKey(keys[i]))
            {
                value = ContentParameters.ReadFloat(parameters, keys[i], 0f);
                return true;
            }
        }

        value = 0f;
        return false;
    }
}