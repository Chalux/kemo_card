using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class ZeusContentTests
{
    private static CombatTargetRef Player(int index = 0) => new(ECombatSide.Player, index);
    private static CombatTargetRef Enemy(int index = 0) => new(ECombatSide.Enemy, index);

    [Test]
    public void Character_and_exclusive_cards_match_design_and_pass_validation()
    {
        var registry = BaseGameContent.BuildRegistry(out var report);
        Assert.That(report.HasIssues, Is.False, string.Join("\n", report.RemovedValidationErrors.Select(e => $"{e.Category}/{e.DefinitionId}: {e.Message}")));

        var definitions = BaseGameContent.Load();
        var zeus = definitions.Characters["zeus"];
        Assert.That(zeus.Element, Is.EqualTo(EElement.Yellow));
        Assert.That(zeus.Role, Is.EqualTo(ERole.Defense));
        Assert.That(zeus.Race, Is.EqualTo(ERace.God));
        Assert.That(zeus.CSkillId, Is.EqualTo("zeus_c_skill"));
        Assert.That(zeus.ActiveSkillChain.Select(t => (t.SkillId, t.Cooldown)), Is.EqualTo(new[]
        {
            ("zeus_lord_of_gods", 6),
            ("zeus_charge_one", 4),
        }));
        Assert.That(zeus.Passives.Select(p => p.BuffId), Is.EqualTo(new[]
        {
            "zeus_passive_p1",
            "zeus_passive_p3",
            "zeus_passive_p2",
            "zeus_passive_p4",
        }));
        Assert.That(zeus.Cards, Has.Count.EqualTo(4));
        foreach (var id in zeus.Cards)
        {
            Assert.That(registry.Store.TryGetCard(id, out var card), Is.True);
            Assert.That(card!.Element, Is.EqualTo((int)EElement.Yellow));
            Assert.That(card.Role, Is.EqualTo(ERole.Defense));
            Assert.That(card.IsExclusive, Is.True);
            Assert.That(card.Rarity, Is.EqualTo(ERarity.Exclusive));
            Assert.That(card.Stats!.Attributes.Sum(pair => pair.Key == AttributeIds.MaxHealth ? pair.Value : pair.Value * 10),
                Is.EqualTo(40));
        }
    }

    [TestCase(10, 1)]
    [TestCase(12, 2)]
    public void C_skill_deals_yellow_def_damage_and_grants_progress(int cCount, int expectedProgress)
    {
        using var sim = NewSimulation();
        var zeus = sim.PlayerTeam.Characters[0];
        zeus.Asc.SetBaseValue(AttributeIds.Defense, 20f);

        sim.BeginMarblePhase();
        sim.Marble.AddCCount(cCount);
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        sim.AdvancePhase();

        Assert.That(EnemyHp(sim, 0), Is.EqualTo(500f - 0.1f * 20f * cCount).Within(0.01f));
        Assert.That(zeus.SkillCounter, Is.EqualTo(expectedProgress));
    }

    [TestCase(6, 8f, 25f, 1, 20f + 2.0f * 8f, 0f)]
    [TestCase(10, 12f, 35f, 2, 30f + 2.5f * 12f, 100f + 3.5f * 40f)]
    public void Active_tiers_apply_stance_shield_draw_and_counter_attacker(
        int progress,
        float defenseBonus,
        float shield,
        int extraDraw,
        float counterDamage,
        float aoeDamage)
    {
        using var sim = NewSimulation();
        var zeus = sim.PlayerTeam.Characters[0];
        zeus.GainSkillCounter(progress);

        var handBefore = zeus.HandSlots.Count(s => !s.IsEmpty);
        var cast = sim.TryApply(new CastActiveSkillCommand(0, []));
        Assert.That(cast.Success, Is.True, cast.Error);
        Assert.That(zeus.SkillCounter, Is.Zero);
        Assert.That(zeus.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(defenseBonus));
        Assert.That(zeus.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(shield));
        Assert.That(zeus.HandSlots.Count(s => !s.IsEmpty), Is.EqualTo(handBefore + extraDraw));
        Assert.That(EnemyHp(sim, 0), Is.EqualTo(500f - aoeDamage).Within(0.01f));
        Assert.That(EnemyHp(sim, 1), Is.EqualTo(500f - aoeDamage).Within(0.01f));

        // Counter hits only the attacker (Enemy 1)
        DamagePipeline.Settle(sim, Enemy(1), Player(), 5f);
        sim.FlushOnDamagedHits();
        Assert.That(EnemyHp(sim, 0), Is.EqualTo(500f - aoeDamage).Within(0.01f));
        Assert.That(EnemyHp(sim, 1), Is.EqualTo(500f - aoeDamage - counterDamage).Within(0.01f));

        // 2-turn stance expires after 2 FireTurnEnd
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(zeus.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(defenseBonus));
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(zeus.Asc.GetCurrentValue(AttributeIds.Defense), Is.Zero);
    }

    [Test]
    public void Charged_guard_replaces_base_guard_via_exclusive_group()
    {
        using var sim = NewSimulation();
        sim.Buffs.Apply(sim, Player(), "zeus_lord_guard");
        sim.Buffs.Apply(sim, Player(), "zeus_charged_guard");
        var zeus = sim.PlayerTeam.Characters[0];
        Assert.That(zeus.Buffs.Find("zeus_lord_guard"), Is.Null);
        Assert.That(zeus.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(12f));
    }

    [Test]
    public void Four_cards_work_end_to_end()
    {
        using var sim1 = NewSimulation("zeus_aegis");
        Play(sim1, Player());
        var z1 = sim1.PlayerTeam.Characters[0];
        Assert.That(z1.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(22f));
        Assert.That(z1.Asc.GetCurrentValue(AttributeIds.Taunt), Is.EqualTo(4f));
        Assert.That(z1.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(6f));
        Assert.That(z1.HandSlots.Count(s => !s.IsEmpty), Is.EqualTo(1));

        using var sim2 = NewSimulation("zeus_thunderbolt");
        Play(sim2, Enemy(0));
        Assert.That(EnemyHp(sim2, 0), Is.EqualTo(500f - (35f + 1.5f * 40f)).Within(0.01f));
        Assert.That(sim2.PlayerTeam.Characters[0].SkillCounter, Is.EqualTo(1));

        using var sim3 = NewSimulation("zeus_olympian_edict");
        Play(sim3, Player());
        Assert.That(Counters(sim3), Is.EqualTo(new[] { 3, 2, 2, 1 }));
        Assert.That(sim3.PlayerTeam.Characters[0].HandSlots.Count(s => !s.IsEmpty), Is.EqualTo(1));

        using var sim4 = NewSimulation("zeus_divine_judgment");
        Play(sim4, Enemy(0));
        Assert.That(EnemyHp(sim4, 0), Is.EqualTo(500f - (55f + 2.2f * 40f)).Within(0.01f));
        Assert.That(EnemyHp(sim4, 1), Is.EqualTo(500f - (55f + 2.2f * 40f)).Within(0.01f));
        Assert.That(sim4.PlayerTeam.Characters[0].SkillCounter, Is.EqualTo(2));
        Assert.That(sim4.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.SkillDamageDealtScale), Is.EqualTo(0.25f).Within(0.001f));
        Assert.That(sim4.PlayerTeam.Characters[2].Asc.GetCurrentValue(AttributeIds.SkillDamageDealtScale), Is.EqualTo(0.25f).Within(0.001f), "Red God matches God");
        Assert.That(sim4.PlayerTeam.Characters[1].Asc.GetCurrentValue(AttributeIds.SkillDamageDealtScale), Is.Zero, "Yellow Human does not match God");
    }

    [Test]
    public void Passives_p1_p3_p2_and_p4_wire_and_trigger_properly()
    {
        // P1: Taunt+5, Wave Wrath (max 12), onDamaged +1 progress max 2/turn
        using var sim1 = NewSimulation();
        sim1.Buffs.Apply(sim1, Player(), "zeus_passive_p1");
        var z1 = sim1.PlayerTeam.Characters[0];
        Assert.That(z1.Asc.GetCurrentValue(AttributeIds.Taunt), Is.EqualTo(5f));
        for (var i = 0; i < 3; i++)
            DamagePipeline.Settle(sim1, Enemy(0), Player(), 1f);
        sim1.FlushOnDamagedHits();
        Assert.That(z1.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(46f), "3 hits -> +6 Atk");
        Assert.That(z1.SkillCounter, Is.EqualTo(2), "Progress capped at 2 per turn");
        sim1.Buffs.FireWaveStart(sim1, expireWaveBoundary: true);
        Assert.That(z1.Buffs.Find("zeus_p1_wrath"), Is.Null, "Wave duration clears on WaveEnd");

        // P3: 6-turn cadence (self+2, Yellow+1, God+2; excludeSelf so [2, 1, 2, 0])
        using var sim3 = NewSimulation();
        sim3.Buffs.Apply(sim3, Player(), "zeus_passive_p3");
        sim3.Buffs.FireWaveStart(sim3);
        Assert.That(Counters(sim3), Is.EqualTo(new[] { 2, 1, 2, 0 }));
        foreach (var ch in sim3.PlayerTeam.Characters)
            ch.PaySkillCounter(ch.SkillCounter);
        sim3.Buffs.FireTurnStart(sim3);
        for (var turn = 1; turn < 6; turn++)
        {
            sim3.IncrementTurnsIntoWave();
            sim3.Buffs.FireTurnStart(sim3);
        }
        Assert.That(Counters(sim3), Is.EqualTo(new[] { 0, 0, 0, 0 }));
        sim3.IncrementTurnsIntoWave();
        sim3.Buffs.FireTurnStart(sim3);
        Assert.That(Counters(sim3), Is.EqualTo(new[] { 2, 1, 2, 0 }));

        // P2: Fatal damage prevention (once/combat) + UntilNextTurnStart immunity + AoE 80+300% Atk counter
        using var sim2 = NewSimulation();
        sim2.Buffs.Apply(sim2, Player(), "zeus_passive_p2");
        DamagePipeline.Settle(sim2, Enemy(0), Player(), 150f);
        Assert.That(sim2.PlayerTeam.SharedHp, Is.EqualTo(100));
        Assert.That(sim2.PlayerTeam.Characters[0].Buffs.HasTag(BuiltinBuffTags.TraitImmuneDamage), Is.True);
        Assert.That(EnemyHp(sim2, 0), Is.EqualTo(500f - (80f + 3.0f * 40f)).Within(0.01f));
        Assert.That(EnemyHp(sim2, 1), Is.EqualTo(500f - (80f + 3.0f * 40f)).Within(0.01f));
        sim2.Buffs.FireTurnStart(sim2);
        Assert.That(sim2.PlayerTeam.Characters[0].Buffs.HasTag(BuiltinBuffTags.TraitImmuneDamage), Is.False, "Expires on TurnStart");

        // P4: First ally active skill/turn strikes random enemy 40+200% Def + allies 10 Shield
        using var sim4 = NewSimulation();
        sim4.Buffs.Apply(sim4, Player(), "zeus_passive_p4");
        var z4 = sim4.PlayerTeam.Characters[0];
        z4.Asc.SetBaseValue(AttributeIds.Defense, 10f);
        z4.GainSkillCounter(6);
        Assert.That(sim4.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        var totalEnemyDmg = (500f - EnemyHp(sim4, 0)) + (500f - EnemyHp(sim4, 1));
        Assert.That(totalEnemyDmg, Is.EqualTo(40f + 2.0f * (10f + 8f)).Within(0.01f));
        Assert.That(sim4.PlayerTeam.Characters.Skip(1).All(c => c.Asc.GetCurrentValue(AttributeIds.Shield) == 10f), Is.True);
        Assert.That(z4.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(35f), "25 active + 10 P4");
    }

    private static CombatSimulation NewSimulation(string? cardId = null)
    {
        var definitions = BaseGameContent.Load();
        var zeusDef = definitions.Characters["zeus"];
        var identities = new[]
        {
            (EElement.Yellow, ERace.God),
            (EElement.Yellow, ERace.Human),
            (EElement.Red, ERace.God),
            (EElement.Green, ERace.Human),
        };
        var characters = identities.Select((identity, index) => CharacterBattleInstance.CreateForTests(
            index == 0 ? "zeus" : $"ally{index}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250,
                [AttributeIds.Attack] = 40,
                [AttributeIds.Damage] = 0,
                [AttributeIds.NormalAttackDamageDealtScale] = -1,
                [AttributeIds.MaxEnergy] = 10,
                [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: index == 0 ? BuildDrawPile(cardId) : null,
            skillCounterCap: 20,
            activeSkillChain: index == 0 ? zeusDef.ActiveSkillChain : null,
            element: identity.Item1,
            race: identity.Item2,
            cSkillId: index == 0 ? zeusDef.CSkillId : "")).ToArray();
        if (cardId is not null)
            characters[0].DrawCards(1);
        foreach (var character in characters)
            character.RefillAvailableEnergy();
        return new CombatSimulation(
            new PlayerTeamState(characters, sharedMaxHp: 100),
            new EnemyTeamState([
                new EnemyUnit("e0", "slime", new Dictionary<string, float> { [AttributeIds.MaxHealth] = 500f, [AttributeIds.Attack] = 0f }),
                new EnemyUnit("e1", "slime", new Dictionary<string, float> { [AttributeIds.MaxHealth] = 500f, [AttributeIds.Attack] = 0f }),
            ]),
            new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20261008);
    }

    private static void Play(CombatSimulation sim, CombatTargetRef target)
    {
        var id = sim.PlayerTeam.Characters[0].HandSlots[0].CardId!;
        var card = BaseGameContent.Load().Cards[id];
        IReadOnlyList<CombatTargetRef> targets = [target];
        if (card.TargetScope == ETargetScope.All)
        {
            var count = card.TargetSide == ETargetSide.Ally ? sim.PlayerTeam.Characters.Count : sim.EnemyTeam.Enemies.Count;
            targets = Enumerable.Range(0, count).Select(index =>
                card.TargetSide == ETargetSide.Ally ? Player(index) : Enemy(index)).ToArray();
        }
        var result = sim.TryApply(new PlayCardCommand(0, 0, targets));
        Assert.That(result.Success, Is.True, result.Error);
        sim.TransitionTo(ECombatPhase.CardExecution);
        sim.AdvancePhase();
    }

    private static float EnemyHp(CombatSimulation sim, int index) =>
        sim.EnemyTeam.Enemies[index].Asc.GetCurrentValue(AttributeIds.Health);

    private static int[] Counters(CombatSimulation sim) =>
        sim.PlayerTeam.Characters.Select(character => character.SkillCounter).ToArray();

    private static IEnumerable<CardRuntimeEntry> BuildDrawPile(string? cardId)
    {
        for (var i = 0; i < 3; i++)
            yield return new CardRuntimeEntry("zeus_aegis", $"zeus-filler-{i}");
        if (cardId is not null)
            yield return new CardRuntimeEntry(cardId, "zeus-card");
    }
}
