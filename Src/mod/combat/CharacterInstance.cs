using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;

namespace KemoCard.Mod.Combat;

public sealed class CharacterInstance
{
    public const int MinStars = PassiveRefDto.MinRequiredStars;
    public const int MaxStars = PassiveRefDto.MaxRequiredStars;

    private readonly List<DeckPreset> _decks = [];
    private readonly IReadOnlyList<DeckPreset> _deckView;

    public string InstanceId { get; }
    public string DefinitionId { get; private set; } = "";
    public CharacterDto? Definition { get; private set; }
    public IReadOnlyList<DeckPreset> Decks => _deckView;
    public int CurrentDeckIndex { get; private set; }
    public bool IsDeckLocked { get; private set; }

    /// <summary>局内角色星级（默认 0 星，最高 2 星，只增不减；非局外成长）。</summary>
    public int Stars { get; private set; }

    public CharacterInstance(CharacterDto definition, string? instanceId = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _deckView = _decks.AsReadOnly();
        InstanceId = instanceId ?? Guid.NewGuid().ToString("N");
        BindDefinition(definition);
        AddDeck(DeckPreset.CreateWithExclusiveCards(definition));
        CurrentDeckIndex = 0;
    }

    public CharacterInstance()
    {
        _deckView = _decks.AsReadOnly();
        InstanceId = Guid.NewGuid().ToString("N");
        DefinitionId = "";
    }

    public void BindDefinition(CharacterDto definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        Definition = definition;
        DefinitionId = definition.Id;
    }

    public void SetDeckLocked(bool locked) => IsDeckLocked = locked;

    /// <summary>提升角色星级（只增不减，上限 <see cref="MaxStars"/>）；返回是否实际提升了星级。</summary>
    public bool TryAddStars(int delta = 1)
    {
        if (delta <= 0 || Stars >= MaxStars)
            return false;

        Stars = Math.Min(MaxStars, Stars + delta);
        return true;
    }

    /// <summary>从 Run 存档恢复星级（仅允许单调恢复到 <c>[MinStars, MaxStars]</c>，不可降低当前星级）。</summary>
    internal void RestoreStars(int stars)
    {
        var clamped = Math.Clamp(stars, MinStars, MaxStars);
        if (clamped > Stars)
            Stars = clamped;
    }

    /// <summary>该角色当前星级是否已解锁指定被动。</summary>
    public bool IsPassiveUnlocked(PassiveRefDto passive)
    {
        ArgumentNullException.ThrowIfNull(passive);
        return Stars >= passive.RequiredStars;
    }

    public bool TryCreateDeck()
    {
        if (IsDeckLocked || Definition is null)
            return false;
        if (_decks.Count >= CombatConstants.MaxDecksPerCharacter)
            return false;

        AddDeck(DeckPreset.CreateWithExclusiveCards(Definition));
        return true;
    }

    public bool TryEditDeck(int deckIndex, Action<DeckPreset> edit)
    {
        if (IsDeckLocked)
            return false;
        if (deckIndex < 0 || deckIndex >= _decks.Count)
            return false;

        edit(_decks[deckIndex]);
        return true;
    }

    public bool TrySetCurrentDeck(int index)
    {
        if (IsDeckLocked)
            return false;
        if (index < 0 || index >= _decks.Count)
            return false;

        CurrentDeckIndex = index;
        return true;
    }

    public void ApplyDeckSnapshots(IReadOnlyList<IReadOnlyList<string>> deckSnapshots, int currentDeckIndex)
    {
        ArgumentNullException.ThrowIfNull(deckSnapshots);
        if (IsDeckLocked)
            throw new InvalidOperationException("战斗期间不能替换卡组快照。");
        if (deckSnapshots.Count == 0)
            return;

        _decks.Clear();
        foreach (var cardIds in deckSnapshots)
            AddDeck(new DeckPreset(Guid.NewGuid().ToString("N"), null, cardIds));

        CurrentDeckIndex = currentDeckIndex >= 0 && currentDeckIndex < _decks.Count
            ? currentDeckIndex
            : 0;
    }

    public DeckPreset? GetCurrentDeck()
    {
        if (_decks.Count == 0 || CurrentDeckIndex < 0 || CurrentDeckIndex >= _decks.Count)
            return null;
        return _decks[CurrentDeckIndex];
    }

    private void AddDeck(DeckPreset deck)
    {
        deck.BindLock(() => IsDeckLocked);
        _decks.Add(deck);
    }

    public HashSet<string> GetBuildableCardIds(IReadOnlySet<string> obtainedCardIds)
    {
        var set = new HashSet<string>(obtainedCardIds, StringComparer.Ordinal);
        if (Definition is not null)
        {
            foreach (var cardId in Definition.Cards)
                set.Add(cardId);
        }
        return set;
    }

    public DeckValidationResult ValidateCurrentDeck(IReadOnlySet<string> obtainedCardIds)
    {
        var deck = GetCurrentDeck();
        if (deck is null)
            return DeckValidationResult.Fail([]);
        return deck.Validate(GetBuildableCardIds(obtainedCardIds));
    }

    public Dictionary<string, float> ComputeAttributeMap(GameDefinitionRegistry definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var deck = GetCurrentDeck();
        if (deck is null)
            return new Dictionary<string, float>(StringComparer.Ordinal);

        var totals = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var cardId in deck.CardIds)
        {
            if (!definitions.Store.TryGetCard(cardId, out var card) || card.Stats is null)
                continue;
            var contribution = AttributeContributionMapper.MapCardStats(card.Stats);
            foreach (var (attributeId, value) in contribution)
            {
                totals.TryGetValue(attributeId, out var current);
                totals[attributeId] = current + value;
            }
        }

        // 角色定义级的能量保底：加算在卡组贡献之上，卡组未成型时也能保证面板能量。
        if (Definition is not null)
        {
            MergeCharacterEnergy(totals, AttributeIds.MaxEnergy, Definition.MaxEnergy);
            MergeCharacterEnergy(totals, AttributeIds.InitialEnergy, Definition.InitialEnergy);
        }

        return totals;
    }

    private static void MergeCharacterEnergy(Dictionary<string, float> totals, string attributeId, int value)
    {
        if (value <= 0)
            return;
        totals.TryGetValue(attributeId, out var current);
        totals[attributeId] = current + value;
    }

    public CharacterAttributes ComputeAttributes(GameDefinitionRegistry definitions) =>
        CharacterAttributes.FromMap(ComputeAttributeMap(definitions));
}