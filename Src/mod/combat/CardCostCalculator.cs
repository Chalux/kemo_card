using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Combat.Condition;
using KemoCard.Mod.Combat.Runtime;

namespace KemoCard.Mod.Combat;

public enum EHandCardSynergy
{
    None,
    CrescendoContinuation,
    CostReduced,
}

public readonly record struct HandCardCostInfo(int EffectiveCost, EHandCardSynergy Synergy);

/// <summary>计算打出卡牌所需的能量（含临时增减费与动态条件减费）。</summary>
public static class CardCostCalculator
{
    public static int Compute(CardDto card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card.CostType == ECostType.Energy ? Math.Max(0, card.Cost) : 0;
    }

    /// <summary>计算手牌实际费用与联动/减费语义（供 UI 消费，避免界面重算战斗规则）。</summary>
    public static HandCardCostInfo EvaluateHandCard(
        CombatSimulation simulation,
        int characterIndex,
        HandSlot slot,
        CardDto card,
        bool canInteract)
    {
        var effectiveCost = Compute(simulation, characterIndex, slot, card);
        if (!canInteract
            || card.CostType != ECostType.Energy
            || characterIndex < 0
            || characterIndex >= simulation.PlayerTeam.Characters.Count)
        {
            return new HandCardCostInfo(effectiveCost, EHandCardSynergy.None);
        }

        var owner = simulation.PlayerTeam.Characters[characterIndex];
        if (effectiveCost > owner.AvailableEnergy)
        {
            return new HandCardCostInfo(effectiveCost, EHandCardSynergy.None);
        }

        if (simulation.IsNextCardCrescendoContinuation(effectiveCost))
        {
            return new HandCardCostInfo(effectiveCost, EHandCardSynergy.CrescendoContinuation);
        }

        if (effectiveCost < card.Cost)
        {
            return new HandCardCostInfo(effectiveCost, EHandCardSynergy.CostReduced);
        }

        return new HandCardCostInfo(effectiveCost, EHandCardSynergy.None);
    }

    public static int Compute(CombatSimulation simulation, int characterIndex, HandSlot slot, CardDto card)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(card);

        if (card.CostType != ECostType.Energy)
            return 0;

        var cost = Math.Max(0, card.Cost);
        if (slot.RuntimeInstanceId is { } runtimeId)
            cost += simulation.GetTempCardCostDelta(runtimeId);

        if (characterIndex >= 0 && characterIndex < simulation.PlayerTeam.Characters.Count)
            cost += simulation.PlayerTeam.Characters[characterIndex].PreviewPendingCostDelta(card);

        if (card.CostModifiers.Count > 0 && characterIndex >= 0 && characterIndex < simulation.PlayerTeam.Characters.Count)
        {
            var owner = simulation.PlayerTeam.Characters[characterIndex];
            var context = new CombatCondContext(simulation, characterIndex, (int)owner.Element, (int)owner.Race);
            foreach (var mod in card.CostModifiers)
            {
                if (mod.Conditions.Count == 0 ||
                    CombatConditionEvaluator.Pass(mod.Conditions, context, $"card:{card.Id}:costModifiers"))
                {
                    cost += mod.Delta;
                }
            }
        }

        cost = Math.Max(0, cost);
        if (slot.RuntimeInstanceId is { } rid && simulation.HasMirror(rid))
            return -cost;

        return cost;
    }
}
