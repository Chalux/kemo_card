using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;

namespace KemoCard.Mod.Combat;

/// <summary>全队唯一的战斗抽牌堆与墓地。牌归构筑它的角色持有、施放和付费。</summary>
public sealed class TeamCardPiles
{
    private readonly IReadOnlyList<CharacterBattleInstance> _owners;
    private readonly List<CardRuntimeEntry> _draw;
    private readonly List<CardRuntimeEntry> _grave = [];
    public IReadOnlyList<CardRuntimeEntry> DrawPile { get; }
    public IReadOnlyList<CardRuntimeEntry> Graveyard { get; }
    public int HandCount => _owners.Sum(owner => owner.HandSlots.Count(slot => !slot.IsEmpty));
    public int RemainingHandSpace => CombatConstants.TeamHandLimit - HandCount;

    internal TeamCardPiles(IReadOnlyList<CharacterBattleInstance> owners, IEnumerable<CardRuntimeEntry>? cards = null)
    {
        _owners = owners;
        _draw = cards?.ToList() ?? [];
        DrawPile = _draw.AsReadOnly();
        Graveyard = _grave.AsReadOnly();
    }

    internal void ImportOwner(TeamCardPiles previous, int oldIndex, int newIndex)
    {
        _draw.AddRange(previous.DrawPile.Where(c => c.CharacterIndex == oldIndex).Select(c => c with { CharacterIndex = newIndex }));
        _grave.AddRange(previous.Graveyard.Where(c => c.CharacterIndex == oldIndex).Select(c => c with { CharacterIndex = newIndex }));
    }

    internal void ShuffleDrawPile(HostRng rng) => Shuffle(_draw, rng);

    // 组队入口也支持已持牌的角色。保留低槽位的手牌，多出的实例放回牌堆底。
    internal void ReturnExcessHandCards()
    {
        if (HandCount <= CombatConstants.TeamHandLimit)
            return;

        var retained = 0;
        for (var slotIndex = 0; slotIndex < CombatConstants.TeamHandLimit; slotIndex++)
        {
            for (var owner = 0; owner < _owners.Count; owner++)
            {
                var slot = _owners[owner].HandSlots[slotIndex];
                if (slot.IsEmpty)
                    continue;
                if (retained < CombatConstants.TeamHandLimit)
                {
                    retained++;
                    continue;
                }
                _draw.Insert(0, new CardRuntimeEntry(slot.CardId!, slot.RuntimeInstanceId!, owner));
                slot.ClearCard();
            }
        }
    }

    internal void Discard(CardRuntimeEntry card) => _grave.Add(card);

    internal void DiscardTop()
    {
        if (_draw.Count == 0)
            return;
        Discard(_draw[^1]);
        _draw.RemoveAt(_draw.Count - 1);
    }

    internal int Draw(int count, HostRng? rng, Action<int, HandSlot>? onDrawn = null, int? requiredOwner = null)
    {
        var drawn = 0;
        // 手牌上限与回调副作用都可能在循环中改变，因此每轮重新检查空位与合法牌。
        while (drawn < count)
        {
            if (RemainingHandSpace <= 0)
                break;

            var index = requiredOwner.HasValue
                ? _draw.FindLastIndex(card => card.CharacterIndex == requiredOwner)
                : (_draw.Count > 0 ? _draw.Count - 1 : -1);
            if (index < 0)
            {
                // 共享牌堆仍残留队友的牌、但指定归属的牌全在墓地时，也允许洗回墓地后继续定向抽取。
                if (!TryShuffleGraveyard(rng, requiredOwner))
                    break;
                index = requiredOwner.HasValue
                    ? _draw.FindLastIndex(card => card.CharacterIndex == requiredOwner)
                    : _draw.Count - 1;
                if (index < 0)
                    break;
            }

            var entry = _draw[index];
            HandSlot? slot = entry.CharacterIndex >= 0 && entry.CharacterIndex < _owners.Count
                ? _owners[entry.CharacterIndex].HandSlots.FirstOrDefault(s => s.IsEmpty)
                : null;
            if (slot is null)
                break;
            _draw.RemoveAt(index);
            slot.PlaceCard(entry.CardId, entry.RuntimeInstanceId);
            onDrawn?.Invoke(entry.CharacterIndex, slot);
            drawn++;
        }
        return drawn;
    }

    private bool TryShuffleGraveyard(HostRng? rng, int? requiredOwner)
    {
        if (rng is null || _grave.Count == 0)
            return false;
        if (requiredOwner.HasValue && !_grave.Exists(card => card.CharacterIndex == requiredOwner))
            return false;

        Shuffle(_grave, rng);
        _draw.AddRange(_grave);
        _grave.Clear();
        return true;
    }

    private static void Shuffle(List<CardRuntimeEntry> cards, HostRng rng)
    {
        for (var i = cards.Count - 1; i > 0; i--)
        {
            var j = rng.NextInt(0, i + 1);
            (cards[i], cards[j]) = (cards[j], cards[i]);
        }
    }
}