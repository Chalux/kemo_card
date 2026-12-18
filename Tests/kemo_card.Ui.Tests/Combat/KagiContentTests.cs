using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.NormalAttack;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class KagiContentTests
{
    private static CombatTargetRef Player(int i = 0) => new(ECombatSide.Player, i);
    private static CombatTargetRef Enemy(int i = 0) => new(ECombatSide.Enemy, i);

    [Test]
    public void Character_and_four_cards_validate_and_have_standard_budget()
    {
        var registry = BaseGameContent.BuildRegistry(out var report);
        Assert.That(report.HasIssues, Is.False,
            string.Join("\n", report.RemovedValidationErrors.Select(e => $"{e.Category}/{e.DefinitionId}: {e.Message}")));
        var def = BaseGameContent.Load().Characters["Kagi"];
        Assert.That(def.Role, Is.EqualTo(ERole.Attack));
        Assert.That(def.Race, Is.EqualTo(ERace.Animal | ERace.Demon));
        Assert.That(def.Element, Is.EqualTo(EElement.Red));
        Assert.That(def.CSkillId, Is.EqualTo("kagi_c_skill"));
        Assert.That(def.ActiveSkillChain.Single().Cooldown, Is.EqualTo(8));
        Assert.That(def.Cards, Has.Count.EqualTo(4));
        foreach (var id in def.Cards)
        {
            Assert.That(registry.Store.TryGetCard(id, out var card), Is.True);
            Assert.That(card!.Element, Is.EqualTo((int)EElement.Red));
            Assert.That(card.Role, Is.EqualTo(ERole.Attack));
            Assert.That(card.IsExclusive, Is.True);
            Assert.That(card.Rarity, Is.EqualTo(ERarity.Exclusive));
            Assert.That(card.Stats!.Attributes.Sum(p => p.Key == AttributeIds.MaxHealth ? p.Value : 10 * p.Value), Is.EqualTo(40));
        }

        Assert.That(registry.Store.Cards["kagi_lockon_pursuit"].Cost, Is.EqualTo(2));
        Assert.That(registry.Store.Cards["kagi_intimidating_roar"].Cost, Is.EqualTo(3));
        Assert.That(registry.Store.Cards["kagi_ambush_preparation"].Cost, Is.EqualTo(2));
        Assert.That(registry.Store.Cards["kagi_hunters_mark"].Cost, Is.EqualTo(1));

        Assert.That(registry.Store.TryGetBuff("kagi_passive_p1", out var p1), Is.True);
        Assert.That(p1!.Hooks.OnMarbleSettled.Single().EffectId, Is.EqualTo("kagi_p1_laser"));
        Assert.That(p1.Hooks.OnMarbleSettled.Single().Params!["triggerInterval"].ToString(), Is.EqualTo("2"));

        Assert.That(registry.Store.TryGetBuff("kagi_passive_p4", out var p4), Is.True);
        Assert.That(p4!.Modifiers.Single().AttributeId, Is.EqualTo(AttributeIds.LaserWidthBonus));
        Assert.That(p4.Modifiers.Single().Magnitude.Scalar, Is.EqualTo(2f));
        Assert.That(p4.Hooks.OnMarbleLaunched.Single().EffectId, Is.EqualTo("kagi_p4_launch_destr"));

        Assert.That(registry.Store.TryGetBuff("kagi_follow_up_2t", out var followUp), Is.True);
        Assert.That(followUp!.DurationType, Is.EqualTo(EBuffDurationType.Turns));
        Assert.That(followUp.Duration, Is.EqualTo(2));
        Assert.That(followUp.EffectiveTags, Does.Contain(BuiltinBuffTags.TraitFollowUp));
    }

    [Test]
    public void Active_applies_mark_triggers_destruction_and_fires_laser()
    {
        using var sim = Build();
        var caster = sim.PlayerTeam.Characters[0];
        caster.GainSkillCounter(8);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [Enemy(1)])).Success, Is.True);
        Assert.That(caster.SkillCounter, Is.Zero);
        var target = sim.EnemyTeam.Enemies[1];
        Assert.That(target.Buffs.HasTag(BuiltinBuffTags.Marked), Is.True);
        Assert.That(target.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageTakenScale), Is.EqualTo(0.5f));
        Assert.That(target.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(-10f));
        Assert.That(sim.Marble.Count, Is.GreaterThanOrEqualTo(20));

        var laser = LaserEvents(sim).Single();
        Assert.That(laser.Direction, Is.EqualTo(EMarbleLaserDirection.Top));
        Assert.That(laser.Width, Is.EqualTo(EMarbleLaserWidth.Normal));
        Assert.That(laser.Color, Is.EqualTo(MarbleColor.Red));
    }

    [Test]
    public void Passive_p1_fires_red_diagonal_lasers_after_every_two_marble_settlements()
    {
        using var sim = Build();
        sim.Buffs.Apply(sim, Player(), "kagi_passive_p1");
        sim.Presentation.Clear();

        sim.NormalAttacks.SettleMarblePhase(sim);
        Assert.That(LaserEvents(sim), Is.Empty, "第 1 次弹珠结算不触发");

        sim.NormalAttacks.SettleMarblePhase(sim);
        var lasers = LaserEvents(sim);
        Assert.That(lasers.Select(l => l.Direction),
            Is.EqualTo(new[] { EMarbleLaserDirection.TopLeft, EMarbleLaserDirection.TopRight }));
        Assert.That(lasers.All(l => l.Color == MarbleColor.Red && l.Width == EMarbleLaserWidth.Normal), Is.True);

        sim.Presentation.Clear();
        sim.NormalAttacks.SettleMarblePhase(sim);
        Assert.That(LaserEvents(sim), Is.Empty, "第 3 次弹珠结算不触发");

        sim.NormalAttacks.SettleMarblePhase(sim);
        Assert.That(LaserEvents(sim).Length, Is.EqualTo(2), "第 4 次弹珠结算再次触发");
    }

    [Test]
    public void Passive_p4_widens_lasers_by_two_levels_and_grants_destruction_on_each_launch()
    {
        using var sim = Build();
        sim.Buffs.Apply(sim, Player(), "kagi_passive_p4");
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.LaserWidthBonus), Is.EqualTo(2f));

        // 主动技的基础宽度是 Normal(3)，+2 档后为 XLarge(5)。
        sim.Presentation.Clear();
        sim.PlayerTeam.Characters[0].GainSkillCounter(8);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [Enemy(1)])).Success, Is.True);
        Assert.That(LaserEvents(sim).Single().Width, Is.EqualTo(EMarbleLaserWidth.XLarge));

        // 每次发射弹珠触发毁灭 50（直接累加本轮普攻 Count）。
        sim.BeginMarblePhase();
        var countBefore = sim.Marble.Count;
        Assert.That(sim.TryApply(new LaunchMarbleCommand(0f)).Success, Is.True);
        Assert.That(sim.Marble.Count, Is.EqualTo(countBefore + 50d).Within(0.001));
        Assert.That(sim.Marble.Queue.Count, Is.EqualTo(1));
    }

    [Test]
    public void Passive_p1_laser_benefits_from_p4_width_bonus()
    {
        using var sim = Build();
        sim.Buffs.Apply(sim, Player(), "kagi_passive_p1");
        sim.Buffs.Apply(sim, Player(), "kagi_passive_p4");
        sim.Presentation.Clear();

        sim.NormalAttacks.SettleMarblePhase(sim);
        sim.NormalAttacks.SettleMarblePhase(sim);
        var lasers = LaserEvents(sim);
        Assert.That(lasers.Length, Is.EqualTo(2));
        Assert.That(lasers.All(l => l.Width == EMarbleLaserWidth.XLarge), Is.True);
    }

    [Test]
    public void Exclusive_cards_apply_their_new_effects()
    {
        // 锁定追击：2 费，追加 1 颗红弹珠。
        using (var sim = BuildWithHand("kagi_lockon_pursuit"))
        {
            var energyBefore = sim.PlayerTeam.Characters[0].AvailableEnergy;
            var queueBefore = sim.Marble.Queue.Count;
            Assert.That(sim.TryApply(new PlayCardCommand(0, 0, [])).Success, Is.True);
            Assert.That(sim.PlayerTeam.Characters[0].AvailableEnergy, Is.EqualTo(energyBefore - 2));
            Assert.That(sim.Marble.Queue.Count, Is.EqualTo(queueBefore + 1));
            Assert.That(sim.Marble.Queue.Items.Last().Color, Is.EqualTo(MarbleColor.Red));
        }

        // 威慑低吼：3 费，自身获得 2 回合追打。
        using (var sim = BuildWithHand("kagi_intimidating_roar"))
        {
            var attacker = sim.PlayerTeam.Characters[0];
            var energyBefore = attacker.AvailableEnergy;
            Assert.That(sim.TryApply(new PlayCardCommand(0, 0, [])).Success, Is.True);
            Assert.That(attacker.AvailableEnergy, Is.EqualTo(energyBefore - 3));
            Assert.That(FollowUpAttack.ResolvePercent(attacker), Is.EqualTo(100f));
            var followUp = attacker.Buffs.Find("kagi_follow_up_2t");
            Assert.That(followUp, Is.Not.Null);
            Assert.That(followUp!.RemainingTurns, Is.EqualTo(2));
        }

        // 伏击准备：2 费，触发毁灭 30。
        using (var sim = BuildWithHand("kagi_ambush_preparation"))
        {
            var energyBefore = sim.PlayerTeam.Characters[0].AvailableEnergy;
            Assert.That(sim.TryApply(new PlayCardCommand(0, 0, [])).Success, Is.True);
            Assert.That(sim.PlayerTeam.Characters[0].AvailableEnergy, Is.EqualTo(energyBefore - 2));
            Assert.That(sim.Marble.Count, Is.EqualTo(30d).Within(0.001));
        }
    }

    [Test]
    public void Stance_removal_keeps_p2_pierce_and_kill_charge()
    {
        using var sim = Build();
        foreach (var p in BaseGameContent.Load().Characters["Kagi"].Passives)
            sim.Buffs.Apply(sim, Player(), p.BuffId);

        // 施加标记不再改变姿态，也不触发旧 P4 的毁灭/染色。
        sim.Buffs.Apply(sim, Enemy(), "kagi_target_mark");
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f));
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0f));
        Assert.That(sim.Marble.Count, Is.EqualTo(0d));

        // P2 仍保留：命中带标记目标无视 50% 防御，击杀带标记敌人技能进度 +4。
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.NormalAttackIgnoreDefenseVsMarked), Is.EqualTo(0.5f));
        sim.EffectExecutor.ApplyFixedDamage(sim, Player(), [Enemy()], 10000);
        Assert.That(sim.PlayerTeam.Characters[0].SkillCounter, Is.EqualTo(4));
    }

    private static CombatSimulation Build()
    {
        var defs = BaseGameContent.Load();
        var chars = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? "Kagi" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250,
                [AttributeIds.MaxEnergy] = 10,
                [AttributeIds.InitialEnergy] = 10,
                [AttributeIds.Attack] = 20,
            },
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? defs.Characters["Kagi"].ActiveSkillChain : null,
            element: EElement.Red,
            race: i == 0 ? ERace.Animal | ERace.Demon : ERace.Human,
            cSkillId: i == 0 ? "kagi_c_skill" : null)).ToArray();
        var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 1000), new EnemyUnit("e1", "slime", 1000)]),
            new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20261009);
        return sim;
    }

    private static CombatSimulation BuildWithHand(string cardId)
    {
        var defs = BaseGameContent.Load();
        var characters = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? "Kagi" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250,
                [AttributeIds.MaxEnergy] = 10,
                [AttributeIds.InitialEnergy] = 10,
                [AttributeIds.Attack] = 20,
            },
            drawPile: i == 0 ? [new CardRuntimeEntry(cardId, "card-0")] : null,
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? defs.Characters["Kagi"].ActiveSkillChain : null,
            element: EElement.Red,
            race: i == 0 ? ERace.Animal | ERace.Demon : ERace.Human,
            cSkillId: i == 0 ? "kagi_c_skill" : null)).ToArray();
        characters[0].DrawCards(1);
        foreach (var character in characters)
            character.RefillAvailableEnergy();
        return new CombatSimulation(
            new PlayerTeamState(characters, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 1000)]),
            new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20261009);
    }

    private static MarbleLaserFiredEvent[] LaserEvents(CombatSimulation sim) =>
        sim.Presentation.Pending
            .OfType<MarbleFxEvent>()
            .Select(e => e.Event)
            .OfType<MarbleLaserFiredEvent>()
            .ToArray();
}
