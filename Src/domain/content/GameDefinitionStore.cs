using KemoCard.Frame.Content;
using KemoCard.Domain.Content.Definitions;

namespace KemoCard.Domain.Content;

public sealed class GameDefinitionStore
{
    private readonly Dictionary<string, CharacterDto> _characters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EnemyDto> _enemies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BattleDto> _battles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EventDto> _events = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ItemDto> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CardDto> _cards = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SkillDto> _skills = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BuffDto> _buffs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EffectDto> _effects = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AttributeDefDto> _attributes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GameplayEffectDefDto> _gameplayEffects = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GameplayTagDefDto> _gameplayTags = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SkillActionDto> _skillActions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StoryDto> _stories = new(StringComparer.Ordinal);
    private readonly Dictionary<string, OrbTypeDto> _orbTypes = new(StringComparer.Ordinal);

    public bool TryGetCharacter(string id, out CharacterDto dto) => TryGet(_characters, id, out dto);

    public bool TryGetEnemy(string id, out EnemyDto dto) => TryGet(_enemies, id, out dto);

    public bool TryGetBattle(string id, out BattleDto dto) => TryGet(_battles, id, out dto);

    public bool TryGetEvent(string id, out EventDto dto) => TryGet(_events, id, out dto);

    public bool TryGetItem(string id, out ItemDto dto) => TryGet(_items, id, out dto);

    public bool TryGetCard(string id, out CardDto dto) => TryGet(_cards, id, out dto);

    public bool TryGetSkill(string id, out SkillDto dto) => TryGet(_skills, id, out dto);

    public bool TryGetBuff(string id, out BuffDto dto) => TryGet(_buffs, id, out dto);

    public bool TryGetEffect(string id, out EffectDto dto) => TryGet(_effects, id, out dto);

    public bool TryGetAttribute(string id, out AttributeDefDto dto) => TryGet(_attributes, id, out dto);

    public bool TryGetGameplayEffect(string id, out GameplayEffectDefDto dto) => TryGet(_gameplayEffects, id, out dto);

    public bool TryGetGameplayTag(string id, out GameplayTagDefDto dto) => TryGet(_gameplayTags, id, out dto);

    public bool TryGetSkillAction(string id, out SkillActionDto dto) => TryGet(_skillActions, id, out dto);

    public bool TryGetStory(string id, out StoryDto dto) => TryGet(_stories, id, out dto);

    public bool TryGetOrbType(string id, out OrbTypeDto dto) => TryGet(_orbTypes, id, out dto);

    private static bool TryGet<T>(Dictionary<string, T> source, string? id, out T dto)
    {
        if (id is null)
        {
            dto = default!;
            return false;
        }

        return source.TryGetValue(id, out dto!);
    }

    public IReadOnlyDictionary<string, CharacterDto> Characters => _characters;

    /// <summary>未屏蔽（重做完成）的可展示角色。</summary>
    public IEnumerable<CharacterDto> EnabledCharacters => _characters.Values.Where(static c => !c.Disabled);

    /// <summary>
    /// 收集仅归属于已屏蔽角色的专属卡 ID：
    /// 若某张专属卡同时出现在未屏蔽角色的卡列表中，则不会被隐藏。
    /// </summary>
    public HashSet<string> CollectDisabledExclusiveCardIds()
    {
        var disabledCards = new HashSet<string>(StringComparer.Ordinal);
        var enabledCards = new HashSet<string>(StringComparer.Ordinal);

        foreach (var character in _characters.Values)
        {
            var target = character.Disabled ? disabledCards : enabledCards;
            foreach (var cardId in character.Cards)
            {
                if (_cards.TryGetValue(cardId, out var card) && card.IsExclusive)
                {
                    target.Add(cardId);
                }
            }
        }

        disabledCards.ExceptWith(enabledCards);
        return disabledCards;
    }

    public IReadOnlyDictionary<string, EnemyDto> Enemies => _enemies;

    public IReadOnlyDictionary<string, BattleDto> Battles => _battles;

    public IReadOnlyDictionary<string, EventDto> Events => _events;

    public IReadOnlyDictionary<string, ItemDto> Items => _items;

    public IReadOnlyDictionary<string, CardDto> Cards => _cards;

    public IReadOnlyDictionary<string, SkillDto> Skills => _skills;

    public IReadOnlyDictionary<string, BuffDto> Buffs => _buffs;

    public IReadOnlyDictionary<string, EffectDto> Effects => _effects;

    public IReadOnlyDictionary<string, AttributeDefDto> Attributes => _attributes;

    public IReadOnlyDictionary<string, GameplayEffectDefDto> GameplayEffects => _gameplayEffects;

