using KemoCard.Mod.Combat.Marble;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// 弹珠三层组合重构的契约与回归测试：
/// 1) 值对象不变量（<see cref="MarbleLifetime"/> / <see cref="MarbleStrikeCounters"/>）；
/// 2) 物理体与特殊碰撞物分层（<see cref="MarblePhysicsBody"/> / <see cref="MarbleSpecialObject"/>）；
/// 3) 弹珠效果管线（<see cref="IMarbleBallEffect"/>）的防御性克隆、全生命周期回调与预测扩展。
/// </summary>
[TestFixture]
public sealed class MarbleCompositionArchitectureTests
{
    private static MarblePhysicsConfig QuietConfig() => MarblePhysicsConfig.Default with
    {
        Gravity = 0f,
        PegRestitution = 1f,
        WallRestitution = 1f,
        DefaultCpThreshold = 9999,
        DefaultScpThreshold = 9999,
        PegRadiusGrowthOnHit = 0f,
    };

    [Test]
    public void Lifetime_tracks_void_origin_and_never_overwrites_explicit_duration()
    {
        var voidLife = new MarbleLifetime(null);
        voidLife.ApplyVoidDefault(5f);
        Assert.That(voidLife.DurationSeconds, Is.EqualTo(5f));
        Assert.That(voidLife.IsFromVoid, Is.True);
        Assert.That(voidLife.InheritableDurationSeconds, Is.Null);

        voidLife.ApplyVoidDefault(9f);
        Assert.That(voidLife.DurationSeconds, Is.EqualTo(9f), "虚无默认值可被刷新");
        Assert.That(voidLife.IsFromVoid, Is.True);

        voidLife.ClearVoidDefault();
        Assert.That(voidLife.DurationSeconds, Is.Null);
        Assert.That(voidLife.IsFromVoid, Is.False);

        var explicitLife = new MarbleLifetime(4f);
        explicitLife.ApplyVoidDefault(10f);
        Assert.That(explicitLife.DurationSeconds, Is.EqualTo(4f), "虚无默认值不得覆盖显式生命周期");
        Assert.That(explicitLife.IsFromVoid, Is.False);
        Assert.That(explicitLife.InheritableDurationSeconds, Is.EqualTo(4f));

        explicitLife.ClearVoidDefault();
        Assert.That(explicitLife.DurationSeconds, Is.EqualTo(4f), "关闭虚无不得清除显式生命周期");

        explicitLife.Advance(3f);
        Assert.That(explicitLife.AgeSeconds, Is.EqualTo(3f));
        Assert.That(explicitLife.RemainingSeconds, Is.EqualTo(1f));
        Assert.That(explicitLife.IsExpired, Is.False);

        explicitLife.Advance(5f);
        Assert.That(explicitLife.AgeSeconds, Is.EqualTo(4f), "年龄钳制在总时长内");
        Assert.That(explicitLife.RemainingSeconds, Is.EqualTo(0f));
        Assert.That(explicitLife.IsExpired, Is.True);

        voidLife.ApplyVoidDefault(6f);
        voidLife.Override(2f);
        Assert.That(voidLife.DurationSeconds, Is.EqualTo(2f));
        Assert.That(voidLife.IsFromVoid, Is.False);
        Assert.That(voidLife.InheritableDurationSeconds, Is.EqualTo(2f));
    }

    [Test]
    public void Strike_counters_progress_and_predict_cp_and_scp_consistently()
    {
        var counters = new MarbleStrikeCounters();
        var cpGains = new List<int>();
        for (var i = 0; i < 7; i++)
        {
            Assert.That(counters.WillTriggerCpOnNextStrike(1), Is.True);
            counters.RecordPhysicalStrike();
            Assert.That(counters.TryConsumeCpTrigger(1, out var triggerCount, out var gain), Is.True);
            Assert.That(triggerCount, Is.EqualTo(i + 1));
            cpGains.Add(gain);
        }
        Assert.That(cpGains, Is.EqualTo(new[] { 1, 2, 4, 8, 16, 32, 32 }));

        var scpCounters = new MarbleStrikeCounters();
        var expectedTiers = new[]
        {
            EMarbleBombSize.Small,
            EMarbleBombSize.Normal,
            EMarbleBombSize.Large,
            EMarbleBombSize.XLarge,
            EMarbleBombSize.XXLarge,
            EMarbleBombSize.Intense,
            EMarbleBombSize.Small,
        };
        foreach (var expected in expectedTiers)
        {
            Assert.That(scpCounters.PredictScpBombOnNextStrike(1), Is.EqualTo(expected));
            scpCounters.RecordPhysicalStrike();
            Assert.That(scpCounters.TryConsumeScpTrigger(1, out var actual), Is.True);
            Assert.That(actual, Is.EqualTo(expected));
        }
    }

