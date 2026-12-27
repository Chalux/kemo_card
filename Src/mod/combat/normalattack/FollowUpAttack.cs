using System.Globalization;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Combat.Buffs;

namespace KemoCard.Mod.Combat.NormalAttack;

/// <summary>
/// 追打（2026-09-21；2026-12-08 修订）：角色参与普通攻击的能力。
/// 非轮值角色持有 <see cref="BuiltinBuffTags.TraitFollowUp"/> 时，会以 <c>params.percent</c>%（缺省 100）
/// 的攻击力参与本回合普通攻击；轮值角色本人持有超过 100% 的追打比例时，普通攻击直接使用该追打比例代替默认的 100%。
/// </summary>
/// <remarks>
/// 口径决议：
/// <list type="bullet">
/// <item>多个追打 buff（含同名 buff 的多个实例；Add 型按层数相乘）同时存在时<b>只取最高值</b>；</item>
/// <item>本回合的归属角色自己持有追打时<b>不重复出手</b>；若其最高追打比例大于 100%，则以该比例代替默认 100% 发动本次普攻；</item>
/// <item>追打沿用普攻公式：<c>(攻击力 × percent × NormalAttackScale) − 目标对应防御</c>，
/// 物/魔取高者、带攻击者元素、走统一的伤害包管线；</item>
/// <item>普攻次数加成（<see cref="KemoCard.Domain.Gas.AttributeIds.NormalAttackCount"/>）按"每一次普攻"
/// 都重新结算，因此追打者在多次普攻里每次都会参与。</item>
/// </list>
/// </remarks>
public static class FollowUpAttack
{
    /// <summary>追打百分比的缺省值（未声明 <c>params.percent</c> 时）。</summary>
    public const float DefaultPercent = 100f;

    /// <summary>该角色的追打百分比（0 = 不追打）；取全部生效实例的最高值。</summary>
    public static float ResolvePercent(CharacterBattleInstance character)
    {
        ArgumentNullException.ThrowIfNull(character);

        var best = 0f;
        foreach (var instance in character.Buffs.All)
        {
            if (instance.IsDormant ||
                !instance.Def.EffectiveTags.Contains(BuiltinBuffTags.TraitFollowUp, StringComparer.Ordinal))
            {
                continue;
            }

            best = MathF.Max(best, ReadPercent(instance));
        }

        return best;
    }

    /// <summary>
    /// 轮值角色本人的普攻倍率（默认 1 = 100%）：当轮值角色持有超过 100% 的追打比例时，
    /// 改用该追打比例代替默认 100%，不再重复出手。
    /// </summary>
    public static float ResolveOwnerMultiplier(CharacterBattleInstance owner) =>
        MathF.Max(1f, ResolvePercent(owner) / 100f);

    /// <summary>按槽位顺序列出本回合参与追打的非轮值角色（不含归属者本人）。</summary>
    public static IEnumerable<(int Index, float Percent)> ResolveParticipants(
        IReadOnlyList<CharacterBattleInstance> characters,
        int ownerIndex)
    {
        ArgumentNullException.ThrowIfNull(characters);

        for (var index = 0; index < characters.Count; index++)
        {
            if (index == ownerIndex)
                continue;

            var percent = ResolvePercent(characters[index]);
            if (percent > 0f)
                yield return (index, percent);
        }
    }

    private static float ReadPercent(BuffInstance instance)
    {
        if (instance.Params is null ||
            !instance.Params.TryGetValue("percent", out var value) ||
            value is null)
        {
            return DefaultPercent;
        }

        var basePercent = float.TryParse(
            value.ToString(),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out var parsed) && float.IsFinite(parsed) && parsed > 0f
            ? parsed
            : DefaultPercent;
        return instance.Def.StackRule == EBuffStackRule.Add
            ? basePercent * Math.Max(1, instance.Stacks)
            : basePercent;
    }
}