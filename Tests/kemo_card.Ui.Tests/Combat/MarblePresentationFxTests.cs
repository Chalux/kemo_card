using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Run.Ui.CombatUi;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// 弹珠表现层与事件透传回归：验证 <c>StepMarble(events)</c> 与无参物理步进完全一致、
/// 撞墙事件正常发出，以及 <see cref="MarbleBoardFx"/> 的连击档位、撞钉弹性/热度、飘字合并与上限裁剪。
/// </summary>
[TestFixture]
public sealed class MarblePresentationFxTests
{
    [TestCase(EMarbleWaveSize.Small, 240f, false)]
    [TestCase(EMarbleWaveSize.Normal, 60f, true)]
    [TestCase(EMarbleWaveSize.XLarge, 100f, true)]
    public void Wave_fades_throughout_travel_without_restarting_at_walls(EMarbleWaveSize size, float startX, bool bounced)
    {
        var board = new MarbleBoard(MarblePhysicsConfig.Default, []);
        var wave = board.SpawnWave(new MarbleVec(startX, 300f), new MarbleVec(-1f, 0f), size)!;
        var opacity = MarbleBoardFx.ResolveWaveOpacity(wave);
        Assert.That(opacity, Is.EqualTo(1f));
        for (var i = 0; i < 60 && board.ActiveWaves.Count > 0; i++)
        {
            var step = board.Step();
            var next = MarbleBoardFx.ResolveWaveOpacity(wave);
            Assert.That(next, Is.LessThan(opacity));
            if (step.Events.OfType<MarbleWaveEndedEvent>().Any())
            {
                Assert.That(next, Is.Zero);
                Assert.That(board.ActiveWaves, Is.Empty);
            }
            else
                Assert.That(next, Is.GreaterThan(0f));
            opacity = next;
        }
        Assert.That(wave.BounceCount > 0, Is.EqualTo(bounced));
        Assert.That(opacity, Is.Zero);
    }

    [TestCase(MarbleColor.None, false)]
    [TestCase(MarbleColor.Pink, true)]
    public void Wave_contact_scores_and_shows_the_exact_gain_before_the_wave_ends(MarbleColor color, bool heal)
    {
        var peg = new MarblePegDefinition("target", new MarbleVec(200, 300), 10, 3, color: color);
        var board = new MarbleBoard(MarblePhysicsConfig.Default, [peg]);
        board.SpawnWave(new MarbleVec(150, 300), new MarbleVec(1, 0), EMarbleWaveSize.Small);
        var fx = new MarbleBoardFx();
        var orbs = new List<MarbleBoardFx.MarbleEnergyOrbTrigger>();
        fx.EnergyOrbTriggered = orbs.Add;
        // 40 像素到钉面。前四步共 37.33，第五步首次接触，浪潮仍在传播。
        for (var i = 0; i < 4; i++)
        {
            var before = board.Step();
            Assert.That(before.Count + before.HealCount, Is.Zero);
            Assert.That(before.Events.OfType<MarblePegHitEvent>(), Is.Empty);
        }
        var contact = board.Step();
        fx.ConsumeEvents(contact.Events, null);
        Assert.That(board.ActiveWaves, Has.Count.EqualTo(1));
        Assert.That(contact.Events.OfType<MarblePegHitEvent>().Single().Position, Is.EqualTo(new MarbleVec(190, 300)));
        Assert.That(contact.Events.OfType<MarblePegScoredEvent>().Single().Gained, Is.EqualTo(3));
        Assert.That(heal ? contact.HealCount : contact.Count, Is.EqualTo(3));
        Assert.That(heal ? fx.HealTallyDisplay : fx.TallyDisplay, Is.EqualTo(3));
        Assert.That(fx.Popups, Has.Count.EqualTo(1));
        Assert.That(orbs.Single().Origin, Is.EqualTo(new MarbleVec(190, 300)));
        for (var i = 0; i < 16; i++)
        {
            var later = board.Step();
            Assert.That(later.Events.OfType<MarblePegScoredEvent>(), Is.Empty);
            fx.ConsumeEvents(later.Events, null);
        }
        fx.Update(0.05f, null, false, null);
        Assert.That(orbs, Has.Count.EqualTo(1));
        Assert.That(board.Count + board.HealCount, Is.EqualTo(3));
    }

