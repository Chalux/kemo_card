using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Run.Ui.CombatUi.Presentation;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Run;

/// <summary>Run 规格 §14.4：表现队列顺序播放、播放中追加、播完回调、动画异常隔离。</summary>
[TestFixture]
public sealed class CombatPresentationDirectorTests
{
    private sealed class RecordingPlayer : ICombatEventPlayer
    {
        public List<CombatPresentationEvent> Played { get; } = [];
        public Func<CombatPresentationEvent, Task>? OnPlay { get; set; }

        public async Task PlayAsync(CombatPresentationEvent presentationEvent)
        {
            Played.Add(presentationEvent);
            if (OnPlay is not null)
                await OnPlay(presentationEvent);
        }
    }

    [Test]
    public async Task Plays_events_in_order_and_raises_drained()
    {
        var director = new CombatPresentationDirector();
        var player = new RecordingPlayer();
        var drained = 0;
        director.Drained += () => drained++;
        director.Enqueue([new BattleStartedEvent(), new WaveStartedEvent(0), new WaveStartedEvent(1)]);

        await director.PlayAsync(player);

        Assert.That(player.Played, Has.Count.EqualTo(3));
        Assert.That(player.Played[0], Is.TypeOf<BattleStartedEvent>());
        Assert.That(player.Played[1], Is.EqualTo(new WaveStartedEvent(0)));
        Assert.That(player.Played[2], Is.EqualTo(new WaveStartedEvent(1)));
        Assert.That(drained, Is.EqualTo(1));
        Assert.That(director.IsPlaying, Is.False);
        Assert.That(director.PendingCount, Is.Zero);
    }

    [Test]
    public async Task Events_enqueued_during_playback_are_appended_to_the_same_run()
    {
        var director = new CombatPresentationDirector();
        var player = new RecordingPlayer();
        player.OnPlay = evt =>
        {
            if (evt is BattleStartedEvent)
            {
                Assert.That(director.IsPlaying, Is.True);
                director.Enqueue([new WaveStartedEvent(7)]);
            }

            return Task.CompletedTask;
        };
        director.Enqueue([new BattleStartedEvent()]);

        await director.PlayAsync(player);

        Assert.That(player.Played, Has.Count.EqualTo(2));
        Assert.That(player.Played[1], Is.EqualTo(new WaveStartedEvent(7)));
    }

