using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Rules.Builtin;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// 战斗模拟测试构造器：既保留既有静态工厂，也提供链式 Fluent API（<see cref="Create"/>），
/// 避免各测试文件重复 20~30 行的队伍 / 敌人 / 注册表拼装样板。
/// </summary>
internal static class CombatSimulationTestBuilder
{
    internal const string PartyHpCardId = "test.party_hp";
    internal const string MarkableCardId = "test.markable";

    public static FluentCombatSimulationBuilder Create() => new();

    private static IReadOnlyDictionary<string, float> BuildCharacterAttributes(
        float maxHealth = 10f,
        float maxEnergy = 0f,
        float initialEnergy = 0f)
    {
        return new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = maxHealth,
            [AttributeIds.MaxEnergy] = maxEnergy,
            [AttributeIds.InitialEnergy] = initialEnergy,
        };
    }

    public static IReadOnlyList<CharacterInstance> CreateParty(int count, GameDefinitionRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        if (count <= 0)
            throw new ArgumentOutOfRangeException(nameof(count));

        var cardIds = registry.Store.TryGetCard(PartyHpCardId, out _)
            ? new List<string> { PartyHpCardId }
            : [];

        return Enumerable.Range(0, count)
            .Select(index => new CharacterInstance(new CharacterDto
            {
                Id = $"party_{index}",
                Cards = cardIds,
            }))
            .ToArray();
    }

    public static CombatSimulation Minimal(
        EnemyUnit enemy,
        GameDefinitionRegistry registry,
        IEnumerable<ICombatRule>? rules = null)
    {
        ArgumentNullException.ThrowIfNull(enemy);
        ArgumentNullException.ThrowIfNull(registry);

        var attrs = BuildCharacterAttributes();
        var player = new PlayerTeamState(
            [CharacterBattleInstance.CreateForTests("c0", attrs)],
            sharedMaxHp: 10);
        var enemyTeam = new EnemyTeamState([enemy]);
        var ruleEngine = new CombatRuleEngine(rules ?? []);
        return new CombatSimulation(player, enemyTeam, ruleEngine, registry);
    }

    public static CombatSimulation Standard() => FullBattle(seed: 1);

    public static CombatSimulation FullBattle(int seed)
    {
        var battle = new BattleDto
        {
            Id = "test_battle",
            CombatRuleIds =
            [
                SharedHpDefeatRule.RuleId,
                AllEnemiesDefeatedVictoryRule.RuleId,
            ],
            Waves =
            [
                new BattleWaveDto
                {
                    EnemySpawns = [new EnemySpawnDto { EnemyId = "slime", Count = 1 }],
                },
            ],
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            cards: new Dictionary<string, CardDto>
            {
                [PartyHpCardId] = new()
                {
                    Id = PartyHpCardId,
                    Stats = new CardStatBlockDto { HpCap = 10 },
                },
            },
            enemies: new Dictionary<string, EnemyDto> { ["slime"] = new() { Id = "slime", MaxHp = 10 } },
            battles: new Dictionary<string, BattleDto> { [battle.Id] = battle });
        var catalog = CombatRuleCatalog.CreateDefault();
        var party = CreateParty(count: CombatConstants.SlotCount, registry);
        var sim = CombatSimulationFactory.TryCreate(
            battle,
            party,
            registry,
            new HostRng(seed, "combat"),
            runSeed: seed,
            runRuleIds: null,
            scriptHost: null,
            modId: "test.mod",
            catalog,
            out var error);
        if (sim is null)
            throw new InvalidOperationException(error ?? "FullBattle 战斗模拟创建失败。");

        sim.TransitionTo(ECombatPhase.Player);
        sim.Marble.BeginTurn(sim.TurnNumber, sim.PlayerTeam.Characters.Count);
        return sim;
    }

    public static CombatSimulation StandardPlayerPhase()
    {
        return Create()
            .WithInitialPhase(ECombatPhase.Player)
            .WithCharacters(4, maxHp: 10f, attack: 0f, healPower: 0f, energy: 0)
            .WithSharedMaxHp(40)
            .WithEnemies(1, maxHp: 10)
            .Build();
    }

    /// <summary>
    /// 玩家阶段：4 名角色，每人手上抓好 <paramref name="handSize"/> 张 <see cref="MarkableCardId"/>，
    /// 可用能量已灌满，供「标记入队」相关测试使用。
    /// </summary>
    public static CombatSimulation PlayerPhaseWithHand(
        ECostType costType = ECostType.Energy,
        int cost = 1,
        int energy = 5,
        int handSize = 3, int characterCount = 4, int deckSize = 5)
    {
        var registry = new GameDefinitionRegistry();
        RebuildMarkableContent(registry, costType, cost);

        var attrs = BuildCharacterAttributes(maxEnergy: energy, initialEnergy: energy);
        var characters = Enumerable.Range(0, characterCount)
            .Select(i => CharacterBattleInstance.CreateForTests(
                $"c{i}",
                attrs,
                Enumerable.Range(0, deckSize)
                    .Select(slot => new CardRuntimeEntry(MarkableCardId, $"rt-c{i}-{slot}"))))
            .ToArray();
        foreach (var character in characters)
        {
            character.DrawCards(handSize);
            character.RefillAvailableEnergy();
        }

        return Create()
            .WithRegistry(registry)
            .WithCharacters(characters)
            .WithSharedMaxHp(40)
            .WithEnemies(1, maxHp: 100)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
    }

    private static void RebuildMarkableContent(
        GameDefinitionRegistry registry,
        ECostType costType,
        int cost)
    {
        var card = new CardDto
        {
            Id = MarkableCardId,
            DisplayNameId = MarkableCardId,
            CostType = costType,
            Cost = cost,
            TargetSide = ETargetSide.Enemy,
            TargetScope = ETargetScope.Single,
            TargetCount = 1,
            RetargetPolicy = ERetargetPolicy.Default,
            SkillRefs = [new SkillRefDto { SkillId = "skill.markable" }],
        };
        CombatTestHelper.RebuildInto(
            registry,
            cards: new Dictionary<string, CardDto> { [card.Id] = card },
            skills: new Dictionary<string, SkillDto>
            {
                ["skill.markable"] = new()
                {
                    Id = "skill.markable",
                    EffectRefs = [new EffectRefDto { EffectId = "effect.markable" }],
                },
            },
            effects: new Dictionary<string, EffectDto>
            {
                ["effect.markable"] = new()
                {
                    Id = "effect.markable",
                    Kind = EEffectKind.Damage,
                    Params = new Dictionary<string, object> { ["amount"] = 1 },
                },
            });
    }
}

