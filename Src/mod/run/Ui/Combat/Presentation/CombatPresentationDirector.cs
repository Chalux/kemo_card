using KemoCard.Frame.Logging;
using KemoCard.Mod.Combat.Presentation;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>
/// 表现队列调度（Run 规格 §14.4）：把模拟器 <c>Drain()</c> 出来的事件按顺序交给
/// <see cref="ICombatEventPlayer"/> 逐条播放；播放中可继续追加（追加到尾），全部播完后触发 <see cref="Drained"/>。
/// 纯 C#，不引用 Godot，便于单测。
/// </summary>
public sealed class CombatPresentationDirector
{
    private readonly Queue<CombatPresentationEvent> _queue = new();
    private CancellationTokenSource? _playbackCts;
    private int _playbackGeneration;

    /// <summary>是否正在播放（<see cref="PlayAsync"/> 尚未返回）。</summary>
    public bool IsPlaying { get; private set; }

    /// <summary>尚未播放的事件数。</summary>
    public int PendingCount => _queue.Count;

    /// <summary>播放代次：每次 <see cref="Cancel"/> 递增，供调用方识别已被取消的播放。</summary>
    public int Generation => _playbackGeneration;

    /// <summary>检查待播放队列里是否存在满足条件的事件。</summary>
    public bool HasPending(Func<CombatPresentationEvent, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return _queue.Any(predicate);
    }

    /// <summary>队列排空、播放循环退出时触发（每次 <see cref="PlayAsync"/> 结束一次）。</summary>
    public event Action? Drained;

    public void Enqueue(IEnumerable<CombatPresentationEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        foreach (var presentationEvent in events)
            _queue.Enqueue(presentationEvent);
    }

    /// <summary>
    /// 顺序播放直到队列为空。已在播放时直接返回（新事件已被 <see cref="Enqueue"/> 追加到当前循环的尾部）。
    /// 播放器抛出的异常会被吞掉（记 <c>AppLog</c> 警告）并继续下一条：一个动画出错不能让整场战斗卡死。
    /// </summary>
    public async Task PlayAsync(ICombatEventPlayer player)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (IsPlaying)
            return;

        var generation = _playbackGeneration;
        var cts = new CancellationTokenSource();
        _playbackCts = cts;
        var token = cts.Token;
        IsPlaying = true;
        using var scope = CombatPlaybackContext.Use(token);
        try
        {
            while (_queue.Count > 0)
            {
                if (token.IsCancellationRequested || generation != _playbackGeneration)
                    break;

                var presentationEvent = _queue.Dequeue();
                if (presentationEvent is MarbleFxEvent firstMarbleFx)
                {
                    var batch = new List<MarbleFxEvent> { firstMarbleFx };
                    while (_queue.Count > 0 && _queue.Peek() is MarbleFxEvent)
                        batch.Add((MarbleFxEvent)_queue.Dequeue());

                    try
                    {
                        // 不加 ConfigureAwait(false)：Godot 的动画 await 必须回到主线程继续操作节点。
                        var batchTask = player.PlayMarbleFxBatchAsync(batch);
                        if (!await WaitForPlaybackAsync(batchTask, token))
                            break;
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warning(
                            $"战斗表现播放失败（MarbleFxEvent[{batch.Count}]）：{ex.Message}",
                            "CombatPresentation");
                    }

                    continue;
                }

                try
                {
                    var playTask = player.PlayAsync(presentationEvent);
                    if (!await WaitForPlaybackAsync(playTask, token))
                        break;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // 动画失败不影响逻辑：界面播完后以 SyncFromState 对账。但必须留痕：
                    // 静默吞掉会让"某个动作从没播过"这种问题完全无从排查。
                    AppLog.Warning(
                        $"战斗表现播放失败（{presentationEvent.GetType().Name}）：{ex.Message}",
                        "CombatPresentation");
                }
            }
        }
        finally
        {
            if (ReferenceEquals(_playbackCts, cts))
            {
                _playbackCts = null;
                cts.Dispose();
            }
            if (generation == _playbackGeneration)
            {
                IsPlaying = false;
                Drained?.Invoke();
            }
        }
    }

    /// <summary>丢弃全部待播放事件并停止当前播放（兼容旧调用方；等价于 <see cref="Cancel"/>）。</summary>
    public void Clear() => Cancel();

    /// <summary>
    /// 取消当前播放并清空队列（重开战斗 / 换回合 / 关窗）：取消令牌会唤醒所有挂起的 Tween/计时器等待，
    /// 代次立即递增，使旧播放循环退出时不会覆盖新播放的 <see cref="IsPlaying"/>。
    /// </summary>
    public void Cancel()
    {
        _playbackGeneration++;
        var cts = _playbackCts;
        _playbackCts = null;
        _queue.Clear();
        IsPlaying = false;
        if (cts is null)
            return;

        try
        {
            cts.Cancel();
        }
        finally
        {
            cts.Dispose();
        }
    }

    private static async Task<bool> WaitForPlaybackAsync(Task playback, CancellationToken token)
    {
        if (playback.IsCompleted)
        {
            await playback;
            return true;
        }

        if (token.IsCancellationRequested)
        {
            ObserveFault(playback);
            return false;
        }

        var completion = new TaskCompletionSource<bool>();
        var registration = token.Register(
            static state => ((TaskCompletionSource<bool>)state!).TrySetResult(false),
            completion);
        _ = playback.ContinueWith(
            static (task, state) =>
            {
                var source = (TaskCompletionSource<bool>)state!;
                if (task.IsFaulted)
                    source.TrySetException(task.Exception!.InnerException ?? task.Exception);
                else if (task.IsCanceled)
                    source.TrySetCanceled();
                else
                    source.TrySetResult(true);
            },
            completion,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        bool finished;
        try
        {
            finished = await completion.Task;
        }
        finally
        {
            // 取消内联恢复时不在同一回调内 Dispose；令牌源由 Cancel/PlayAsync 收尾释放。
            if (!token.IsCancellationRequested)
                registration.Dispose();
        }

        if (!finished)
        {
            ObserveFault(playback);
            return false;
        }

        return true;
    }

    private static void ObserveFault(Task playback) =>
        _ = playback.ContinueWith(
            static task => _ = task.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
}
