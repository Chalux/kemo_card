using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// 种族特色弹珠机制：不死族「虚无 / 地形改造 / 弹珠特殊改造」与植物族「特殊碰撞物 / 撞钉成长」。
/// </summary>
[TestFixture]
public sealed class MarbleRaceMechanicsTests
{
    private static MarblePhysicsConfig QuietConfig() => MarblePhysicsConfig.Default with
    {
        Gravity = 0f,
        PegRestitution = 1f,
        WallRestitution = 0.92f,
        DefaultCpThreshold = 9999,
        DefaultScpThreshold = 9999,
        PegRadiusGrowthOnHit = 0f,
    };

    private static MarbleBoard CreateBoard(MarblePhysicsConfig config, params MarblePegDefinition[] pegs) =>
        new(config, pegs);

    [Test]
    public void Void_floor_bounces_marble_and_lifetime_expiry_removes_it_without_leaving_board()
    {
        var board = CreateBoard(QuietConfig());
        board.SetVoidField(active: true, floorY: 500f, ballLifetimeSeconds: 2f);

        Assert.That(board.VoidActive, Is.True);
        Assert.That(board.VoidFloorY, Is.EqualTo(500f));
        Assert.That(board.TrySpawnActive(
            new MarbleBallSpec(1, 8f),
            new MarbleVec(260f, 180f),
            new MarbleVec(0f, 300f)), Is.True);

        var ball = board.ActiveBalls.Single();
        Assert.That(ball.LifetimeSeconds, Is.EqualTo(2f), "虚无状态自动赋予生命周期");

        var events = new List<MarbleEvent>();
        for (var i = 0; i < 200 && board.ActiveBalls.Count > 0; i++)
            events.AddRange(board.Step().Events);

        Assert.That(board.ActiveBalls, Is.Empty, "生命周期耗尽后回收");
        Assert.That(events.OfType<MarbleBallExpiredEvent>().Count(), Is.EqualTo(1));
        Assert.That(events.OfType<MarbleBallLeftEvent>(), Is.Empty, "虚无底墙关闭底部出口，球不会离盘");
        Assert.That(events.OfType<MarbleWallHitEvent>().Any(), Is.True, "球应在底墙上反弹");
        Assert.That(events.OfType<MarbleWallHitEvent>().Max(e => e.Position.Y), Is.LessThanOrEqualTo(500f));
    }

    [Test]
    public void Disabling_void_clears_auto_lifetime_and_reopens_bottom_exit()
    {
        var board = CreateBoard(QuietConfig());
        board.SetVoidField(active: true, floorY: 500f, ballLifetimeSeconds: 30f);
        board.TrySpawnActive(new MarbleBallSpec(1, 8f), new MarbleVec(260f, 200f), new MarbleVec(0f, 200f));

        var ball = board.ActiveBalls.Single();
        Assert.That(ball.LifetimeSeconds, Is.EqualTo(30f));

        board.SetVoidField(active: false, floorY: 0f, ballLifetimeSeconds: 0f);

        Assert.That(board.VoidActive, Is.False);
        Assert.That(ball.LifetimeSeconds, Is.Null, "只清除虚无自动赋予的生命周期");

        var events = new List<MarbleEvent>();
        for (var i = 0; i < 400 && board.ActiveBalls.Count > 0; i++)
            events.AddRange(board.Step().Events);

        Assert.That(events.OfType<MarbleBallLeftEvent>().Count(), Is.EqualTo(1), "关闭虚无后底部重新开放");
        Assert.That(events.OfType<MarbleBallExpiredEvent>(), Is.Empty);
    }

    [Test]
    public void Ignore_gravity_ball_keeps_horizontal_motion_instead_of_falling()
    {
        var board = CreateBoard(MarblePhysicsConfig.Default with
        {
            Gravity = 900f,
            PegRadiusGrowthOnHit = 0f,
        });
        board.TrySpawnActive(
            new MarbleBallSpec(1, 8f, traits: MarbleBallTraits.IgnoreGravity),
            new MarbleVec(100f, 200f),
            new MarbleVec(200f, 0f));

        var ball = board.ActiveBalls.Single();
        for (var i = 0; i < 30; i++)
            board.Step();

        Assert.That(ball.Position.Y, Is.EqualTo(200f).Within(0.001f), "移除重力后不应下落");
        Assert.That(ball.Position.X, Is.GreaterThan(150f), "水平速度保持不变");
    }