    [Test]
    public void Special_objects_are_distinct_from_balls_use_positive_ids_and_recycle_on_expiry_and_stuck()
    {
        var config = QuietConfig() with { StuckWindowSeconds = 0.2f, StuckWarningSeconds = 0.1f };
        var board = new MarbleBoard(config, Array.Empty<MarblePegDefinition>());

        Assert.That(board.TrySpawnSpecialObject(
            new MarbleSpecialObjectSpec(2, 5f, MarbleColor.Green, lifetimeSeconds: 0.1f),
            new MarbleVec(180f, 200f),
            new MarbleVec(100f, 0f)), Is.True);
        Assert.That(board.TrySpawnSpecialObject(
            new MarbleSpecialObjectSpec(3, 5f, MarbleColor.Yellow),
            new MarbleVec(320f, 200f),
            MarbleVec.Zero), Is.True);

        Assert.That(board.ActiveBalls, Is.Empty);
        Assert.That(board.SpecialObjects, Has.Count.EqualTo(2));
        Assert.That(board.SpecialObjects[0], Is.InstanceOf<MarbleSpecialObject>());
        Assert.That(board.SpecialObjects[0].Id, Is.GreaterThan(0));
        Assert.That(board.SpecialObjects[1].Id, Is.EqualTo(board.SpecialObjects[0].Id + 1));

        var events = new List<MarbleEvent>();
        for (var i = 0; i < 40 && board.SpecialObjects.Count > 0; i++)
            events.AddRange(board.Step().Events);

        var removed = events.OfType<MarbleSpecialObjectRemovedEvent>().ToArray();
        Assert.That(removed.Select(e => e.Reason), Is.EquivalentTo(new[]
        {
            MarbleBodyRemovalReason.Expired,
            MarbleBodyRemovalReason.Stuck,
        }));
    }

    [Test]
    public void Forecast_clone_isolates_state_and_skips_motion_window_allocation()
    {
        var board = new MarbleBoard(QuietConfig(), Array.Empty<MarblePegDefinition>());
        Assert.That(board.TrySpawnActive(
            new MarbleBallSpec(1, 8f),
            new MarbleVec(260f, 200f),
            new MarbleVec(10f, 20f)), Is.True);
        var ball = board.ActiveBalls.Single();
        ball.Body.TryRegisterContact("peg-a");

        var probe = ball.Body.CloneForForecast();
        Assert.That(probe.Motion, Is.Null, "预测轻量副本不得分配 MarbleMotionWindow");
        Assert.That(probe.ContactedPegIds, Is.EquivalentTo(new[] { "peg-a" }));

        probe.Position = new MarbleVec(10f, 10f);
        probe.Velocity = new MarbleVec(99f, 99f);
        probe.TryRegisterContact("peg-b");

        Assert.That(ball.Position, Is.EqualTo(new MarbleVec(260f, 200f)));
        Assert.That(ball.Velocity, Is.EqualTo(new MarbleVec(10f, 20f)));
        Assert.That(ball.ContactedPegIds, Is.EquivalentTo(new[] { "peg-a" }));
    }

