using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class RenoContentTests
{
    private static CombatTargetRef Player(int index = 0) => new(ECombatSide.Player, index);

    [Test]
    public void Character_metadata_and_validation_match_design()
    {
        var registry = BaseGameContent.BuildRegistry(out var report);
        Assert.That(report.HasIssues, Is.False, string.Join("\n", report.RemovedValidationErrors.Select(e => $"{e.Category}/{e.DefinitionId}: {e.Message}")));
        Assert.That(CombatContentValidator.TryValidateHealTargeting(registry, out var error), Is.True, error);

        var reno = BaseGameContent.Load().Characters["reno"];
        Assert.That(reno.Element, Is.EqualTo(EElement.Green));
        Assert.That(reno.Role, Is.EqualTo(ERole.Support));
        Assert.That(reno.Race, Is.EqualTo(ERace.Dragon));
        Assert.That(reno.CSkillId, Is.EqualTo("reno_c_skill"));
        Assert.That(reno.ActiveSkillChain.Single().SkillId, Is.EqualTo("reno_dragon_boon"));
        Assert.That(reno.ActiveSkillChain.Single().Cooldown, Is.EqualTo(8));
        Assert.That(reno.Passives.Select(p => p.BuffId), Is.EqualTo(new[]
        {
            "reno_passive_p1",
            "reno_passive_p3",
            "reno_passive_p2",
            "reno_passive_p4",
        }));
        foreach (var id in reno.Cards)
        {
            Assert.That(registry.Store.TryGetCard(id, out var card), Is.True);
            Assert.That(card!.Element, Is.EqualTo((int)EElement.Green));
            Assert.That(card.Role, Is.EqualTo(ERole.Support));
            Assert.That(card.IsExclusive, Is.True);
            Assert.That(card.Rarity, Is.EqualTo(ERarity.Exclusive));
        }
    }

    [Test]
    public void C_skill_heals_and_buffs_green_or_dragon_allies()
    {
        using var sim = NewSimulation();
        sim.PlayerTeam.ApplySharedDamage(400);
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.HealPower, 20f);
        sim.BeginMarblePhase();
        sim.Marble.AddCCount(10);
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        sim.AdvancePhase();

        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(612).Within(0.01));
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(25f));
        Assert.That(sim.PlayerTeam.Characters[1].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(25f), "Green Human matches");
        Assert.That(sim.PlayerTeam.Characters[2].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(25f), "Red Dragon matches");
        Assert.That(sim.PlayerTeam.Characters[3].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f), "Blue Animal does not");
    }

    [Test]
    public void Active_grants_dragon_blood_shield_regen_and_heal_power()
    {
        using var sim = NewSimulation();
        sim.PlayerTeam.ApplySharedDamage(500);
        Cast(sim);

        // +2 Dragon Blood per ally (MaxHealth +30, Atk +2 per ally -> team MaxHp +120!)
        Assert.That(sim.PlayerTeam.MaxHp, Is.EqualTo(1120));
        Assert.That(sim.PlayerTeam.Characters.All(c =>
            c.Buffs.Find("reno_ancient_dragon_blood")?.Stacks == 2 &&
            c.Asc.GetCurrentValue(AttributeIds.Shield) == 20f &&
            c.Asc.GetCurrentValue(AttributeIds.Attack) == 22f), Is.True);
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(15f));

        // TurnStart regen ticks 15 + 0.8 * 15 = 27
        sim.Buffs.FireTurnStart(sim);
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(527).Within(0.01));
    }

    [Test]
    public void Four_cards_build_blood_scale_shield_and_discount_roar_at_six_team_stacks()
    {
        using var sim = NewSimulation(["reno_dragon_hoard", "reno_dragon_blessing", "reno_dragon_breath", "reno_dragon_roar"]);
        var c0 = sim.PlayerTeam.Characters[0];
        sim.PlayerTeam.ApplySharedDamage(500);

        // Initially < 6 stacks -> Roar costs 3
        Assert.That(CardCostCalculator.Compute(sim, 0, c0.HandSlots[3], sim.Definitions.Store.Cards[c0.HandSlots[3].CardId!]), Is.EqualTo(3));

        // Grant 6 Dragon Blood to c0 -> team-max >= 6 -> Roar discounts to 2!
        for (var stack = 0; stack < 6; stack++)
            sim.Buffs.Apply(sim, Player(0), "reno_ancient_dragon_blood", new Dictionary<string, object>());
        Assert.That(CardCostCalculator.Compute(sim, 0, c0.HandSlots[3], sim.Definitions.Store.Cards[c0.HandSlots[3].CardId!]), Is.EqualTo(2));

        // Play all 4 cards (blessing targets ally1)
        Mark(sim, 0);
        Mark(sim, 1, Player(1));
        Mark(sim, 2);
        Mark(sim, 3);
        Execute(sim);

        // c0 started at 6 stacks + 2 from hoard & blessing = 8; allies 1..3 got 2 stacks each -> total 14 stacks -> team MaxHp = 1000 + 14*15 = 1210
        Assert.That(sim.PlayerTeam.MaxHp, Is.EqualTo(1210));
        // Roar gave +16 Atk, +0.3 Card/NA, +1 TeamBaseBallsBonus, +18 Shield (plus breath 4% MaxHp shield)
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.TeamBaseBallsBonus), Is.EqualTo(1f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.CardDamageDealtScale), Is.EqualTo(0.3f).Within(0.001f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Shield), Is.GreaterThan(18f));
        Assert.That(sim.PlayerTeam.Characters[1].Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(6f));

        // BeginMarblePhase enqueues TeamBaseBallsBonus = +1 ball on top of queue
        var beforeBalls = sim.Marble.Queue.Count;
        sim.BeginMarblePhase();
        Assert.That(sim.Marble.Queue.Count, Is.EqualTo(beforeBalls + 1));
    }

    [Test]
    public void Passives_p1_p3_p2_and_p4_wire_and_scale_with_team_max_health()
    {
        using var sim = NewSimulation();
        sim.Buffs.Apply(sim, Player(), "reno_passive_p1");
        sim.Buffs.Apply(sim, Player(), "reno_passive_p2");
        sim.Buffs.Apply(sim, Player(), "reno_passive_p3");
        sim.Buffs.Apply(sim, Player(), "reno_passive_p4");

        var c0 = sim.PlayerTeam.Characters[0];
        var ally3 = sim.PlayerTeam.Characters[3]; // Blue Animal

        // P1: Immune to Storm
        Assert.That(c0.Buffs.HasTag(BuiltinBuffTags.TraitImmuneSlotStorm), Is.True);

        // P4 adds +40 MaxHealth to self -> team MaxHp = 1040 -> 10 steps of 100 for P2!
        Assert.That(sim.PlayerTeam.MaxHp, Is.EqualTo(1040));
        // P2 base: 10*2 = +20 Atk, 10*1 = +10 HP; Green|Dragon extra: 10*1 = +10 Atk, 10*0.5 = +5 HP
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f + 30f).Within(0.01f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(10f + 15f).Within(0.01f));
        Assert.That(ally3.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f + 20f).Within(0.01f), "Blue Animal gets base P2 only");
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.HealingDealtScale), Is.EqualTo(0.25f).Within(0.001f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.ShieldDealtScale), Is.EqualTo(0.25f).Within(0.001f));
        Assert.That(ally3.Asc.GetCurrentValue(AttributeIds.HealingDealtScale), Is.Zero);

        // P3 WaveStart: [2, 2, 2, 0]
        sim.Buffs.FireWaveStart(sim);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 2, 2, 0 }));

        // P1 TurnStart: heals 12 + 0.8*25 = 32 (* 1.25 P4 = 40!) and +1 Dragon Blood per ally
        sim.PlayerTeam.ApplySharedDamage(500);
        sim.Buffs.FireTurnStart(sim);
        Assert.That(sim.PlayerTeam.Characters.All(c => c.Buffs.Find("reno_ancient_dragon_blood")?.Stacks == 1), Is.True);
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(1000f - 500f + 40f).Within(0.01f));
    }

    private static CombatSimulation NewSimulation(string[]? cards = null)
    {
        var def = BaseGameContent.Load().Characters["reno"];
        var identities = new[]
        {
            (EElement.Green, ERace.Dragon),
            (EElement.Green, ERace.Human),
            (EElement.Red, ERace.Dragon),
            (EElement.Blue, ERace.Animal),
        };
        var characters = identities.Select((identity, index) => CharacterBattleInstance.CreateForTests(
            index == 0 ? "reno" : $"ally{index}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250,
                [AttributeIds.Attack] = 20,
                [AttributeIds.HealPower] = 10,
                [AttributeIds.Damage] = 0,
                [AttributeIds.NormalAttackDamageDealtScale] = -1,
                [AttributeIds.MaxEnergy] = 10,
                [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: index == 0 ? cards?.Reverse().Select((id, number) => new CardRuntimeEntry(id, $"card-{number}")) : null,
            skillCounterCap: 20,
            activeSkillChain: index == 0 ? def.ActiveSkillChain : null,
            element: identity.Item1,
            race: identity.Item2,
            cSkillId: index == 0 ? def.CSkillId : "")).ToArray();
        characters[0].DrawCards(cards?.Length ?? 0);
        foreach (var character in characters)
            character.RefillAvailableEnergy();
        var enemies = new[]
        {
            new EnemyUnit("e0", "slime", new Dictionary<string, float> { [AttributeIds.MaxHealth] = 500f, [AttributeIds.Attack] = 0f }),
        };
        return new CombatSimulation(
            new PlayerTeamState(characters, 1000),
            new EnemyTeamState(enemies),
            new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20261006);
    }

    private static void Cast(CombatSimulation sim)
    {
        sim.PlayerTeam.Characters[0].GainSkillCounter(8);
        var result = sim.TryApply(new CastActiveSkillCommand(0, []));
        Assert.That(result.Success, Is.True, result.Error);
    }

    private static void Mark(CombatSimulation sim, int slot, params CombatTargetRef[] targets)
    {
        var result = sim.TryApply(new PlayCardCommand(0, slot, targets));
        Assert.That(result.Success, Is.True, result.Error);
    }

    private static void Execute(CombatSimulation sim)
    {
        sim.TransitionTo(ECombatPhase.CardExecution);
        sim.AdvancePhase();
    }

    private static int[] Counters(CombatSimulation sim) =>
        sim.PlayerTeam.Characters.Select(character => character.SkillCounter).ToArray();
}
