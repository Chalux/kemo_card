using KemoCard.Mod.Combat.Marble;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class MarbleMechanicsTests
{
    private static MarbleBoard CreateTestBoard(IEnumerable<MarblePegDefinition> pegs, MarblePhysicsConfig? config = null)
    {
        var cfg = config ?? MarblePhysicsConfig.Default;
        return new MarbleBoard(cfg, pegs);
    }

    private static void StepUntilNoBalls(MarbleBoard board, List<MarbleEvent>? events = null, int maxSteps = 2000)
    {
        for (var i = 0; i < maxSteps && board.ActiveBalls.Count > 0; i++)
        {
            var res = board.Step();
            events?.AddRange(res.Events);
        }
    }

    [Test]
    public void Cp_doubles_per_trigger_capped_at_32_and_is_independent_per_ball()
    {
        // 无重力水平来回弹跳测试阈值 1 验证 +1, +2, +4, +8, +16, +32, +32
        var cfg = MarblePhysicsConfig.Default with
        {
            Gravity = 0f,
            PegRestitution = 1f,
            DefaultCpThreshold = 1,
            DefaultScpThreshold = 999,
            PegRadiusGrowthOnHit = 0f,
        };
        var pegs = new[]
        {
            new MarblePegDefinition("left", new MarbleVec(200f, 300f), 12f, 1, color: MarbleColor.Red),
            new MarblePegDefinition("right", new MarbleVec(320f, 300f), 12f, 1, color: MarbleColor.Red),
        };
        var board = CreateTestBoard(pegs, cfg);

        var events = new List<MarbleEvent>();
        board.TrySpawnActive(new MarbleBallSpec(1, 8f), new MarbleVec(260f, 300f), new MarbleVec(300f, 0f));
        for (var i = 0; i < 1000 && events.OfType<MarbleCpGainedEvent>().Count() < 7; i++)
            events.AddRange(board.Step().Events);

        var cpEvents = events.OfType<MarbleCpGainedEvent>().ToArray();
        Assert.That(cpEvents.Length, Is.EqualTo(7), "应连续触发 7 次 CP");
        Assert.That(cpEvents.Select(e => e.GainedCCount), Is.EqualTo(new[] { 1, 2, 4, 8, 16, 32, 32 }));

        // 新球必须在独立盘面或回收后重新从 +1 计数
        var prevTotal = board.CCount;
        board.RecallBalls();
        board.TrySpawnActive(new MarbleBallSpec(1, 8f), new MarbleVec(260f, 300f), new MarbleVec(300f, 0f));
        var secondEvents = new List<MarbleEvent>();
        for (var i = 0; i < 400 && secondEvents.OfType<MarbleCpGainedEvent>().Count() < 1; i++)
            secondEvents.AddRange(board.Step().Events);
        var secondCp = secondEvents.OfType<MarbleCpGainedEvent>().ToArray();
        Assert.That(secondCp[0].GainedCCount, Is.EqualTo(1), "新弹珠从 +1 重新起算");
        Assert.That(board.CCount, Is.EqualTo(prevTotal + 1));
    }

    [Test]
    public void Non_ball_hits_do_not_increment_cp()
    {
        var cfg = MarblePhysicsConfig.Default with { PegRadiusGrowthOnHit = 0f };
        var pegs = new[]
        {
            new MarblePegDefinition("p0", new MarbleVec(260f, 200f), 12f, 1, color: MarbleColor.Blue),
            new MarblePegDefinition("p1", new MarbleVec(260f, 260f), 12f, 1, color: MarbleColor.Blue),
            new MarblePegDefinition("p2", new MarbleVec(260f, 320f), 12f, 1, color: MarbleColor.Blue),
            new MarblePegDefinition("p3", new MarbleVec(260f, 380f), 12f, 1, color: MarbleColor.Blue),
        };
        var board = CreateTestBoard(pegs, cfg);

        // 镭射命中 4 次：不得计入 CP
        board.FireLaser(EMarbleLaserDirection.Top, EMarbleLaserWidth.Normal);
        Assert.That(board.CCount, Is.Zero, "非弹珠碰撞不得增加 C-Count");

        // 爆弹命中也不得计入 CP
        board.TriggerBomb(new MarbleVec(260f, 230f), EMarbleBombSize.Large);
        Assert.That(board.CCount, Is.Zero, "爆弹命中不得增加 C-Count");
    }

    [Test]
    public void Scp_triggers_bomb_tiers_scales_with_ball_radius_and_resets_after_intense()
    {
        var cfg = MarblePhysicsConfig.Default with
        {
            Gravity = 0f,
            PegRestitution = 1f,
            DefaultCpThreshold = 999,
            DefaultScpThreshold = 1,
            PegRadiusGrowthOnHit = 0f,
        };
        var pegs = new[]
        {
            new MarblePegDefinition("left", new MarbleVec(200f, 300f), 12f, 1, color: MarbleColor.Yellow),
            new MarblePegDefinition("right", new MarbleVec(320f, 300f), 12f, 1, color: MarbleColor.Yellow),
        };
        var board = CreateTestBoard(pegs, cfg);

        var events = new List<MarbleEvent>();
        // 半尺寸弹珠：半径比例 0.5
        board.TrySpawnActive(new MarbleBallSpec(1, 4f), new MarbleVec(260f, 300f), new MarbleVec(300f, 0f));
        for (var i = 0; i < 1000 && events.OfType<MarbleBombExplodedEvent>().Count() < 7; i++)
            events.AddRange(board.Step().Events);

        var bombs = events.OfType<MarbleBombExplodedEvent>().ToArray();
        Assert.That(bombs.Length, Is.EqualTo(7), "7 次物理撞击触发 7 次 SCP 爆弹");
        Assert.That(bombs.Select(b => b.Size), Is.EqualTo(new[]
        {
            EMarbleBombSize.Small,
            EMarbleBombSize.Normal,
            EMarbleBombSize.Large,
            EMarbleBombSize.XLarge,
            EMarbleBombSize.XXLarge,
            EMarbleBombSize.Intense,
            EMarbleBombSize.Small, // 激烈后重置回小
        }));
        Assert.That(bombs[0].EffectiveRadius, Is.EqualTo(MarblePhysicsConfig.GetBombRadius(EMarbleBombSize.Small) * 0.5f).Within(0.01f));
        Assert.That(float.IsPositiveInfinity(bombs[5].EffectiveRadius), Is.True);
    }

    [Test]
    public void Laser_covers_8_directions_colored_bonus_and_pink_heal()
    {
        var pegs = new[]
        {
            new MarblePegDefinition("top", new MarbleVec(260f, 150f), 12f, 2, color: MarbleColor.Red),
            new MarblePegDefinition("left", new MarbleVec(100f, 320f), 12f, 2, color: MarbleColor.Pink),
            new MarblePegDefinition("corner", new MarbleVec(60f, 60f), 12f, 2, color: MarbleColor.Blue),
        };
        var board = CreateTestBoard(pegs);
        var events = new List<MarbleEvent>();

        // 方向 8（正上）红色细镭射：只命中 top（红钉），享受同色 1.5 倍 => 2 * 1.5 = 3 Count
        var topHits = board.FireLaser(EMarbleLaserDirection.Top, EMarbleLaserWidth.Thin, MarbleColor.Red, events: events);
        Assert.That(topHits, Is.EqualTo(new[] { "top" }));
        Assert.That(board.Count, Is.EqualTo(3d).Within(0.001d));
        Assert.That(board.HealCount, Is.Zero);

        // 方向 4（正左）无色正常镭射：命中 left（粉钉）=> 记入 HealCount = 2
        var leftHits = board.FireLaser(EMarbleLaserDirection.Left, EMarbleLaserWidth.Normal, MarbleColor.None, events: events);
        Assert.That(leftHits, Is.EqualTo(new[] { "left" }));
        Assert.That(board.HealCount, Is.EqualTo(2d).Within(0.001d));

        // 极大镭射：全屏命中全部 3 枚
        var fullHits = board.FireLaser(EMarbleLaserDirection.TopLeft, EMarbleLaserWidth.XXLarge, MarbleColor.None, events: events);
        Assert.That(fullHits, Has.Count.EqualTo(3));
    }

    [Test]
    public void Chain_triggers_filtered_pegs_without_recursion()
    {
        var pegs = new[]
        {
            new MarblePegDefinition("p_src", new MarbleVec(260f, 200f), 12f, 1, color: MarbleColor.Red),
            new MarblePegDefinition("p_y1", new MarbleVec(100f, 400f), 12f, 2, color: MarbleColor.Yellow,
                effect: new MarblePegEffect("chain_peg", Kind: EMarblePegEffectKind.Chain, ChainSpec: new MarbleChainSpec(2, 2))),
            new MarblePegDefinition("p_y2", new MarbleVec(400f, 400f), 12f, 3, color: MarbleColor.Yellow),
            new MarblePegDefinition("p_b1", new MarbleVec(200f, 500f), 12f, 1, color: MarbleColor.Blue),
        };
        var board = CreateTestBoard(pegs);
        var events = new List<MarbleEvent>();

        // 给弹珠挂 1 次「对黄撞钉 连锁 2」
        var ballSpec = new MarbleBallSpec(
            1,
            8f,
            MarbleColor.None,
            effects: [new MarbleBallChainEffect(new MarbleChainSpec(1, 2, EMarbleChainTargetFilter.Color, MarbleColor.Yellow))]);
        board.TrySpawnActive(ballSpec, new MarbleVec(260f, 175f), new MarbleVec(0f, 200f));
        StepUntilNoBalls(board, events);

        var chainEvents = events.OfType<MarbleChainTriggeredEvent>().ToArray();
        Assert.That(chainEvents.Length, Is.EqualTo(1), "连锁派生命中 p_y1 上的连锁钉不得无限递归");
        Assert.That(chainEvents[0].TargetPegIds, Is.EquivalentTo(new[] { "p_y1", "p_y2" }));
    }

    [Test]
    public void Charge_peg_triggers_at_most_once_per_ball()
    {
        var chargeEffect = new MarblePegEffect("charge_test", Kind: EMarblePegEffectKind.Charge, CombatEffectId: "eff.charge");
        var pegs = new[]
        {
            new MarblePegDefinition("p_charge", new MarbleVec(260f, 220f), 20f, 1, effect: chargeEffect, color: MarbleColor.Yellow),
        };
        var board = CreateTestBoard(pegs, MarblePhysicsConfig.Default with { PegRadiusGrowthOnHit = 0f });
        var events = new List<MarbleEvent>();

        // 第 1 颗球即使撞击两次，充能撞钉也只触发 1 次
        board.TrySpawnActive(new MarbleBallSpec(1, 8f), new MarbleVec(260f, 160f), new MarbleVec(0f, 200f));
        for (var i = 0; i < 60 && board.ActiveBalls.Count > 0; i++)
            events.AddRange(board.Step().Events);

        // 强制把它拉回上方再撞同一枚充能钉
        if (board.ActiveBalls.Count > 0)
        {
            board.ActiveBalls[0].Position = new MarbleVec(260f, 160f);
            board.ActiveBalls[0].Velocity = new MarbleVec(0f, 200f);
            StepUntilNoBalls(board, events);
        }

        var triggers = events.OfType<MarbleChargePegTriggeredEvent>().ToArray();
        Assert.That(triggers, Has.Length.EqualTo(1), "同一颗弹珠在场期间最多触发 1 次该充能撞钉");

        // 第 2 颗新球可以再触发 1 次
        board.TrySpawnActive(new MarbleBallSpec(1, 8f), new MarbleVec(260f, 160f), new MarbleVec(0f, 200f));
        StepUntilNoBalls(board, events);
        Assert.That(events.OfType<MarbleChargePegTriggeredEvent>().Count(), Is.EqualTo(2));
    }

    [Test]
    public void Charge_peg_merge_keeps_single_trigger_limit_for_same_ball()
    {
        var chargeEffect = new MarblePegEffect("charge_merge", Kind: EMarblePegEffectKind.Charge, CombatEffectId: "eff.charge");
        var board = CreateTestBoard(
            [
                new MarblePegDefinition("p_charge", new MarbleVec(260f, 220f), 20f, 1, effect: chargeEffect, color: MarbleColor.Yellow),
                new MarblePegDefinition("p_neighbor", new MarbleVec(300f, 220f), 20f, 1, color: MarbleColor.Blue),
            ],
            MarblePhysicsConfig.Default with { Gravity = 0f, PegRadiusGrowthOnHit = 0f });
        var events = new List<MarbleEvent>();

        board.TrySpawnActive(new MarbleBallSpec(1, 8f), new MarbleVec(260f, 160f), new MarbleVec(0f, 200f));
        for (var i = 0; i < 120 && !events.OfType<MarbleChargePegTriggeredEvent>().Any(); i++)
            events.AddRange(board.Step().Events);
        Assert.That(events.OfType<MarbleChargePegTriggeredEvent>().Count(), Is.EqualTo(1));

        // 膨胀使两钉严格重叠并合并为新 ID（保留充能效果）；同一颗球再次撞上新钉不得重复触发。
        Assert.That(board.TryExpandPeg("p_charge", 4f), Is.True);
        var merged = board.Pegs.Single();
        Assert.That(merged.Id, Does.StartWith("merged-"));
        Assert.That(merged.AttachedEffect?.Kind, Is.EqualTo(EMarblePegEffectKind.Charge));

        var ball = board.ActiveBalls.Single();
        ball.Position = new MarbleVec(260f, 160f);
        ball.Velocity = new MarbleVec(0f, 200f);
        for (var i = 0; i < 180; i++)
            events.AddRange(board.Step().Events);

        Assert.That(events.OfType<MarbleChargePegTriggeredEvent>().Count(), Is.EqualTo(1),
            "合并生成新 ID 后，同一颗弹珠仍受单钉单次触发上限约束");
    }

    [Test]
    public void Laser_direct_hit_triggers_spawn_peg_effect()
    {
        var spawn = new MarblePegSpawnSpec(Count: 2, Points: 1, RadiusScale: 0.5f, Speed: 120f, LifetimeSeconds: 2f);
        var board = CreateTestBoard([
            new MarblePegDefinition(
                "p_spawn",
                new MarbleVec(260f, 220f),
                12f,
                1,
                new MarblePegEffect("peg.spawn", RemainingTriggers: 1, Kind: EMarblePegEffectKind.Spawn, SpawnSpec: spawn),
                MarbleColor.Green),
        ]);
        var events = new List<MarbleEvent>();

        var hits = board.FireLaser(EMarbleLaserDirection.Top, EMarbleLaserWidth.Normal, events: events);

        Assert.That(hits, Is.EquivalentTo(new[] { "p_spawn" }));
        Assert.That(board.SpecialObjects, Has.Count.EqualTo(2), "激光直击也必须触发 Spawn 钉子播种");
        Assert.That(events.OfType<MarbleSpecialObjectSpawnedEvent>().Count(), Is.EqualTo(2));
        Assert.That(board.Pegs.Single().AttachedEffect, Is.Null, "播种次数耗尽后移除附加效果");
        Assert.That(events.OfType<MarbleLaserFiredEvent>().Single().HitPegIds, Is.EquivalentTo(new[] { "p_spawn" }));
    }

    [Test]
    public void Charge_peg_respects_max_triggers_per_turn()
    {
        var chargeEffect = new MarblePegEffect(
            "charge_cap",
            Kind: EMarblePegEffectKind.Charge,
            CombatEffectId: "eff.charge",
            MaxTriggersPerTurn: 2);
        var board = CreateTestBoard(
            [new MarblePegDefinition("p_charge", new MarbleVec(260f, 220f), 20f, 1, effect: chargeEffect, color: MarbleColor.Yellow)],
            MarblePhysicsConfig.Default with { PegRadiusGrowthOnHit = 0f });
        var events = new List<MarbleEvent>();

        for (var i = 0; i < 3; i++)
        {
            board.TrySpawnActive(new MarbleBallSpec(1, 8f), new MarbleVec(260f, 160f), new MarbleVec(0f, 200f));
            StepUntilNoBalls(board, events);
        }

        Assert.That(
            events.OfType<MarbleChargePegTriggeredEvent>().Count(),
            Is.EqualTo(2),
            "每回合上限 2 次，第三颗球不得继续触发");
    }

    [Test]
    public void Destruction_and_board_manipulation_helpers_work()
    {
        var board = CreateTestBoard([
            new MarblePegDefinition("p0", new MarbleVec(100f, 300f), 12f, 1, color: MarbleColor.Yellow),
            new MarblePegDefinition("p1", new MarbleVec(200f, 300f), 12f, 1, color: MarbleColor.Green,
                effect: new MarblePegEffect("burn", RemainingTurns: 1, Kind: EMarblePegEffectKind.Burning)),
        ]);

        board.AddDestructionCount(15);
        board.AddDestructionHealCount(4);
        Assert.That(board.SettledCount, Is.EqualTo(15));
        Assert.That(board.SettledHealCount, Is.EqualTo(4));

        Assert.That(board.TrySpawnRandomPeg(MarbleColor.Red), Is.True);
        Assert.That(board.CountPegsByColor(MarbleColor.Red), Is.EqualTo(1));

        // 燃烧撞钉回合末触发一次 OnPegScored，但不再写入已结算的本轮 Count，并随 1 回合到期移除
        var events = new List<MarbleEvent>();
        board.TickTurnEndPegEffects(events);
        Assert.That(events.OfType<MarblePegScoredEvent>().Count(), Is.EqualTo(1));
        Assert.That(board.SettledCount, Is.EqualTo(15));
        Assert.That(board.Pegs.First(p => p.Id == "p1").AttachedEffect, Is.Null);
    }

    private const float Epsilon = 1e-3f;

    #region T5：§12.5 撞钉膨胀、附加效果、连锁合并与球位合法化

    [Test]
    public void Initial_overlapping_pegs_are_rejected_at_board_construction()
    {
        var pegs = new[]
        {
            new MarblePegDefinition("a", new MarbleVec(150f, 250f), 12f, 1),
            new MarblePegDefinition("b", new MarbleVec(170f, 250f), 12f, 1), // 距 20 < 24
        };

        Assert.Throws<ArgumentException>(() => _ = new MarbleBoard(MarblePhysicsConfig.Default, pegs));
    }

    [Test]
    public void Tangent_pegs_do_not_merge_while_strictly_overlapping_pegs_chain_merge_with_area_weighted_geometry()
    {
        var config = MarblePhysicsConfig.Default with { Gravity = 0f };
        // p1 与 p2 相切（距 20 == 10 + 10）不合并；p3 放在更右侧，当 p1 膨胀覆盖 p2 后新半径再覆盖 p3 形成三钉连锁合并。
        var p1 = new MarblePegDefinition("p1", new MarbleVec(150f, 260f), 10f, 2,
            new MarblePegEffect("eff.p1", RemainingTriggers: 2));
        var p2 = new MarblePegDefinition("p2", new MarbleVec(170f, 260f), 10f, 5,
            new MarblePegEffect("eff.p2", RemainingTriggers: 3));
        var p3 = new MarblePegDefinition("p3", new MarbleVec(196f, 260f), 10f, 4,
            new MarblePegEffect("eff.p3", RemainingTriggers: 1));
        var board = new MarbleBoard(config, [p1, p2, p3]);
        Assert.That(board.Pegs, Has.Count.EqualTo(3), "相切撞钉不得合并");

        var events = new List<MarbleEvent>();
        // 构造合法的非重叠初始盘面：p1(150,r=10) 与 p2(170,r=10) 恰好相切不合并；p3(191,r=10) 与 p2 间隔 1px。
        // 当 p1 膨胀 +18 -> r=28 时，与 p2 合并得新钉 r=sqrt(28²+10²)≈29.73、中心 X≈152.26，
        // 距 p3(191) 为 38.74 < 29.73 + 10 = 39.73，于是连锁合并 p3 收敛为单枚新钉！
        var chainBoard = new MarbleBoard(config, [
            p1,
            p2,
            new MarblePegDefinition("p3", new MarbleVec(191f, 260f), 10f, 4, new MarblePegEffect("eff.p3")),
        ]);
        var chainEvents = new List<MarbleEvent>();
        Assert.That(chainBoard.TryExpandPeg("p1", 18f, chainEvents), Is.True);

        Assert.That(chainBoard.Pegs, Has.Count.EqualTo(1), "三钉连锁重叠必须一次迭代收敛为单枚新钉");
        var merged = chainBoard.Pegs[0];
        Assert.That(merged.Points, Is.EqualTo(2 + 5 + 4), "合并点数必须为所有被合并钉点数之和");
        var expectedRadius = MathF.Sqrt(28f * 28f + 10f * 10f + 10f * 10f);
        Assert.That(merged.Radius, Is.EqualTo(expectedRadius).Within(0.05f), "合并半径按 sqrt(Σr²) 面积守恒");
        Assert.That(merged.AttachedEffect?.EffectId, Is.EqualTo("eff.p1"),
            "主钉优先级（半径最大）必须保留 p1 的唯一附加效果");
        Assert.That(chainEvents.OfType<MarblePegMergedEvent>().Count(), Is.GreaterThanOrEqualTo(2),
            "三钉应通过两次迭代连锁合并完成");
    }

    [Test]
    public void Merge_retains_secondary_effect_by_priority_when_primary_has_none_and_clamps_to_walls()
    {
        var config = MarblePhysicsConfig.Default with { Gravity = 0f };
        // 主钉贴近左墙且无附加效果；另两枚同半径钉按点数高者胜出保留效果。
        var primary = new MarblePegDefinition("big", new MarbleVec(20f, 260f), 16f, 1, effect: null);
        var low = new MarblePegDefinition("low", new MarbleVec(46f, 260f), 10f, 2, new MarblePegEffect("eff.low"));
        var high = new MarblePegDefinition("high", new MarbleVec(46f, 286f), 10f, 7, new MarblePegEffect("eff.high"));
        var board = new MarbleBoard(config, [primary, low, high]);

        Assert.That(board.TryExpandPeg("big", 14f), Is.True);
        var merged = board.Pegs.Single();
        Assert.That(merged.AttachedEffect?.EffectId, Is.EqualTo("eff.high"),
            "主钉无效果时必须按半径 → 点数 → 序号优先级从其余被合并钉选留 1 份");
        Assert.That(merged.Position.X - merged.Radius, Is.GreaterThanOrEqualTo(-Epsilon),
            "靠墙合并后的新钉不得越出左壁");
    }

    [Test]
    public void Merge_depenetrates_enclosed_ball_and_registers_contact_without_scoring()
    {
        var config = MarblePhysicsConfig.Default with { Gravity = 0f };
        var p1 = new MarblePegDefinition("p1", new MarbleVec(140f, 260f), 10f, 2);
        var p2 = new MarblePegDefinition("p2", new MarbleVec(172f, 260f), 10f, 3);
        var board = new MarbleBoard(config, [p1, p2]);
        var ballSpec = new MarbleBallSpec(1, 8f);

        // 球刚好位于两钉之间的空隙中，随后 p1 膨胀并与 p2 合并，新钉包住球。
        Assert.That(board.TrySpawnActive(ballSpec, new MarbleVec(156f, 260f), MarbleVec.Zero), Is.True);
        Assert.That(board.TryExpandPeg("p1", 15f), Is.True);

        var merged = board.Pegs.Single();
        var ball = board.ActiveBalls.Single();
        Assert.That(MarbleVec.Distance(ball.Position, merged.Position),
            Is.GreaterThanOrEqualTo(ball.Radius + merged.Radius - Epsilon),
            "合并后被包住的球必须沿自由空间推出新钉之外");
        Assert.That(ball.ContactedPegIds, Does.Contain(merged.Id),
            "推出后必须把新钉记入 ContactedPegIds");
        Assert.That(board.Count, Is.Zero, "合并推出不得计分");

        var nextStep = board.Step();
        Assert.That(nextStep.Events.OfType<MarblePegHitEvent>(), Is.Empty,
            "未脱离新钉前紧接着的物理步不得对新钉重复计分");
    }

    [Test]
    public void Split_ball_with_ignore_peg_id_does_not_immediately_rescore_source_peg()
    {
        var config = MarblePhysicsConfig.Default with { Gravity = 0f };
        var peg = new MarblePegDefinition("split_src", new MarbleVec(180f, 260f), 12f, 4);
        var runtime = new MarbleRuntime(config, [peg]);
        var spec = new MarbleBallSpec(1, 8f);

        // 生成在源钉外侧擦边带内，传入 ignorePegId = "split_src"。
        var spawnPos = new MarbleVec(180f, 260f - (12f + 8f + 0.2f));
        Assert.That(runtime.TrySpawnActive(spec, spawnPos, new MarbleVec(0f, -60f), ignorePegId: "split_src"), Is.True);

        var step = runtime.Step();
        Assert.That(step.Events.OfType<MarblePegHitEvent>(), Is.Empty,
            "分裂源钉登记进 ignorePegId 后，第 0 帧不得原地重复计分");
        Assert.That(runtime.Count, Is.Zero);
    }

    [Test]
    public void Simultaneous_hit_effect_scores_before_expanding_peg_and_merging()
    {
        var config = MarblePhysicsConfig.Default with { Gravity = 0f };
        var expanding = new MarblePegDefinition("exp", new MarbleVec(180f, 260f), 10f, 3,
            new MarblePegEffect("eff.expand", RemainingTriggers: 1, ExpandRadiusOnHit: 12f, BonusPointsOnHit: 5));
        var neighbor = new MarblePegDefinition("nbr", new MarbleVec(206f, 260f), 10f, 2);
        var runtime = new MarbleRuntime(config, [expanding, neighbor]);
        var spec = new MarbleBallSpec(2, 8f);

        // 球一帧内直撞 exp 钉。
        var spawn = new MarbleVec(180f, 260f - (10f + 8f + config.ContactEpsilon + 0.5f));
        Assert.That(runtime.TrySpawnActive(spec, spawn, new MarbleVec(0f, 120f)), Is.True);

        var step = runtime.Step();
        var hit = step.Events.OfType<MarblePegHitEvent>().Single();
        Assert.That(hit.Gained, Is.EqualTo(2 * 3), "命中计分必须发生在撞钉附加效果改点数与合并之前");
        Assert.That(runtime.Pegs, Has.Count.EqualTo(1), "命中后的膨胀效果应触发与相邻钉合并");
        Assert.That(runtime.Pegs[0].Points, Is.EqualTo((3 + 5) + 2), "合并后的新钉包含命中加点与邻钉点数之和");
        Assert.That(step.Events.OfType<MarblePegMergedEvent>().Count(), Is.EqualTo(1));
    }

    #endregion
}
