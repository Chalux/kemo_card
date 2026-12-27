using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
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
    public void Active_applies_mark_with_na_taken_100_def_zero_and_fires_xxlarge_bottom_laser()
    {
        using var sim = Build();
        var caster = sim.PlayerTeam.Characters[0];
        sim.EnemyTeam.Enemies[1].Asc.SetBaseValue(AttributeIds.Defense, 25f);
        caster.GainSkillCounter(8);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [Enemy(1)])).Success, Is.True);
        Assert.That(caster.SkillCounter, Is.Zero);
        var target = sim.EnemyTeam.Enemies[1];
        Assert.That(target.Buffs.HasTag(BuiltinBuffTags.Marked), Is.True);
        Assert.That(target.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageTakenScale), Is.EqualTo(1.0f).Within(0.001f));
        Assert.That(target.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(0f).Within(0.001f));
        Assert.That(sim.Definitions.Store.Skills["kagi_target_lock"].ActionRefs.Any(a => a.ActionId == "kagi_active_destr"),
            Is.False, "Destruction 20 removed from Kagi active");

        Assert.That(LaserEvents(sim), Is.Empty, "Active laser must wait until all marbles settle");
        var countBeforeLaser = sim.Marble.Count;
        Assert.That(sim.TryApply(new EndTurnCommand()).Success, Is.True);
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Marble));
        Assert.That(LaserEvents(sim), Is.Empty, "Marble phase still in progress");
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        var laser = LaserEvents(sim).Single();
        Assert.That(sim.Marble.Count, Is.GreaterThan(countBeforeLaser), "Laser hits pegs and adds Count before settlement");
        Assert.That(laser.Direction, Is.EqualTo(EMarbleLaserDirection.Bottom));
        Assert.That(laser.Width, Is.EqualTo(EMarbleLaserWidth.XXLarge));
        Assert.That(laser.Color, Is.EqualTo(MarbleColor.Red));
    }

    [Test]
    public void Active_laser_cast_during_marble_phase_fires_after_all_marbles_finish()
    {
        using var sim = Build();
        Assert.That(sim.TryApply(new EndTurnCommand()).Success, Is.True);
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Marble));

        sim.PlayerTeam.Characters[0].GainSkillCounter(8);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [Enemy(0)])).Success, Is.True);
        Assert.That(LaserEvents(sim), Is.Empty, "镭射在弹珠未结束前不得发射");

        MarblePhaseTests.ShootQueuedBalls(sim);
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.CardExecution));
        var laser = LaserEvents(sim).Single();
        Assert.That(laser.Direction, Is.EqualTo(EMarbleLaserDirection.Bottom));
        Assert.That(laser.Color, Is.EqualTo(MarbleColor.Red));
    }

    [Test]
    public void C_skill_keeps_damage_and_buffs_red_animal_demon_allies_attack_by_c_count()
    {
        var chars = new[]
        {
            CharacterBattleInstance.CreateForTests("kagi", new Dictionary<string, float> { [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 20 }, element: EElement.Red, race: ERace.Animal | ERace.Demon, cSkillId: "kagi_c_skill"),
            CharacterBattleInstance.CreateForTests("ally_red", new Dictionary<string, float> { [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 20 }, element: EElement.Red, race: ERace.Human),
            CharacterBattleInstance.CreateForTests("ally_blue_animal", new Dictionary<string, float> { [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 20 }, element: EElement.Blue, race: ERace.Animal),
            CharacterBattleInstance.CreateForTests("ally_green_machine", new Dictionary<string, float> { [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 20 }, element: EElement.Green, race: ERace.Machine),
        };
        using var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 2000)]),
            new CombatRuleEngine([]),
            BaseGameContent.ReadOnlyRegistry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261222);

        sim.Marble.AddCCount(0, 10);
        sim.NormalAttacks.SettleMarblePhase(sim);

        // C-Skill buffs settle before damage: Attack 20 -> 30, so damage = 12% * 30 * 10 = 36
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000 - 36).Within(0.1));
        // Attack buff: +10 to Red/Animal/Demon, +0 to Green/Machine
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(30f).Within(0.01f));
        Assert.That(chars[1].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(30f).Within(0.01f));
        Assert.That(chars[2].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(30f).Within(0.01f));
        Assert.That(chars[3].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f).Within(0.01f));
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f).Within(0.01f));
    }

    [Test]
    public void Passive_p1_fires_red_diagonal_lasers_after_every_two_marble_balls_settle()
    {
        using var sim = Build();
        sim.Buffs.Apply(sim, Player(), "kagi_passive_p1");
        sim.Presentation.Clear();

        // 单纯调用整轮弹珠结算（无单颗弹珠离场）不得误触。
        sim.NormalAttacks.SettleMarblePhase(sim);
        sim.NormalAttacks.SettleMarblePhase(sim);
        Assert.That(LaserEvents(sim), Is.Empty, "整轮结算不触发 P1，必须按单颗弹珠结算计数");

        // 第 1 回合（2 颗球）：第 1 颗结算不触发，第 2 颗结算立即发射红元素斜下双镭射并计入本轮 Count。
        Assert.That(sim.TryApply(new EndTurnCommand()).Success, Is.True);
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Marble));
        Assert.That(sim.Marble.Queue.Count, Is.EqualTo(2));

        LaunchAndSettleOneBall(sim);
        Assert.That(LaserEvents(sim), Is.Empty, "第 1 颗弹珠结算不触发");
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Marble));

        var countBeforeSecondBallSettle = sim.Marble.Count;
        Assert.That(sim.TryApply(new LaunchMarbleCommand(MathF.PI * 0.5f)).Success, Is.True);
        for (var i = 0; i < 1800 && sim.Phase == ECombatPhase.Marble; i++)
            sim.StepMarble();

        var lasers = LaserEvents(sim);
        Assert.That(lasers.Select(l => l.Direction),
            Is.EqualTo(new[] { EMarbleLaserDirection.BottomLeft, EMarbleLaserDirection.BottomRight }));
        Assert.That(lasers.All(l => l.Color == MarbleColor.Red && l.Width == EMarbleLaserWidth.Normal), Is.True);
        var countAfterSecondBall = sim.Marble.Count;
        Assert.That(countAfterSecondBall, Is.GreaterThanOrEqualTo(countBeforeSecondBallSettle),
            "第 2 颗球触发的镭射应在进入普攻结算前完成记分并并入本轮");

        // 推进自动相位完成普攻结算，确认镭射得分进入本轮结算。
        sim.Presentation.Clear();
        sim.AdvanceAutomaticPhases();
        Assert.That(sim.NormalAttacks.LastMarbleSettlement!.TotalCount, Is.EqualTo(MarbleBoard.FloorCount(countAfterSecondBall)));

        // 第 2 回合：第 3 颗结算不触发，第 4 颗结算再次触发（跨回合累计）。
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Player));
        Assert.That(sim.TryApply(new EndTurnCommand()).Success, Is.True);
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Marble));

        LaunchAndSettleOneBall(sim);
        Assert.That(LaserEvents(sim), Is.Empty, "第 3 颗弹珠结算不触发");

        LaunchAndSettleOneBall(sim);
        Assert.That(LaserEvents(sim).Length, Is.EqualTo(2), "第 4 颗弹珠结算再次触发");
    }

    [Test]
    public void Passive_p4_widens_lasers_by_two_levels_and_grants_destruction_on_each_launch()
    {
        using var sim = Build();
        sim.Buffs.Apply(sim, Player(), "kagi_passive_p4");
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.LaserWidthBonus), Is.EqualTo(2f));

        // 主动技的基础宽度已是 XXLarge(6)，+2 档仍钳制为 XXLarge(6)；镭射延迟到弹珠阶段结束。
        sim.Presentation.Clear();
        sim.PlayerTeam.Characters[0].GainSkillCounter(8);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [Enemy(1)])).Success, Is.True);
        Assert.That(sim.TryApply(new EndTurnCommand()).Success, Is.True);
        Assert.That(LaserEvents(sim), Is.Empty);

        // 每次发射弹珠触发毁灭 50（直接累加本轮普攻 Count）。
        var countBefore = sim.Marble.Count;
        Assert.That(sim.TryApply(new LaunchMarbleCommand(0f)).Success, Is.True);
        Assert.That(sim.Marble.Count, Is.EqualTo(countBefore + 50d).Within(0.001));
        Assert.That(sim.Marble.Queue.Count, Is.EqualTo(1));

        // 弹珠阶段结束后延迟镭射发射：+2 档仍钳制为 XXLarge(6)。
        Assert.That(LaserEvents(sim), Is.Empty);
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        Assert.That(LaserEvents(sim).Single().Width, Is.EqualTo(EMarbleLaserWidth.XXLarge));
    }

    [Test]
    public void Passive_p1_laser_benefits_from_p4_width_bonus()
    {
        using var sim = Build();
        sim.Buffs.Apply(sim, Player(), "kagi_passive_p1");
        sim.Buffs.Apply(sim, Player(), "kagi_passive_p4");
        sim.Presentation.Clear();

        Assert.That(sim.TryApply(new EndTurnCommand()).Success, Is.True);
        LaunchAndSettleOneBall(sim);
        Assert.That(LaserEvents(sim), Is.Empty);
        LaunchAndSettleOneBall(sim);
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

        // 血踪烙印：1 费，施加 2 回合猎踪（受到普攻伤害 +25%），不再增加自身攻击。
        using (var sim = BuildWithHand("kagi_hunters_mark"))
        {
            var attacker = sim.PlayerTeam.Characters[0];
            var target = sim.EnemyTeam.Enemies[0];
            var energyBefore = attacker.AvailableEnergy;
            Assert.That(sim.TryApply(new PlayCardCommand(0, 0, [Enemy()])).Success, Is.True);
            Assert.That(attacker.AvailableEnergy, Is.EqualTo(energyBefore - 1));
            var mark = target.Buffs.Find("kagi_hunters_mark_buff");
            Assert.That(mark, Is.Not.Null);
            Assert.That(mark!.RemainingTurns, Is.EqualTo(2));
            Assert.That(target.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageTakenScale), Is.EqualTo(0.25f).Within(0.001f));
            Assert.That(attacker.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f).Within(0.001f));
            Assert.That(attacker.Buffs.Find("kagi_hunters_atk"), Is.Null);
        }

        // 狂牙连噬：3 费，自身获得 3 回合 200% 追打。
        using (var sim = BuildWithHand("kagi_intimidating_roar"))
        {
            var attacker = sim.PlayerTeam.Characters[0];
            var energyBefore = attacker.AvailableEnergy;
            Assert.That(sim.TryApply(new PlayCardCommand(0, 0, [])).Success, Is.True);
            Assert.That(attacker.AvailableEnergy, Is.EqualTo(energyBefore - 3));
            Assert.That(FollowUpAttack.ResolvePercent(attacker), Is.EqualTo(200f));
            var followUp = attacker.Buffs.Find("kagi_follow_up_2t");
            Assert.That(followUp, Is.Not.Null);
            Assert.That(followUp!.RemainingTurns, Is.EqualTo(3));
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
            BaseGameContent.ReadOnlyRegistry,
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
            BaseGameContent.ReadOnlyRegistry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261009);
    }

    private static void LaunchAndSettleOneBall(CombatSimulation sim, float angle = MathF.PI * 0.5f)
    {
        Assert.That(sim.TryApply(new LaunchMarbleCommand(angle)).Success, Is.True);
        for (var i = 0; i < 1800 && sim.Phase == ECombatPhase.Marble && sim.Marble.HasActiveSimulationBodies; i++)
            sim.StepMarble();
        Assert.That(sim.Marble.HasActiveSimulationBodies, Is.False, "单颗弹珠应在步数上限内完成离场结算");
    }

    private static MarbleLaserFiredEvent[] LaserEvents(CombatSimulation sim) =>
        sim.Presentation.Pending
            .OfType<MarbleFxEvent>()
            .Select(e => e.Event)
            .OfType<MarbleLaserFiredEvent>()
            .ToArray();
}
