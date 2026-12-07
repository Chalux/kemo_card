using KemoCard.Mod.Combat.Marble;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class MarbleNewMechanicsTests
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
    public void Cp_threshold_offset_and_non_ball_hits_do_not_increment_cp()
    {
        var cfg = MarblePhysicsConfig.Default with { DefaultCpThreshold = 6, PegRadiusGrowthOnHit = 0f };
        var pegs = new[]
        {
            new MarblePegDefinition("p0", new MarbleVec(260f, 200f), 12f, 1, color: MarbleColor.Blue),
            new MarblePegDefinition("p1", new MarbleVec(260f, 260f), 12f, 1, color: MarbleColor.Blue),
            new MarblePegDefinition("p2", new MarbleVec(260f, 320f), 12f, 1, color: MarbleColor.Blue),
            new MarblePegDefinition("p3", new MarbleVec(260f, 380f), 12f, 1, color: MarbleColor.Blue),
        };
        var board = CreateTestBoard(pegs, cfg);
        board.CpThresholdOffset = -2; // 阈值降至 4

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
        var ballSpec = new MarbleBallSpec(1, 8f, MarbleColor.None, [new MarbleChainSpec(1, 2, EMarbleChainTargetFilter.Color, MarbleColor.Yellow)]);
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
}