    [Test]
    public void Reusing_spec_with_stateful_effects_never_shares_mutable_state_between_balls()
    {
        var chainSpec = new MarbleChainSpec(remainingCharges: 1, targetCount: 1);
        var spawnSpec = new MarblePegSpawnSpec(Count: 1, Points: 1, Speed: 100f, LifetimeSeconds: 1f);
        var sharedSpec = new MarbleBallSpec(
            1,
            8f,
            MarbleColor.Red,
            effects:
            [
                new MarbleBallChainEffect(chainSpec),
                new MarbleBallFirstHitSpawnEffect(spawnSpec),
            ]);

        // 修改外部传入的 spec 不应影响已构造的 MarbleBallSpec。
        chainSpec.RemainingCharges = 0;

        var board = new MarbleBoard(
            QuietConfig(),
            [
                new MarblePegDefinition("p0", new MarbleVec(200f, 300f), 12f, 1, color: MarbleColor.Blue),
                new MarblePegDefinition("p1", new MarbleVec(400f, 300f), 12f, 1, color: MarbleColor.Blue),
            ]);
        Assert.That(board.TrySpawnActive(sharedSpec, new MarbleVec(140f, 300f), new MarbleVec(300f, 0f)), Is.True);
        Assert.That(board.TrySpawnActive(sharedSpec, new MarbleVec(140f, 300f), new MarbleVec(0f, 0f)), Is.True);

        var first = board.ActiveBalls[0];
        var second = board.ActiveBalls[1];
        var firstChain = first.Effects.OfType<MarbleBallChainEffect>().Single();
        var secondChain = second.Effects.OfType<MarbleBallChainEffect>().Single();
        Assert.That(firstChain.Spec.RemainingCharges, Is.EqualTo(1));
        Assert.That(secondChain.Spec.RemainingCharges, Is.EqualTo(1));

        for (var i = 0; i < 30 && first.PhysicalStrikeCount == 0; i++)
            board.Step();

        Assert.That(firstChain.IsExhausted, Is.True, "第一颗球的连锁次数已消耗");
        Assert.That(first.Effects.OfType<MarbleBallFirstHitSpawnEffect>().Single().IsConsumed, Is.True);
        Assert.That(secondChain.IsExhausted, Is.False, "第二颗球必须持有独立效果副本");
        Assert.That(second.Effects.OfType<MarbleBallFirstHitSpawnEffect>().Single().IsConsumed, Is.False);
    }

    [Test]
    public void Custom_ball_effect_receives_lifecycle_callbacks_forecasts_bomb_and_supports_adding_effects()
    {
        var log = new List<string>();
        var activeLog = new List<string>();
        var custom = new RecordingBallEffect(log, EMarbleBombSize.Large, addSecondaryOnStrike: true);
        var persistent = new RecordingBallEffect(activeLog, forecastBomb: null, addSecondaryOnStrike: false, exhaustOnStrike: false);

        var runtime = new MarbleRuntime(
            QuietConfig() with { Gravity = 900f },
            [new MarblePegDefinition("p0", new MarbleVec(270f, 220f), 16f, 1, color: MarbleColor.Red)]);
        runtime.BeginTurn(1, 3);
        Assert.That(runtime.AddEffectToQueuedBalls(custom), Is.True);
        Assert.That(runtime.AddEffectToQueuedBalls(persistent), Is.True);
        Assert.That(runtime.TryLaunch(MathF.PI * 0.5f), Is.True);

        var ball = runtime.ActiveBalls.Single();
        Assert.That(runtime.TryForecastNextStrike(ball, 60, out var forecast), Is.True);
        Assert.That(forecast.TriggersBomb, Is.True);
        Assert.That(forecast.BombSize, Is.EqualTo(EMarbleBombSize.Large));

        for (var i = 0; i < 400 && runtime.ActiveBalls.Count > 0; i++)
            runtime.Step();

        Assert.That(runtime.ActiveBalls, Is.Empty);
        Assert.That(log, Does.Contain("collision"));
        Assert.That(log, Does.Contain("strike"));
        Assert.That(log, Does.Contain("step"));
        Assert.That(log, Does.Not.Contain("removed:LeftBoard"), "耗尽后的效果不再接收后续回调");
        Assert.That(log.Count(x => x == "strike"), Is.EqualTo(1), "耗尽后不再触发");
        Assert.That(log, Does.Contain("secondary-added"));
        Assert.That(log, Does.Contain("secondary-step"));
        Assert.That(activeLog, Does.Contain("removed:LeftBoard"));
    }

    [Test]
    public void Custom_ball_effect_receives_expired_and_stuck_removal_reasons()
    {
        var expiredLog = new List<string>();
        var stuckLog = new List<string>();
        var config = QuietConfig() with { StuckWindowSeconds = 0.2f, StuckWarningSeconds = 0.1f };
        var runtime = new MarbleRuntime(config, Array.Empty<MarblePegDefinition>());

        Assert.That(runtime.TrySpawnActive(
            new MarbleBallSpec(1, 8f, lifetimeSeconds: 0.08f, effects: [new RecordingBallEffect(expiredLog, null, false, exhaustOnStrike: false)]),
            new MarbleVec(200f, 200f),
            new MarbleVec(50f, 0f)), Is.True);
        Assert.That(runtime.TrySpawnActive(
            new MarbleBallSpec(1, 8f),
            new MarbleVec(320f, 200f),
            MarbleVec.Zero), Is.True);
        Assert.That(runtime.AddEffectToActiveBalls(new RecordingBallEffect(stuckLog, null, false, exhaustOnStrike: false)), Is.EqualTo(2));

        for (var i = 0; i < 40 && runtime.ActiveBalls.Count > 0; i++)
            runtime.Step();

        Assert.That(expiredLog, Does.Contain("removed:Expired"));
        Assert.That(stuckLog, Does.Contain("removed:Expired"));
        Assert.That(stuckLog, Does.Contain("removed:Stuck"));
    }

