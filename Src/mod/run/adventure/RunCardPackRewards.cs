using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;

namespace KemoCard.Mod.Run.Adventure;

/// <summary>卡包只投放非专属卡的链底 ID；已持有链升一阶，满级或无升级链的已持有卡出池。</summary>
public sealed class RunCardPackRewards(RunController run, GameDefinitionStore store)
{
    #region 卡包投放与升阶

    public static bool IsPackCard(CardDto card) => !card.IsExclusive && card.Rarity != ERarity.Exclusive &&
        !card.HideInDex && card.Role != ERole.None;

    public IReadOnlyList<CardDto> EligibleCards() => store.Cards.Values.Where(IsPackCard)
        .GroupBy(card => string.IsNullOrWhiteSpace(card.CardGroupId)
            ? $"card:{card.Id}"
            : $"group:{card.CardGroupId}:{(int)card.Role}", StringComparer.Ordinal)
        .Select(group => group.OrderBy(card => card.UpgradeTier).ThenBy(card => card.Id, StringComparer.Ordinal).First())
        .Where(card => ResolveGrant(card.Id) is not null).OrderBy(card => card.Id, StringComparer.Ordinal).ToArray();

    public CardDto? ResolveGrant(string rootId)
    {
        if (!store.TryGetCard(rootId, out var root) || !IsPackCard(root)) return null;
        var chain = Chain(root);
        if (chain[0].Id != rootId) return null;
        var highest = chain.Where(card => run.State.CardCollection.Contains(card.Id)).LastOrDefault();
        return highest is null ? root : chain.FirstOrDefault(card => card.UpgradeTier > highest.UpgradeTier);
    }

    private CardDto[] Chain(CardDto card) => string.IsNullOrWhiteSpace(card.CardGroupId) ? [card] :
        store.Cards.Values.Where(candidate => candidate.CardGroupId == card.CardGroupId && candidate.Role == card.Role && IsPackCard(candidate))
            .OrderBy(candidate => candidate.UpgradeTier).ThenBy(candidate => candidate.Id, StringComparer.Ordinal).ToArray();

    public bool CanGrant(IReadOnlyList<string> rootIds) => !run.State.Phase.IsCombatPhase() &&
        rootIds.Distinct(StringComparer.Ordinal).Count() == rootIds.Count &&
        rootIds.All(id => ResolveGrant(id) is not null);

    public bool Grant(IReadOnlyList<string> rootIds)
    {
        if (!CanGrant(rootIds)) return false;
        // 先计算全部结果，避免前半包入库后才发现后半包已满级。
        var grants = rootIds.Select(id => ResolveGrant(id)!).ToArray();
        foreach (var grant in grants)
        {
            var oldIds = Chain(grant).Where(card => card.UpgradeTier < grant.UpgradeTier).Select(card => card.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var id in oldIds) run.RemoveCard(id);
            run.AddCard(grant.Id, grant.Role);
        }
        foreach (var role in grants.Select(grant => grant.Role).Distinct())
            run.NotifyDeckChanged(role);
        return true;
    }

    #endregion
}