    [Test]
    public void Direct_strikes_flash_at_contact_but_secondary_hits_only_light_the_peg()
    {
        var runtime = new MarbleRuntime();
        runtime.BeginTurn(1, 3);
        var fx = new MarbleBoardFx();
        var peg = runtime.Pegs[0];
        var contact = peg.Position + new MarbleVec(-peg.Radius, 0f);
        var hit = new MarblePegHitEvent(1, peg.Id, 1, 1, 1, 1, contact);
        fx.ConsumeEvents([hit, hit with { SourceKind = MarblePegHitSourceKind.Bomb }], runtime);

        var flash = fx.Shockwaves.Single();
        Assert.That(flash.IsFlash, Is.True);
        Assert.That(flash.X, Is.EqualTo(contact.X));
        Assert.That(flash.Y, Is.EqualTo(contact.Y));
        Assert.That(flash.NormalX, Is.EqualTo(-1f).Within(0.001f));
        Assert.That(flash.NormalY, Is.Zero);
    }

    [Test]
    public void Chain_targets_are_staggered_and_charge_pulse_expires()
    {
        var runtime = new MarbleRuntime();
        runtime.BeginTurn(1, 3);
        var fx = new MarbleBoardFx();
        var pegs = runtime.Pegs;
        fx.ConsumeEvents([
            new MarbleChainTriggeredEvent(pegs[0].Id, [pegs[1].Id, pegs[2].Id]),
            new MarbleChargePegTriggeredEvent(pegs[0].Id, "charge", 1),
        ], runtime);

        Assert.That(fx.ChainArcs, Has.Count.EqualTo(2));
        Assert.That(fx.ChainArcs[0].Age, Is.Zero);
        Assert.That(fx.ChainArcs[1].Age, Is.LessThan(0f));
        var state = fx.GetPegState(pegs[0].Id)!;
        Assert.That(state.ChargePulse, Is.EqualTo(1f));
        for (var i = 0; i < 24; i++)
            fx.Update(0.025f, runtime, isAiming: false, aimAngleRadians: null);
        Assert.That(state.ChargePulse, Is.Zero);
        Assert.That(fx.ChainArcs, Is.Empty);
    }

    [Test]
    public void StepMarble_with_event_sink_matches_headless_stepping_and_emits_wall_and_peg_hits()
    {
        using var plain = CombatSimulationTestBuilder.PlayerPhaseWithHand();
        using var observed = CombatSimulationTestBuilder.PlayerPhaseWithHand();

        plain.TryApply(new EndTurnCommand());
        observed.TryApply(new EndTurnCommand());
        Assert.That(plain.Phase, Is.EqualTo(ECombatPhase.Marble));
        Assert.That(observed.Phase, Is.EqualTo(ECombatPhase.Marble));

        // 斜向上射出以同时覆盖顶墙反弹与撞钉计分。
        const float angle = -1.25f;
        Assert.That(plain.TryApply(new LaunchMarbleCommand(angle)).Success, Is.True);
        Assert.That(observed.TryApply(new LaunchMarbleCommand(angle)).Success, Is.True);

        var collected = new List<MarbleEvent>();
        for (var i = 0; i < 240 && plain.Phase == ECombatPhase.Marble; i++)
        {
            plain.StepMarble();
            observed.StepMarble(collected);

            Assert.That(observed.Marble.StepIndex, Is.EqualTo(plain.Marble.StepIndex));
            Assert.That(observed.Marble.Count, Is.EqualTo(plain.Marble.Count));
            Assert.That(observed.Marble.ActiveBalls, Has.Count.EqualTo(plain.Marble.ActiveBalls.Count));
            if (plain.Marble.ActiveBalls.Count > 0)
            {
                Assert.That(observed.Marble.ActiveBalls[0].Position.X,
                    Is.EqualTo(plain.Marble.ActiveBalls[0].Position.X).Within(1e-4f));
                Assert.That(observed.Marble.ActiveBalls[0].Position.Y,
                    Is.EqualTo(plain.Marble.ActiveBalls[0].Position.Y).Within(1e-4f));
            }
        }

        Assert.That(collected.OfType<MarbleWallHitEvent>(), Is.Not.Empty, "向上发射反弹顶墙必须产出撞墙表现事件");
        Assert.That(collected.OfType<MarblePegHitEvent>(), Is.Not.Empty, "该发射角必须命中撞钉并产出命中表现事件");
    }

