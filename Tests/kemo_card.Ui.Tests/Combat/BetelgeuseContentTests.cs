using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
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

    private const string P1 = "betelgeuse_passive_p1";
    private const string P2 = "betelgeuse_passive_p2";
    private const string P3 = "betelgeuse_passive_p3";
    private const string P4 = "betelgeuse_passive_p4";

    private const string OrionAlpha = "betelgeuse_orion_alpha";
    private const string ChargeTwo = "betelgeuse_charge_two";
    private const string ChargeThree = "betelgeuse_charge_three";
    private const string DevourStance = "betelgeuse_dth_stance_buff";

    [Test]
    public void Definition_is_unblocked_with_reworked_chain_passives_and_preserved_cards()
    {
        var definitions = BaseGameContent.Load();
        var character = definitions.Characters[CharacterId];

        Assert.That(character.Disabled, Is.False, "参宿四重做完成后应解除屏蔽");
        Assert.That(
            character.ActiveSkillChain.Select(tier => (tier.SkillId, tier.Cooldown)).ToArray(),
            Is.EqualTo(new[]
            {
                (OrionAlpha, 5),
                (ChargeTwo, 5),
                (ChargeThree, 5),
            }),
            "三档主动技统一 CD 5（累计进度 5 / 10 / 15）");
        Assert.That(character.CSkillId, Is.EqualTo("betelgeuse_c_skill"));
        Assert.That(
            character.Passives.Select(passive => passive.BuffId).ToArray(),
            Is.EqualTo(new[] { P1, P2, P3, P4 }));
        Assert.That(
            character.Passives.Select(passive => passive.RequiredStars).ToArray(),
            Is.EqualTo(new[] { 1, 1, 2, 2 }));
        Assert.That(
            character.Cards,
            Is.EqualTo(new[] { CrimsonMatrix, Occultation, Devour, KeyClosure }));

        // Card costs/types/targets/stats stay unchanged by the rework.
        Assert.That(definitions.Cards[KeyClosure].Cost, Is.EqualTo(1));
        Assert.That(definitions.Cards[CrimsonMatrix].Cost, Is.EqualTo(2));
        Assert.That(definitions.Cards[Occultation].Cost, Is.EqualTo(2));
        Assert.That(definitions.Cards[Devour].Cost, Is.EqualTo(2));
        foreach (var cardId in new[] { KeyClosure, CrimsonMatrix, Occultation, Devour })
        {
            Assert.That(definitions.Cards[cardId].CardType, Is.EqualTo(ECardType.Guard));
            Assert.That(definitions.Cards[cardId].TargetSide, Is.EqualTo(ETargetSide.Self));
            Assert.That(definitions.Cards[cardId].TargetScope, Is.EqualTo(ETargetScope.Self));
        }
    }

    [Test]
    public void C_skill_grants_capped_per_ccount_shield_and_red_defense_damage()
    {
        using var sim = BuildSim();
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.Defense, 20f);
        sim.BeginMarblePhase();
        sim.Marble.AddCCount(30);
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        sim.AdvancePhase();

        Assert.That(sim.EnemyTeam.Enemies[0].Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(240f),
            "10% * 20 Defense * 30 C-Count = 60");
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(25f),
            "30 C-Count shield capped at 25");
    }

    [Test]
    public void Active_tier_one_grants_25_shield_4_taunt_and_one_red_orb()
    {
        using var sim = BuildSim(reserves: 10);
        var c0 = sim.PlayerTeam.Characters[0];
        c0.GainSkillCounter(5);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);

        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(25f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Taunt), Is.EqualTo(4f));
        Assert.That(sim.PlayerTeam.Characters[1].Asc.GetCurrentValue(AttributeIds.Shield), Is.Zero,
            "T1 shield is self-only");
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(1));
        Assert.That(sim.Orbs.Queue.Orbs[0].OrbTypeId, Is.EqualTo("red"));
    }

    [Test]
    public void Active_tier_two_shields_all_allies_taunts_self_grants_orbs_and_recolors_pegs()
    {
        using var sim = BuildSim(reserves: 10);
        var c0 = sim.PlayerTeam.Characters[0];
        var ally = sim.PlayerTeam.Characters[1];
        SetPegs(sim, MarbleColor.Yellow, 5);
        c0.GainSkillCounter(10);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);

        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(20f));
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(20f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Taunt), Is.EqualTo(4f));
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.Taunt), Is.Zero, "taunt is self-only");
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(2));
        Assert.That(sim.Marble.CountPegsByColor(MarbleColor.Red), Is.EqualTo(3));
    }

    [Test]
    public void Active_tier_three_shields_all_allies_buffs_defense_grants_four_orbs_and_spawns_red_pegs()
    {
        using var sim = BuildSim(reserves: 10);
        var c0 = sim.PlayerTeam.Characters[0];
        var ally = sim.PlayerTeam.Characters[1];
        SetPegs(sim, MarbleColor.Yellow, 5);
        c0.GainSkillCounter(15);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);

        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(30f));
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(30f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(8f));
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(8f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Taunt), Is.Zero);
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(4));
        Assert.That(sim.Marble.CountPegsByColor(MarbleColor.Red), Is.EqualTo(2));
        Assert.That(sim.Marble.Pegs.Count, Is.EqualTo(7), "5 existing pegs + 2 spawned Red pegs");
    }

    [Test]
    public void Four_exclusive_cards_apply_reworked_shield_defense_taunt_draw_orb_and_recolor()
    {
        using var sim = BuildSim([KeyClosure, CrimsonMatrix, Occultation, Devour], reserves: 10);
        SetPegs(sim, MarbleColor.Yellow, 5);
        var c0 = sim.PlayerTeam.Characters[0];
        var ally = sim.PlayerTeam.Characters[1];

        for (var i = 0; i < 4; i++)
            Assert.That(sim.TryApply(new PlayCardCommand(0, i, [])).Success, Is.True);
        sim.TransitionTo(ECombatPhase.CardExecution);
        sim.AdvancePhase();

        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(45f), "20 (Key Closure) + 25 (Occultation)");
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.Shield), Is.Zero);
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(18f), "8 (Crimson Matrix) + 10 (Devour)");
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(8f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Taunt), Is.EqualTo(4f));
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.Taunt), Is.Zero);
        Assert.That(sim.Marble.CountPegsByColor(MarbleColor.Red), Is.EqualTo(3));
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(1));
        Assert.That(sim.Orbs.Queue.Orbs[0].OrbTypeId, Is.EqualTo("red"));
        Assert.That(c0.DrawPile.Count, Is.EqualTo(9), "Key Closure draws 1 from the 10-card reserve pile");

        // Devour the Heavens stance: first hit per turn grants 1 Red orb (once per turn, not per hit).
        Assert.That(c0.Buffs.Find(DevourStance), Is.Not.Null);
        var enemy = new CombatTargetRef(ECombatSide.Enemy, 0);
        sim.Buffs.FireOnDamagedHits(sim, 0, 3, enemy);
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(2), "3 hits in the same turn -> only 1 orb");
        Assert.That(sim.EnemyTeam.Enemies[0].Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(300f),
            "Devour stance only grants a Red orb without counterattack (counter comes from 2★ p3)");

        sim.Buffs.FireTurnStart(sim);
        sim.Buffs.FireOnDamagedHits(sim, 0, 1, enemy);
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(3), "new turn -> first hit grants another orb");
        Assert.That(sim.EnemyTeam.Enemies[0].Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(300f));
    }

    [Test]
    public void Passives_p1_and_p2_grant_defense_taunt_and_emit_cadence_progress()
    {
        using var sim = BuildSim();
        var c0 = sim.PlayerTeam.Characters[0];
        var ally = sim.PlayerTeam.Characters[1];
        sim.Buffs.Apply(sim, new(ECombatSide.Player, 0), P1);
        sim.Buffs.Apply(sim, new(ECombatSide.Player, 0), P2);

        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(4f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Taunt), Is.EqualTo(4f));

        // P2 wave start: self +2, allied Red / Astronomy / Unknown each +1 (stacking).
        sim.Buffs.FireWaveStart(sim);
        Assert.That(c0.SkillCounter, Is.EqualTo(2));
        Assert.That(ally.SkillCounter, Is.EqualTo(1), "Blue Astronomy ally matches Astronomy only (+1)");

        // P2 in-wave cadence: every 8th turn start only.
        sim.IncrementTurnsIntoWave();
        sim.Buffs.FireTurnStart(sim);
        Assert.That(c0.SkillCounter, Is.EqualTo(2), "turn 1 is not a multiple of 8");
        Assert.That(ally.SkillCounter, Is.EqualTo(1));

        for (var i = 0; i < 7; i++)
            sim.IncrementTurnsIntoWave();
        sim.Buffs.FireTurnStart(sim);
        Assert.That(c0.SkillCounter, Is.EqualTo(4), "turn 8: self +2");
        Assert.That(ally.SkillCounter, Is.EqualTo(2), "turn 8: Astronomy ally +1");
    }

    [Test]
    public void Passive_p3_counters_first_hit_per_turn_and_grants_one_red_orb()
    {
        using var sim = BuildSim();
        var c0 = sim.PlayerTeam.Characters[0];
        sim.Buffs.Apply(sim, new(ECombatSide.Player, 0), P1);
        sim.Buffs.Apply(sim, new(ECombatSide.Player, 0), P3);
        var attacker = new CombatTargetRef(ECombatSide.Enemy, 0);

        sim.Buffs.FireOnDamagedHits(sim, 0, 1, attacker);
        Assert.That(sim.EnemyTeam.Enemies[0].Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(276f),
            "16 + 200% * 4 Defense = 24 counter damage to the attacker");
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(1));
        Assert.That(sim.Orbs.Queue.Orbs[0].OrbTypeId, Is.EqualTo("red"));

        // Same turn second hit is blocked by oncePerTurn on the whole ChainEffects payload.
        sim.Buffs.FireOnDamagedHits(sim, 0, 1, attacker);
        Assert.That(sim.EnemyTeam.Enemies[0].Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(276f));
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(1));

        // Next turn resets the once-per-turn gate.
        sim.Buffs.FireTurnStart(sim);
        sim.Buffs.FireOnDamagedHits(sim, 0, 1, attacker);
        Assert.That(sim.EnemyTeam.Enemies[0].Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(252f));
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(2));
    }

    [Test]
    public void Passive_p4_grants_starburst_shield_to_all_allies_and_scales_red_orb_damage_by_red_pegs()
    {
        using var sim = BuildSim();
        var c0 = sim.PlayerTeam.Characters[0];
        var ally = sim.PlayerTeam.Characters[1];
        var redScaleKey = AttributeIds.OrbDamageScaleFor(EElement.Red);

        // 5 Red pegs -> +25% on every ally (helper buff applied to all allies via p4 onApply).
        SetPegs(sim, MarbleColor.Red, 5);
        sim.Buffs.Apply(sim, new(ECombatSide.Player, 0), P4);
        Assert.That(c0.Asc.GetCurrentValue(redScaleKey), Is.EqualTo(0.25f).Within(0.001f));
        Assert.That(ally.Asc.GetCurrentValue(redScaleKey), Is.EqualTo(0.25f).Within(0.001f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.OrbDamageScaleFor(EElement.Blue)), Is.Zero,
            "elementMask 1 only boosts Red orbs");

        // 10 Red pegs -> +50% cap; 15 Red pegs stays capped at +50%.
        SetPegs(sim, MarbleColor.Red, 10);
        sim.Buffs.FireTurnStart(sim);
        Assert.That(c0.Asc.GetCurrentValue(redScaleKey), Is.EqualTo(0.5f).Within(0.001f));
        Assert.That(ally.Asc.GetCurrentValue(redScaleKey), Is.EqualTo(0.5f).Within(0.001f));

        SetPegs(sim, MarbleColor.Red, 15);
        sim.Buffs.FireTurnStart(sim);
        Assert.That(c0.Asc.GetCurrentValue(redScaleKey), Is.EqualTo(0.5f).Within(0.001f));
        Assert.That(ally.Asc.GetCurrentValue(redScaleKey), Is.EqualTo(0.5f).Within(0.001f));

        // Each Starburst grants 20 Shield to every ally (p4 itself is Self-scoped on Betelgeuse only).
        sim.Buffs.FireStarburst(sim);
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(20f));
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(20f));

        sim.Buffs.FireStarburst(sim);
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(40f));
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(40f));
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

    private static void SetPegs(CombatSimulation sim, MarbleColor color, int count)
    {
        sim.Marble.ResetBoard(
            Enumerable.Range(0, count)
                .Select(i => new MarblePegDefinition(
                    $"peg-{i}",
                    new MarbleVec(80f + (i % 5) * 60f, 100f + (i / 5) * 60f),
                    12f,
                    1,
                    color: color))
                .ToArray());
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
            BaseGameContent.ReadOnlyRegistry,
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
