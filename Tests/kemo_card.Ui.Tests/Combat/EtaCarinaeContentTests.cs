using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Effects;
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
    public void Definition_is_enabled_and_cards_are_pure_attack_with_expected_costs_and_stats()
    {
        var store = BaseGameContent.Load();
        var ch = store.Characters["eta_carinae"];
        Assert.That(ch.Disabled, Is.False);
        Assert.That(ch.Element, Is.EqualTo(EElement.Green));
        Assert.That(ch.Role, Is.EqualTo(ERole.Attack));

        var nova = store.Cards["eta_carinae_carina_nova"];
        Assert.That((nova.Cost, nova.CardType, nova.TargetSide, nova.TargetScope),
            Is.EqualTo((1, ECardType.Support, ETargetSide.Self, ETargetScope.Self)));

        var jet = store.Cards["eta_carinae_bipolar_jet"];
        Assert.That((jet.Cost, jet.CardType, jet.TargetSide, jet.TargetScope),
            Is.EqualTo((2, ECardType.Support, ETargetSide.Self, ETargetScope.Self)));

        var ring = store.Cards["eta_carinae_cataclysm_ring"];
        Assert.That((ring.Cost, ring.CardType, ring.TargetSide, ring.TargetScope),
            Is.EqualTo((4, ECardType.Weak, ETargetSide.Enemy, ETargetScope.Single)));

        var glow = store.Cards["eta_carinae_nebula_afterglow"];
        Assert.That((glow.Cost, glow.CardType, glow.TargetSide, glow.TargetScope),
            Is.EqualTo((2, ECardType.Support, ETargetSide.Ally, ETargetScope.Team)));

        var totalHp = ch.Cards.Sum(id => store.Cards[id].Stats?.Attributes.GetValueOrDefault("MaxHealth") ?? 0f);
        var totalAtk = ch.Cards.Sum(id => store.Cards[id].Stats?.Attributes.GetValueOrDefault("Attack") ?? 0f);
        var totalOther = ch.Cards.Sum(id => (store.Cards[id].Stats?.Attributes.GetValueOrDefault("Defense") ?? 0f) +
                                            (store.Cards[id].Stats?.Attributes.GetValueOrDefault("HealPower") ?? 0f));
        Assert.That(totalHp, Is.EqualTo(90f));
        Assert.That(totalAtk, Is.EqualTo(7f));
        Assert.That(totalOther, Is.Zero);
    }

    [Test]
    public void Active_applies_2t_omen_max_2_copies_per_turn_and_12_erosion_to_all_enemies()
    {
        using var sim = Build(enemyCount: 2);
        Cast(sim);

        var omen = sim.PlayerTeam.Characters[0].Buffs.Find("eta_supernova_omen");
        Assert.That(omen, Is.Not.Null);
        Assert.That(omen!.RemainingTurns, Is.EqualTo(2));

        foreach (var enemy in sim.EnemyTeam.Enemies)
            Assert.That(enemy.Buffs.Find("eta_calamity_erosion")?.Stacks, Is.EqualTo(12));

        // 获球复制上限为每回合 2 次：授予 3 颗红球只额外复制 2 颗绿球（合计 5 颗）
        sim.Orbs.Grant(sim, BuiltinOrbTypes.Red, 0, 1);
        sim.Orbs.Grant(sim, BuiltinOrbTypes.Red, 0, 1);
        sim.Orbs.Grant(sim, BuiltinOrbTypes.Red, 0, 1);
        Assert.That(sim.Orbs.Queue.Orbs.Count(o => o.OrbTypeId == BuiltinOrbTypes.Green), Is.EqualTo(2));
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(5));
    }

    [Test]
    public void C_skill_deals_8pct_aoe_green_damage_and_grants_1_or_2_green_orbs()
    {
        using (var simLow = Build(enemyCount: 2))
        {
            simLow.BeginMarblePhase();
            simLow.Marble.AddCCount(10);
            Assert.That(simLow.TryApply(new EndMarbleCommand()).Success, Is.True);
            simLow.AdvancePhase();

            // 8% * 20 * 10 = 16
            Assert.That(simLow.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(10000 - 16).Within(0.01));
            Assert.That(simLow.EnemyTeam.Enemies[1].CurrentHpExact, Is.EqualTo(10000 - 16).Within(0.01));
            Assert.That(simLow.Orbs.Queue.Orbs.Count(o => o.OrbTypeId == BuiltinOrbTypes.Green), Is.EqualTo(1));
        }

        using (var simHigh = Build(enemyCount: 2))
        {
            simHigh.BeginMarblePhase();
            simHigh.Marble.AddCCount(15);
            Assert.That(simHigh.TryApply(new EndMarbleCommand()).Success, Is.True);
            simHigh.AdvancePhase();

            // 8% * 20 * 15 = 24
            Assert.That(simHigh.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(10000 - 24).Within(0.01));
            Assert.That(simHigh.Orbs.Queue.Orbs.Count(o => o.OrbTypeId == BuiltinOrbTypes.Green), Is.EqualTo(2));
        }
    }

    [Test]
    public void Carina_nova_grants_2_orbs_when_queue_at_most_4_and_1_when_5()
    {
        using (var sim4 = Build(["eta_carinae_carina_nova"]))
        {
            sim4.Orbs.Grant(sim4, BuiltinOrbTypes.Blue, 0, 4);
            Mark(sim4, 0);
            Assert.That(sim4.Orbs.Queue.Orbs.Count(o => o.OrbTypeId == BuiltinOrbTypes.Green), Is.EqualTo(2));
        }

        using (var sim5 = Build(["eta_carinae_carina_nova"]))
        {
            sim5.Orbs.Grant(sim5, BuiltinOrbTypes.Blue, 0, 5);
            Mark(sim5, 0);
            Assert.That(sim5.Orbs.Queue.Orbs.Count(o => o.OrbTypeId == BuiltinOrbTypes.Green), Is.EqualTo(1));
        }
    }

    [Test]
    public void Bipolar_jet_cataclysm_ring_and_nebula_afterglow_work_as_designed()
    {
        using var sim = Build([
            "eta_carinae_bipolar_jet",
            "eta_carinae_cataclysm_ring",
            "eta_carinae_cataclysm_ring",
            "eta_carinae_nebula_afterglow",
        ], enemyCount: 2);

        // 先对无侵蚀敌人打大爆发：不新建 Buff
        Mark(sim, 1, [new CombatTargetRef(ECombatSide.Enemy, 0)]);
        Assert.That(sim.EnemyTeam.Enemies[0].Buffs.Find("eta_calamity_erosion"), Is.Null);

        // 双极喷流：1 绿球 + 敌全体 2 层侵蚀
        Mark(sim, 0);
        Assert.That(sim.Orbs.Queue.Orbs.Count(o => o.OrbTypeId == BuiltinOrbTypes.Green), Is.EqualTo(1));
        Assert.That(sim.EnemyTeam.Enemies[0].Buffs.Find("eta_calamity_erosion")?.Stacks, Is.EqualTo(2));
        Assert.That(sim.EnemyTeam.Enemies[1].Buffs.Find("eta_calamity_erosion")?.Stacks, Is.EqualTo(2));

        // 模拟主动技叠到 12 层后，打出实际 4 费大爆发卡验证 +50% -> 18 层
        for (var i = 0; i < 10; i++)
            sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Enemy, 0), "eta_calamity_erosion");
        Assert.That(sim.EnemyTeam.Enemies[0].Buffs.Find("eta_calamity_erosion")?.Stacks, Is.EqualTo(12));
        sim.PlayerTeam.Characters[0].GainAvailableEnergy(4);
        Mark(sim, 2, [new CombatTargetRef(ECombatSide.Enemy, 0)]);
        Assert.That(sim.EnemyTeam.Enemies[0].Buffs.Find("eta_calamity_erosion")?.Stacks, Is.EqualTo(18));

        // 不容他者的星辉：同阵营 +12 攻（2 回合），非同阵营 -6 攻（2 回合）
        Mark(sim, 3);
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(32f));
        Assert.That(sim.PlayerTeam.Characters[1].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(52f));
        Assert.That(sim.PlayerTeam.Characters[2].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(32f));
        Assert.That(sim.PlayerTeam.Characters[3].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(14f));
    }

    [Test]
    public void Passives_p1_p3_p2_and_p4_apply_pure_attack_starburst_and_aura_effects()
    {
        using var sim = Build();
        ApplyPassive(sim, 1);
        ApplyPassive(sim, 2);
        ApplyPassive(sim, 3);
        ApplyPassive(sim, 4);

        var c0 = sim.PlayerTeam.Characters[0];
        var ally1 = sim.PlayerTeam.Characters[1]; // Green Human
        var ally2 = sim.PlayerTeam.Characters[2]; // Blue Astronomy|Calamity
        var ally3 = sim.PlayerTeam.Characters[3]; // Red Animal

        // p1: AutoOrbPowerScale +0.5; p2: in-faction +12 Atk +0.5 OrbDamageScale; p4: self +0.5 OrbDamageScale
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.AutoOrbPowerScale), Is.EqualTo(0.5f).Within(0.001f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.OrbDamageScale), Is.EqualTo(1.0f).Within(0.001f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(32f));
        Assert.That(ally1.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(52f));
        Assert.That(ally2.Asc.GetCurrentValue(AttributeIds.OrbDamageScale), Is.EqualTo(0.5f).Within(0.001f));

        // p2 out-of-faction: -6 Atk, -6 Def, no HealPower loss, no TurnStart progress drain
        Assert.That(ally3.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(14f));
        Assert.That(ally3.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(-6f));
        Assert.That(ally3.Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(10f));

        // p3 wave start: self +2, ally1 (Green) +1, ally2 (Astro+Calamity) +2, ally3 +0
        sim.Buffs.FireWaveStart(sim);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 1, 2, 0 }));

        // 星爆（满 7 绿球自动触发）：p1 每激活 1 个绿球施加 1 层侵蚀（共 7 层），p4 获得 2 颗绿充能球，不再产盾
        sim.Orbs.Grant(sim, BuiltinOrbTypes.Green, 0, 7);
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Shield), Is.Zero);
        Assert.That(sim.EnemyTeam.Enemies[0].Buffs.Find("eta_calamity_erosion")?.Stacks, Is.EqualTo(7));
        Assert.That(sim.Orbs.Queue.Orbs.Select(o => o.OrbTypeId), Is.EqualTo(new[] { "green", "green" }));
    }

    [Test]
    public void Passive_p1_counts_green_orbs_per_batch_and_includes_ally_produced_orbs()
    {
        using var sim = Build(enemyCount: 1);
        ApplyPassive(sim, 1);

        // 混合批次：3 颗绿球（队友产）+ 1 颗红球 -> 仅绿球计入，施加 3 层灾厄侵蚀
        sim.Orbs.Grant(sim, BuiltinOrbTypes.Green, 1, 3);
        sim.Orbs.Grant(sim, BuiltinOrbTypes.Red, 1, 1);
        Assert.That(sim.Orbs.TriggerManual(sim).Triggered, Is.True);
        Assert.That(sim.EnemyTeam.Enemies[0].Buffs.Find("eta_calamity_erosion")?.Stacks, Is.EqualTo(3));
    }

    private static CombatSimulation Build(string[]? cards = null, int enemyCount = 1)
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
                [AttributeIds.Defense] = 0,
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
        var enemies = Enumerable.Range(0, enemyCount)
            .Select(i => new EnemyUnit($"e{i}", "slime", maxHp: 10000))
            .ToArray();
        return new(
            new PlayerTeamState(characters, 1000),
            new EnemyTeamState(enemies),
            new CombatRuleEngine([]),
            BaseGameContent.ReadOnlyRegistry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261008);
    }

    private static void ApplyPassive(CombatSimulation sim, int number) => sim.Buffs.Apply(sim, Player(), $"eta_carinae_passive_p{number}");
    private static int[] Counters(CombatSimulation sim) => sim.PlayerTeam.Characters.Select(character => character.SkillCounter).ToArray();
    private static void Cast(CombatSimulation sim) { sim.PlayerTeam.Characters[0].GainSkillCounter(6); var r = sim.TryApply(new CastActiveSkillCommand(0, [])); Assert.That(r.Success, Is.True, r.Error); }
    private static void Mark(CombatSimulation sim, int slot, CombatTargetRef[]? targets = null)
    {
        var r = sim.TryApply(new PlayCardCommand(0, slot, targets ?? []));
        Assert.That(r.Success, Is.True, r.Error);
    }
}