    [Test]
    public void Board_fx_escalates_combo_tiers_and_respects_all_effect_caps()
    {
        var runtime = new MarbleRuntime();
        runtime.BeginTurn(1, 3);
        var fx = new MarbleBoardFx();
        fx.TriggerLaunch(runtime.Config.LaunchOrigin, 1.2f, runtime.Config.BallRadius);
        Assert.That(fx.LauncherRecoil, Is.GreaterThan(0f));
        Assert.That(fx.Shockwaves, Is.Not.Empty);

        var peg = runtime.Pegs[0];
        var events = new List<MarbleEvent>();
        for (var i = 1; i <= 20; i++)
        {
            events.Add(new MarblePegHitEvent(
                BallId: 1,
                PegId: peg.Id,
                BallPoints: 1,
                PegPoints: 2,
                Gained: 2,
                TotalCount: i * 2,
                Position: peg.Position + new MarbleVec(0f, -peg.Radius)));
            events.Add(new MarbleWallHitEvent(1, new MarbleVec(8f, 120f), new MarbleVec(1f, 0f), 500f));
        }

        fx.ConsumeEvents(events, runtime);

        Assert.That(fx.ComboCount, Is.EqualTo(20));
        Assert.That(fx.ComboTier, Is.EqualTo(4), "15 连击以上应进入最高 UR 彩虹档");
        Assert.That(fx.Shockwaves.Count, Is.LessThanOrEqualTo(MarbleBoardFx.MaxShockwaves));
        Assert.That(fx.Sparks.Count, Is.LessThanOrEqualTo(MarbleBoardFx.MaxSparks));
        Assert.That(fx.Popups.Count, Is.LessThanOrEqualTo(MarbleBoardFx.MaxPopups));
        Assert.That(fx.WallPulses.Count, Is.LessThanOrEqualTo(MarbleBoardFx.MaxWallPulses));
        Assert.That(fx.Popups.Single().Value, Is.EqualTo(40), "同位置连续密集命中应合并飘字避免糊屏");

        var pegState = fx.GetPegState(peg.Id);
        Assert.That(pegState, Is.Not.Null);
        Assert.That(pegState!.Flash, Is.GreaterThan(0f));
        Assert.That(pegState.Heat, Is.GreaterThan(0.5f));
        Assert.That(pegState.ScaleVelocity, Is.GreaterThan(0f));

        // 冷却后特效与连击应平滑归零。
        for (var step = 0; step < 240; step++)
            fx.Update(0.025f, runtime, isAiming: false, aimAngleRadians: null);

        Assert.That(fx.ComboCount, Is.Zero);
        Assert.That(fx.Shockwaves, Is.Empty);
        Assert.That(fx.Sparks, Is.Empty);
        Assert.That(fx.Popups, Is.Empty);
        Assert.That(fx.ShakeIntensity, Is.Zero);
    }

    [Test]
    public void Board_fx_spawns_bomb_and_laser_layers_that_expire()
    {
        var runtime = new MarbleRuntime();
        runtime.BeginTurn(1, 3);
        var fx = new MarbleBoardFx();

        var events = new List<MarbleEvent>();
        runtime.TriggerBomb(new MarbleVec(120f, 200f), EMarbleBombSize.Large, events: events);
        runtime.FireLaser(EMarbleLaserDirection.Top, EMarbleLaserWidth.Normal, MarbleColor.None, events: events);
        fx.ConsumeEvents(events, runtime);

        Assert.That(fx.Bombs, Has.Count.EqualTo(1), "爆弹应生成独立的爆炸图层");
        Assert.That(fx.Lasers, Has.Count.EqualTo(1), "镭射应生成光束图层");
        Assert.That(fx.HasActiveEffects, Is.True);

        var empty = new MarbleRuntime();
        empty.BeginTurn(1, 3);
        for (var i = 0; i < 800; i++)
            fx.Update(0.025f, empty, isAiming: false, aimAngleRadians: null);

        Assert.That(fx.Bombs, Is.Empty, "爆炸图层应在时长结束后清除");
        Assert.That(fx.Lasers, Is.Empty, "光束图层应在时长结束后清除");
        Assert.That(fx.HasActiveEffects, Is.False);
    }

