using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class MarblePhaseTests
{
    /// <summary>
    /// 供卡牌 / 普攻数值单测使用的受控弹珠结算助手：
    /// 若调用方传入非零瞄准角（约定 <c>1.35f</c> 代表“精确计 1 分”），先把盘面校准为单枚 1 分测试钉，
    /// 避免开战随机抽钉导致非弹珠测试的预期伤害漂移；零角直接向右发射避开测试钉（计 0 分）。
    /// </summary>
    internal static void ShootQueuedBalls(CombatSimulation sim, float firstAngle = 0f, float bonusAngle = 0f)
    {
        if (firstAngle != 0f || bonusAngle != 0f)
        {
            var config = sim.Marble.Config;
            // 沿 1.35 弧度出射轨迹在 t=0.25s 处放置单枚 1 分测试钉；水平 0 弧度发射沿右墙坠落不碰该钉。
            var dir = MarbleVec.FromAngle(1.35f);
            const float t = 0.25f;
            var hitPoint = new MarbleVec(
                config.LaunchOrigin.X + dir.X * config.LaunchSpeed * t,
                config.LaunchOrigin.Y + dir.Y * config.LaunchSpeed * t + 0.5f * config.Gravity * t * t);
            sim.Marble.ResetBoard([new MarblePegDefinition("test-single-peg", hitPoint, config.PegRadius, 1, color: MarbleColor.Red)]);
        }

        var angle = firstAngle;
        var hasBonusBall = sim.Marble.Queue.Count > 2;
        for (var step = 0; step < 3600 && sim.Phase == ECombatPhase.Marble; step++)
        {
            if (sim.Marble.CanLaunch)
            {
                Assert.That(sim.TryApply(new LaunchMarbleCommand(angle)).Success, Is.True);
                angle = hasBonusBall && sim.Marble.Queue.Count == 1 ? bonusAngle : 0f;
            }
            sim.StepMarble();
        }
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.CardExecution), "最后一颗球离盘后才锁定结算");
    }

    [Test]
    public void Ending_cards_waits_for_input_and_only_fires_after_all_balls_retire()
    {
        using var sim = CombatSimulationTestBuilder.PlayerPhaseWithHand();
        var hp = sim.EnemyTeam.Enemies[0].CurrentHp;
        var turn = sim.TurnNumber;
        sim.TryApply(new EndTurnCommand());
        sim.AdvanceAutomaticPhases();
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Marble));
        Assert.That(sim.Marble.Queue.Count, Is.EqualTo(2));
        Assert.That(sim.Marble.Pegs, Has.Count.EqualTo(MarbleBoardLayout.DefaultPegCount));
        Assert.That(sim.NormalAttacks.ExecutionCount, Is.Zero);
        Assert.That(sim.TryApply(new EndTurnCommand()).Success, Is.False);
        Assert.That(sim.TryApply(new LaunchMarbleCommand(float.NaN)).Success, Is.False);
        Assert.That(sim.TryApply(new PlayCardCommand(0, 0, [])).Success, Is.False);

        // 瞄准开战随机抽取出的前排偏侧撞钉（带重力补偿），斜向命中后自然偏折离盘，验证真实盘面计分与队列推进。
        var config = sim.Marble.Config;
        var origin = config.LaunchOrigin;
        var targetPeg = sim.Marble.Pegs
            .Where(p => p.Color != MarbleColor.Pink && MathF.Abs(p.Position.X - origin.X) > 20f)
            .OrderBy(p => p.Position.Y)
            .ThenBy(p => MathF.Abs(p.Position.X - origin.X))
            .First();
        var dx = targetPeg.Position.X - origin.X;
        var dy = targetPeg.Position.Y - origin.Y;
        var approxT = MathF.Sqrt(dx * dx + dy * dy) / config.LaunchSpeed;
        var aimAngle = MathF.Atan2(dy - 0.5f * config.Gravity * approxT * approxT, dx);
        Assert.That(sim.TryApply(new LaunchMarbleCommand(aimAngle)).Success, Is.True);
        Assert.That(sim.TryApply(new LaunchMarbleCommand(0)).Success, Is.False);
        for (var step = 0; step < 1800 && sim.Marble.ActiveBalls.Count > 0; step++)
            sim.StepMarble();

        var firstBallCount = sim.Marble.Count;
        Assert.That(firstBallCount, Is.GreaterThanOrEqualTo(targetPeg.Points));
        Assert.That(sim.Marble.CanLaunch, Is.True);
        Assert.That(sim.Marble.Queue.Count, Is.EqualTo(1));
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHp, Is.EqualTo(hp));
        Assert.That(sim.TurnNumber, Is.EqualTo(turn));
        ShootQueuedBalls(sim);
        sim.AdvanceAutomaticPhases();
        Assert.That(sim.NormalAttacks.LastMarbleSettlement?.TotalCount, Is.GreaterThanOrEqualTo(firstBallCount));
        Assert.That(sim.TurnNumber, Is.EqualTo(turn + 1));
    }

    [Test]
    public void Early_end_is_available_before_first_launch_and_recall_is_idempotent()
    {
        using var sim = CombatSimulationTestBuilder.PlayerPhaseWithHand();
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.NormalAttackCount, 2);
        Assert.That(sim.TryApply(new EndTurnCommand()).Success, Is.True);
        Assert.That(sim.Marble.Queue.Count, Is.EqualTo(4));
        Assert.That(sim.Marble.HasLaunched, Is.False, "尚未发射弹珠");

        // 提前结束不再受清场 / 时长门槛限制；首次发射前的提示只在界面层。
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.False);
        Assert.That(sim.Marble.ActiveBalls, Is.Empty);
        Assert.That(sim.Marble.Queue.Count, Is.Zero);
    }
}