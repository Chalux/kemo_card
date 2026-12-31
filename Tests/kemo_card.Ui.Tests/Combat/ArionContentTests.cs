using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class ArionContentTests
{
    private static CombatTargetRef Player(int index = 0) => new(ECombatSide.Player, index);

    [Test]
    public void Active_cd5_advances_crescendo_and_decrescendo_and_heals_team()
    {
        var def = BaseGameContent.Load().Characters["arion"];
        Assert.That(def.ActiveSkillChain[0].Cooldown, Is.EqualTo(5));

        using var sim = NewSimulation();
        sim.PlayerTeam.ApplySharedDamage(500);
        sim.PlayerTeam.Characters[0].GainSkillCounter(5);
        var result = sim.TryApply(new CastActiveSkillCommand(0, []));
        Assert.That(result.Success, Is.True, result.Error);

        Assert.That(sim.CrescendoLevel, Is.EqualTo(1));
        Assert.That(sim.DecrescendoLevel, Is.EqualTo(1));
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(500 + 12 + 10).Within(0.01), "12 + 100% * 10 = 22");
    }

    [Test]
    public void SeaVerse_grants_3_charge_5_blue_chain_to_all_turn_marbles()
    {
        using var sim = NewSimulation(["arion_sea_verse", "arion_tidal_chorus"]);
        Play(sim, 0);
        Play(sim, 1);

        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find("arion_sea_verse_buff"), Is.Not.Null);

        sim.BeginMarblePhase();
        Assert.That(sim.Marble.Queue.Count, Is.GreaterThanOrEqualTo(2));
        foreach (var ball in sim.Marble.Queue.Items)
        {
            var chain = ball.Effects.OfType<MarbleBallChainEffect>().SingleOrDefault();
            Assert.That(chain, Is.Not.Null, "Every queued ball (including bonus Blue ball) should receive Sea Verse chain");
            Assert.That(chain!.Spec.RemainingCharges, Is.EqualTo(3));
            Assert.That(chain.Spec.TargetCount, Is.EqualTo(5));
            Assert.That(chain.Spec.Filter, Is.EqualTo(EMarbleChainTargetFilter.Color));
            Assert.That(chain.Spec.RequiredColor, Is.EqualTo(MarbleColor.Blue));
        }
    }

    [Test]
    public void DolphinAria_heals_and_scales_by_crescendo_level()
    {
        var store = BaseGameContent.ReadOnlyRegistry.Store;
        var ariaSkill = store.Skills["arion_dolphin_aria"];
        var healEntry = SkillPayloadInspector.CollectEntries(store, ariaSkill)
            .Single(e => e.Kind == ESkillValueKind.Heal);

        // Preview reflects current CrescendoLevel (0 -> 11, 1 -> 22, 2 -> 33).
        using (var previewSim = NewSimulation(["arion_dolphin_aria"]))
        {
            Assert.That(CombatSkillValuePreview.PreviewHeal(previewSim, 0, ariaSkill, healEntry), Is.EqualTo(11));
            previewSim.AdvanceCrescendo(1);
            Assert.That(CombatSkillValuePreview.PreviewHeal(previewSim, 0, ariaSkill, healEntry), Is.EqualTo(22));
            previewSim.AdvanceCrescendo(1);
            Assert.That(CombatSkillValuePreview.PreviewHeal(previewSim, 0, ariaSkill, healEntry), Is.EqualTo(33));
        }

        // Playing 2-cost Dolphin Aria first sets CrescendoLevel = 1 -> 11 * (1 + 1) = 22.
        using (var sim1 = NewSimulation(["arion_dolphin_aria"]))
        {
            sim1.PlayerTeam.ApplySharedDamage(500);
            Play(sim1, 0);
            Assert.That(sim1.CrescendoLevel, Is.EqualTo(1));
            Assert.That(sim1.PlayerTeam.SharedHpExact, Is.EqualTo(522).Within(0.01));
        }

        // Playing 1-cost Sea Verse then 2-cost Dolphin Aria reaches CrescendoLevel = 2 -> 11 * (1 + 2) = 33.
        using (var sim2 = NewSimulation(["arion_sea_verse", "arion_dolphin_aria"]))
        {
            sim2.PlayerTeam.ApplySharedDamage(500);
            Play(sim2, 0); // cost 1 -> Crescendo 1
            Play(sim2, 1); // cost 2 -> Crescendo 2
            Assert.That(sim2.CrescendoLevel, Is.EqualTo(2));
            Assert.That(sim2.PlayerTeam.SharedHpExact, Is.EqualTo(533).Within(0.01));
        }

        // Playing 1-cost Sea Verse, active skill (+1 -> 2), then 2-cost Dolphin Aria reaches CrescendoLevel = 3 -> 11 * (1 + 3) = 44.
        using (var sim3 = NewSimulation(["arion_sea_verse", "arion_dolphin_aria"]))
        {
            sim3.PlayerTeam.ApplySharedDamage(500);
            Play(sim3, 0); // cost 1 -> Crescendo 1
            sim3.PlayerTeam.Characters[0].GainSkillCounter(5);
            Assert.That(sim3.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True); // Crescendo 2, heal 22
            var hpAfterActive = sim3.PlayerTeam.SharedHpExact;
            Assert.That(hpAfterActive, Is.EqualTo(522).Within(0.01));
            Play(sim3, 1); // cost 2 -> Crescendo 3, heal 44
            Assert.That(sim3.CrescendoLevel, Is.EqualTo(3));
            Assert.That(sim3.PlayerTeam.SharedHpExact - hpAfterActive, Is.EqualTo(44).Within(0.01));
        }
    }

    [Test]
    public void TidalChorus_buffs_all_allies_and_enqueues_one_extra_blue_marble()
    {
        using var sim = NewSimulation(["arion_tidal_chorus"]);
        Play(sim, 0);

        Assert.That(sim.PlayerTeam.Characters.All(c => c.Buffs.Find("arion_tidal_chorus_buff") is not null), Is.True);
        var baseBalls = sim.Marble.Queue.Count;
        sim.BeginMarblePhase();
        Assert.That(sim.Marble.Queue.Count, Is.EqualTo(baseBalls + 1));
        Assert.That(sim.Marble.Queue.Items.Count(b => b.Color == MarbleColor.Blue), Is.EqualTo(1));
    }

    [Test]
    public void HeroicAnthem_cycles_attack_3_5_6_across_6_turns_and_expires()
    {
        using var sim = NewSimulation(["arion_heroic_anthem"]);
        Play(sim, 0);

        var expectedAttacks = new[] { 23f, 25f, 26f, 23f, 25f, 26f };
        for (var turn = 0; turn < expectedAttacks.Length; turn++)
        {
            Assert.That(
                sim.PlayerTeam.Characters.All(c => MathF.Abs(c.Asc.GetCurrentValue(AttributeIds.Attack) - expectedAttacks[turn]) < 0.01f),
                Is.True,
                $"Turn {turn + 1} should grant +{expectedAttacks[turn] - 20f} Attack to all allies");
            sim.Buffs.FireTurnEnd(sim);
        }

        Assert.That(sim.PlayerTeam.Characters.All(c => c.Buffs.Find("arion_heroic_anthem_buff") is null), Is.True);
        Assert.That(sim.PlayerTeam.Characters.All(c => MathF.Abs(c.Asc.GetCurrentValue(AttributeIds.Attack) - 20f) < 0.01f), Is.True);
    }

    [Test]
    public void Passive_p1_doubles_chain_count_gained()
    {
        using var baseline = NewSimulation();
        baseline.Marble.ResetBoard(
        [
            new MarblePegDefinition("src", new MarbleVec(100f, 100f), 12f, 1, color: MarbleColor.Yellow),
            new MarblePegDefinition("dst", new MarbleVec(200f, 100f), 12f, 2, color: MarbleColor.Yellow),
        ]);
        baseline.SyncMarbleThresholds();
        Assert.That(baseline.Marble.TryTriggerChain(new MarbleChainSpec(1, 1, EMarbleChainTargetFilter.Random), "src"), Is.True);
        Assert.That(baseline.Marble.Count, Is.EqualTo(3).Within(0.01), "1 * 2 * 1.5 same-color = 3");

        using var sim = NewSimulation();
        sim.Buffs.Apply(sim, Player(), "arion_passive_p1");
        sim.Marble.ResetBoard(
        [
            new MarblePegDefinition("src", new MarbleVec(100f, 100f), 12f, 1, color: MarbleColor.Yellow),
            new MarblePegDefinition("dst", new MarbleVec(200f, 100f), 12f, 2, color: MarbleColor.Yellow),
        ]);
        sim.SyncMarbleThresholds();
        Assert.That(sim.Marble.TryTriggerChain(new MarbleChainSpec(1, 1, EMarbleChainTargetFilter.Random), "src"), Is.True);
        Assert.That(sim.Marble.Count, Is.EqualTo(6).Within(0.01), "P1 increases chain Count by 100% (x2)");
    }

    [Test]
    public void Passive_p2_wave_start_and_every_5_turns_in_wave_grants_skill_progress()
    {
        using var sim = NewSimulation();
        sim.Buffs.Apply(sim, Player(), "arion_passive_p3");

        // Identities:
        // 0: Arion (Blue, Melody|Hero) -> self +1
        // 1: ally1 (Blue, Human)       -> Blue +1
        // 2: ally2 (Green, Melody|Hero)-> Melody +1, Hero +1 = +2
        // 3: ally3 (Red, Animal)       -> +0
        sim.Buffs.FireWaveStart(sim);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 1, 1, 2, 0 }));

        // Advance wave turn to 5 -> should trigger again.
        for (var t = 1; t < 5; t++)
        {
            sim.IncrementTurnsIntoWave();
            if (t < 4)
            {
                sim.Buffs.FireTurnStart(sim, expireBoundary: false);
                Assert.That(Counters(sim), Is.EqualTo(new[] { 1, 1, 2, 0 }), $"Should not trigger at TurnsIntoWave={sim.TurnsIntoWave}");
            }
        }
        sim.IncrementTurnsIntoWave(); // TurnsIntoWave == 5
        sim.Buffs.FireTurnStart(sim, expireBoundary: false);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 2, 4, 0 }));
    }

    [Test]
    public void Passive_p3_converts_non_special_peg_to_one_shot_3x_chain_peg_and_clears_after_hit()
    {
        using var sim = NewSimulation();
        sim.Buffs.Apply(sim, Player(), "arion_passive_p1");
        sim.Buffs.Apply(sim, Player(), "arion_passive_p2");
        sim.SyncMarbleThresholds();

        var existingSpecial = new MarblePegEffect("other_charge", Kind: EMarblePegEffectKind.Charge, CombatEffectId: "other_peg_charge");
        sim.Marble.ResetBoard(
        [
            new MarblePegDefinition("plain_a", new MarbleVec(200f, 200f), 16f, 1, color: MarbleColor.Yellow),
            new MarblePegDefinition("plain_b", new MarbleVec(360f, 200f), 16f, 1, color: MarbleColor.Yellow),
            new MarblePegDefinition("special", new MarbleVec(500f, 200f), 16f, 1, existingSpecial, MarbleColor.Red),
        ]);

        sim.Buffs.FireTurnStart(sim);

        var chainPegs = sim.Marble.Pegs.Where(p => p.AttachedEffect?.EffectId == "peg.arion_chain_3x").ToArray();
        Assert.That(chainPegs, Has.Length.EqualTo(1));
        var spec = chainPegs[0].AttachedEffect!.ChainSpec!;
        Assert.That(spec.RemainingCharges, Is.EqualTo(1));
        Assert.That(spec.TargetCount, Is.EqualTo(99));
        Assert.That(spec.CountMultiplier, Is.EqualTo(3));
        Assert.That(chainPegs[0].AttachedEffect!.Persistent, Is.False);
        Assert.That(sim.Marble.Pegs.Single(p => p.Id == "special").AttachedEffect!.CombatEffectId, Is.EqualTo("other_peg_charge"));

        // Strike the chain peg directly via launch.
        var peg = chainPegs[0];
        sim.Marble.EnqueueBall(new MarbleBallSpec(1, sim.Marble.Config.BallRadius, MarbleColor.None));
        var target = peg.Position;
        var origin = sim.Marble.Config.LaunchOrigin;
        var angle = MathF.Atan2(target.Y - origin.Y, target.X - origin.X);
        sim.BeginMarblePhase();
        // Replace board queue position / directly launch straight down or simulate via ball spawn on peg:
        sim.Marble.RecallBalls();
        Assert.That(sim.Marble.TrySpawnActive(
            new MarbleBallSpec(1, sim.Marble.Config.BallRadius, MarbleColor.None),
            new MarbleVec(peg.Position.X - 40f, peg.Position.Y),
            new MarbleVec(600f, 0f)), Is.True);

        var events = new List<MarbleEvent>();
        for (var i = 0; i < 30 && peg.AttachedEffect is not null; i++)
            sim.StepMarble(events);

        Assert.That(peg.AttachedEffect, Is.Null, "One-shot chain peg should clear after triggering");
        // Direct hit = 1; chain hits 2 other pegs * 1pt * 3x (P3) * 2x (P1) = 12; total = 13.
        Assert.That(sim.Marble.Count, Is.EqualTo(13).Within(0.01));
    }

    [Test]
    public void Passive_p4_heals_team_rounded_up_on_each_chain_trigger()
    {
        using var sim = NewSimulation();
        sim.PlayerTeam.ApplySharedDamage(500);
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.HealPower, 5f); // 1 + 0.5 = 1.5 -> ceil = 2
        sim.Buffs.Apply(sim, Player(), "arion_passive_p4");

        sim.Marble.ResetBoard(
        [
            new MarblePegDefinition("src", new MarbleVec(100f, 100f), 12f, 1, color: MarbleColor.Blue),
            new MarblePegDefinition("dst1", new MarbleVec(200f, 100f), 12f, 1, color: MarbleColor.Blue),
            new MarblePegDefinition("dst2", new MarbleVec(300f, 100f), 12f, 1, color: MarbleColor.Blue),
        ]);

        Assert.That(sim.Marble.TryTriggerChain(new MarbleChainSpec(1, 2, EMarbleChainTargetFilter.Random), "src"), Is.True);
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(502).Within(0.01), "ceil(1 + 10% * 5) = 2");

        Assert.That(sim.Marble.TryTriggerChain(new MarbleChainSpec(1, 2, EMarbleChainTargetFilter.Random), "src"), Is.True);
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(504).Within(0.01));
    }

    [Test]
    public void C_skill_heals_and_when_c_count_over_12_grants_next_turn_crescendo_and_blue_melody_hero_progress()
    {
        // C-Count = 12: heals 6% * 10 * 12 = 7.2; does NOT grant crescendo marker or skill progress.
        using (var sim12 = NewSimulation())
        {
            sim12.PlayerTeam.ApplySharedDamage(500);
            sim12.Marble.AddCCount(0, 12);
            sim12.NormalAttacks.SettleMarblePhase(sim12);
            Assert.That(sim12.PlayerTeam.SharedHpExact, Is.EqualTo(507.2).Within(0.05));
            Assert.That(sim12.PlayerTeam.Characters[0].Buffs.Find("arion_c_crescendo_marker"), Is.Null);
            Assert.That(Counters(sim12), Is.EqualTo(new[] { 0, 0, 0, 0 }));
        }

        // C-Count = 13: heals 6% * 10 * 13 = 7.8; grants next-turn Crescendo +1 and +1 progress to Blue/Melody/Hero allies.
        var chars = new[]
        {
            CharacterBattleInstance.CreateForTests("arion", new Dictionary<string, float> { [AttributeIds.MaxHealth] = 250, [AttributeIds.HealPower] = 10 }, skillCounterCap: 20, element: EElement.Blue, race: ERace.Melody | ERace.Hero, cSkillId: "arion_c_skill"),
            CharacterBattleInstance.CreateForTests("ally_blue", new Dictionary<string, float> { [AttributeIds.MaxHealth] = 250, [AttributeIds.HealPower] = 10 }, skillCounterCap: 20, element: EElement.Blue, race: ERace.Human),
            CharacterBattleInstance.CreateForTests("ally_melody", new Dictionary<string, float> { [AttributeIds.MaxHealth] = 250, [AttributeIds.HealPower] = 10 }, skillCounterCap: 20, element: EElement.Green, race: ERace.Melody),
            CharacterBattleInstance.CreateForTests("ally_yellow_astro", new Dictionary<string, float> { [AttributeIds.MaxHealth] = 250, [AttributeIds.HealPower] = 10 }, skillCounterCap: 20, element: EElement.Yellow, race: ERace.Astronomy | ERace.Academic),
        };
        using var sim13 = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 1000)]),
            new CombatRuleEngine([]),
            BaseGameContent.ReadOnlyRegistry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261222);
        sim13.PlayerTeam.ApplySharedDamage(500);
        sim13.Marble.AddCCount(0, 13);
        sim13.NormalAttacks.SettleMarblePhase(sim13);
        Assert.That(sim13.PlayerTeam.SharedHpExact, Is.EqualTo(507.8).Within(0.05));
        Assert.That(Counters(sim13), Is.EqualTo(new[] { 1, 1, 1, 0 }));
        Assert.That(chars[0].Buffs.Find("arion_c_crescendo_marker"), Is.Not.Null);

        sim13.Buffs.FireTurnEnd(sim13);
        Assert.That(sim13.CrescendoLevel, Is.EqualTo(0));
        sim13.Buffs.FireTurnStart(sim13, expireBoundary: false);
        Assert.That(sim13.CrescendoLevel, Is.EqualTo(1));
    }

    private static CombatSimulation NewSimulation(string[]? cards = null)
    {
        var def = BaseGameContent.Load().Characters["arion"];
        var identities = new[]
        {
            (EElement.Blue, ERace.Melody | ERace.Hero),
            (EElement.Blue, ERace.Human),
            (EElement.Green, ERace.Melody | ERace.Hero),
            (EElement.Red, ERace.Animal),
        };
        var characters = identities.Select((identity, index) => CharacterBattleInstance.CreateForTests(
            index == 0 ? "arion" : $"ally{index}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250,
                [AttributeIds.Attack] = 20,
                [AttributeIds.HealPower] = 10,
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
            BaseGameContent.ReadOnlyRegistry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261222);
    }

    private static void Play(CombatSimulation sim, int slot, IReadOnlyList<CombatTargetRef>? targets = null)
    {
        var result = sim.TryApply(new PlayCardCommand(0, slot, targets ?? []));
        Assert.That(result.Success, Is.True, result.Error);
    }

    private static int[] Counters(CombatSimulation sim) =>
        sim.PlayerTeam.Characters.Select(c => c.SkillCounter).ToArray();
}