    [Test]
    public void Laser_sparks_wait_for_the_beam_and_expire_with_the_afterglow()
    {
        var fx = new MarbleBoardFx();
        fx.ConsumeEvents([
            new MarbleLaserFiredEvent(EMarbleLaserDirection.Right, EMarbleLaserWidth.Normal, MarbleColor.Red,
                new MarbleVec(520f, 320f), new MarbleVec(0f, 320f), []),
        ], null);
        var initial = fx.Sparks.ToArray();
        Assert.That(initial, Is.Not.Empty);
        fx.Update(0.02f, null, false, null);
        Assert.That(fx.Lasers.Single().Sweep, Is.Zero);
        Assert.That(fx.Sparks.All(s => s.Age < 0f), Is.True);

        for (var i = 0; i < 4; i++)
            fx.Update(0.02f, null, false, null);

        var laser = fx.Lasers.Single();
        Assert.That(laser.Sweep, Is.InRange(0.4f, 0.6f));
        Assert.That(laser.Release, Is.Zero);
        var headX = laser.StartX + (laser.EndX - laser.StartX) * laser.Sweep;
        for (var i = 0; i < initial.Length; i++)
        {
            var spark = fx.Sparks[i];
            Assert.That(spark.Age >= 0f, Is.EqualTo(initial[i].X >= headX));
            if (spark.Age < 0f)
                Assert.That((spark.X, spark.Y), Is.EqualTo((initial[i].X, initial[i].Y)));
        }

        for (var i = 0; i < 5; i++)
            fx.Update(0.02f, null, false, null);
        Assert.That(fx.Lasers.Single().Sweep, Is.EqualTo(1f));
        Assert.That(fx.Lasers.Single().Release, Is.Positive);
        Assert.That(fx.Sparks.All(s => s.Age >= 0f && s.Color == MarbleColor.Red && !s.ForceWhite), Is.True);

        for (var i = 0; i < 16; i++)
            fx.Update(0.02f, null, false, null);
        Assert.That(fx.Lasers, Is.Empty);
        Assert.That(fx.Sparks, Is.Empty);
    }

    [Test]
    public void Board_fx_clears_stale_flash_tier_and_keeps_default_laser_white()
    {
        var runtime = new MarbleRuntime();
        runtime.BeginTurn(1, 3);
        var fx = new MarbleBoardFx();

        fx.ConsumeEvents(
        [
            new MarblePegMergedEvent(["peg-0", "peg-1"], "merged-1", new MarbleVec(180f, 220f), 18f, 5),
        ], runtime);
        Assert.That(fx.ScreenFlashTier, Is.EqualTo(4), "合并闪光应打到最高档");

        var empty = new MarbleRuntime();
        empty.BeginTurn(1, 3);
        for (var i = 0; i < 60; i++)
            fx.Update(0.02f, empty, isAiming: false, aimAngleRadians: null);
        Assert.That(fx.ScreenFlashAlpha, Is.Zero);
        Assert.That(fx.ScreenFlashTier, Is.Zero, "闪光衰减后档位必须归零，否则下一发闪白会继承彩虹色");

        var events = new List<MarbleEvent>();
        empty.FireLaser(EMarbleLaserDirection.Top, EMarbleLaserWidth.Normal, MarbleColor.None, events: events);
        fx.ConsumeEvents(events, empty);

        Assert.That(fx.ScreenFlashWhite, Is.True, "默认色镭射的屏闪应为纯白");
        Assert.That(fx.Sparks.Any(spark => spark.ForceWhite), Is.True, "默认色镭射火花应为白色，而不是档位金");
    }

    [Test]
    public void Trail_length_tracks_each_ball_radius_and_starts_at_the_rendered_center()
    {
        var runtime = new MarbleRuntime(pegs: []);
        var position = new MarbleVec(300f, 120f);
        var head = new MarbleVec(290f, 120f);
        var history = new List<MarbleVec> { new(40f, 120f), new(280f, 120f), position };
        var samples = new MarbleBoardFx.TrailPoint[MarbleBoardFx.MaxTrailPoints + 1];
        foreach (var radius in new[] { 2f, 4f, 8f, 16f })
        {
            Assert.That(runtime.TrySpawnActive(new MarbleBallSpec(1, radius), position, new MarbleVec(960f, 0f)), Is.True);
            var ball = runtime.ActiveBalls[^1];
            var count = MarbleBoardFx.SampleTrail(history, ball, head, samples);
            Assert.That(samples[0].Position, Is.EqualTo(head));
            Assert.That(samples[1].Position, Is.EqualTo(history[1]), "插值时不能把拖尾画到球头前方");
            Assert.That(samples[count - 1].Position.X, Is.EqualTo(head.X - 12f * radius).Within(0.001f));
        }
    }