    [Test]
    public void Ghost_ball_passes_through_peg_but_still_triggers_peg_hit_and_score()
    {
        var board = CreateBoard(
            QuietConfig(),
            new MarblePegDefinition("p0", new MarbleVec(260f, 300f), 20f, 3, color: MarbleColor.Red));

        board.TrySpawnActive(
            new MarbleBallSpec(1, 8f, traits: MarbleBallTraits.GhostThroughPegs),
            new MarbleVec(100f, 300f),
            new MarbleVec(300f, 0f));

        var ball = board.ActiveBalls.Single();
        var events = new List<MarbleEvent>();
        for (var i = 0; i < 120 && ball.Position.X < 420f; i++)
            events.AddRange(board.Step().Events);

        Assert.That(ball.Position.X, Is.GreaterThan(400f), "幽体穿钉：球穿过撞钉继续前进");
        Assert.That(ball.Velocity.X, Is.EqualTo(300f).Within(0.001f), "不产生撞钉反弹");
        Assert.That(board.Count, Is.EqualTo(3d).Within(0.001d), "穿钉仍触发撞钉命中与记分");
        Assert.That(events.OfType<MarblePegBallStruckEvent>().Count(), Is.EqualTo(1));
        Assert.That(events.OfType<MarblePegHitEvent>().Count(), Is.EqualTo(1));
    }

    [Test]
    public void Spawn_effect_generates_flying_special_collision_objects_on_direct_hit()
    {
        var spawn = new MarblePegSpawnSpec(
            Count: 3,
            Points: 2,
            RadiusScale: 0.5f,
            SpreadRadius: 20f,
            Speed: 300f,
            LifetimeSeconds: 2f);
        var board = CreateBoard(
            QuietConfig(),
            new MarblePegDefinition(
                "pomegranate",
                new MarbleVec(260f, 300f),
                12f,
                1,
                new MarblePegEffect(
                    "peg.spawn.pomegranate",
                    RemainingTriggers: 1,
                    Kind: EMarblePegEffectKind.Spawn,
                    SpawnSpec: spawn),
                MarbleColor.Green));

        var events = new List<MarbleEvent>();
        Assert.That(board.TryTriggerPegHit(
            "pomegranate",
            MarblePegHitSourceKind.Ball,
            multiplierPoints: 1,
            events: events), Is.True);

        Assert.That(board.Pegs, Has.Count.EqualTo(1), "播种不再生成子撞钉");
        Assert.That(board.SpecialObjects, Has.Count.EqualTo(3), "生成 3 枚飞行特殊碰撞物");
        Assert.That(events.OfType<MarbleSpecialObjectSpawnedEvent>().Count(), Is.EqualTo(3));
        Assert.That(board.SpecialObjects.All(o => o.Points == 2), Is.True);
        Assert.That(board.SpecialObjects.All(o => o.Color == MarbleColor.Green), Is.True,
            "生成物默认继承父钉颜色");
        Assert.That(board.SpecialObjects.All(o => o.LifetimeSeconds == 2f), Is.True);
        Assert.That(board.Pegs.Single().AttachedEffect, Is.Null,
            "播种次数耗尽后移除附加效果");
    }

    [Test]
    public void Special_object_hits_peg_and_scores_without_ball_struck_hook_cp_or_radius_growth()
    {
        var board = CreateBoard(
            QuietConfig() with { PegRadiusGrowthOnHit = 6f },
            new MarblePegDefinition(
                "target",
                new MarbleVec(300f, 300f),
                12f,
                2,
                new MarblePegEffect("peg.hit_fx", ExpandRadiusOnHit: 10f, BonusPointsOnHit: 5),
                MarbleColor.Blue));

        var events = new List<MarbleEvent>();
        Assert.That(board.TrySpawnSpecialObject(
            new MarbleBallSpec(3, 6f, MarbleColor.Red, lifetimeSeconds: 2f),
            new MarbleVec(120f, 300f),
            new MarbleVec(300f, 0f),
            sourceId: "parent",
            events: events), Is.True);

        for (var i = 0; i < 120 && !events.OfType<MarblePegHitEvent>().Any(); i++)
            events.AddRange(board.Step().Events);

        var hit = events.OfType<MarblePegHitEvent>().Single();
        Assert.That(hit.SourceKind, Is.EqualTo(MarblePegHitSourceKind.Projectile));
        Assert.That(hit.Gained, Is.EqualTo(6d), "特殊碰撞物按自身点数触发撞钉记分");
        Assert.That(hit.BallId, Is.EqualTo(-1), "不是弹珠本体");
        Assert.That(events.OfType<MarblePegBallStruckEvent>(), Is.Empty,
            "不触发「撞钉被弹珠撞击」钩子");
        Assert.That(board.CCount, Is.Zero, "不推进弹珠侧 CP / C-Count");

        var peg = board.Pegs.Single();
        Assert.That(peg.Radius, Is.EqualTo(12f), "非弹珠碰撞不增加撞钉半径（基础与附加膨胀均跳过）");
        Assert.That(peg.Points, Is.EqualTo(7), "仍执行撞钉被命中的加点效果");
        Assert.That(board.SpecialObjects, Has.Count.EqualTo(1), "碰撞后继续飞行 / 反弹");
    }

