using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class CupidContentTests
{
    private static CombatTargetRef Player(int index = 0) => new(ECombatSide.Player, index);

    [Test]
    public void Shipped_character_and_cards_pass_validation_and_attribute_budget()
    {
        var registry = BaseGameContent.BuildRegistry(out var report);
        Assert.That(report.HasIssues, Is.False, string.Join("\n", report.RemovedValidationErrors.Select(e => $"{e.Category}/{e.DefinitionId}: {e.Message}")));
        Assert.That(CombatContentValidator.TryValidateHealTargeting(registry, out var error), Is.True, error);

        var character = BaseGameContent.Load().Characters["cupid"];
        Assert.That(character.Element, Is.EqualTo(EElement.Blue));
        Assert.That(character.Role, Is.EqualTo(ERole.Support));
        Assert.That(character.Race, Is.EqualTo(ERace.God | ERace.Angel));
        Assert.That(character.CSkillId, Is.EqualTo("cupid_c_skill"));
        Assert.That(character.ActiveSkillChain.Single().Cooldown, Is.EqualTo(7));
        Assert.That(character.Cards, Has.Count.EqualTo(4));
        foreach (var id in character.Cards)
        {
            Assert.That(registry.Store.TryGetCard(id, out var card), Is.True);
            Assert.That(card!.Element, Is.EqualTo((int)EElement.Blue));
            Assert.That(card.Role, Is.EqualTo(ERole.Support));
            Assert.That(card.IsExclusive, Is.True);
            Assert.That(card.Rarity, Is.EqualTo(ERarity.Exclusive));
            Assert.That(card.Stats!.Attributes.Sum(pair => pair.Key == AttributeIds.MaxHealth ? pair.Value : pair.Value * 10),
                Is.EqualTo(40));
        }
    }

    [TestCase(10, 20f, 20f, 10f)]
    [TestCase(50, 20f, 100f, 45f)]
    public void C_skill_deals_blue_heal_power_damage_and_capped_team_heal(
        int cCount, float healPower, float expectedDamage, float expectedHeal)
    {
        using var sim = NewSimulation();
        sim.PlayerTeam.ApplySharedDamage(500);
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.HealPower, healPower);
        sim.BeginMarblePhase();
        sim.Marble.AddCCount(cCount);
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        sim.AdvancePhase();

        Assert.That(sim.EnemyTeam.Enemies[0].Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(500f - expectedDamage).Within(0.01f));
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(500f + expectedHeal).Within(0.01f));
    }

    [Test]
    public void Active_heals_grants_temp_energy_lowers_cp_threshold_and_buffs_allies()
    {
        using var sim = NewSimulation();
        sim.PlayerTeam.ApplySharedDamage(500);
        var currentEnergy = sim.PlayerTeam.Characters.Select(c => c.CurrentEnergy).ToArray();
        Cast(sim);

        // Heal: 55 + 1.5*6 = 64
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(564).Within(0.01));
        Assert.That(sim.PlayerTeam.Characters.Select(c => c.AvailableEnergy), Is.EqualTo(new[] { 11, 11, 11, 11 }));
        Assert.That(sim.PlayerTeam.Characters.Select(c => c.CurrentEnergy), Is.EqualTo(currentEnergy));
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.CpThresholdOffset), Is.EqualTo(-2f));
        Assert.That(sim.PlayerTeam.Characters.All(c =>
            Math.Abs(c.Asc.GetCurrentValue(AttributeIds.CSkillPowerScale) - 0.4f) < 0.001f &&
            Math.Abs(c.Asc.GetCurrentValue(AttributeIds.SkillDamageDealtScale) - 0.3f) < 0.001f), Is.True);
    }

    [Test]
    public void Four_cards_handle_dynamic_cost_and_extra_cost_bonuses()
    {
        // Leaden Peace at base cost 2 -> weaken -10 + allies 15 Shield + 1 Blue ball
        using var simPeace = NewSimulation(["cupid_leaden_peace"]);
        Mark(simPeace, 0);
        Execute(simPeace);
        Assert.That(simPeace.EnemyTeam.Enemies.All(e => Math.Abs(e.Asc.GetCurrentValue(AttributeIds.Attack) - 70f) < 0.01f), Is.True);
        Assert.That(simPeace.PlayerTeam.Characters.All(c => c.Asc.GetCurrentValue(AttributeIds.Shield) == 15f), Is.True);
        Assert.That(simPeace.Marble.Queue.Items.Any(b => b.Color == MarbleColor.Blue), Is.True);

        // Love Nectar at inflated cost 2 (after Golden Blessing adds +1 cost to sole hand card)
        using var simCombo = NewSimulation(["cupid_golden_blessing", "cupid_love_nectar"]);
        simCombo.PlayerTeam.ApplySharedDamage(500);
        Mark(simCombo, 0); // Golden Blessing runs immediately in Player phase? Wait: cards execute in CardExecution OR Player? Let's execute Golden Blessing first!
        Execute(simCombo);
        Assert.That(Counters(simCombo), Is.EqualTo(new[] { 1, 0, 1, 1 }), "God/Angel allies get +1 progress");
        simCombo.TransitionTo(ECombatPhase.Player);
        // After Golden Blessing played onto Love Nectar (the other hand card), Love Nectar cost is 1+1=2
        Assert.That(CardCostCalculator.Compute(simCombo, 0, simCombo.PlayerTeam.Characters[0].HandSlots[1], simCombo.Definitions.Store.Cards[simCombo.PlayerTeam.Characters[0].HandSlots[1].CardId!]), Is.EqualTo(2));
        Mark(simCombo, 1);
        Execute(simCombo);
        // Love Nectar at cost 2 -> heals 28 and grants (2-1)*10 = 10 Shield to allies
        Assert.That(simCombo.PlayerTeam.SharedHpExact, Is.EqualTo(528).Within(0.01));
        Assert.That(simCombo.PlayerTeam.Characters.All(c => c.Asc.GetCurrentValue(AttributeIds.Shield) == 10f), Is.True);

        // United Guard at inflated cost 4 -> 18 shield, 34 heal, +(4-3)*4 = 4 C-Count, allies +(4-3) = +1 progress
        using var simUnited = NewSimulation(["cupid_golden_blessing", "cupid_united_guard"]);
        simUnited.PlayerTeam.ApplySharedDamage(500);
        Mark(simUnited, 0);
        Execute(simUnited);
        simUnited.TransitionTo(ECombatPhase.Player);
        Mark(simUnited, 1);
        Execute(simUnited);
        Assert.That(simUnited.Marble.GetCCount(0), Is.Zero, "回合结束 C 技结算后清空该角色的 C-Count");
        var cSkill = simUnited.Presentation.Drain()
            .OfType<CSkillTriggeredEvent>()
            .SingleOrDefault(evt => evt.CharacterIndex == 0);
        Assert.That(cSkill?.CCount, Is.EqualTo(4));
        Assert.That(Counters(simUnited), Is.EqualTo(new[] { 2, 1, 2, 2 }), "1+1 on God/Angel, 0+1 on others");
    }

    [Test]
    public void Passives_p1_p3_p2_and_p4_wire_and_trigger_properly()
    {
        using var sim = NewSimulation(["cupid_united_guard", "cupid_love_nectar"]);
        sim.Buffs.Apply(sim, Player(), "cupid_passive_p1");
        sim.Buffs.Apply(sim, Player(), "cupid_passive_p2");
        sim.Buffs.Apply(sim, Player(), "cupid_passive_p3");
        sim.Buffs.Apply(sim, Player(), "cupid_passive_p4");

        var c0 = sim.PlayerTeam.Characters[0];
        // P4 aura applied immediately
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(25f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(11f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.CSkillPowerScale), Is.EqualTo(0.3f).Within(0.001f));

        // P3 WaveStart: self +2, Blue ally +1, God ally +1, Angel ally +1
        sim.Buffs.FireWaveStart(sim);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 1, 1, 1 }));

        // P4 onCSkillSettled: heals flat 12 ONCE (not 4x!)
        sim.PlayerTeam.ApplySharedDamage(500);
        sim.Buffs.FireCSkillSettled(sim, 0);
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(512).Within(0.01));

        // P2 onAnyAllyActiveSkillCast: 40 + 2.2*11 = 64.2 dmg + random hand card -1 cost (love_nectar 1->0)
        c0.GainSkillCounter(7);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        var enemyLoss = (500f - sim.EnemyTeam.Enemies[0].Asc.GetCurrentValue(AttributeIds.Health)) +
                        (500f - sim.EnemyTeam.Enemies[1].Asc.GetCurrentValue(AttributeIds.Health));
        Assert.That(enemyLoss, Is.EqualTo((40f + 2.2f * 11f) * 1.3f).Within(0.01f));

        // P1 onAnyAllyCardSettled: play 3-cost united_guard -> heals 12+0.5*11 = 17.5 & CP -1
        var beforeHp = sim.PlayerTeam.SharedHpExact;
        Mark(sim, 0); // united_guard (cost 3)
        Execute(sim);
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.CpThresholdOffset), Is.EqualTo(-3f), "-2 Active + -1 P1");
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.GreaterThan(beforeHp));
    }

    private static CombatSimulation NewSimulation(string[]? cards = null)
    {
        var def = BaseGameContent.Load().Characters["cupid"];
        var identities = new[]
        {
            (EElement.Blue, ERace.God | ERace.Angel),
            (EElement.Blue, ERace.Human),
            (EElement.Red, ERace.God),
            (EElement.Green, ERace.Angel),
        };
        var characters = identities.Select((identity, index) => CharacterBattleInstance.CreateForTests(
            index == 0 ? "cupid" : $"ally{index}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250,
                [AttributeIds.Attack] = 20,
                [AttributeIds.HealPower] = 6,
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
        var enemies = Enumerable.Range(0, 2).Select(index => new EnemyUnit($"e{index}", "slime",
            new Dictionary<string, float> { [AttributeIds.MaxHealth] = 500, [AttributeIds.Attack] = 80 })).ToArray();
        return new CombatSimulation(
            new PlayerTeamState(characters, 1000),
            new EnemyTeamState(enemies),
            new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20261008);
    }

    private static void Cast(CombatSimulation sim)
    {
        sim.PlayerTeam.Characters[0].GainSkillCounter(7);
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
}
