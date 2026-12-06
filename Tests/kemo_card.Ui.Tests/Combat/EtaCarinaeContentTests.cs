using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Orbs;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class EtaCarinaeContentTests
{
    private static CombatTargetRef Player(int index = 0) => new(ECombatSide.Player, index);

    [Test]
    public void Character_and_four_exclusive_cards_pass_validation()
    {
        var registry = BaseGameContent.BuildRegistry(out var report);
        Assert.That(report.HasIssues, Is.False, string.Join("\n", report.RemovedValidationErrors.Select(e => $"{e.Category}/{e.DefinitionId}: {e.Message}")));
        Assert.That(CombatContentValidator.TryValidateHealTargeting(registry, out var error), Is.True, error);

        var character = BaseGameContent.Load().Characters["eta_carinae"];
        Assert.That(character.Element, Is.EqualTo(EElement.Green));
        Assert.That(character.Role, Is.EqualTo(ERole.Attack));
        Assert.That(character.Race, Is.EqualTo(ERace.Astronomy | ERace.Calamity));
        Assert.That(character.CSkillId, Is.EqualTo("eta_carinae_c_skill"));
        Assert.That(character.ActiveSkillChain.Single().Cooldown, Is.EqualTo(6));
        Assert.That(character.Cards, Is.EquivalentTo(new[]
        {
            "eta_carinae_carina_nova",
            "eta_carinae_cataclysm_ring",
            "eta_carinae_bipolar_jet",
            "eta_carinae_nebula_afterglow",
        }));
        foreach (var id in character.Cards)
        {
            Assert.That(registry.Store.TryGetCard(id, out var card), Is.True);
            Assert.That(card!.Role, Is.EqualTo(ERole.Attack));
            Assert.That(card.Element, Is.EqualTo((int)EElement.Green));
            Assert.That(card.IsExclusive, Is.True);
            Assert.That(card.Rarity, Is.EqualTo(ERarity.Exclusive));
        }
    }

    [Test]
    public void C_skill_deals_aoe_green_damage_and_applies_erosion_stacks()
    {
        using var sim = Build();
        sim.BeginMarblePhase();
        sim.Marble.AddCCount(16);
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        sim.AdvancePhase();

        // 7% * 20 * 16 = 22.4 - 0 enemy def = 22.4
        Assert.That(Hp(sim), Is.EqualTo(10000f - 22.4f).Within(0.01f));
        var erosion = sim.EnemyTeam.Enemies[0].Buffs.Find("eta_calamity_erosion");
        Assert.That(erosion, Is.Not.Null);
        Assert.That(erosion!.Stacks, Is.EqualTo(2), "floor(16 / 8) = 2");
    }

    [Test]
    public void Active_applies_supernova_omen_and_converts_two_burning_pegs()
    {
        using var sim = Build();
        Cast(sim);

        var c0 = sim.PlayerTeam.Characters[0];
        Assert.That(c0.Buffs.Find("eta_supernova_omen"), Is.Not.Null);
        Assert.That(sim.Marble.Pegs.Count(p => p.AttachedEffect?.Kind == EMarblePegEffectKind.Burning && p.AttachedEffect.RemainingTurns == 3), Is.EqualTo(2));

        sim.Orbs.Grant(sim, BuiltinOrbTypes.Red, 0, 1);
        Assert.That(sim.Orbs.Queue.Count, Is.GreaterThanOrEqualTo(2));
        Assert.That(sim.Orbs.Queue.Orbs.Count(o => o.OrbTypeId == BuiltinOrbTypes.Green), Is.GreaterThanOrEqualTo(1));
    }

    [Test]
    public void Four_cards_build_and_detonate_erosion_without_consuming_stacks()
    {
        using var sim = Build([
            "eta_carinae_carina_nova",
            "eta_carinae_cataclysm_ring",
            "eta_carinae_bipolar_jet",
            "eta_carinae_nebula_afterglow",
        ]);
        sim.PlayerTeam.ApplySharedDamage(200f);
        Mark(sim, 0);
        Mark(sim, 1);
        Mark(sim, 2);
        Mark(sim, 3);
        Execute(sim);

        Assert.That(Shield(sim), Is.EqualTo(20f));
        Assert.That(Counters(sim)[0], Is.EqualTo(1));
        Assert.That(sim.Marble.Pegs.Count(p => p.AttachedEffect?.Kind == EMarblePegEffectKind.Burning), Is.EqualTo(2));
        Assert.That(sim.EnemyTeam.Enemies[0].Buffs.Find("eta_calamity_erosion")?.Stacks, Is.EqualTo(2));
        Assert.That(Hp(sim), Is.EqualTo(10000f - 36f).Within(0.01f));
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(820.0).Within(0.01));
    }

    [Test]
    public void Passives_p1_p3_p2_and_p4_apply_faction_aura_shield_break_and_erosion()
    {
        using var sim = Build();
        ApplyPassive(sim, 1);
        ApplyPassive(sim, 2);
        ApplyPassive(sim, 3);
        ApplyPassive(sim, 4);

        var c0 = sim.PlayerTeam.Characters[0];
        var ally1 = sim.PlayerTeam.Characters[1];
        var ally2 = sim.PlayerTeam.Characters[2];
        var ally3 = sim.PlayerTeam.Characters[3];

        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.OrbDamageScale), Is.EqualTo(0.4f).Within(0.001f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(26f));
        Assert.That(ally1.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(46f));
        Assert.That(ally2.Asc.GetCurrentValue(AttributeIds.OrbDamageScale), Is.EqualTo(0.4f).Within(0.001f));
        Assert.That(ally3.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(16f), "Out-of-faction ally Atk -4");
        Assert.That(ally3.Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(7f), "Out-of-faction ally HealPower -3");

        sim.Buffs.FireWaveStart(sim);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 1, 1, 2, 0 }));

        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.AutoOrbPowerScale), Is.EqualTo(0.45f).Within(0.001f));
        sim.Orbs.Grant(sim, BuiltinOrbTypes.Green, 0, 7);
        Assert.That(Shield(sim), Is.EqualTo(20f));
        Assert.That(sim.EnemyTeam.Enemies[0].Buffs.Find("eta_calamity_erosion")?.Stacks, Is.EqualTo(1));

        DamagePipeline.Settle(sim, new(ECombatSide.Enemy, 0), Player(), 20);
        Assert.That(Shield(sim), Is.Zero);
        Assert.That(sim.Orbs.Queue.Orbs.Select(o => o.OrbTypeId), Is.EqualTo(new[] { "green", "green" }));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.OrbDamageScale), Is.EqualTo(0.75f).Within(0.001f));
    }

    private static CombatSimulation Build(string[]? cards = null, GameDefinitionRegistry? registry = null)
    {
        var def = BaseGameContent.Load().Characters["eta_carinae"];
        var identities = new[]
        {
            (EElement.Green, ERace.Astronomy | ERace.Calamity),
            (EElement.Green, ERace.Human),
            (EElement.Blue, ERace.Astronomy | ERace.Calamity),
            (EElement.Red, ERace.Animal),
        };
        var characters = identities.Select((identity, index) => CharacterBattleInstance.CreateForTests(
            index == 0 ? "eta_carinae" : $"ally{index}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250,
                [AttributeIds.MaxEnergy] = 10,
                [AttributeIds.InitialEnergy] = 10,
                [AttributeIds.Attack] = index == 1 ? 40 : 20,
                [AttributeIds.HealPower] = 10,
                [AttributeIds.NormalAttackDamageDealtScale] = -1,
            },
            drawPile: index == 0 ? cards?.Reverse().Select((id, i) => new CardRuntimeEntry(id, $"c{i}")) : null,
            skillCounterCap: 20,
            activeSkillChain: index == 0 ? def.ActiveSkillChain : null,
            element: identity.Item1,
            race: identity.Item2,
            cSkillId: index == 0 ? def.CSkillId : "")).ToArray();
        characters[0].DrawCards(cards?.Length ?? 0);
        foreach (var character in characters)
            character.RefillAvailableEnergy();
        return new(
            new PlayerTeamState(characters, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: 10000)]),
            new CombatRuleEngine([]),
            registry ?? BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20261008);
    }

    private static void ApplyPassive(CombatSimulation sim, int number) => sim.Buffs.Apply(sim, Player(), $"eta_carinae_passive_p{number}");
    private static float Shield(CombatSimulation sim) => sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Shield);
    private static float Hp(CombatSimulation sim) => sim.EnemyTeam.Enemies[0].Asc.GetCurrentValue(AttributeIds.Health);
    private static int[] Counters(CombatSimulation sim) => sim.PlayerTeam.Characters.Select(character => character.SkillCounter).ToArray();
    private static void Cast(CombatSimulation sim) { sim.PlayerTeam.Characters[0].GainSkillCounter(6); var r = sim.TryApply(new CastActiveSkillCommand(0, [])); Assert.That(r.Success, Is.True, r.Error); }
    private static void Mark(CombatSimulation sim, int slot) { var r = sim.TryApply(new PlayCardCommand(0, slot, [])); Assert.That(r.Success, Is.True, r.Error); }
    private static void Execute(CombatSimulation sim) { sim.TransitionTo(ECombatPhase.CardExecution); sim.AdvancePhase(); }
}
