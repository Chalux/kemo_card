using KemoCard.Domain.Content.Definitions;

namespace KemoCard.Mod.Combat.Marble;

/// <summary>
/// 弹珠与撞钉的颜色模型（独立于角色/卡牌四元素 <see cref="EElement"/>）：
/// 弹珠默认 <see cref="None"/>（白色）；撞钉生成时从红/黄/绿/蓝/粉 5 色随机选取；
/// 碰撞任意一方为 <see cref="Pink"/> 时计入治疗 <c>HealCount</c>。
/// </summary>
public enum MarbleColor
{
    None = 0,
    Red = 1,
    Yellow = 2,
    Green = 3,
    Blue = 4,
    Pink = 5,
}

/// <summary>
/// 弹珠「协同」规则：当属于 <see cref="SourceElements"/> 的元素弹珠命中属于 <see cref="TargetElements"/>
/// 的元素撞钉时，同样触发 1.5× Count 效果（扩展同色判定，不与同色叠乘）。
/// </summary>
public readonly record struct MarbleColorSynergy(EElement SourceElements, EElement TargetElements)
{
    public bool Matches(MarbleColor sourceColor, MarbleColor pegColor)
    {
        var sourceElement = MarbleColorRules.ToElement(sourceColor);
        var pegElement = MarbleColorRules.ToElement(pegColor);
        return sourceElement != EElement.None &&
               pegElement != EElement.None &&
               (SourceElements & sourceElement) != 0 &&
               (TargetElements & pegElement) != 0;
    }
}

/// <summary>
/// 弹珠与撞钉颜色的纯规则工具：5 色随机池、重叠合并按钉数加权选色、粉色分流判定与 <see cref="EElement"/> 双向映射。
/// </summary>
public static class MarbleColorRules
{
    private static readonly MarbleColor[] PegRandomPool =
    [
        MarbleColor.Red,
        MarbleColor.Yellow,
        MarbleColor.Green,
        MarbleColor.Blue,
        MarbleColor.Pink,
    ];

    /// <summary>撞钉随机生成候选池（不含无颜色/白色）。</summary>
    public static IReadOnlyList<MarbleColor> RandomPegPool => PegRandomPool;

    public static bool IsValid(MarbleColor color) =>
        color is >= MarbleColor.None and <= MarbleColor.Pink;

    public static void Validate(MarbleColor color, string paramName)
    {
        if (!IsValid(color))
            throw new ArgumentOutOfRangeException(paramName, color, "弹珠/撞钉颜色枚举值无效。");
    }

    /// <summary>从红/黄/绿/蓝/粉 5 色中均匀随机选取 1 色（各 20%）。</summary>
    public static MarbleColor PickRandomPegColor(Func<int, int, int> nextInt)
    {
        ArgumentNullException.ThrowIfNull(nextInt);
        var index = nextInt(0, PegRandomPool.Length);
        if (index < 0 || index >= PegRandomPool.Length)
            throw new ArgumentOutOfRangeException(nameof(nextInt), $"颜色随机索引 {index} 越出 [0, {PegRandomPool.Length})。");
        return PegRandomPool[index];
    }

    /// <summary>
    /// 重叠撞钉合并选色（按参与合并的非白色撞钉数量加权随机）：
    /// 白色不参与候选，仅当参与合并的所有撞钉全为白色时结果才为白色；
    /// 有效候选同色（或全白）时直接保留且不消耗随机数。
    /// </summary>
    public static MarbleColor PickMergedPegColor(IReadOnlyList<MarblePeg> component, Func<int, int, int> nextInt)
    {
        ArgumentNullException.ThrowIfNull(component);
        ArgumentNullException.ThrowIfNull(nextInt);

        if (component.Count == 0)
            return MarbleColor.None;

        var candidates = new List<MarbleColor>(component.Count);
        var firstColor = MarbleColor.None;
        var allSame = true;

        for (var i = 0; i < component.Count; i++)
        {
            var color = component[i].Color;
            if (color == MarbleColor.None)
                continue;

            if (candidates.Count == 0)
                firstColor = color;
            else if (color != firstColor)
                allSame = false;

            candidates.Add(color);
        }

        if (candidates.Count == 0)
            return MarbleColor.None;

        if (allSame)
            return firstColor;

        var index = nextInt(0, candidates.Count);
        if (index < 0 || index >= candidates.Count)
            throw new ArgumentOutOfRangeException(nameof(nextInt), $"合并颜色索引 {index} 越出 [0, {candidates.Count})。");
        return candidates[index];
    }