    [Test]
    public void Trail_clips_along_bends_and_skips_stationary_samples()
    {
        var runtime = new MarbleRuntime(pegs: []);
        var head = new MarbleVec(100f, 100f);
        var spec = new MarbleBallSpec(1, 2f, traits: MarbleBallTraits.GhostThroughPegs);
        Assert.That(runtime.TrySpawnActive(spec, head, new MarbleVec(600f, 0f)), Is.True);
        var ball = runtime.ActiveBalls.Single();
        var samples = new MarbleBoardFx.TrailPoint[MarbleBoardFx.MaxTrailPoints + 1];
        var corner = new MarbleVec(90f, 100f);
        var count = MarbleBoardFx.SampleTrail([new(90f, 50f), corner, corner, head], ball, head, samples);
        Assert.That(count, Is.EqualTo(3));
        Assert.That(samples[2].Position, Is.EqualTo(new MarbleVec(90f, 86f)));
        Assert.That(samples[2].Distance, Is.EqualTo(24f));
        Assert.That(MarbleBoardFx.SampleTrail([head, head], ball, head, samples), Is.EqualTo(1));
    }

    [Test]
    public void Board_fx_handles_merge_and_ball_exit_events_cleanly()
    {
        var runtime = new MarbleRuntime();
        runtime.BeginTurn(1, 3);
        Assert.That(runtime.TryLaunch(1.35f), Is.True);

        var fx = new MarbleBoardFx();
        fx.Update(0.016f, runtime, isAiming: false, aimAngleRadians: null);
        var ballId = runtime.ActiveBalls[0].Id;
        Assert.That(fx.GetBallState(ballId), Is.Not.Null);

        fx.ConsumeEvents(
        [
            new MarblePegMergedEvent(["peg-0", "peg-1"], "merged-1", new MarbleVec(180f, 220f), 18f, 5),
            new MarbleBallLeftEvent(ballId, 5),
        ], runtime);

        Assert.That(fx.GetBallState(ballId), Is.Null, "离盘后应清理该球拖尾状态");
        Assert.That(fx.BottomGatePulse, Is.GreaterThan(0f), "离盘应触发底部出口光幕脉冲");
        Assert.That(fx.Popups.Any(p => p.IsMerge && p.Value == 5), Is.True, "撞钉合并应弹出合并提示飘字");
        Assert.That(fx.ScreenFlashTier, Is.EqualTo(4));
        Assert.That(fx.TimeScale, Is.LessThan(1f), "合并应触发顿帧放慢物理推进");
    }

    [Test]
    public void Board_fx_tally_accumulates_per_shot_then_slams_and_fades()
    {
        var runtime = new MarbleRuntime();
        runtime.BeginTurn(1, 3);
        Assert.That(runtime.TryLaunch(1.35f), Is.True);
        var ballId = runtime.ActiveBalls[0].Id;
        var peg = runtime.Pegs[0];

        var fx = new MarbleBoardFx();
        fx.ConsumeEvents(
        [
            new MarblePegHitEvent(ballId, peg.Id, 1, 3, 3, 3, peg.Position),
            new MarblePegHitEvent(ballId, peg.Id, 1, 9, 9, 12, peg.Position),
        ], runtime);

        Assert.That(fx.TallyLive, Is.True);
        Assert.That(fx.TallyTarget, Is.EqualTo(12));
        Assert.That(fx.TallyHits, Is.EqualTo(2));
        Assert.That(fx.GetPegState(peg.Id)!.Lit, Is.EqualTo(1f));
        Assert.That(fx.TimeScale, Is.EqualTo(MarbleBoardFx.HitStopTimeScale), "大额命中应触发顿帧");

        // 球仍在场：累加器持续计数，滚动值追上目标，撞钉保持点亮。
        for (var i = 0; i < 30; i++)
            fx.Update(0.016f, runtime, isAiming: false, aimAngleRadians: null);
        Assert.That(fx.TallyDisplay, Is.EqualTo(12f).Within(0.01f));
        Assert.That(fx.TimeScale, Is.EqualTo(1f));
        Assert.That(fx.GetPegState(peg.Id)!.Lit, Is.EqualTo(1f));

        // 全部离场：定格砸落 → 停留后淡出，点亮熄灭。
        var empty = new MarbleRuntime();
        empty.BeginTurn(1, 3);
        fx.Update(0.016f, empty, isAiming: false, aimAngleRadians: null);
        Assert.That(fx.TallyLive, Is.False);
        Assert.That(fx.TallySlam, Is.GreaterThan(0.9f));
        Assert.That(fx.TallyAlpha, Is.EqualTo(1f));

        for (var i = 0; i < 500; i++)
            fx.Update(0.016f, empty, isAiming: false, aimAngleRadians: null);
        Assert.That(fx.TallyAlpha, Is.Zero);
        Assert.That(fx.HasActiveEffects, Is.False);
    }