    [Test]
    public void Peg_growth_adds_points_on_hit_and_at_turn_end_and_grows_radius()
    {
        var board = CreateBoard(
            QuietConfig(),
            new MarblePegDefinition("p0", new MarbleVec(260f, 300f), 12f, 1, color: MarbleColor.Blue));

        board.SetPegGrowth(pointsOnHit: 2, pointsPerTurn: 3, radiusPerTurn: 2f);

        Assert.That(board.TryTriggerPegHit(
            "p0",
            MarblePegHitSourceKind.Ball,
            multiplierPoints: 1), Is.True);

        var peg = board.Pegs.Single();
        Assert.That(peg.Points, Is.EqualTo(3), "命中时 +2 点（初始 1）");
        Assert.That(peg.Radius, Is.EqualTo(12f), "命中本身不增加半径（配置成长 0）");

        board.TickTurnEndPegEffects();

        Assert.That(peg.Points, Is.EqualTo(6), "回合结束再 +3 点");
        Assert.That(peg.Radius, Is.EqualTo(14f), "回合结束 +2 半径");
    }

    [Test]
    public void Apply_ball_traits_covers_queued_and_active_balls_and_replaces_when_requested()
    {
        var board = new MarbleBoard(QuietConfig(), Array.Empty<MarblePegDefinition>());
        var queue = new MarbleQueue(QuietConfig().MaxBallRadius);
        queue.Enqueue(new MarbleBallSpec(1, 8f));
        board.TrySpawnActive(new MarbleBallSpec(1, 8f), new MarbleVec(260f, 200f), new MarbleVec(0f, 0f));

        Assert.That(queue.ApplyTraits(
            MarbleBallTraits.IgnoreGravity | MarbleBallTraits.GhostThroughPegs,
            lifetimeSeconds: 4f), Is.EqualTo(1));
        Assert.That(queue[0].Traits, Is.EqualTo(MarbleBallTraits.IgnoreGravity | MarbleBallTraits.GhostThroughPegs));
        Assert.That(queue[0].LifetimeSeconds, Is.EqualTo(4f));

        var applied = board.ApplyBallTraits(
            MarbleBallTraits.IgnoreGravity | MarbleBallTraits.GhostThroughPegs,
            lifetimeSeconds: 4f);

        Assert.That(applied, Is.EqualTo(1));
        var ball = board.ActiveBalls.Single();
        Assert.That(ball.Traits, Is.EqualTo(MarbleBallTraits.IgnoreGravity | MarbleBallTraits.GhostThroughPegs));
        Assert.That(ball.LifetimeSeconds, Is.EqualTo(4f));

        board.ApplyBallTraits(MarbleBallTraits.IgnoreGravity, replace: true);
        Assert.That(ball.Traits, Is.EqualTo(MarbleBallTraits.IgnoreGravity), "replace 覆盖既有改造");
    }

    [Test]
    public void Predict_next_launch_applies_void_default_lifetime()
    {
        var config = QuietConfig() with { LaunchSpeed = 600f, MaxSpeed = 1200f };
        var runtime = new MarbleRuntime(config, Array.Empty<MarblePegDefinition>());
        runtime.BeginTurn(1, 1);
        runtime.SetVoidField(active: true, floorY: 500f, ballLifetimeSeconds: 0.5f);

        var trajectory = runtime.PredictNextLaunch(0f, 4000f);

        Assert.That(trajectory, Is.Not.Null);
        Assert.That(trajectory!.PathLength, Is.GreaterThan(0f));
        Assert.That(trajectory.PathLength, Is.LessThan(400f),
            "预测轨迹必须与实弹一样在虚无默认寿命耗尽时停止，而不是比实弹飞得更久");
    }