    [Test]
    public async Task Second_play_call_while_playing_returns_immediately()
    {
        var director = new CombatPresentationDirector();
        var gate = new TaskCompletionSource();
        var player = new RecordingPlayer { OnPlay = _ => gate.Task };
        director.Enqueue([new BattleStartedEvent()]);

        var first = director.PlayAsync(player);
        Assert.That(director.IsPlaying, Is.True);

        var second = director.PlayAsync(player);
        Assert.That(second.IsCompleted, Is.True, "并发调用不开第二个循环");

        gate.SetResult();
        await first;
        Assert.That(player.Played, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Player_exception_does_not_stop_the_queue()
    {
        var director = new CombatPresentationDirector();
        var player = new RecordingPlayer
        {
            OnPlay = evt => evt is BattleStartedEvent
                ? throw new InvalidOperationException("boom")
                : Task.CompletedTask,
        };
        director.Enqueue([new BattleStartedEvent(), new WaveStartedEvent(1)]);

        await director.PlayAsync(player);

        Assert.That(player.Played, Has.Count.EqualTo(2), "异常后继续播放下一条");
        Assert.That(director.IsPlaying, Is.False);
    }

    [Test]
    public void Clear_drops_pending_events()
    {
        var director = new CombatPresentationDirector();
        director.Enqueue([new BattleStartedEvent()]);

        director.Clear();

        Assert.That(director.PendingCount, Is.Zero);
    }

    private sealed class BatchRecordingPlayer : ICombatEventPlayer
    {
        public List<CombatPresentationEvent> SingleEvents { get; } = [];
        public List<IReadOnlyList<MarbleFxEvent>> Batches { get; } = [];
        public List<string> Order { get; } = [];
        public Func<IReadOnlyList<MarbleFxEvent>, Task>? OnPlayBatch { get; set; }

        public Task PlayAsync(CombatPresentationEvent presentationEvent)
        {
            SingleEvents.Add(presentationEvent);
            Order.Add(presentationEvent.GetType().Name);
            return Task.CompletedTask;
        }

        public async Task PlayMarbleFxBatchAsync(IReadOnlyList<MarbleFxEvent> batch)
        {
            Batches.Add(batch.ToArray());
            Order.Add($"MarbleFxBatch({batch.Count})");
            if (OnPlayBatch is not null)
                await OnPlayBatch(batch);
        }
    }

    private static MarbleLaserFiredEvent CreateLaser(EMarbleLaserDirection direction) =>
        new(direction, EMarbleLaserWidth.Normal, MarbleColor.Red, new MarbleVec(0f, 0f), new MarbleVec(100f, 100f), []);

    private static MarblePegHitEvent CreatePegHit(string pegId) =>
        new(
            BallId: -1,
            PegId: pegId,
            BallPoints: 1,
            PegPoints: 1,
            Gained: 1.5,
            TotalCount: 1.5,
            Position: new MarbleVec(10f, 10f),
            SourceKind: MarblePegHitSourceKind.Laser,
            SourceId: "laser:7",
            IsHeal: false,
            TotalHealCount: 0d,
            SourceColor: MarbleColor.Red,
            PegColor: MarbleColor.Red);

    [Test]
    public async Task Contiguous_marble_fx_events_are_batched_together()
    {
        var director = new CombatPresentationDirector();
        var player = new BatchRecordingPlayer();
        director.Enqueue(
        [
            new MarbleFxEvent(CreatePegHit("p1")),
            new MarbleFxEvent(CreateLaser(EMarbleLaserDirection.TopLeft)),
            new MarbleFxEvent(CreateLaser(EMarbleLaserDirection.TopRight)),
            new MarbleCalculationRevealEvent(12, 3),
        ]);

        await director.PlayAsync(player);

        Assert.That(player.Batches, Has.Count.EqualTo(1));
        Assert.That(player.Batches[0], Has.Count.EqualTo(3));
        Assert.That(player.Batches[0][0].Event, Is.TypeOf<MarblePegHitEvent>());
        Assert.That(player.Batches[0][1].Event, Is.TypeOf<MarbleLaserFiredEvent>());
        Assert.That(player.Batches[0][2].Event, Is.TypeOf<MarbleLaserFiredEvent>());
        Assert.That(player.Order, Is.EqualTo(new[] { "MarbleFxBatch(3)", nameof(MarbleCalculationRevealEvent) }));
    }

    [Test]
    public async Task Non_contiguous_marble_fx_events_split_into_separate_batches()
    {
        var director = new CombatPresentationDirector();
        var player = new BatchRecordingPlayer();
        director.Enqueue(
        [
            new MarbleFxEvent(CreateLaser(EMarbleLaserDirection.Left)),
            new WaveStartedEvent(1),
            new MarbleFxEvent(CreateLaser(EMarbleLaserDirection.Right)),
            new MarbleFxEvent(CreatePegHit("p2")),
        ]);

        await director.PlayAsync(player);

        Assert.That(player.Batches, Has.Count.EqualTo(2));
        Assert.That(player.Batches[0], Has.Count.EqualTo(1));
        Assert.That(player.Batches[1], Has.Count.EqualTo(2));
        Assert.That(player.Order, Is.EqualTo(new[] { "MarbleFxBatch(1)", nameof(WaveStartedEvent), "MarbleFxBatch(2)" }));
    }

    [Test]
    public async Task Calculation_reveal_waits_for_laser_batch_completion()
    {
        var director = new CombatPresentationDirector();
        var gate = new TaskCompletionSource();
        var player = new BatchRecordingPlayer
        {
            OnPlayBatch = _ => gate.Task,
        };
        director.Enqueue(
        [
            new MarbleFxEvent(CreateLaser(EMarbleLaserDirection.Bottom)),
            new MarbleCalculationRevealEvent(20, 0),
        ]);

        var playTask = director.PlayAsync(player);
        Assert.That(player.Batches, Has.Count.EqualTo(1));
        Assert.That(player.SingleEvents, Is.Empty, "镭射未播完前不得提前播放 Count 计算展示");

        gate.SetResult();
        await playTask;

        Assert.That(player.SingleEvents, Has.Count.EqualTo(1));
        Assert.That(player.SingleEvents[0], Is.TypeOf<MarbleCalculationRevealEvent>());
    }

    [Test]
    public async Task Default_player_falls_back_to_playing_batched_marble_fx_in_order()
    {
        var director = new CombatPresentationDirector();
        var player = new RecordingPlayer();
        var e1 = new MarbleFxEvent(CreatePegHit("p1"));
        var e2 = new MarbleFxEvent(CreateLaser(EMarbleLaserDirection.Top));
        director.Enqueue([e1, e2, new WaveStartedEvent(2)]);

        await director.PlayAsync(player);

        Assert.That(player.Played, Has.Count.EqualTo(3));
        Assert.That(player.Played[0], Is.SameAs(e1));
        Assert.That(player.Played[1], Is.SameAs(e2));
        Assert.That(player.Played[2], Is.EqualTo(new WaveStartedEvent(2)));
    }

    [Test]
    public async Task Marble_fx_batch_exception_does_not_stop_the_queue()
    {
        var director = new CombatPresentationDirector();
        var player = new BatchRecordingPlayer
        {
            OnPlayBatch = _ => throw new InvalidOperationException("laser boom"),
        };
        director.Enqueue(
        [
            new MarbleFxEvent(CreateLaser(EMarbleLaserDirection.Top)),
            new MarbleCalculationRevealEvent(5, 0),
        ]);

        await director.PlayAsync(player);

        Assert.That(player.Batches, Has.Count.EqualTo(1));
        Assert.That(player.SingleEvents, Has.Count.EqualTo(1));
        Assert.That(player.SingleEvents[0], Is.TypeOf<MarbleCalculationRevealEvent>());
        Assert.That(director.IsPlaying, Is.False);
    }
}