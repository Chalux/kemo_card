using System.Text.Json;
using KemoCard.Frame.Condition;
using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Condition;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class CardCostAndCadenceTests
{
    [OneTimeSetUp]
    public void EnsureCombatConditionsRegistered() => BaseGameContent.EnsureBuiltinConditionsRegistered();

    private static Dictionary<string, float> DefaultAttrs(float attack = 10f, float energy = 10f) => new(StringComparer.Ordinal)
    {
        [AttributeIds.MaxHealth] = 100f,
        [AttributeIds.Attack] = attack,
        [AttributeIds.Defense] = 0f,
        [AttributeIds.MaxEnergy] = energy,
        [AttributeIds.InitialEnergy] = energy,
    };

    private static Dictionary<string, object> JsonDict(string raw) =>
        JsonSerializer.Deserialize<Dictionary<string, object>>(raw)!;

    [Test]
    public void Crescendo_increments_on_strict_plus_one_cost_and_resets_otherwise()
    {
        CardDto MakeCard(string id, int cost) => new()
        {
            Id = id,
            CostType = ECostType.Energy,
            Cost = cost,
            TargetSide = ETargetSide.Enemy,
            TargetScope = ETargetScope.Single,
            TargetCount = 1,
            SkillRefs = [new SkillRefDto { SkillId = "skill.noop" }],
        };

        var registry = CombatTestHelper.CreateFullRegistry(
            cards: new Dictionary<string, CardDto>
            {
                ["c.0"] = MakeCard("c.0", 0),
                ["c.1"] = MakeCard("c.1", 1),
                ["c.2"] = MakeCard("c.2", 2),
                ["c.5"] = MakeCard("c.5", 5),
            },
            skills: new Dictionary<string, SkillDto>
            {
                ["skill.noop"] = new() { Id = "skill.noop" },
            });

        // 抽牌从抽牌堆顶部依次取 4 张（倒序或正序均可按手牌 RuntimeInstanceId 查找）
        var deck = new[]
        {
            new CardRuntimeEntry("c.0", "i0"),
            new CardRuntimeEntry("c.1", "i1"),
            new CardRuntimeEntry("c.2", "i2"),
            new CardRuntimeEntry("c.5", "i3"),
        };

        var chars = new[]
        {
            CharacterBattleInstance.CreateForTests("c0", DefaultAttrs(), drawPile: deck),
            CharacterBattleInstance.CreateForTests("c1", DefaultAttrs()),
            CharacterBattleInstance.CreateForTests("c2", DefaultAttrs()),
            CharacterBattleInstance.CreateForTests("c3", DefaultAttrs()),
        };

        using var sim = new CombatSimulation(
            new PlayerTeamState(chars, 400),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: 500)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 1);

        sim.BeginNextTurn(incrementTurnsIntoWave: true);
        chars[0].DrawCards(4);
        var target = new[] { new CombatTargetRef(ECombatSide.Enemy, 0) };
        int SlotOf(string cardId) => chars[0].HandSlots.First(s => s.CardId == cardId).SlotIndex;

        Assert.That(sim.TryApply(new PlayCardCommand(0, SlotOf("c.0"), target, "i0")).Success, Is.True);
        Assert.That(sim.CrescendoLevel, Is.EqualTo(1));

        Assert.That(sim.TryApply(new PlayCardCommand(0, SlotOf("c.1"), target, "i1")).Success, Is.True);
        Assert.That(sim.CrescendoLevel, Is.EqualTo(2));

        Assert.That(sim.TryApply(new PlayCardCommand(0, SlotOf("c.2"), target, "i2")).Success, Is.True);
        Assert.That(sim.CrescendoLevel, Is.EqualTo(3));

        // 跳费打出 5 费：打破严格 +1 连续序列，重置为 1
        Assert.That(sim.TryApply(new PlayCardCommand(0, SlotOf("c.5"), target, "i3")).Success, Is.True);
        Assert.That(sim.CrescendoLevel, Is.EqualTo(1));
    }

    [Test]
    public void Decrescendo_increments_on_strict_minus_one_cost_and_resets_otherwise()
    {
        CardDto MakeCard(string id, int cost) => new()
        {
            Id = id,
            CostType = ECostType.Energy,
            Cost = cost,
            TargetSide = ETargetSide.Enemy,
            TargetScope = ETargetScope.Single,
            TargetCount = 1,
            SkillRefs = [new SkillRefDto { SkillId = "skill.noop" }],
        };

        var registry = CombatTestHelper.CreateFullRegistry(
            cards: new Dictionary<string, CardDto>
            {
                ["c.3"] = MakeCard("c.3", 3),
                ["c.2"] = MakeCard("c.2", 2),
                ["c.1"] = MakeCard("c.1", 1),
                ["c.4"] = MakeCard("c.4", 4),
            },
            skills: new Dictionary<string, SkillDto>
            {
                ["skill.noop"] = new() { Id = "skill.noop" },
            });

        var deck = new[]
        {
            new CardRuntimeEntry("c.3", "i3"),
            new CardRuntimeEntry("c.2", "i2"),
            new CardRuntimeEntry("c.1", "i1"),
            new CardRuntimeEntry("c.4", "i4"),
        };

        var chars = new[]
        {
            CharacterBattleInstance.CreateForTests("c0", DefaultAttrs(energy: 12f), drawPile: deck),
            CharacterBattleInstance.CreateForTests("c1", DefaultAttrs()),
            CharacterBattleInstance.CreateForTests("c2", DefaultAttrs()),
            CharacterBattleInstance.CreateForTests("c3", DefaultAttrs()),
        };

        using var sim = new CombatSimulation(
            new PlayerTeamState(chars, 400),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: 500)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 1);

        sim.BeginNextTurn(incrementTurnsIntoWave: true);
        chars[0].DrawCards(4);
        var target = new[] { new CombatTargetRef(ECombatSide.Enemy, 0) };
        int SlotOf(string cardId) => chars[0].HandSlots.First(s => s.CardId == cardId).SlotIndex;

        Assert.That(sim.TryApply(new PlayCardCommand(0, SlotOf("c.3"), target, "i3")).Success, Is.True);
        Assert.That(sim.DecrescendoLevel, Is.EqualTo(1));

        Assert.That(sim.TryApply(new PlayCardCommand(0, SlotOf("c.2"), target, "i2")).Success, Is.True);
        Assert.That(sim.DecrescendoLevel, Is.EqualTo(2));

        Assert.That(sim.TryApply(new PlayCardCommand(0, SlotOf("c.1"), target, "i1")).Success, Is.True);
        Assert.That(sim.DecrescendoLevel, Is.EqualTo(3));

        // 跳费打出 4 费：打破严格 -1 连续序列，重置为 1
        Assert.That(sim.TryApply(new PlayCardCommand(0, SlotOf("c.4"), target, "i4")).Success, Is.True);
        Assert.That(sim.DecrescendoLevel, Is.EqualTo(1));
    }

    [Test]
    public void Card_cost_modifiers_and_conditional_cost_offsets_work_and_expire_on_turn_end()
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            cards: new Dictionary<string, CardDto>
            {
                ["c.base"] = new()
                {
                    Id = "c.base",
                    CostType = ECostType.Energy,
                    Cost = 3,
                    CostModifiers =
                    [
                        new ConditionalCostOffsetDto
                        {
                            Delta = -2,
                            Conditions =
                            [
                                new ConditionRefDto
                                {
                                    Kind = BuiltinCombatConditions.CrescendoAtLeast,
                                    Params = JsonDict("""{"level":2}"""),
                                },
                            ],
                        },
                    ],
                    TargetSide = ETargetSide.Enemy,
                    TargetScope = ETargetScope.Single,
                    TargetCount = 1,
                    SkillRefs = [new SkillRefDto { SkillId = "skill.hit" }],
                },
                ["c.zero"] = new()
                {
                    Id = "c.zero",
                    CostType = ECostType.Energy,
                    Cost = 0,
                    TargetSide = ETargetSide.Enemy,
                    TargetScope = ETargetScope.Single,
                    TargetCount = 1,
                    SkillRefs = [new SkillRefDto { SkillId = "skill.noop" }],
                },
                ["c.one"] = new()
                {
                    Id = "c.one",
                    CostType = ECostType.Energy,
                    Cost = 1,
                    TargetSide = ETargetSide.Enemy,
                    TargetScope = ETargetScope.Single,
                    TargetCount = 1,
                    SkillRefs = [new SkillRefDto { SkillId = "skill.noop" }],
                },
            },
            skills: new Dictionary<string, SkillDto>
            {
                ["skill.noop"] = new() { Id = "skill.noop" },
                ["skill.hit"] = new()
                {
                    Id = "skill.hit",
                    ActionRefs = [new SkillActionRefDto { ActionId = "act.cost_down" }],
                },
            },
            skillActions: new Dictionary<string, SkillActionDto>
            {
                ["act.cost_down"] = new()
                {
                    Id = "act.cost_down",
                    Kind = ESkillActionKind.ModifyCardCost,
                    Params = new Dictionary<string, object> { ["delta"] = -1, ["scope"] = "handAll", ["expiresTurnEnd"] = true },
                },
            });

        var deck = new[]
        {
            new CardRuntimeEntry("c.zero", "i0"),
            new CardRuntimeEntry("c.one", "i1"),
            new CardRuntimeEntry("c.base", "i2"),
        };
        var chars = Enumerable.Range(0, 4)
            .Select(i => CharacterBattleInstance.CreateForTests($"c{i}", DefaultAttrs(), drawPile: i == 0 ? deck : null))
            .ToArray();

        using var sim = new CombatSimulation(
            new PlayerTeamState(chars, 400),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: 500)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 2);

        sim.BeginNextTurn(incrementTurnsIntoWave: true);
        chars[0].DrawCards(3);
        HandSlot SlotOf(string cardId) => chars[0].HandSlots.First(s => s.CardId == cardId);
        var baseSlot = SlotOf("c.base");

        // 初始 Crescendo=0，c.base 为 3 费
        Assert.That(CardCostCalculator.Compute(sim, 0, baseSlot, registry.Store.Cards["c.base"]), Is.EqualTo(3));

        var target = new[] { new CombatTargetRef(ECombatSide.Enemy, 0) };
        Assert.That(sim.TryApply(new PlayCardCommand(0, SlotOf("c.zero").SlotIndex, target, "i0")).Success, Is.True); // Crescendo=1
        Assert.That(sim.TryApply(new PlayCardCommand(0, SlotOf("c.one").SlotIndex, target, "i1")).Success, Is.True);  // Crescendo=2 -> ConditionalCostOffset 激活 (-2)

        Assert.That(sim.CrescendoLevel, Is.EqualTo(2));
        Assert.That(CardCostCalculator.Compute(sim, 0, baseSlot, registry.Store.Cards["c.base"]), Is.EqualTo(1));

        // 施加 handAll 临时降费
        sim.EffectExecutor.ExecuteSkillActionRef(
            new SkillActionRefDto { ActionId = "act.cost_down" },
            sim,
            new CombatTargetRef(ECombatSide.Player, 0),
            target);
        Assert.That(CardCostCalculator.Compute(sim, 0, baseSlot, registry.Store.Cards["c.base"]), Is.EqualTo(0));

        // 跨回合后临时 handAll 降费失效（条件减费仍在，Crescendo 依然为 2）
        sim.RollTurnLedgers();
        Assert.That(CardCostCalculator.Compute(sim, 0, baseSlot, registry.Store.Cards["c.base"]), Is.EqualTo(1));
    }


}
