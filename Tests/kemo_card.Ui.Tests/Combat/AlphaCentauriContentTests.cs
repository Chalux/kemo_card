using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Orbs;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class AlphaCentauriContentTests
{
    private static CombatTargetRef Player(int index = 0) => new(ECombatSide.Player, index);

    [Test]
    public void Character_and_four_exclusive_support_cards_pass_validation()
    {
        var registry = BaseGameContent.BuildRegistry(out var report);
        Assert.That(report.HasIssues, Is.False, string.Join("\n", report.RemovedValidationErrors.Select(e => $"{e.Category}/{e.DefinitionId}: {e.Message}")));
        Assert.That(CombatContentValidator.TryValidateHealTargeting(registry, out var error), Is.True, error);

        var character = BaseGameContent.Load().Characters["alpha_centauri"];
        Assert.That(character.Element, Is.EqualTo(EElement.Yellow));
        Assert.That(character.Role, Is.EqualTo(ERole.Support));
        Assert.That(character.Race, Is.EqualTo(ERace.Astronomy | ERace.Academic));
        Assert.That(character.CSkillId, Is.EqualTo("alpha_centauri_c_skill"));
        Assert.That(character.ActiveSkillChain.Single().Cooldown, Is.EqualTo(8));
        Assert.That(character.Cards, Is.EquivalentTo(new[]
        {
            "alpha_centauri_southern_light",
            "alpha_centauri_centaur_guidance",
            "alpha_centauri_binary_resonance",
            "alpha_centauri_stellar_guard",
        }));
        foreach (var id in character.Cards)
        {
            Assert.That(registry.Store.TryGetCard(id, out var card), Is.True);
            Assert.That(card!.Element, Is.EqualTo((int)EElement.Yellow));
            Assert.That(card.Role, Is.EqualTo(ERole.Support));
            Assert.That(card.IsExclusive, Is.True);
            Assert.That(card.Rarity, Is.EqualTo(ERarity.Exclusive));
        }
    }

    [Test]
    public void C_skill_heals_by_heal_power_and_buffs_yellow_or_astronomy_allies()
    {
        using var sim = NewSimulation();
        sim.PlayerTeam.ApplySharedDamage(500);
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.HealPower, 20f);
        sim.BeginMarblePhase();
        sim.Marble.AddCCount(10);
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        sim.AdvancePhase();

        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(512).Within(0.01), "6% * 20 * 10 = 12");
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(25));
        Assert.That(sim.PlayerTeam.Characters[1].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(25), "Yellow Human matches Yellow");
        Assert.That(sim.PlayerTeam.Characters[2].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(25), "Blue Astronomy matches Astronomy");
        Assert.That(sim.PlayerTeam.Characters[3].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20), "Green Animal does not match");
    }

    [Test]
    public void Active_grants_three_yellow_orbs_heals_and_buffs_team_for_two_turns()
    {
        using var sim = NewSimulation();
        sim.PlayerTeam.ApplySharedDamage(500);
        Cast(sim);

        Assert.That(sim.Orbs.Queue.Orbs.Select(o => o.OrbTypeId), Is.EqualTo(new[] { "yellow", "yellow", "yellow" }));
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(554).Within(0.01), "45 + 1.5 * 6 = 54");
        Assert.That(sim.PlayerTeam.Characters.All(c =>
            Math.Abs(c.Asc.GetCurrentValue(AttributeIds.Attack) - 26f) < 0.01f &&
            Math.Abs(c.Asc.GetCurrentValue(AttributeIds.OrbDamageScale) - 0.3f) < 0.01f), Is.True);

        sim.Buffs.FireTurnEnd(sim);
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(26));
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20));
    }

    [Test]
    public void Four_exclusive_cards_execute_expected_effects()
    {
        using var sim = NewSimulation(
        [
            "alpha_centauri_southern_light",
            "alpha_centauri_centaur_guidance",
            "alpha_centauri_binary_resonance",
            "alpha_centauri_stellar_guard",
        ]);
        sim.PlayerTeam.ApplySharedDamage(500);
        Mark(sim, 0);
        Mark(sim, 1);
        Mark(sim, 2);
        Mark(sim, 3);
        Execute(sim);

        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(500 + 28 + 24.8).Within(0.01));
        Assert.That(sim.PlayerTeam.Characters[0].AvailableEnergy, Is.EqualTo(10 - (1 + 1 + 2 + 2) + 1));
        Assert.That(sim.PlayerTeam.Characters[0].SkillCounter, Is.EqualTo(1));
        Assert.That(sim.PlayerTeam.Characters.All(c => c.Asc.GetCurrentValue(AttributeIds.Shield) == 15f), Is.True);
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(3));
        Assert.That(sim.Marble.Queue.Items.Any(b => b.Color == MarbleColor.Yellow), Is.True);
        Assert.That(sim.Marble.Pegs.Count(p => p.AttachedEffect?.Kind == EMarblePegEffectKind.Charge), Is.EqualTo(2));
    }

    [Test]
    public void Passives_p1_p3_p2_and_p4_wire_and_trigger_cleanly()
    {
        using var sim = NewSimulation();
        sim.Buffs.Apply(sim, Player(), "alpha_centauri_passive_p1");
        sim.Buffs.Apply(sim, Player(), "alpha_centauri_passive_p2");
        sim.Buffs.Apply(sim, Player(), "alpha_centauri_passive_p3");
        sim.Buffs.Apply(sim, Player(), "alpha_centauri_passive_p4");

        // P1: Poison immunity
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.HasTag(BuiltinBuffTags.TraitImmunePoison), Is.True);

        // P2 & P3 WaveStart: 1 permanent Charge peg + identity-stacked progress (+2, +1, +2, 0)
        sim.Buffs.FireWaveStart(sim);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 1, 2, 0 }));
        Assert.That(sim.Marble.Pegs.Count(p => p.AttachedEffect?.Kind == EMarblePegEffectKind.Charge && p.AttachedEffect.Persistent), Is.EqualTo(1));

        // 8-turn cadence on P3
        ResetCounters(sim);
        sim.Buffs.FireTurnStart(sim);
        for (var turn = 1; turn < 8; turn++)
        {
            sim.IncrementTurnsIntoWave();
            sim.Buffs.FireTurnStart(sim);
        }
        Assert.That(Counters(sim), Is.EqualTo(new[] { 0, 0, 0, 0 }));
        sim.IncrementTurnsIntoWave();
        sim.Buffs.FireTurnStart(sim);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 1, 2, 0 }));

        // P4 on 7-orb auto trigger + P1 heal per orb
        sim.PlayerTeam.ApplySharedDamage(500);
        sim.Orbs.Grant(sim, BuiltinOrbTypes.Yellow, 0, 7);
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(500 + 7 * 4 + 0.2 * 6).Within(0.01));
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(28));
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.OrbDamageScale), Is.EqualTo(0.25f).Within(0.001f));
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find("ac_p4_energy_marker"), Is.Not.Null);
    }

    private static CombatSimulation NewSimulation(string[]? cards = null, GameDefinitionRegistry? registry = null)
    {
        var def = BaseGameContent.Load().Characters["alpha_centauri"];
        var identities = new[]
        {
            (EElement.Yellow, ERace.Astronomy | ERace.Academic),
            (EElement.Yellow, ERace.Human),
            (EElement.Blue, ERace.Astronomy | ERace.Academic),
            (EElement.Green, ERace.Animal),
        };
        var characters = identities.Select((identity, index) => CharacterBattleInstance.CreateForTests(
            index == 0 ? "alpha_centauri" : $"ally{index}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250,
                [AttributeIds.Attack] = 20,
                [AttributeIds.HealPower] = 6,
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
        var enemies = new[] { new EnemyUnit("e0", "slime", new Dictionary<string, float> { [AttributeIds.MaxHealth] = 1000, [AttributeIds.Attack] = 0 }) };
        return new CombatSimulation(
            new PlayerTeamState(characters, 1000),
            new EnemyTeamState(enemies),
            new CombatRuleEngine([]),
            registry ?? BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20261008);
    }

    private static void Cast(CombatSimulation sim)
    {
        sim.PlayerTeam.Characters[0].GainSkillCounter(8);
        var result = sim.TryApply(new CastActiveSkillCommand(0, []));
        Assert.That(result.Success, Is.True, result.Error);
    }

    private static void Mark(CombatSimulation sim, int slot)
    {
        var result = sim.TryApply(new PlayCardCommand(0, slot, []));
        Assert.That(result.Success, Is.True, result.Error);
    }

    private static void Execute(CombatSimulation sim)
    {
        sim.TransitionTo(ECombatPhase.CardExecution);
        sim.AdvancePhase();
    }

    private static int[] Counters(CombatSimulation sim) =>
        sim.PlayerTeam.Characters.Select(character => character.SkillCounter).ToArray();

    private static void ResetCounters(CombatSimulation sim)
    {
        foreach (var character in sim.PlayerTeam.Characters)
            character.PaySkillCounter(character.SkillCounter);
    }
}
