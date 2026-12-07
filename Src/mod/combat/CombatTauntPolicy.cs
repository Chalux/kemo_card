namespace KemoCard.Mod.Combat;

/// <summary>
/// 嘲讽筛选统一口径（UI 准星 / 敌方 AI / 玩家点选 / 弹珠聚焦四端共用）：
/// 全员嘲讽均为 0 时不做筛选；存在任意非 0 嘲讽（含负嘲讽）时，仅保留等于最大值（容差 1e-4）的槽位。
/// </summary>
public static class CombatTauntPolicy
{
    public const float Epsilon = 0.0001f;

    public static bool TryFindHighestNonZero(IReadOnlyList<float> taunts, out float highest)
    {
        ArgumentNullException.ThrowIfNull(taunts);

        highest = float.NegativeInfinity;
        var anyNonZero = false;
        foreach (var taunt in taunts)
        {
            if (!float.IsFinite(taunt))
                continue;

            if (taunt > highest)
                highest = taunt;

            if (MathF.Abs(taunt) > Epsilon)
                anyNonZero = true;
        }

        return anyNonZero && float.IsFinite(highest);
    }

    public static bool IsHighest(float taunt, float highest) =>
        float.IsFinite(taunt) && MathF.Abs(taunt - highest) <= Epsilon;
}