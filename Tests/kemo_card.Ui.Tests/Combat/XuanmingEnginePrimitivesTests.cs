using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Run.Ui.CombatUi;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class XuanmingEnginePrimitivesTests
{
    private static CombatSimulation BuildSim(out CharacterBattleInstance[] chars, int maxHp = 300)
    {
        chars =
        [
            CharacterBattleInstance.CreateForTests(
                "tester",
                new Dictionary<string, float>
                {
                    [AttributeIds.MaxHealth] = maxHp,
                    [AttributeIds.Attack] = 20,
                    [AttributeIds.MaxEnergy] = 10,
                    [AttributeIds.InitialEnergy] = 10,
                },
                skillCounterCap: 20,
                element: EElement.Blue,
                race: ERace.Undead | ERace.Fish),
        ];

        var sim = CombatSimulationTestBuilder.Create()
            .WithBaseGameContent()
            .WithCharacters(chars)
            .WithSharedMaxHp(maxHp)
            .WithEnemies(1, maxHp: 2000)
            .WithInitialPhase(ECombatPhase.Player)
            .WithSeed(20261224)
            .Build();
        sim.BeginNextTurn(incrementTurnsIntoWave: true);
        return sim;
    }

    [Test]
    public void DevourLife_floors_max_hp_percent_bypasses_shield_and_allows_defeat()
    {
        using var sim = BuildSim(out var chars, maxHp: 301);
        chars[0].Asc.SetBaseValue(AttributeIds.Shield, 999f);

        sim.Definitions.Store.EffectsMutable["test.devour50"] = new EffectDto
        {
            Id = "test.devour50",
            Kind = EEffectKind.DevourLife,
            Params = new Dictionary<string, object> { ["percent"] = 50 },
        };
        try
        {
            var src = new CombatTargetRef(ECombatSide.Player, 0);
            // floor(301 * 50%) = 150 -> 301 - 150 = 151（无视护盾）
            sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = "test.devour50" }, sim, src, [src]);
            Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(151f).Within(0.01f));
            Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(999f));
            Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Player));

            // 再次消耗 150 -> 剩 1 血
            sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = "test.devour50" }, sim, src, [src]);
            Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(1f).Within(0.01f));
            Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Player));

            // 第三次直接归零并判负
            sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = "test.devour50" }, sim, src, [src]);
            Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(0f).Within(0.01f));
            Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Defeat));
        }
        finally
        {
            sim.Definitions.Store.EffectsMutable.Remove("test.devour50");
        }
    }

    [Test]
    public void TeamHpRatioAtMost_updates_dormancy_live_on_damage_and_heal()
    {
        using var sim = BuildSim(out var chars, maxHp: 200);
        sim.Definitions.Store.BuffsMutable["test.low_hp_atk"] = new BuffDto
        {
            Id = "test.low_hp_atk",
            StackRule = EBuffStackRule.Replace,
            DurationType = EBuffDurationType.Permanent,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.Attack,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 10f },
                },
            ],
            Conditions =
            [
                new ConditionRefDto { Kind = "TeamHpRatioAtMost", Params = new() { ["ratio"] = 0.5 } },
            ],
        };
        try
        {
            sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), "test.low_hp_atk");
            Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f));

            sim.PlayerTeam.ApplySharedDamage(100f); // 100 / 200 = 50%
            Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(30f));

            sim.PlayerTeam.HealShared(1f); // 101 / 200 > 50%
            Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f));
        }
        finally
        {
            sim.Definitions.Store.BuffsMutable.Remove("test.low_hp_atk");
        }
    }

    [Test]
    public void Single_ball_void_bound_bounces_off_void_floor_and_expires_without_global_void()
    {
        var config = MarblePhysicsConfig.Default;
        var board = new MarbleBoard(config, []);
        Assert.That(board.VoidActive, Is.False);

        var spec = new MarbleBallSpec(1, config.BallRadius, MarbleColor.None, traits: MarbleBallTraits.VoidBound);
        var ball = board.AddLaunchedBall(spec, new MarbleVec(0f, 500f));
        Assert.That(ball.LifetimeSeconds, Is.EqualTo(6f));

        // 推进 3 秒：若无单球虚无底墙早已掉出盘底；有单球虚无则会反弹并留在场上
        for (var i = 0; i < 180; i++)
            board.Step();
        Assert.That(board.VoidActive, Is.False);
        Assert.That(board.ActiveBalls.Count, Is.EqualTo(1));
        Assert.That(board.ActiveBalls[0].Position.Y, Is.LessThanOrEqualTo(config.Height * 0.92f));

        // 再推进 3.2 秒：生命周期耗尽后自然消散
        var expired = false;
        for (var i = 0; i < 200; i++)
        {
            var step = board.Step();
            if (step.Events.OfType<MarbleBallExpiredEvent>().Any())
                expired = true;
        }
        Assert.That(expired, Is.True);
        Assert.That(board.ActiveBalls.Count, Is.EqualTo(0));
    }

    [Test]
    public void Ball_count_multiplier_scales_peg_hit_gain()
    {
        var config = MarblePhysicsConfig.Default;
        var peg = new MarblePegDefinition("p1", new MarbleVec(260f, 120f), config.PegRadius, points: 2, color: MarbleColor.None);
        var board = new MarbleBoard(config, [peg]);
        var spec = new MarbleBallSpec(1, config.BallRadius, MarbleColor.None, countMultiplier: 1.5f);
        board.AddLaunchedBall(spec, new MarbleVec(0f, 400f));

        for (var i = 0; i < 60 && board.Count == 0d; i++)
            board.Step();

        // 1 * 2 * 1.5 = 3
        Assert.That(board.Count, Is.EqualTo(3d).Within(1e-4));
    }

    [Test]
    public void Wave_spawns_opposite_velocity_sweeps_pegs_bounces_off_wall_and_does_not_advance_cp_or_grow_peg()
    {
        var config = MarblePhysicsConfig.Default;
        var pegs = new[]
        {
            new MarblePegDefinition("origin_peg", new MarbleVec(60f, 200f), 10f, points: 1, color: MarbleColor.None),
            // 位于 origin 左后方贴近左壁的钉（应被浪潮直接命中）
            new MarblePegDefinition("back_peg", new MarbleVec(30f, 200f), 10f, points: 2, color: MarbleColor.None),
            // 位于左壁反弹后向右扫过的钉（距 origin 约 110，反弹后总距 60+50=110 <= 140）
            new MarblePegDefinition("bounce_peg", new MarbleVec(55f, 260f), 10f, points: 3, color: MarbleColor.None),
        };
        var board = new MarbleBoard(config, pegs);
        var wave = board.SpawnWave(
            origin: new MarbleVec(60f, 200f),
            direction: new MarbleVec(-1f, 0.4f),
            baseSize: EMarbleWaveSize.Small,
            multiplierPoints: 1,
            sourceColor: MarbleColor.None,
            sourceBallId: null,
            excludePegId: "origin_peg");
        Assert.That(wave, Is.Not.Null);

        var bounced = false;
        var hitIds = new List<string>();
        var ballStruckCount = 0;
        for (var i = 0; i < 60 && board.ActiveWaves.Count > 0; i++)
        {
            var step = board.Step();
            foreach (var ev in step.Events)
            {
                if (ev is MarbleWaveBouncedEvent)
                    bounced = true;
                else if (ev is MarblePegHitEvent hit && hit.SourceKind == MarblePegHitSourceKind.Wave)
                    hitIds.Add(hit.PegId);
                else if (ev is MarblePegBallStruckEvent)
                    ballStruckCount++;
            }
        }

        Assert.That(bounced, Is.True, "浪潮命中左壁后应反弹");
        Assert.That(hitIds, Does.Not.Contain("origin_peg"), "起点撞钉不应吃本次浪潮");
        Assert.That(hitIds, Contains.Item("back_peg"));
        Assert.That(hitIds, Contains.Item("bounce_peg"));
        Assert.That(hitIds.Count(id => id == "back_peg"), Is.EqualTo(1), "同一道浪潮对每枚钉最多命中 1 次");
        Assert.That(ballStruckCount, Is.EqualTo(0), "浪潮不应触发钩子 1 / CP / SCP");
        Assert.That(board.Pegs.First(p => p.Id == "back_peg").Radius, Is.EqualTo(10f), "浪潮不应膨胀撞钉");
    }

    [Test]
    public void Wave_wings_continue_forward_while_the_center_reflects_at_the_original_curvature()
    {
        var origin = new MarbleVec(100, 250);
        var direction = new MarbleVec(-1, 0);
        var board = new MarbleBoard(MarblePhysicsConfig.Default,
        [
            new MarblePegDefinition("return", new MarbleVec(55, 350), 10, 1, color: MarbleColor.None),
            new MarblePegDefinition("wing", new MarbleVec(20, 350), 10, 1, color: MarbleColor.None),
            new MarblePegDefinition("twice", new MarbleVec(60, 250), 10, 1, color: MarbleColor.None),
        ]);
        var wave = board.SpawnWave(origin, direction, EMarbleWaveSize.XLarge)!;
        var hits = new List<(string, int)>();
        for (var step = 1; step <= 36; step++)
        {
            var result = board.Step();
            foreach (var hit in result.Events.OfType<MarblePegHitEvent>())
                hits.Add((hit.PegId, step));
            if (step == 11)
            {
                var bounce = result.Events.OfType<MarbleWaveBouncedEvent>().Single();
                Assert.That(bounce.Position, Is.EqualTo(new MarbleVec(0, 250)));
                Assert.That(board.ActiveWaves.Single(), Is.SameAs(wave));
                Assert.That(wave.Origin, Is.EqualTo(origin));
                Assert.That(wave.Direction, Is.EqualTo(direction));
                Assert.That(wave.Fronts.Single(f => f.Reflections == 1).Origin, Is.EqualTo(new MarbleVec(-100, 250)));
            }
        }
        // 入射翼在中轴触墙后仍抵达 wing。回浪距离按镜像源计算，twice 不能反复记分。
        Assert.That(hits, Is.EqualTo(new[] { ("twice", 4), ("wing", 13), ("return", 19) }));
    }

    [Test]
    public void Wave_first_wall_contact_can_be_at_the_fan_edge()
    {
        var board = new MarbleBoard(MarblePhysicsConfig.Default, []);
        board.SpawnWave(new MarbleVec(60, 200), new MarbleVec(0, 1), EMarbleWaveSize.Small);
        for (var i = 1; i < 13; i++)
            Assert.That(board.Step().Events.OfType<MarbleWaveBouncedEvent>(), Is.Empty);
        var first = board.Step().Events.OfType<MarbleWaveBouncedEvent>().Single();
        Assert.That(first.Position.X, Is.EqualTo(0f).Within(0.001f));
        Assert.That(first.Position.Y, Is.EqualTo(200f + 60f * MathF.Sqrt(3f)).Within(0.001f));
    }

    [Test]
    public void Wave_grazing_a_peg_uses_the_fan_edge_intersection()
    {
        var edge = MarbleVec.FromAngle(MathF.PI / 6f);
        var origin = new MarbleVec(150, 250);
        var center = origin + edge * 100f + new MarbleVec(-edge.Y, edge.X) * 9.95f;
        var board = new MarbleBoard(MarblePhysicsConfig.Default,
            [new MarblePegDefinition("edge", center, 10, 1, color: MarbleColor.None)]);
        board.SpawnWave(origin, new MarbleVec(1, 0), EMarbleWaveSize.Small);
        for (var i = 0; i < 10; i++)
            Assert.That(board.Step().Count, Is.Zero);
        var hit = board.Step().Events.OfType<MarblePegHitEvent>().Single();
        Assert.That(MarbleVec.Distance(hit.Position, center), Is.EqualTo(10).Within(0.001f));
        Assert.That(MarbleVec.Distance(hit.Position, origin), Is.EqualTo(99f).Within(0.01f));
    }

    [Test]
    public void Wave_corner_and_void_floor_use_only_the_reflected_distance()
    {
        var board = new MarbleBoard(MarblePhysicsConfig.Default,
            [new MarblePegDefinition("corner", new MarbleVec(140, 140), 10, 1, color: MarbleColor.None)]);
        var wave = board.SpawnWave(new MarbleVec(76, 76), new MarbleVec(-1, -1), EMarbleWaveSize.XLarge)!;
        for (var i = 0; i < 31; i++)
            Assert.That(board.Step().Count, Is.Zero);
        Assert.That(board.Step().Events.OfType<MarblePegHitEvent>().Single().PegId, Is.EqualTo("corner"));
        Assert.That(wave.BounceCount, Is.EqualTo(2));

        var floor = new MarbleBoard(MarblePhysicsConfig.Default,
            [new MarblePegDefinition("below", new MarbleVec(260, 520), 10, 1, color: MarbleColor.None),
             new MarblePegDefinition("above", new MarbleVec(260, 390), 10, 1, color: MarbleColor.None)]);
        floor.SetVoidField(true, 480, 6);
        floor.SpawnWave(new MarbleVec(260, 440), new MarbleVec(0, 1), EMarbleWaveSize.Small);
        for (var i = 0; i < 12; i++)
            Assert.That(floor.Step().Count, Is.Zero);
        Assert.That(floor.Step().Events.OfType<MarblePegHitEvent>().Single().PegId, Is.EqualTo("above"));
    }

    [Test]
    public void Wave_tier_bonus_upgrades_spawned_wave_size()
    {
        var config = MarblePhysicsConfig.Default;
        var board = new MarbleBoard(config, []) { WaveTierBonus = 1 };
        var wave = board.SpawnWave(new MarbleVec(260f, 300f), new MarbleVec(0f, -1f), EMarbleWaveSize.Small);
        Assert.That(wave, Is.Not.Null);
        Assert.That(wave!.Size, Is.EqualTo(EMarbleWaveSize.Normal));
    }

    [Test]
    public void Launch_speed_and_ball_size_multipliers_apply_and_clamp_properly()
    {
        var runtime = new MarbleRuntime(MarblePhysicsConfig.Default, []);
        runtime.BeginTurn(1, 3);
        runtime.LaunchSpeedMultiplier = 1.25f;
        runtime.Queue.ScaleAllRadius(1.25f, 2f, runtime.Config.MaxBallRadius);
        Assert.That(runtime.Queue[0].Radius, Is.EqualTo(runtime.Config.BallRadius * 1.25f).Within(1e-4f));

        Assert.That(runtime.TryLaunch(MathF.PI * 0.5f), Is.True);
        Assert.That(runtime.ActiveBalls[0].Velocity.Y, Is.EqualTo(runtime.Config.LaunchSpeed * 1.25f).Within(1e-2f));
    }

    [Test]
    public void Ghost_ball_loses_extra_momentum_on_wall_collision()
    {
        var config = MarblePhysicsConfig.Default;
        var normalBoard = new MarbleBoard(config, []);
        var ghostBoard = new MarbleBoard(config, []);

        var normalBall = normalBoard.AddLaunchedBall(
            new MarbleBallSpec(1, config.BallRadius, MarbleColor.None, traits: MarbleBallTraits.IgnoreGravity),
            new MarbleVec(600f, 150f));
        var ghostBall = ghostBoard.AddLaunchedBall(
            new MarbleBallSpec(1, config.BallRadius, MarbleColor.None, traits: MarbleBallTraits.IgnoreGravity | MarbleBallTraits.GhostThroughPegs),
            new MarbleVec(600f, 150f));

        for (var i = 0; i < 60 && normalBall.Velocity.X > 0f; i++)
        {
            normalBoard.Step();
            ghostBoard.Step();
        }

        Assert.That(normalBall.Velocity.X, Is.LessThan(0f));
        Assert.That(ghostBall.Velocity.X, Is.EqualTo(normalBall.Velocity.X * config.GhostWallMomentumRetention).Within(1e-2f));
        Assert.That(ghostBall.Velocity.Y, Is.EqualTo(normalBall.Velocity.Y * config.GhostWallMomentumRetention).Within(1e-2f));
    }

    [Test]
    public void Wave_end_does_not_start_a_lingering_effect()
    {
        var fx = new MarbleBoardFx();
        var runtime = new MarbleRuntime(MarblePhysicsConfig.Default, []);
        fx.ConsumeEvents(
        [
            new MarbleWaveSpawnedEvent(1, EMarbleWaveSize.Normal, new MarbleVec(60f, 200f), new MarbleVec(-1f, 0f), 0.65f, 190f),
        ], runtime);
        Assert.That(fx.Sparks.Count, Is.GreaterThan(0));
        Assert.That(fx.Shockwaves.Count, Is.GreaterThan(0));

        fx.ConsumeEvents(
        [
            new MarbleWaveBouncedEvent(1, new MarbleVec(0f, 200f), new MarbleVec(1f, 0f), 1),
        ], runtime);
        Assert.That(fx.WallPulses.Count, Is.GreaterThan(0));
        var sparks = fx.Sparks.Count;
        var rings = fx.Shockwaves.Count;
        fx.ConsumeEvents([new MarbleWaveEndedEvent(1)], runtime);
        Assert.That(fx.Sparks, Has.Count.EqualTo(sparks));
        Assert.That(fx.Shockwaves, Has.Count.EqualTo(rings));

        fx.Reset();
        fx.ConsumeEvents([new MarbleWaveEndedEvent(2)], runtime);
        Assert.That(fx.HasActiveEffects, Is.False);
    }
}