    /// <summary>同色碰撞（白色除外）的数值加成倍率。</summary>
    public const double SameColorBonusMultiplier = 1.5d;

    /// <summary>任意一方为粉色时，本次撞击记分转入治疗 <c>HealCount</c>。</summary>
    public static bool IsPinkInteraction(MarbleColor sourceColor, MarbleColor pegColor) =>
        sourceColor == MarbleColor.Pink || pegColor == MarbleColor.Pink;

    /// <summary>来源与撞钉颜色相同且均非白色（<see cref="MarbleColor.None"/>）时触发 1.5× 同色倍率。</summary>
    public static bool IsSameColorBonus(MarbleColor sourceColor, MarbleColor pegColor) =>
        sourceColor != MarbleColor.None && sourceColor == pegColor;

    /// <summary>返回本次撞击/记分的同色倍率：同色（白色除外）为 1.5，其余为 1.0。</summary>
    public static double GetScoreMultiplier(MarbleColor sourceColor, MarbleColor pegColor) =>
        IsSameColorBonus(sourceColor, pegColor) ? SameColorBonusMultiplier : 1d;

    /// <summary>返回本次撞击/记分的倍率：满足同色（白色除外）或任一「协同」规则时为 1.5，其余为 1.0。</summary>
    public static double GetScoreMultiplier(
        MarbleColor sourceColor,
        MarbleColor pegColor,
        IReadOnlyList<MarbleColorSynergy>? synergies)
    {
        if (IsSameColorBonus(sourceColor, pegColor))
            return SameColorBonusMultiplier;
        if (synergies is not null)
        {
            for (var i = 0; i < synergies.Count; i++)
            {
                if (synergies[i].Matches(sourceColor, pegColor))
                    return SameColorBonusMultiplier;
            }
        }
        return 1d;
    }

    /// <summary>将弹珠/撞钉颜色映射为元素（白色与粉色返回 <see cref="EElement.None"/>）。</summary>
    public static EElement ToElement(MarbleColor color) => color switch
    {
        MarbleColor.Red => EElement.Red,
        MarbleColor.Yellow => EElement.Yellow,
        MarbleColor.Green => EElement.Green,
        MarbleColor.Blue => EElement.Blue,
        _ => EElement.None,
    };

    /// <summary>仅红/黄/绿/蓝四色返回 <c>true</c> 与对应元素，白色与粉色返回 <c>false</c>。</summary>
    public static bool TryToElement(MarbleColor color, out EElement element)
    {
        element = ToElement(color);
        return element != EElement.None;
    }

    /// <summary>将无属性或单一元素标志映射为对应颜色；多元素复合标志返回 <c>false</c>（不静默丢位）。</summary>
    public static bool TryFromSingleElement(EElement element, out MarbleColor color)
    {
        switch (element)
        {
            case EElement.None:
                color = MarbleColor.None;
                return true;
            case EElement.Red:
                color = MarbleColor.Red;
                return true;
            case EElement.Yellow:
                color = MarbleColor.Yellow;
                return true;
            case EElement.Green:
                color = MarbleColor.Green;
                return true;
            case EElement.Blue:
                color = MarbleColor.Blue;
                return true;
            default:
                color = MarbleColor.None;
                return false;
        }
    }

    /// <summary>单一元素直接映射为对应颜色；复合多元素返回 <see cref="MarbleColor.None"/>。</summary>
    public static MarbleColor FromSingleElementOrNone(EElement element) =>
        TryFromSingleElement(element, out var color) ? color : MarbleColor.None;
}