    [Test]
    public void First_hit_spawn_triggers_on_peg_strike_for_ghost_ball_and_only_once()
    {
        var spawnSpec = new MarblePegSpawnSpec(Count: 2, Points: 1, Speed: 120f, LifetimeSeconds: 2f);
        var board = new MarbleBoard(
            QuietConfig(),
            [
                new MarblePegDefinition("p0", new MarbleVec(200f, 300f), 12f, 1, color: MarbleColor.Blue),
                new MarblePegDefinition("p1", new MarbleVec(320f, 300f), 12f, 1, color: MarbleColor.Blue),
            ]);

        var spec = new MarbleBallSpec(
            1,
            8f,
            MarbleColor.Red,
            traits: MarbleBallTraits.GhostThroughPegs | MarbleBallTraits.IgnoreGravity,
            effects: [new MarbleBallFirstHitSpawnEffect(spawnSpec)]);
        Assert.That(board.TrySpawnActive(spec, new MarbleVec(140f, 300f), new MarbleVec(300f, 0f)), Is.True);
        var ball = board.ActiveBalls.Single();

        for (var i = 0; i < 60 && ball.PhysicalStrikeCount < 2; i++)
            board.Step();

        Assert.That(ball.PhysicalStrikeCount, Is.EqualTo(2), "幽体弹珠应依次穿过两枚撞钉");
        Assert.That(ball.HasActiveEffect<MarbleBallFirstHitSpawnEffect>(), Is.False, "首次撞钉附魔应已消耗");
        Assert.That(board.SpecialObjects, Has.Count.EqualTo(2), "仅首次撞钉触发一次生成");
    }

    [Test]
    public void Void_field_updates_and_clears_special_objects_consistently_with_balls()
    {
        var board = new MarbleBoard(QuietConfig(), Array.Empty<MarblePegDefinition>());
        Assert.That(board.TrySpawnSpecialObject(
            new MarbleSpecialObjectSpec(1, 6f, MarbleColor.Green),
            new MarbleVec(200f, 650f),
            MarbleVec.Zero), Is.True);
        Assert.That(board.TrySpawnSpecialObject(
            new MarbleSpecialObjectSpec(1, 6f, MarbleColor.Yellow, lifetimeSeconds: 4f),
            new MarbleVec(260f, 650f),
            MarbleVec.Zero), Is.True);

        var voidSpecial = board.SpecialObjects[0];
        var explicitSpecial = board.SpecialObjects[1];

        board.SetVoidField(active: true, floorY: 500f, ballLifetimeSeconds: 9f);
        Assert.That(voidSpecial.Position.Y, Is.LessThanOrEqualTo(500f - voidSpecial.Radius));
        Assert.That(explicitSpecial.Position.Y, Is.LessThanOrEqualTo(500f - explicitSpecial.Radius));
        Assert.That(voidSpecial.LifetimeSeconds, Is.EqualTo(9f));
        Assert.That(explicitSpecial.LifetimeSeconds, Is.EqualTo(4f), "显式生命周期不应被虚无默认值覆盖");

        board.MoveVoidFloor(420f);
        Assert.That(voidSpecial.Position.Y, Is.LessThanOrEqualTo(420f - voidSpecial.Radius));
        Assert.That(explicitSpecial.Position.Y, Is.LessThanOrEqualTo(420f - explicitSpecial.Radius));

        board.SetVoidField(active: false, floorY: 0f, ballLifetimeSeconds: 0f);
        Assert.That(voidSpecial.LifetimeSeconds, Is.Null, "关闭虚无应清除自动赋予的生命周期");
        Assert.That(explicitSpecial.LifetimeSeconds, Is.EqualTo(4f), "关闭虚无不应清除显式生命周期");
    }

