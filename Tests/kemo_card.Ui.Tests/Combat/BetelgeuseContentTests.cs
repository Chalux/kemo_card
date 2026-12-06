using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Orbs;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class BetelgeuseContentTests
{
    private const string CharacterId = "betelgeuse";
    private const string KeyClosure = "betelgeuse_key_closure";
    private const string CrimsonMatrix = "betelgeuse_crimson_matrix";
    private const string Occultation = "betelgeuse_occulation";
    private const string Devour = "betelgeuse_devour_the_heavens";

    [Test]
    public void Character_metadata_and_validation_match_design()
    {
        var registry = BaseGameContent.BuildRegistry(out var report);
        Assert.That(report.HasIssues, Is.False, string.Join("\n", report.RemovedValidationErrors.Select(e => $"{e.Category}/{e.DefinitionId}: {e.Message}")));

        var definitions = BaseGameContent.Load();
        var character = definitions.Characters[CharacterId];
        Assert.That(character.Element, Is.EqualTo(EElement.Red));
        Assert.That(character.Role, Is.EqualTo(ERole.Defense));
        Assert.That(character.Race, Is.EqualTo(ERace.Astronomy | ERace.Unknown));
        Assert.That(character.CSkillId, Is.EqualTo("betelgeuse_c_skill"));
        Assert.That(character.Passives.Select(p => p.BuffId), Is.EqualTo(new[]
        {
            "betelgeuse_passive_p1",
            "betelgeuse_passive_p2",
            "betelgeuse_passive_p3",
            "betelgeuse_passive_p4",
        }));
        Assert.That(character.ActiveSkillChain.Select(t => (t.SkillId, t.Cooldown)), Is.EqualTo(new[]
        {
            ("betelgeuse_orion_alpha", 5),
            ("betelgeuse_charge_two", 4),
            ("betelgeuse_charge_three", 5),
        }));
        foreach (var id in new[] { KeyClosure, CrimsonMatrix, Occultation, Devour })
        {
            var card = definitions.Cards[id];
            Assert.That(card.Element, Is.EqualTo((int)EElement.Red));
            Assert.That(card.Role, Is.EqualTo(ERole.Defense));
            Assert.That(card.CardType, Is.EqualTo(ECardType.Guard));
            Assert.That(card.IsExclusive, Is.True);
        }
    }

    [Test]
    public void C_skill_deals_red_defense_damage_and_grants_capped_shield()
    {
        using var sim = BuildSim();
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.Defense, 20f);
        sim.BeginMarblePhase();
        sim.Marble.AddCCount(30);
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        sim.AdvancePhase();

        Assert.That(sim.EnemyTeam.Enemies[0].Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(240f), "10% * 20 * 30 = 60");
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(25f), "1 * 30 capped at 25");
    }

    [Test]
    public void Active_three_tiers_apply_cumulative_thresholds_and_effects()
    {
        using var sim = BuildSim(reserves: 10);
        var c0 = sim.PlayerTeam.Characters[0];
        c0.GainSkillCounter(5);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Taunt), Is.EqualTo(4f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(8f));
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(2));

        using var sim3 = BuildSim(reserves: 10);
        var t3Char = sim3.PlayerTeam.Characters[0];
        t3Char.GainSkillCounter(14);
        Assert.That(sim3.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(t3Char.SkillCounter, Is.EqualTo(4), "T3 refunds 4 skill counter");
        Assert.That(t3Char.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(45f));
        Assert.That(sim3.PlayerTeam.Characters.All(c =>
            Math.Abs(c.Asc.GetCurrentValue(AttributeIds.Defense) - 12f) < 0.01f &&
            Math.Abs(c.Asc.GetCurrentValue(AttributeIds.DamageTakenScale) - (-0.15f)) < 0.001f), Is.True);
        // fillToCap grants Red orbs up to cap (triggers auto-burst if 7 reached, or fills up to 7)
        Assert.That(sim3.EnemyTeam.Enemies[0].Asc.GetCurrentValue(AttributeIds.Health), Is.LessThan(300f));
    }

    [Test]
    public void Four_exclusive_cards_and_counters_execute_properly()
    {
        using var sim = BuildSim([KeyClosure, CrimsonMatrix, Occultation, Devour], reserves: 10);
        // Pre-fill 5 Red orbs so Occultation (+2 Red) auto-bursts 7 orbs while KeyClosure's watcher is active
        sim.Orbs.Grant(sim, BuiltinOrbTypes.Red, 0, 5);
        for (var i = 0; i < 4; i++)
            Assert.That(sim.TryApply(new PlayCardCommand(0, i, [])).Success, Is.True);
        sim.TransitionTo(ECombatPhase.CardExecution);
        sim.AdvancePhase();

        var c0 = sim.PlayerTeam.Characters[0];
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(6f + 8f + 10f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Taunt), Is.EqualTo(5f));
        // 25 (Occultation) + 28 (4*7 orb watcher capped at 28) = 53
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(53f));
        Assert.That(c0.ComputeDrawCount(), Is.GreaterThanOrEqualTo(2));

        // Enemy attack triggers Devour stance counter (20 + 2.0 * Def)
        sim.TransitionTo(ECombatPhase.Enemy);
        sim.AdvancePhase();
        Assert.That(sim.EnemyTeam.Enemies[0].Asc.GetCurrentValue(AttributeIds.Health), Is.LessThan(300f));
        Assert.That(sim.Orbs.Queue.Count, Is.GreaterThanOrEqualTo(1));
    }

    [Test]
    public void Passives_wire_taunt_progress_ondamaged_and_peg_count_orb_scale()
    {
        using var sim = BuildSim();
        var c0 = sim.PlayerTeam.Characters[0];
        sim.Buffs.Apply(sim, new(ECombatSide.Player, 0), "betelgeuse_passive_p1");
        sim.Buffs.Apply(sim, new(ECombatSide.Player, 0), "betelgeuse_passive_p2");
        sim.Buffs.Apply(sim, new(ECombatSide.Player, 0), "betelgeuse_passive_p3");
        sim.Buffs.Apply(sim, new(ECombatSide.Player, 0), "betelgeuse_passive_p4");

        // P1: Immune seal + permanent Taunt +5
        Assert.That(c0.Buffs.HasTag(BuiltinBuffTags.TraitImmuneSeal), Is.True);
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Taunt), Is.EqualTo(5f));

        // P2: WaveStart progress (+2 self, +1 ally matching Red|Astronomy|Unknown)
        sim.Buffs.FireWaveStart(sim);
        Assert.That(sim.PlayerTeam.Characters.Select(c => c.SkillCounter).ToArray(), Is.EqualTo(new[] { 2, 1 }));

        // P4: Base Def +4 and 10 Red pegs -> +0.30 Red OrbDamageScale (elementMask 1)
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(4f));
        sim.Marble.ResetBoard(Enumerable.Range(0, 10).Select(i => new MarblePegDefinition(
            $"p{i}",
            new MarbleVec(100 + i * 20, 100),
            10f,
            1,
            null,
            MarbleColor.Red)));
        sim.Buffs.FireTurnStart(sim);
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.OrbDamageScaleFor(EElement.Red)), Is.EqualTo(0.30f).Within(0.001f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.OrbDamageScaleFor(EElement.Blue)), Is.Zero);

        // P3: Enemy hits c0 -> heals 12, counters, gains 1 Red orb
        sim.PlayerTeam.ApplySharedDamage(50f);
        var beforeHp = sim.PlayerTeam.SharedHp;
        sim.TransitionTo(ECombatPhase.Enemy);
        sim.AdvancePhase();
        var allDmg = sim.Presentation.Drain().OfType<DamageDealtEvent>().ToArray();
        var damage = (int)allDmg.Where(e => e.Target.Side == ECombatSide.Player).Sum(e => e.Amount);
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(beforeHp - damage + 12));
        Assert.That(sim.EnemyTeam.Enemies[0].Asc.GetCurrentValue(AttributeIds.Health),
            Is.EqualTo(300f - (15f + 1.8f * 4f + c0.Asc.GetCurrentValue(AttributeIds.Damage))).Within(0.01f));
        Assert.That(sim.Orbs.Queue.Orbs[0].OrbTypeId, Is.EqualTo("red"));
    }

    [Test]
    public void Enemy_attack_skills_target_a_chosen_character()
    {
        var definitions = BaseGameContent.Load();
        var tackle = definitions.Skills["slime_tackle"];
        Assert.That(tackle.TargetOverride, Is.Not.Null);
        Assert.That(tackle.TargetOverride!.Side, Is.EqualTo(ETargetSide.Enemy));
        Assert.That(tackle.TargetOverride.Scope, Is.EqualTo(ETargetScope.Single));
    }

    private static CombatSimulation BuildSim(string[]? cards = null, int reserves = 0)
    {
        var def = BaseGameContent.Load().Characters[CharacterId];
        var characters = new[]
        {
            CharacterBattleInstance.CreateForTests(
                CharacterId,
                DefaultAttributes(),
                drawPile: Enumerable.Repeat(KeyClosure, reserves).Concat((cards ?? []).Reverse()).Select((id, i) => new CardRuntimeEntry(id, $"c-{i}")),
                skillCounterCap: 20,
                activeSkillChain: def.ActiveSkillChain,
                element: EElement.Red,
                race: ERace.Astronomy | ERace.Unknown,
                cSkillId: def.CSkillId),
            CharacterBattleInstance.CreateForTests(
                "ally1",
                DefaultAttributes(),
                skillCounterCap: 20,
                element: EElement.Blue,
                race: ERace.Astronomy),
        };
        characters[0].DrawCards(cards?.Length ?? 0);
        foreach (var ch in characters)
            ch.RefillAvailableEnergy();
        var enemies = new[]
        {
            new EnemyUnit("e0", "slime", new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 300f,
                [AttributeIds.NormalAttackDamageDealtScale] = 0f,
            }),
        };
        return new CombatSimulation(
            new PlayerTeamState(characters, sharedMaxHp: 100),
            new EnemyTeamState(enemies),
            new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20260925);
    }

    private static Dictionary<string, float> DefaultAttributes() => new(StringComparer.Ordinal)
    {
        [AttributeIds.MaxHealth] = 50f,
        [AttributeIds.Attack] = 10f,
        [AttributeIds.Damage] = 0f,
        [AttributeIds.NormalAttackDamageDealtScale] = -1f,
        [AttributeIds.MaxEnergy] = 10f,
        [AttributeIds.InitialEnergy] = 10f,
    };
}