    public IReadOnlyDictionary<string, GameplayTagDefDto> GameplayTags => _gameplayTags;

    public IReadOnlyDictionary<string, SkillActionDto> SkillActions => _skillActions;

    public IReadOnlyDictionary<string, StoryDto> Stories => _stories;

    public IReadOnlyDictionary<string, OrbTypeDto> OrbTypes => _orbTypes;

    public bool Contains(EContentCategory category, string id)
    {
        if (id is null)
        {
            return false;
        }

        return category switch
        {
            EContentCategory.Character => _characters.ContainsKey(id),
            EContentCategory.Enemy => _enemies.ContainsKey(id),
            EContentCategory.Battle => _battles.ContainsKey(id),
            EContentCategory.Event => _events.ContainsKey(id),
            EContentCategory.Item => _items.ContainsKey(id),
            EContentCategory.Card => _cards.ContainsKey(id),
            EContentCategory.Skill => _skills.ContainsKey(id),
            EContentCategory.Buff => _buffs.ContainsKey(id),
            EContentCategory.Effect => _effects.ContainsKey(id),
            EContentCategory.Attribute => _attributes.ContainsKey(id),
            EContentCategory.GameplayEffect => _gameplayEffects.ContainsKey(id),
            EContentCategory.GameplayTag => _gameplayTags.ContainsKey(id),
            EContentCategory.SkillAction => _skillActions.ContainsKey(id),
            EContentCategory.Story => _stories.ContainsKey(id),
            EContentCategory.OrbType => _orbTypes.ContainsKey(id),
            _ => false,
        };
    }

    internal void Clear()
    {
        _characters.Clear();
        _enemies.Clear();
        _battles.Clear();
        _events.Clear();
        _items.Clear();
        _cards.Clear();
        _skills.Clear();
        _buffs.Clear();
        _effects.Clear();
        _attributes.Clear();
        _gameplayEffects.Clear();
        _gameplayTags.Clear();
        _skillActions.Clear();
        _stories.Clear();
        _orbTypes.Clear();
    }

    internal void Remove(EContentCategory category, string id)
    {
        switch (category)
        {
            case EContentCategory.Character:
                _characters.Remove(id);
                break;
            case EContentCategory.Enemy:
                _enemies.Remove(id);
                break;
            case EContentCategory.Battle:
                _battles.Remove(id);
                break;
            case EContentCategory.Event:
                _events.Remove(id);
                break;
            case EContentCategory.Item:
                _items.Remove(id);
                break;
            case EContentCategory.Card:
                _cards.Remove(id);
                break;
            case EContentCategory.Skill:
                _skills.Remove(id);
                break;
            case EContentCategory.Buff:
                _buffs.Remove(id);
                break;
            case EContentCategory.Effect:
                _effects.Remove(id);
                break;
            case EContentCategory.Attribute:
                _attributes.Remove(id);
                break;
            case EContentCategory.GameplayEffect:
                _gameplayEffects.Remove(id);
                break;
            case EContentCategory.GameplayTag:
                _gameplayTags.Remove(id);
                break;
            case EContentCategory.SkillAction:
                _skillActions.Remove(id);
                break;
            case EContentCategory.Story:
                _stories.Remove(id);
                break;
            case EContentCategory.OrbType:
                _orbTypes.Remove(id);
                break;
        }
    }

    internal Dictionary<string, CharacterDto> CharactersMutable => _characters;

    internal Dictionary<string, EnemyDto> EnemiesMutable => _enemies;

    internal Dictionary<string, BattleDto> BattlesMutable => _battles;

    internal Dictionary<string, EventDto> EventsMutable => _events;

    internal Dictionary<string, ItemDto> ItemsMutable => _items;

    internal Dictionary<string, CardDto> CardsMutable => _cards;

    internal Dictionary<string, SkillDto> SkillsMutable => _skills;

    internal Dictionary<string, BuffDto> BuffsMutable => _buffs;

    internal Dictionary<string, EffectDto> EffectsMutable => _effects;

    internal Dictionary<string, AttributeDefDto> AttributesMutable => _attributes;

    internal Dictionary<string, GameplayEffectDefDto> GameplayEffectsMutable => _gameplayEffects;

    internal Dictionary<string, GameplayTagDefDto> GameplayTagsMutable => _gameplayTags;

    internal Dictionary<string, SkillActionDto> SkillActionsMutable => _skillActions;

    internal Dictionary<string, StoryDto> StoriesMutable => _stories;

    internal Dictionary<string, OrbTypeDto> OrbTypesMutable => _orbTypes;
}