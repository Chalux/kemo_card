using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.NormalAttack;
using KemoCard.Mod.Combat.Orbs;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class FomalhautContentTests
{
    private static CombatTargetRef Player(int index = 0) => new(ECombatSide.Player, index);

    [Test]
    public void Shipped_character_has_four_blue_attack_cards_and_passes_validation()
    {
        var registry = BaseGameContent.BuildRegistry(out var report);
        Assert.That(report.HasIssues, Is.False, string.Join("\n", report.RemovedValidationErrors.Select(e => $"{e.Category}/{e.DefinitionId}: {e.Message}")));

        var character = BaseGameContent.Load().Characters["fomalhaut"];
        Assert.That(character.Element, Is.EqualTo(EElement.Blue));
        Assert.That(character.Role, Is.EqualTo(ERole.Attack));
        Assert.That(character.Race, Is.EqualTo(ERace.Astronomy | ERace.Unknown));
        Assert.That(character.CSkillId, Is.EqualTo("fomalhaut_c_skill"));
        Assert.That(character.ActiveSkillChain.Single().Cooldown, Is.EqualTo(7));
        Assert.That(character.Cards, Is.EqualTo(new[]
        {
            "fomalhaut_southern_fish_light",
            "fomalhaut_dust_ring",
            "fomalhaut_lone_star_echo",
            "fomalhaut_stellar_tide",
        }));
        foreach (var id in character.Cards)
        {
            Assert.That(registry.Store.TryGetCard(id, out var card), Is.True);
            Assert.That(card!.Role, Is.EqualTo(ERole.Attack));
            Assert.That(card.Element, Is.EqualTo((int)EElement.Blue));
            Assert.That(card.IsExclusive, Is.True);
            Assert.That(card.Rarity, Is.EqualTo(ERarity.Exclusive));
        }
    }

    [Test]
    public void C_skill_deals_blue_c_damage_and_grants_orbs_per_15_ccount()
    {
        using var sim = NewSimulation();
        sim.BeginMarblePhase();
        sim.Marble.AddCCount(32);
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        sim.AdvancePhase();

        // 0.1 * 20 * 32 = 64 - 5 enemy Def = 59
        Assert.That(Hp(sim, 0), Is.EqualTo(1000f - 59f).Within(0.01f));
        Assert.That(sim.Orbs.Queue.Orbs.Select(o => o.OrbTypeId), Is.EqualTo(new[] { "blue", "blue" }), "32/15 = 2 capped at 2");
    }

    [Test]
    public void Active_buffs_attack_and_orb_damage_gains_orbs_and_recolors_colorless_balls()
    {
        using var sim = NewSimulation();
        sim.Marble.EnqueueBall(new MarbleBallSpec(1, 10f, MarbleColor.None));
        sim.Marble.EnqueueBall(new MarbleBallSpec(1, 10f, MarbleColor.Red));

        Cast(sim);

        var caster = sim.PlayerTeam.Characters[0];
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(32f));
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.OrbDamageScale), Is.EqualTo(0.4f).Within(0.001f));
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(3));
        Assert.That(sim.Marble.Queue[^2].Color, Is.EqualTo(MarbleColor.Blue));
        Assert.That(sim.Marble.Queue[^1].Color, Is.EqualTo(MarbleColor.Red), "Active recolors only colorless balls");

        sim.Buffs.FireTurnEnd(sim);
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(32f));
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f));
    }

    [Test]
    public void Four_exclusive_cards_work_end_to_end()
    {
        using var sim = NewSimulation(
        [
            "fomalhaut_southern_fish_light",
            "fomalhaut_dust_ring",
            "fomalhaut_lone_star_echo",
            "fomalhaut_stellar_tide",
        ]);
        sim.Marble.EnqueueBall(new MarbleBallSpec(1, 10f, MarbleColor.Red));
        Mark(sim, 0, new CombatTargetRef(ECombatSide.Enemy, 0));
        Mark(sim, 1);
        Mark(sim, 2);
        Mark(sim, 3);
        Execute(sim);

        Assert.That(Hp(sim, 0), Is.EqualTo(1000f - 39f - 48f).Within(0.01f));
        Assert.That(Hp(sim, 1), Is.EqualTo(1000f - 48f).Within(0.01f));
        Assert.That(sim.PlayerTeam.Characters[0].SkillCounter, Is.EqualTo(1));
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(4), "Card 1 (+2) + Card 4 (+2)");
        Assert.That(sim.Marble.Queue.Items.All(b => b.Color == MarbleColor.Blue), Is.True);

        sim.Marble.AddDestructionCount(24);
        sim.Buffs.FireBeforeMarbleAttackSettle(sim, 0);
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(6));
    }

    [Test]
    public void Passives_wire_blue_orb_bonus_stackable_followup_turn_start_balance_and_floor_progress()
    {
        using var sim = NewSimulation();
        ApplyPassive(sim, 1);
        ApplyPassive(sim, 2);
        ApplyPassive(sim, 3);
        ApplyPassive(sim, 4);

        var caster = sim.PlayerTeam.Characters[0];
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.OrbDamageScaleFor(EElement.Blue)), Is.EqualTo(0.25f).Within(0.001f));
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.OrbDamageScaleFor(EElement.Red)), Is.Zero);

        // P3 WaveStart
        sim.Buffs.FireWaveStart(sim);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 1, 2, 2, 0 }));

        // P4 TurnStart with <3 orbs refills 1 Blue orb
        sim.Buffs.FireTurnStart(sim);
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(1));

        // Grant 3 more Blue orbs (total 4) -> next TurnStart applies fh_p4_orb_surge (+0.30 OrbDamageScale)
        sim.Orbs.Grant(sim, BuiltinOrbTypes.Blue, 0, 3);
        sim.Buffs.FireTurnStart(sim);
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.OrbDamageScale), Is.EqualTo(0.30f).Within(0.001f));

        // Trigger Blue orbs twice -> 2 stacks * 25% = 50% FollowUp
        sim.Orbs.TriggerManual(sim);
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(26f));
        Assert.That(FollowUpAttack.ResolvePercent(caster), Is.EqualTo(25));

        sim.Orbs.Grant(sim, BuiltinOrbTypes.Blue, 0, 3);
        Assert.That(sim.Orbs.TriggerManual(sim).Triggered, Is.True);
        Assert.That(FollowUpAttack.ResolvePercent(caster), Is.EqualTo(50));

        EnableNormalAttacks(sim);
        sim.IncrementTurnNumber();
        var result = sim.NormalAttacks.Execute(sim)!;
        Assert.That(result.Strikes.Count(s => !s.IsOwnerStrike && s.Percent == 50), Is.EqualTo(1));
    }

    private static CombatSimulation NewSimulation(string[]? cards = null)
    {
        var definition = BaseGameContent.Load().Characters["fomalhaut"];
        var identities = new[]
        {
            (EElement.Blue, ERace.Astronomy | ERace.Unknown),
            (EElement.Blue, ERace.Human),
            (EElement.Red, ERace.Astronomy | ERace.Unknown),
            (EElement.Green, ERace.Animal),
        };
        var characters = identities.Select((identity, index) => CharacterBattleInstance.CreateForTests(
            index == 0 ? "fomalhaut" : $"ally{index}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250,
                [AttributeIds.Attack] = 20,
                [AttributeIds.NormalAttackDamageDealtScale] = -2,
                [AttributeIds.MaxEnergy] = 10,
                [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: index == 0 ? cards?.Reverse().Select((id, number) => new CardRuntimeEntry(id, $"card-{number}")) : null,
            skillCounterCap: 20,
            activeSkillChain: index == 0 ? definition.ActiveSkillChain : null,
            element: identity.Item1,
            race: identity.Item2,
            cSkillId: index == 0 ? definition.CSkillId : "")).ToArray();
        characters[0].DrawCards(cards?.Length ?? 0);
        foreach (var character in characters)
            character.RefillAvailableEnergy();
        var enemies = Enumerable.Range(0, 2).Select(index => new EnemyUnit($"e{index}", "slime", new Dictionary<string, float>
        {
            [AttributeIds.MaxHealth] = 1000,
            [AttributeIds.Defense] = 5,
        })).ToArray();
        return new CombatSimulation(
            new PlayerTeamState(characters, 1000),
            new EnemyTeamState(enemies),
            new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20261008);
    }

    private static void ApplyPassive(CombatSimulation sim, int number) =>
        sim.Buffs.Apply(sim, Player(), $"fomalhaut_passive_p{number}");

    private static void EnableNormalAttacks(CombatSimulation sim)
    {
        foreach (var character in sim.PlayerTeam.Characters)
            character.Asc.SetBaseValue(AttributeIds.NormalAttackDamageDealtScale, 0);
    }

    private static void Cast(CombatSimulation sim)
    {
        sim.PlayerTeam.Characters[0].GainSkillCounter(7);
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

    private static float Hp(CombatSimulation sim, int index) => sim.EnemyTeam.Enemies[index].Asc.GetCurrentValue(AttributeIds.Health);
    private static int[] Counters(CombatSimulation sim) => sim.PlayerTeam.Characters.Select(character => character.SkillCounter).ToArray();
}