    [Test]
    public void OnRemoved_sees_removed_ball_already_excluded_and_can_spawn_at_active_ball_cap()
    {
        var config = QuietConfig() with { MaxActiveBalls = 1 };
        var board = new MarbleBoard(config, Array.Empty<MarblePegDefinition>());
        var removedSawSelf = true;
        var replacementSpawned = false;

        var effect = new SpawnOnRemoveEffect(ctx =>
        {
            removedSawSelf = ctx.Board.ActiveBalls.Any(b => b.Id == ctx.Ball.Id);
            replacementSpawned = ctx.Board.TrySpawnActive(
                new MarbleBallSpec(2, 8f, MarbleColor.Blue),
                new MarbleVec(260f, 200f),
                new MarbleVec(50f, 0f));
        });

        Assert.That(board.TrySpawnActive(
            new MarbleBallSpec(1, 8f, lifetimeSeconds: 0.05f, effects: [effect]),
            new MarbleVec(200f, 200f),
            new MarbleVec(50f, 0f)), Is.True);

        var originalId = board.ActiveBalls.Single().Id;
        for (var i = 0; i < 10 && board.ActiveBalls.Any(b => b.Id == originalId); i++)
            board.Step();

        Assert.That(removedSawSelf, Is.False, "OnRemoved 执行时离场球应已从 ActiveBalls 移除");
        Assert.That(replacementSpawned, Is.True, "达到 MaxActiveBalls 上限时 OnRemoved 内仍应能生成替补球");
        Assert.That(board.ActiveBalls, Has.Count.EqualTo(1));
        Assert.That(board.ActiveBalls.Single().Id, Is.Not.EqualTo(originalId));
    }

    [Test]
    public void Forecast_effect_bomb_selects_largest_non_exhausted_bomb_size()
    {
        var board = new MarbleBoard(
            QuietConfig(),
            [new MarblePegDefinition("p0", new MarbleVec(260f, 300f), 12f, 1, color: MarbleColor.Red)]);
        var spec = new MarbleBallSpec(
            1,
            8f,
            MarbleColor.Red,
            effects:
            [
                new MarbleBallBombEffect(EMarbleBombSize.Small),
                new MarbleBallBombEffect(EMarbleBombSize.Large),
            ]);
        Assert.That(board.TrySpawnActive(spec, new MarbleVec(260f, 200f), new MarbleVec(0f, 300f)), Is.True);

        var ball = board.ActiveBalls.Single();
        Assert.That(board.TryForecastNextStrike(ball, 60, out var forecast), Is.True);
        Assert.That(forecast.TriggersBomb, Is.True);
        Assert.That(forecast.BombSize, Is.EqualTo(EMarbleBombSize.Large));
    }

    private sealed class SpawnOnRemoveEffect(Action<MarbleBallEffectContext> onRemoved) : IMarbleBallEffect
    {
        public IMarbleBallEffect Clone() => this;

        public void OnRemoved(in MarbleBallEffectContext context, MarbleBodyRemovalReason reason) =>
            onRemoved(context);
    }

    private sealed class RecordingBallEffect : IMarbleBallEffect
    {
        private readonly List<string> _log;
        private readonly EMarbleBombSize? _forecastBomb;
        private readonly bool _addSecondaryOnStrike;
        private readonly bool _exhaustOnStrike;
        private bool _exhausted;

        public RecordingBallEffect(
            List<string> log,
            EMarbleBombSize? forecastBomb,
            bool addSecondaryOnStrike,
            bool exhaustOnStrike = true)
        {
            _log = log;
            _forecastBomb = forecastBomb;
            _addSecondaryOnStrike = addSecondaryOnStrike;
            _exhaustOnStrike = exhaustOnStrike;
        }

        public bool IsExhausted => _exhausted;

        public IMarbleBallEffect Clone() =>
            new RecordingBallEffect(_log, _forecastBomb, _addSecondaryOnStrike, _exhaustOnStrike);

        public void OnCollision(in MarbleBallCollisionEffectContext context) =>
            _log.Add("collision");

        public void OnPegStrike(in MarbleBallPegStrikeEffectContext context)
        {
            _log.Add("strike");
            if (_addSecondaryOnStrike)
            {
                context.Ball.AddEffect(new MarkerEffect(_log));
                _log.Add("secondary-added");
            }
            if (_exhaustOnStrike)
                _exhausted = true;
        }

        public void OnStepFinished(in MarbleBallEffectContext context, float deltaSeconds) =>
            _log.Add("step");

        public void OnRemoved(in MarbleBallEffectContext context, MarbleBodyRemovalReason reason) =>
            _log.Add($"removed:{reason}");

        public EMarbleBombSize? ForecastBombOnNextStrike(MarbleBall ball) => _forecastBomb;
    }

    private sealed class MarkerEffect(List<string> log) : IMarbleBallEffect
    {
        public IMarbleBallEffect Clone() => new MarkerEffect(log);

        public void OnStepFinished(in MarbleBallEffectContext context, float deltaSeconds) =>
            log.Add("secondary-step");
    }
}