/// <summary>
/// 链式战斗模拟构造器：默认构建 4 人队（100 HP / 20 攻 / 10 能量）、1 个 1000 HP 史莱姆、玩家阶段。
/// </summary>
internal sealed class FluentCombatSimulationBuilder
{
    private int _seed = 1;
    private ECombatPhase _initialPhase = ECombatPhase.Player;
    private int? _sharedMaxHp;
    private GameDefinitionRegistry? _registry;
    private bool _autoRefillEnergy;
    private BattleDto? _battle;
    private IContentEffectScriptHost? _scriptHost;
    private string _modId = "test.mod";
    private readonly List<ICombatRule> _rules = [];
    private List<CharacterBattleInstance>? _characters;
    private List<EnemyUnit>? _enemies;

    private readonly Dictionary<string, CardDto> _cards = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SkillDto> _skills = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EffectDto> _effects = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SkillActionDto> _skillActions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BuffDto> _buffs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GameplayEffectDefDto> _gameplayEffects = new(StringComparer.Ordinal);
    private readonly Dictionary<string, OrbTypeDto> _orbs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AttributeDefDto> _attributes = new(StringComparer.Ordinal);

    public FluentCombatSimulationBuilder WithSeed(int seed) { _seed = seed; return this; }
    public FluentCombatSimulationBuilder WithInitialPhase(ECombatPhase phase) { _initialPhase = phase; return this; }
    public FluentCombatSimulationBuilder WithSharedMaxHp(int sharedMaxHp) { _sharedMaxHp = sharedMaxHp; return this; }
    public FluentCombatSimulationBuilder WithRegistry(GameDefinitionRegistry registry) { _registry = registry; return this; }
    public FluentCombatSimulationBuilder WithBaseGameContent() { _registry = BaseGameContent.ReadOnlyRegistry; return this; }
    public FluentCombatSimulationBuilder WithMutableBaseGameContent() { _registry = BaseGameContent.BuildRegistry(); return this; }
    public FluentCombatSimulationBuilder WithBattle(BattleDto battle) { _battle = battle; return this; }
    public FluentCombatSimulationBuilder AutoRefillEnergy() { _autoRefillEnergy = true; return this; }

    public FluentCombatSimulationBuilder WithScriptHost(IContentEffectScriptHost host, string modId = "test.mod")
    {
        _scriptHost = host;
        _modId = modId;
        return this;
    }

    public FluentCombatSimulationBuilder WithRules(params ICombatRule[] rules)
    {
        _rules.AddRange(rules);
        return this;
    }

