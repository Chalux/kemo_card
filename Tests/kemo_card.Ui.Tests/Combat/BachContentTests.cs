using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class BachContentTests
{
    private static CombatTargetRef Player(int i = 0) => new(ECombatSide.Player, i);
    private static CombatTargetRef Enemy(int i = 0) => new(ECombatSide.Enemy, i);

    [Test]
    public void Cantata_deals_aoe_green_damage_and_benefits_from_both_card_and_skill_damage_scales()
    {
        using var sim = Build(cards: ["bach_cantata"], enemyCount: 2);
        var bach = sim.PlayerTeam.Characters[0];
        bach.Asc.SetBaseValue(AttributeIds.CardDamageDealtScale, 0.5f);
        bach.Asc.SetBaseValue(AttributeIds.SkillDamageDealtScale, 0.5f);

        // base = 15 + 1.0 * 20 = 35; additive dealt bonus = 0.5 + 0.5 = 1.0 -> 35 * 2 = 70
        Play(sim, 0, [Enemy(0), Enemy(1)]);
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000 - 70).Within(0.01));
        Assert.That(sim.EnemyTeam.Enemies[1].CurrentHpExact, Is.EqualTo(2000 - 70).Within(0.01));
    }

    [Test]
    public void Hymn_costs_3_and_grants_3_turns_attack_12_and_skill_damage_50_percent()
    {
        var cardDef = BaseGameContent.Load().Cards["bach_hymn"];
        Assert.That(cardDef.Cost, Is.EqualTo(3));

        using var sim = Build(cards: ["bach_hymn"]);
        var bach = sim.PlayerTeam.Characters[0];
        var energyBefore = bach.AvailableEnergy;

        Play(sim, 0, [Player()]);
        Assert.That(bach.AvailableEnergy, Is.EqualTo(energyBefore - 3));
        Assert.That(bach.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(32f).Within(0.01f));
        Assert.That(bach.Asc.GetCurrentValue(AttributeIds.SkillDamageDealtScale), Is.EqualTo(0.5f).Within(0.01f));

        sim.Buffs.FireTurnEnd(sim);
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(bach.Buffs.Find("bach_hymn_boost"), Is.Not.Null);
        Assert.That(bach.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(32f).Within(0.01f));

        sim.Buffs.FireTurnEnd(sim);
        Assert.That(bach.Buffs.Find("bach_hymn_boost"), Is.Null);
        Assert.That(bach.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f).Within(0.01f));
        Assert.That(bach.Asc.GetCurrentValue(AttributeIds.SkillDamageDealtScale), Is.EqualTo(0f).Within(0.01f));
    }

    [Test]
    public void Trio_deals_3_hits_of_6_plus_50_percent_attack_green_damage()
    {
        using var sim = Build(cards: ["bach_trio"]);
        // 3 hits * (6 + 0.5 * 20) = 3 * 16 = 48
        Play(sim, 0, [Enemy(0)]);
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000 - 48).Within(0.01));
    }

    [Test]
    public void Fugue_costs_1_and_grants_2_skill_progress_to_green_human_or_god_allies()
    {
        var cardDef = BaseGameContent.Load().Cards["bach_fugue"];
        Assert.That(cardDef.Cost, Is.EqualTo(1));

        // 0: Bach (Green, Human|God) -> +2
        // 1: ally1 (Red, Human) -> +2
        // 2: ally2 (Green, Animal) -> +2
        // 3: ally3 (Blue, Machine) -> +0
        using var sim = Build(cards: ["bach_fugue"]);
        var bach = sim.PlayerTeam.Characters[0];
        var energyBefore = bach.AvailableEnergy;

        Play(sim, 0, [Player()]);
        Assert.That(bach.AvailableEnergy, Is.EqualTo(energyBefore - 1));
        Assert.That(sim.PlayerTeam.Characters.Select(c => c.SkillCounter).ToArray(),
            Is.EqualTo(new[] { 2, 2, 2, 0 }));
    }

    [Test]
    public void Active_tier1_cd6_and_tier2_cd6_deal_expected_damage_and_tier2_refunds_6_progress()
    {
        var def = BaseGameContent.Load().Characters["bach"];
        Assert.That(def.ActiveSkillChain.Select(t => t.Cooldown).ToArray(), Is.EqualTo(new[] { 6, 6 }));

        // Tier 1: CD 6 -> 24 + 2.0 * 20 = 64 AoE Green Skill damage
        using (var sim1 = Build(enemyCount: 2))
        {
            var bach = sim1.PlayerTeam.Characters[0];
            bach.GainSkillCounter(6);
            Assert.That(sim1.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
            Assert.That(sim1.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000 - 64).Within(0.01));
            Assert.That(sim1.EnemyTeam.Enemies[1].CurrentHpExact, Is.EqualTo(2000 - 64).Within(0.01));
            Assert.That(bach.SkillCounter, Is.EqualTo(0));
        }

        // Tier 2 (Charge I): CD 12 -> 30 + 2.5 * 20 = 80 AoE Green Skill damage, self +6 Skill Progress
        using (var sim2 = Build(enemyCount: 2))
        {
            var bach = sim2.PlayerTeam.Characters[0];
            bach.GainSkillCounter(12);
            Assert.That(sim2.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
            Assert.That(sim2.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000 - 80).Within(0.01));
            Assert.That(sim2.EnemyTeam.Enemies[1].CurrentHpExact, Is.EqualTo(2000 - 80).Within(0.01));
            Assert.That(bach.SkillCounter, Is.EqualTo(6));
        }
    }

    [Test]
    public void Passive_p1_grants_12_attack_and_p3_cannon_deals_24_plus_200_percent_attack()
    {
        using var sim = Build(enemyCount: 2);
        sim.Buffs.Apply(sim, Player(), "bach_passive_p1");
        sim.Buffs.Apply(sim, Player(), "bach_passive_p2");

        var bach = sim.PlayerTeam.Characters[0];
        Assert.That(bach.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(32f).Within(0.01f));

        // Active T1 with Atk 32: 24 + 2*32 = 88
        // P3 cannon with Atk 32: 24 + 2*32 = 88
        // Total AoE = 176
        bach.GainSkillCounter(6);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000 - 176).Within(0.01));
        Assert.That(sim.EnemyTeam.Enemies[1].CurrentHpExact, Is.EqualTo(2000 - 176).Within(0.01));
    }

    [Test]
    public void Passive_p4_stacks_on_turn_start_up_to_4_stacks()
    {
        using var sim = Build();
        sim.Buffs.Apply(sim, Player(), "bach_passive_p4");
        var bach = sim.PlayerTeam.Characters[0];

        for (var turn = 1; turn <= 5; turn++)
        {
            sim.Buffs.FireTurnStart(sim, expireBoundary: false);
            var expectedStacks = Math.Min(turn, 4);
            var stackBuff = bach.Buffs.Find("bach_p4_stack");
            Assert.That(stackBuff?.Stacks, Is.EqualTo(expectedStacks));
            Assert.That(bach.Asc.GetCurrentValue(AttributeIds.SkillDamageDealtScale), Is.EqualTo(0.25f * expectedStacks).Within(0.001f));
            Assert.That(bach.Asc.GetCurrentValue(AttributeIds.CardDamageDealtScale), Is.EqualTo(0.25f * expectedStacks).Within(0.001f));
            Assert.That(bach.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(-0.25f * expectedStacks).Within(0.001f));
        }
    }

    [Test]
    public void C_skill_deals_10_percent_attack_times_c_count_green_damage_and_benefits_from_card_damage_scale()
    {
        using var sim = Build(enemyCount: 2);
        var bach = sim.PlayerTeam.Characters[0];
        bach.Asc.SetBaseValue(AttributeIds.CardDamageDealtScale, 0.5f);
        sim.Marble.AddCCount(0, 10);
        sim.NormalAttacks.SettleMarblePhase(sim);

        // Single target: 10% * 20 * 10 = 20; * (1 + 0.5) = 30
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000f - 30f).Within(0.05f));
        Assert.That(sim.EnemyTeam.Enemies[1].CurrentHpExact, Is.EqualTo(2000f).Within(0.05f));
    }

    private static CombatSimulation Build(string[]? cards = null, int enemyCount = 1)
    {
        var def = BaseGameContent.Load().Characters["bach"];
        var identities = new[]
        {
            (EElement.Green, ERace.Human | ERace.God),
            (EElement.Red, ERace.Human),
            (EElement.Green, ERace.Animal),
            (EElement.Blue, ERace.Machine),
        };
        var chars = identities.Select((id, i) => CharacterBattleInstance.CreateForTests(
            i == 0 ? "bach" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250,
                [AttributeIds.Attack] = 20,
                [AttributeIds.MaxEnergy] = 10,
                [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: i == 0 ? cards?.Reverse().Select((cardId, idx) => new CardRuntimeEntry(cardId, $"c{idx}")) : null,
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? def.ActiveSkillChain : null,
            element: id.Item1,
            race: id.Item2,
            cSkillId: i == 0 ? "bach_c_skill" : null)).ToArray();

        var enemies = Enumerable.Range(0, enemyCount)
            .Select(i => new EnemyUnit($"e{i}", "slime", 2000))
            .ToArray();

        var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState(enemies),
            new CombatRuleEngine([]),
            BaseGameContent.ReadOnlyRegistry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261222);
        chars[0].RefillAvailableEnergy();
        chars[0].DrawCards(cards?.Length ?? 0);
        return sim;
    }

    private static void Play(CombatSimulation sim, int slot, IReadOnlyList<CombatTargetRef> targets)
    {
        var result = sim.TryApply(new PlayCardCommand(0, slot, targets));
        Assert.That(result.Success, Is.True, result.Error);
    }
}
