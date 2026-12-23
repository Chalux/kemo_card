using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Presentation;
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

    private static CombatTargetRef Player(int index = 0) => new(ECombatSide.Player, index);

    #region 额外元素弹珠（ExtraBlueBalls / ExtraRedBalls）

    [Test]
    public void AllAllies_ExtraBlueBalls_counts_once_regardless_of_which_teammate_is_rotating()
    {
        var teamBlue = new BuffDto
        {
            Id = "test.team_blue_ball",
            StackRule = EBuffStackRule.Add,
            DurationType = EBuffDurationType.Turns,
            Duration = 1,
            ApplyScope = EBuffApplyScope.AllAllies,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.ExtraBlueBalls,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 1f },
                },
            ],
        };
        using var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(3, maxHp: 250, attack: 20)
            .WithEnemies(1, maxHp: 1000)
            .WithBuff(teamBlue)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();

        sim.Buffs.Apply(sim, Player(0), teamBlue.Id);
        Assert.That(sim.PlayerTeam.Characters.All(c => c.Asc.GetCurrentValue(AttributeIds.ExtraBlueBalls) == 1f), Is.True,
            "AllAllies 展开到每个队友各 +1");

        for (var turn = 1; turn <= 3; turn++)
        {
            sim.Marble.BeginTurn(turn, 3);
            var baseBalls = sim.Marble.Queue.Count;
            sim.BeginMarblePhase();
            Assert.That(sim.Marble.Queue.Count, Is.EqualTo(baseBalls + 1),
                $"轮值槽位 {(turn - 1) % 3} 时只多出 1 颗蓝弹珠（不重复计数）");
            Assert.That(sim.Marble.Queue.Items.Count(b => b.Color == MarbleColor.Blue), Is.EqualTo(1));
        }
    }

    [Test]
    public void SelfOnly_ExtraBlueBalls_does_not_apply_when_teammate_is_rotating()
    {
        var selfBlue = new BuffDto
        {
            Id = "test.self_blue_ball",
            StackRule = EBuffStackRule.Add,
            DurationType = EBuffDurationType.Turns,
            Duration = 1,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.ExtraBlueBalls,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 1f },
                },
            ],
        };
        using var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(2, maxHp: 250, attack: 20)
            .WithEnemies(1, maxHp: 1000)
            .WithBuff(selfBlue)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();

        sim.Buffs.Apply(sim, Player(0), selfBlue.Id);
        sim.Marble.BeginTurn(2, 2); // 轮值槽位 1
        var baseBalls = sim.Marble.Queue.Count;
        sim.BeginMarblePhase();
        Assert.That(sim.Marble.Queue.Count, Is.EqualTo(baseBalls),
            "仅 Self 生效的额外弹珠只在本人轮值时计入：全队效果应使用 applyScope: AllAllies 或 hookTargets: allies");
    }

    #endregion

    #region onChargePegTriggered 钩子

    [Test]
    public void OnChargePegTriggered_fires_for_any_charge_peg_and_respects_once_and_max_per_turn()
    {
        var shield16 = new EffectDto
        {
            Id = "test.eff_shield16",
            Kind = EEffectKind.GainShield,
            Params = new Dictionary<string, object> { ["amount"] = 16 },
        };
        var shield5 = new EffectDto
        {
            Id = "test.eff_shield5",
            Kind = EEffectKind.GainShield,
            Params = new Dictionary<string, object> { ["amount"] = 5 },
        };
        var maxThreeListener = new BuffDto
        {
            Id = "test.charge_max3",
            DurationType = EBuffDurationType.Permanent,
            Hooks = new BuffEffectHooksDto
            {
                OnChargePegTriggered =
                [
                    new EffectRefDto
                    {
                        EffectId = shield16.Id,
                        Params = new Dictionary<string, object> { ["maxPerTurn"] = 3 },
                    },
                ],
            },
        };
        var onceListener = new BuffDto
        {
            Id = "test.charge_once",
            DurationType = EBuffDurationType.Permanent,
            Hooks = new BuffEffectHooksDto
            {
                OnChargePegTriggered =
                [
                    new EffectRefDto
                    {
                        EffectId = shield5.Id,
                        Params = new Dictionary<string, object> { ["oncePerTurn"] = true },
                    },
                ],
            },
        };

        using var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(1, maxHp: 250, attack: 20)
            .WithEnemies(1, maxHp: 1000)
            .WithBuff(maxThreeListener)
            .WithBuff(onceListener)
            .WithEffect(shield16)
            .WithEffect(shield5)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
        var character = sim.PlayerTeam.Characters[0];
        sim.Buffs.Apply(sim, Player(0), maxThreeListener.Id);
        sim.Buffs.Apply(sim, Player(0), onceListener.Id);

        sim.Marble.ResetBoard(
        [
            new MarblePegDefinition(
                "p_charge", new MarbleVec(200f, 300f), 12f, 1,
                effect: new MarblePegEffect("peg.charge", Kind: EMarblePegEffectKind.Charge)),
        ]);

        // 无 CombatEffectId 的充能撞钉同样触发监听；5 次实际触发：maxPerTurn 3 + oncePerTurn 1
        for (var i = 0; i < 5; i++)
            Assert.That(sim.Marble.TryTriggerChargePeg("p_charge"), Is.True);
        Assert.That(character.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(3 * 16 + 5).Within(0.01f));

        // 新回合清空每回合门闩后重新计数
        sim.Buffs.FireTurnStart(sim);
        for (var i = 0; i < 5; i++)
            Assert.That(sim.Marble.TryTriggerChargePeg("p_charge"), Is.True);
        Assert.That(character.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(2 * (3 * 16 + 5)).Within(0.01f));
    }

    #endregion

    #region 延迟镭射刷新

    [Test]
    public void Deferred_lasers_enqueued_by_hook_during_flush_are_also_fired()
    {
        var deferredLaser = new EffectDto
        {
            Id = "test.deferred_laser",
            Kind = EEffectKind.FireLaser,
            Params = new Dictionary<string, object>
            {
                ["direction"] = "Top",
                ["width"] = "Normal",
                ["color"] = "None",
                ["deferUntilMarblePhaseEnd"] = true,
            },
        };
        var chainLaserHook = new BuffDto
        {
            Id = "test.chain_laser_hook",
            DurationType = EBuffDurationType.Permanent,
            Hooks = new BuffEffectHooksDto
            {
                OnMarbleChainTriggered = [new EffectRefDto { EffectId = deferredLaser.Id }],
            },
        };
        using var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(1, maxHp: 250, attack: 20)
            .WithEnemies(1, maxHp: 1000)
            .WithBuff(chainLaserHook)
            .WithEffect(deferredLaser)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
        sim.Buffs.Apply(sim, Player(0), chainLaserHook.Id);

        var centerX = sim.Marble.Config.Width * 0.5f;
        sim.Marble.ResetBoard(
        [
            new MarblePegDefinition("chain", new MarbleVec(centerX, 200f), 12f, 1,
                effect: new MarblePegEffect("peg.chain", Kind: EMarblePegEffectKind.Chain,
                    ChainSpec: new MarbleChainSpec(1, 1, EMarbleChainTargetFilter.Random))),
            new MarblePegDefinition("target", new MarbleVec(centerX, 300f), 12f, 1),
        ]);

        // 玩家阶段登记第一条延迟镭射；提前结束弹珠阶段时统一发射。
        sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = deferredLaser.Id }, sim, Player(0), [Player(0)]);
        sim.Marble.BeginTurn(1, 1);
        sim.BeginMarblePhase();
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);

        var laserEvents = sim.Presentation.Pending
            .OfType<MarbleFxEvent>()
            .Select(e => e.Event)
            .OfType<MarbleLaserFiredEvent>()
            .ToArray();
        Assert.That(laserEvents, Has.Length.EqualTo(2),
            "第一条镭射命中连锁钉触发钩子再次登记延迟镭射，应在同一次刷新中继续发射");
    }

    #endregion
}