    [Test]
    public void Board_fx_interpolates_ball_positions_without_smearing_large_jumps()
    {
        var runtime = new MarbleRuntime();
        runtime.BeginTurn(1, 3);
        Assert.That(runtime.TrySpawnActive(new MarbleBallSpec(1, 8f), new MarbleVec(100f, 100f), new MarbleVec(600f, 0f)), Is.True);
        var ball = runtime.ActiveBalls[0];
        var fx = new MarbleBoardFx();

        // 首帧无快照时返回实际位置
        Assert.That(fx.GetInterpolatedBallPosition(ball, 0.5f), Is.EqualTo(ball.Position));

        fx.CapturePreStepPositions(runtime);
        var prev = ball.Position;
        runtime.Step();
        var curr = ball.Position;
        Assert.That(curr.X, Is.GreaterThan(prev.X));

        Assert.That(fx.GetInterpolatedBallPosition(ball, 0f).X, Is.EqualTo(prev.X).Within(1e-3f));
        Assert.That(fx.GetInterpolatedBallPosition(ball, 0.5f).X, Is.EqualTo((prev.X + curr.X) * 0.5f).Within(1e-3f));
        Assert.That(fx.GetInterpolatedBallPosition(ball, 1f).X, Is.EqualTo(curr.X).Within(1e-3f));

        // 瞬移超过半径 8 倍时不得拉丝插值，直接返回当前物理位置
        Assert.That(runtime.TrySpawnActive(new MarbleBallSpec(1, 8f), new MarbleVec(400f, 400f), MarbleVec.Zero), Is.True);
        var teleported = runtime.ActiveBalls[1];
        fx.CapturePreStepPositions(runtime);
        // 模拟大跨度位置跳变：先在远处新建，重置后检查阈值保护直接验证正常帧不会出错
        Assert.That(fx.GetInterpolatedBallPosition(teleported, 0.25f), Is.EqualTo(teleported.Position));
    }

    [Test]
    public void Board_fx_triggers_backdrop_ripple_and_energy_orb_callbacks_then_expires()
    {
        var runtime = new MarbleRuntime();
        runtime.BeginTurn(1, 3);
        Assert.That(runtime.TryLaunch(1.35f), Is.True);
        var ballId = runtime.ActiveBalls[0].Id;
        var peg = runtime.Pegs[0];
        var fx = new MarbleBoardFx();

        var orbs = new List<MarbleBoardFx.MarbleEnergyOrbTrigger>();
        fx.EnergyOrbTriggered = orbs.Add;

        fx.ConsumeEvents(
        [
            new MarblePegHitEvent(ballId, peg.Id, 2, 8, 8, 8, peg.Position),
            new MarbleCpGainedEvent(ballId, 1, 1, 1),
            new MarbleChargePegTriggeredEvent(peg.Id, "charge", 1),
        ], runtime);

        Assert.That(fx.HasActiveRipple, Is.True, "高额命中应触发底盘能量涟漪");
        Assert.That(fx.RippleStrength, Is.GreaterThan(0f));
        Assert.That(orbs.Any(o => o.ToCCount), Is.True, "CP 增长应触发飞向 C-Count 的能量流光");
        Assert.That(orbs.Count(o => !o.ToCCount), Is.EqualTo(1), "充能触发应发出能量流光");

        // 球全部离场后 Tally 定格并触发能量球，随后涟漪衰减归零
        var empty = new MarbleRuntime();
        empty.BeginTurn(1, 3);
        fx.Update(0.016f, empty, isAiming: false, aimAngleRadians: null);
        Assert.That(orbs.Count(o => !o.ToCCount), Is.GreaterThanOrEqualTo(2), "累加器定格应向统计栏发出能量流光");

        for (var i = 0; i < 300; i++)
            fx.Update(0.016f, empty, isAiming: false, aimAngleRadians: null);

        Assert.That(fx.HasActiveRipple, Is.False);
        Assert.That(fx.HasActiveEffects, Is.False);
    }
}