    [Test]
    public void Void_field_persists_across_turns_and_can_be_moved()
    {
        var runtime = new MarbleRuntime();
        runtime.BeginTurn(1, 3);
        runtime.SetVoidField(active: true, floorY: 500f, ballLifetimeSeconds: 6f);

        runtime.BeginTurn(2, 3);

        Assert.That(runtime.VoidActive, Is.True, "虚无属于盘面状态，跨回合保留");
        Assert.That(runtime.VoidFloorY, Is.EqualTo(500f));
        Assert.That(runtime.Queue.Items.All(spec => spec.LifetimeSeconds is null), Is.True,
            "待发队列在发射时再补默认生命周期");

        runtime.MoveVoidFloor(460f);
        Assert.That(runtime.VoidFloorY, Is.EqualTo(460f));
    }

    [Test]
    public void Non_ball_hit_sources_do_not_grow_peg_radius()
    {
        var board = CreateBoard(
            QuietConfig() with { PegRadiusGrowthOnHit = 10f },
            new MarblePegDefinition("p", new MarbleVec(260f, 320f), 12f, 1, color: MarbleColor.Red));

        board.FireLaser(EMarbleLaserDirection.Top, EMarbleLaserWidth.Normal);
        Assert.That(board.Pegs.Single().Radius, Is.EqualTo(12f), "镭射命中不膨胀撞钉");

        board.TriggerBomb(new MarbleVec(260f, 320f), EMarbleBombSize.Small);
        Assert.That(board.Pegs.Single().Radius, Is.EqualTo(12f), "爆弹命中不膨胀撞钉");

        Assert.That(board.TryTriggerPegHit("p", MarblePegHitSourceKind.Chain), Is.True);
        Assert.That(board.Pegs.Single().Radius, Is.EqualTo(12f), "连锁命中不膨胀撞钉");
        Assert.That(board.Count, Is.GreaterThan(0d));
    }

    [Test]
    public void Special_object_cap_is_configurable()
    {
        var board = new MarbleBoard(
            QuietConfig() with { MaxSpecialObjects = 1 },
            Array.Empty<MarblePegDefinition>());

        Assert.That(board.TrySpawnSpecialObject(
            new MarbleBallSpec(1, 6f),
            new MarbleVec(120f, 300f),
            new MarbleVec(100f, 0f)), Is.True);
        Assert.That(board.TrySpawnSpecialObject(
            new MarbleBallSpec(1, 6f),
            new MarbleVec(260f, 300f),
            new MarbleVec(100f, 0f)), Is.False, "达到配置上限后抑制生成");
        Assert.That(board.SpecialObjects, Has.Count.EqualTo(1));
    }

    [Test]
    public void First_hit_spawn_modifier_on_next_ball_spawns_corn_on_first_peg_contact()
    {
        var runtime = new MarbleRuntime(
            QuietConfig(),
            [new MarblePegDefinition("p0", new MarbleVec(260f, 240f), 14f, 1)]);
        runtime.BeginTurn(1, 3);

        var corn = new MarblePegSpawnSpec(
            Count: 4,
            Points: 1,
            RadiusScale: 0.55f,
            SpreadRadius: 18f,
            Speed: 460f,
            LifetimeSeconds: 3.5f,
            InheritColor: true);
        Assert.That(runtime.SetNextBallFirstHitSpawn(corn), Is.True);
        Assert.That(runtime.TryLaunch(MathF.PI * 0.5f), Is.True);

        for (var i = 0; i < 120 && runtime.SpecialObjects.Count == 0; i++)
            runtime.Step();

        Assert.That(runtime.SpecialObjects, Has.Count.EqualTo(4), "首次撞钉时生成 4 个玉米粒");
        Assert.That(runtime.ActiveBalls.Single().HasActiveEffect<MarbleBallFirstHitSpawnEffect>(), Is.False, "一次性附魔已消耗");
    }