    public FluentCombatSimulationBuilder WithCard(CardDto card) { _cards[card.Id] = card; return this; }
    public FluentCombatSimulationBuilder WithSkill(SkillDto skill) { _skills[skill.Id] = skill; return this; }
    public FluentCombatSimulationBuilder WithEffect(EffectDto effect) { _effects[effect.Id] = effect; return this; }
    public FluentCombatSimulationBuilder WithSkillAction(SkillActionDto action) { _skillActions[action.Id] = action; return this; }
    public FluentCombatSimulationBuilder WithBuff(BuffDto buff) { _buffs[buff.Id] = buff; return this; }
    public FluentCombatSimulationBuilder WithGameplayEffect(GameplayEffectDefDto ge) { _gameplayEffects[ge.Id] = ge; return this; }
    public FluentCombatSimulationBuilder WithOrb(OrbTypeDto orb) { _orbs[orb.Id] = orb; return this; }
    public FluentCombatSimulationBuilder WithAttribute(AttributeDefDto attr) { _attributes[attr.Id] = attr; return this; }

    public FluentCombatSimulationBuilder WithCharacters(params CharacterBattleInstance[] characters)
    {
        _characters = [.. characters];
        return this;
    }

    public FluentCombatSimulationBuilder WithCharacter(CharacterBattleInstance character)
    {
        _characters ??= [];
        _characters.Add(character);
        return this;
    }

    public FluentCombatSimulationBuilder WithCharacters(
        int count = CombatConstants.SlotCount,
        float maxHp = 100f,
        float attack = 20f,
        float healPower = 10f,
        int energy = 10,
        int skillCounterCap = 20,
        EElement element = EElement.None,
        ERace race = ERace.None,
        IReadOnlyList<ActiveSkillChainEntryDto>? activeSkillChain = null)
    {
        var attrs = new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = maxHp,
            [AttributeIds.Attack] = attack,
            [AttributeIds.HealPower] = healPower,
            [AttributeIds.MaxEnergy] = energy,
            [AttributeIds.InitialEnergy] = energy,
        };
        _characters = Enumerable.Range(0, count)
            .Select(i => CharacterBattleInstance.CreateForTests(
                $"c{i}", attrs,
                skillCounterCap: skillCounterCap,
                activeSkillChain: i == 0 ? activeSkillChain : null,
                element: element,
                race: race))
            .ToList();
        return this;
    }

    public FluentCombatSimulationBuilder WithEnemies(params EnemyUnit[] enemies)
    {
        _enemies = [.. enemies];
        return this;
    }

    public FluentCombatSimulationBuilder WithEnemies(int count = 1, int maxHp = 1000, string enemyDefId = "slime")
    {
        _enemies = Enumerable.Range(0, count)
            .Select(i => new EnemyUnit($"e{i}", enemyDefId, maxHp))
            .ToList();
        return this;
    }

    public CombatSimulation Build()
    {
        var characters = _characters ?? BuildDefaultCharacters();
        if (_autoRefillEnergy)
        {
            foreach (var c in characters)
                c.RefillAvailableEnergy();
        }

        var enemies = _enemies ?? [new EnemyUnit("e0", "slime", 1000)];
        var sharedMaxHp = _sharedMaxHp ?? (int)MathF.Max(1f, characters.Sum(c => c.Asc.GetCurrentValue(AttributeIds.MaxHealth)));
        var registry = _registry ?? CombatTestHelper.CreateFullRegistry(
            cards: _cards,
            skills: _skills,
            effects: _effects,
            buffs: _buffs,
            attributes: _attributes,
            gameplayEffects: _gameplayEffects,
            skillActions: _skillActions,
            orbs: _orbs);

        return new CombatSimulation(
            new PlayerTeamState(characters, sharedMaxHp),
            new EnemyTeamState(enemies),
            new CombatRuleEngine(_rules),
            registry,
            initialPhase: _initialPhase,
            battle: _battle,
            scriptHost: _scriptHost,
            modId: _modId,
            runSeed: _seed);
    }

    private static List<CharacterBattleInstance> BuildDefaultCharacters()
    {
        var attrs = new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = 100f,
            [AttributeIds.Attack] = 20f,
            [AttributeIds.HealPower] = 10f,
            [AttributeIds.MaxEnergy] = 10f,
            [AttributeIds.InitialEnergy] = 10f,
        };
        return Enumerable.Range(0, CombatConstants.SlotCount)
            .Select(i => CharacterBattleInstance.CreateForTests($"c{i}", attrs))
            .ToList();
    }
}
