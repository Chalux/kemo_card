using System;
using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Threading;
using KemoCard.Frame.Logging;

namespace KemoCard.Frame.Util;

/// <summary>
/// Godot 主线程 SynchronizationContext。
/// 安装后，所有 async/await 续体将通过 _Process 泵送回主线程执行，
/// 避免跨线程操作场景树。
/// </summary>
public sealed class GodotMainThreadSyncContext : SynchronizationContext
{
    private readonly ConcurrentQueue<(SendOrPostCallback callback, object? state)> _queue = new();
    private readonly object _stateGate = new();
    private CancellationTokenSource _shutdownCts = new();
    private SynchronizationContext? _previous;
    private int _mainThreadId;
    private volatile bool _shutdown;
    private bool _installed;

    public GodotMainThreadSyncContext()
    {
        _mainThreadId = Environment.CurrentManagedThreadId;
    }

    /// <summary>是否仍处于已安装状态（卸载后 Post/Send 会明确失败而不是挂死等待）。</summary>
    public bool IsInstalled => !_shutdown;

    public override void Post(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);
        if (!TryEnqueue((d, state), out _))
        {
            AppLog.Warning("SynchronizationContext 已卸载，忽略 Post 回调。", "SyncContext");
        }
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);

        // 主线程直接执行：不依赖 Current 是否恰好被 Godot 临时替换，避免主线程自锁。
        if (Current == this || Environment.CurrentManagedThreadId == _mainThreadId)
        {
            if (_shutdown)
                throw new InvalidOperationException("SynchronizationContext 已卸载，无法同步派发回调。");
            d(state);
            return;
        }

        using var mre = new ManualResetEventSlim(false);
        ExceptionDispatchInfo? error = null;
        // token 必须在入队当下与 _shutdown 原子捕获：否则 Uninstall→Install 换新 CTS 后，
        // 旧回调被丢弃而等待者拿着新 token 永久挂起。
        if (!TryEnqueue((s =>
        {
            try
            {
                d(s);
            }
            catch (Exception ex)
            {
                error = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                try { mre.Set(); }
                catch (ObjectDisposedException) { }
            }
        }, state), out var shutdownToken))
        {
            throw new InvalidOperationException("SynchronizationContext 已卸载，无法同步派发回调。");
        }

        try
        {
            mre.Wait(shutdownToken);
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException("SynchronizationContext 在 Send 完成前已卸载。");
        }

        error?.Throw();
    }

    private bool TryEnqueue((SendOrPostCallback callback, object? state) item, out CancellationToken shutdownToken)
    {
        lock (_stateGate)
        {
            shutdownToken = _shutdown ? CancellationToken.None : _shutdownCts.Token;
            if (_shutdown)
                return false;

            _queue.Enqueue(item);
            return true;
        }
    }

    public override SynchronizationContext CreateCopy()
    {
        return this;
    }

    /// <summary>
    /// 安装此上下文为当前线程的 SynchronizationContext。
    /// </summary>
    public void Install()
    {
        if (_installed)
        {
            return;
        }

        lock (_stateGate)
        {
            if (_installed)
                return;
            _mainThreadId = Environment.CurrentManagedThreadId;
            _previous = Current;
            if (_shutdownCts.IsCancellationRequested)
            {
                _shutdownCts = new CancellationTokenSource();
            }
            _shutdown = false;
            _installed = true;
        }
        SetSynchronizationContext(this);
    }

    /// <summary>
    /// 卸载并恢复先前的 SynchronizationContext：先排空队列，再唤醒仍在等待的后台 Send。
    /// </summary>
    public void Uninstall()
    {
        CancellationTokenSource? shutdownCts;
        lock (_stateGate)
        {
            if (_shutdown)
            {
                return;
            }

            _shutdown = true;
            shutdownCts = _shutdownCts;
            _installed = false;
        }
        DrainQueue();
        try { shutdownCts.Cancel(); }
        catch (ObjectDisposedException) { }

        if (Current == this)
        {
            SetSynchronizationContext(_previous);
        }
    }

    /// <summary>
    /// 从主线程调用，泵送所有排队的回调。
    /// 每次调用最多处理 maxBatch 个回调，防止单帧卡死。
    /// </summary>
    public void Pump(int maxBatch = 32)
    {
        if (maxBatch <= 0)
        {
            maxBatch = 32;
        }

        var previous = Current;
        bool switched = !ReferenceEquals(previous, this);
        if (switched)
        {
            SetSynchronizationContext(this);
        }

        try
        {
            for (int i = 0; i < maxBatch; i++)
            {
                if (!_queue.TryDequeue(out var item))
                {
                    break;
                }

                try
                {
                    item.callback(item.state);
                }
                catch (Exception e)
                {
                    AppLog.Error($"SynchronizationContext 回调异常: {e}", "SyncContext");
                }
            }
        }
        finally
        {
            if (switched)
            {
                SetSynchronizationContext(previous);
            }
        }
    }

    private void DrainQueue()
    {
        while (_queue.TryDequeue(out var item))
        {
            try
            {
                item.callback(item.state);
            }
            catch (Exception e)
            {
                AppLog.Error($"SynchronizationContext 卸载时回调异常（已继续排空）: {e}", "SyncContext");
            }
        }
    }
}