    [Test]
    public void Content_actions_expose_void_traits_and_plant_growth_parameters()
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto>
            {
                ["eff.void"] = new()
                {
                    Id = "eff.void",
                    Kind = EEffectKind.ModifyMarbleBoard,
                    Params = new Dictionary<string, object>
                    {
                        ["op"] = "setvoidfield",
                        ["floorRatio"] = 0.9f,
                        ["lifetimeSeconds"] = 8f,
                    },
                },
                ["eff.traits"] = new()
                {
                    Id = "eff.traits",
                    Kind = EEffectKind.EnqueueMarbleBall,
                    Params = new Dictionary<string, object>
                    {
                        ["count"] = 1,
                        ["traits"] = "IgnoreGravity,GhostThroughPegs",
                        ["lifetimeSeconds"] = 5f,
                    },
                },
                ["eff.apply"] = new()
                {
                    Id = "eff.apply",
                    Kind = EEffectKind.ModifyMarbleBoard,
                    Params = new Dictionary<string, object>
                    {
                        ["op"] = "applyballtraits",
                        ["traits"] = "GhostThroughPegs",
                        ["scope"] = "queued",
                        ["lifetimeSeconds"] = 3f,
                    },
                },
                ["eff.growth"] = new()
                {
                    Id = "eff.growth",
                    Kind = EEffectKind.ModifyMarbleBoard,
                    Params = new Dictionary<string, object>
                    {
                        ["op"] = "setpeggrowth",
                        ["pointsOnHit"] = 2,
                        ["pointsPerTurn"] = 1,
                        ["radiusPerTurn"] = 0.5f,
                    },
                },
                ["eff.seed"] = new()
                {
                    Id = "eff.seed",
                    Kind = EEffectKind.ModifyMarbleBoard,
                    Params = new Dictionary<string, object>
                    {
                        ["op"] = "spawnspecialpeg",
                        ["special"] = "pomegranate",
                        ["count"] = 1,
                    },
                },
            });

        var characters = Enumerable.Range(0, CombatConstants.SlotCount)
            .Select(i => CharacterBattleInstance.CreateForTests($"race-c{i}", new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 100f,
                [AttributeIds.MaxEnergy] = 10f,
                [AttributeIds.InitialEnergy] = 10f,
                [AttributeIds.Attack] = 10f,
            }))
            .ToArray();
        using var sim = new CombatSimulation(
            new PlayerTeamState(characters, 300),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: 500)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 7);

        var source = new CombatTargetRef(ECombatSide.Player, 0);
        sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = "eff.void" }, sim, source, []);

        Assert.That(sim.Marble.VoidActive, Is.True);
        Assert.That(sim.Marble.VoidFloorY, Is.EqualTo(sim.Marble.Config.Height * 0.9f).Within(0.01f));
        Assert.That(sim.Marble.DefaultVoidBallLifetimeSeconds, Is.EqualTo(8f));

        var queueBefore = sim.Marble.Queue.Count;
        sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = "eff.traits" }, sim, source, []);
        Assert.That(sim.Marble.Queue.Count, Is.EqualTo(queueBefore + 1));
        var enqueued = sim.Marble.Queue[^1];
        Assert.That(enqueued.Traits, Is.EqualTo(MarbleBallTraits.IgnoreGravity | MarbleBallTraits.GhostThroughPegs));
        Assert.That(enqueued.LifetimeSeconds, Is.EqualTo(5f));

        sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = "eff.apply" }, sim, source, []);
        Assert.That(sim.Marble.Queue.Items.All(spec => MarbleBallTraitsRules.Has(
            spec.Traits, MarbleBallTraits.GhostThroughPegs)), Is.True);
        Assert.That(sim.Marble.Queue.Items.All(spec => spec.LifetimeSeconds == 3f), Is.True);

        sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = "eff.growth" }, sim, source, []);
        Assert.That(sim.Marble.PegPointsGrowthOnHit, Is.EqualTo(2));
        Assert.That(sim.Marble.PegPointsGrowthPerTurn, Is.EqualTo(1));
        Assert.That(sim.Marble.PegRadiusGrowthPerTurn, Is.EqualTo(0.5f));

        var pegCount = sim.Marble.Pegs.Count;
        sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = "eff.seed" }, sim, source, []);
        Assert.That(sim.Marble.Pegs.Count, Is.GreaterThan(pegCount), "生成带播种效果的父钉");
        var seedPeg = sim.Marble.Pegs.First(p => p.AttachedEffect is
        {
            Kind: EMarblePegEffectKind.Spawn,
            SpawnSpec: not null,
        });

        sim.Marble.TryTriggerPegHit(seedPeg.Id, MarblePegHitSourceKind.Ball);
        Assert.That(sim.Marble.SpecialObjects, Is.Not.Empty, "直击父钉后生成飞行特殊碰撞物");
    }
}