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
public sealed class GodotMainThreadSyncContext : SynchronizationContext, IDisposable
{
    private sealed class ShutdownSignal : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private int _refCount = 1;

        public CancellationToken Token => _cts.Token;

        public bool TryAcquire()
        {
            while (true)
            {
                var current = Volatile.Read(ref _refCount);
                if (current <= 0)
                {
                    return false;
                }

                if (Interlocked.CompareExchange(ref _refCount, current + 1, current) == current)
                {
                    return true;
                }
            }
        }

        public void CancelAndRelease()
        {
            try { _cts.Cancel(); }
            catch (ObjectDisposedException) { }
            Release();
        }

        public void Release()
        {
            if (Interlocked.Decrement(ref _refCount) == 0)
            {
                _cts.Dispose();
            }
        }

        public void Dispose() => CancelAndRelease();
    }

    private readonly ConcurrentQueue<(SendOrPostCallback callback, object? state)> _queue = new();
    private readonly object _stateGate = new();
    private ShutdownSignal _shutdownSignal = new();
    private volatile SynchronizationContext? _previous;
    private readonly Action<SendOrPostCallback, object?>? _fallback;
    private int _mainThreadId;
    private volatile bool _shutdown;
    private volatile bool _installed;

    public GodotMainThreadSyncContext(Action<SendOrPostCallback, object?>? fallback = null)
    {
        _fallback = fallback;
        Volatile.Write(ref _mainThreadId, Environment.CurrentManagedThreadId);
    }

    /// <summary>是否仍处于已安装状态（未安装或已卸载后 Post/Send 会明确失败而不是挂死等待）。</summary>
    public bool IsInstalled => _installed && !_shutdown;

    public override void Post(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);
        if (!TryEnqueue((d, state), out _))
        {
            // await 可以在卸载后才提交续体。交还给宿主上下文，不能静默吞掉外层 Task。
            DispatchFallback(d, state);
        }
    }

    private void DispatchFallback(SendOrPostCallback d, object? state)
    {
        if (_previous is { } host && !ReferenceEquals(host, this))
            host.Post(d, state);
        else if (_fallback is not null)
            _fallback(d, state);
        else
            base.Post(d, state);
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);

        // 主线程直接执行：不依赖 Current 是否恰好被 Godot 临时替换，避免主线程自锁。
        if (Environment.CurrentManagedThreadId == Volatile.Read(ref _mainThreadId))
        {
            if (!_installed || _shutdown)
                throw new InvalidOperationException("SynchronizationContext 未安装或已卸载，无法同步派发回调。");
            var previous = Current;
            bool switched = !ReferenceEquals(previous, this);
            if (switched)
            {
                SetSynchronizationContext(this);
            }
            try
            {
                d(state);
            }
            finally
            {
                if (switched)
                {
                    SetSynchronizationContext(previous);
                }
            }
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
        }, state), out var shutdownSignal))
        {
            throw new InvalidOperationException("SynchronizationContext 已卸载，无法同步派发回调。");
        }

        try
        {
            mre.Wait(shutdownSignal!.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            throw new InvalidOperationException("SynchronizationContext 在 Send 完成前已卸载。");
        }
        finally
        {
            shutdownSignal!.Release();
        }

        error?.Throw();
    }

    private bool TryEnqueue((SendOrPostCallback callback, object? state) item, out ShutdownSignal? shutdownSignal)
    {
        lock (_stateGate)
        {
            if (!_installed || _shutdown || !_shutdownSignal.TryAcquire())
            {
                shutdownSignal = null;
                return false;
            }

            shutdownSignal = _shutdownSignal;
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

        ShutdownSignal? oldSignal = null;
        lock (_stateGate)
        {
            if (_installed)
                return;
            Volatile.Write(ref _mainThreadId, Environment.CurrentManagedThreadId);
            var current = Current;
            // 避免重复安装或跨线程卸载残留导致 _previous 指向自身形成回溯死循环。
            _previous = ReferenceEquals(current, this) ? null : current;
            // 始终替换新信号对象，避免与 Uninstall() 的并发/重入取消产生竞态。
            oldSignal = _shutdownSignal;
            _shutdownSignal = new ShutdownSignal();
            _shutdown = false;
            _installed = true;
        }
        oldSignal?.Release();
        SetSynchronizationContext(this);
    }

    /// <summary>
    /// 卸载并恢复先前的 SynchronizationContext：主线程排空队列，非主线程把剩余回调转交宿主；
    /// 并取消/唤醒仍在等待的后台 Send。
    /// </summary>
    public void Uninstall()
    {
        ShutdownSignal? shutdownSignal;
        int ownerThreadId;
        lock (_stateGate)
        {
            if (_shutdown)
            {
                return;
            }

            _shutdown = true;
            ownerThreadId = Volatile.Read(ref _mainThreadId);
            shutdownSignal = _shutdownSignal;
            _shutdownSignal = new ShutdownSignal();
            _installed = false;
        }
        if (ReferenceEquals(Current, this))
        {
            SynchronizationContext? host = _previous;
            var guard = 0;
            HashSet<GodotMainThreadSyncContext>? visited = null;
            while (host is GodotMainThreadSyncContext parent && !parent.IsInstalled && guard++ < 32)
            {
                if (!(visited ??= [this]).Add(parent))
                {
                    host = null;
                    break;
                }
                host = parent._previous;
            }
            if (ReferenceEquals(host, this))
            {
                host = null;
            }
            SetSynchronizationContext(host);
        }
        shutdownSignal.CancelAndRelease();

        if (Environment.CurrentManagedThreadId == ownerThreadId)
        {
            DrainQueue();
        }
        else
        {
            ForwardQueueToFallback();
        }
    }

    public void Dispose() => Uninstall();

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

    private void ForwardQueueToFallback()
    {
        while (_queue.TryDequeue(out var item))
        {
            try
            {
                DispatchFallback(item.callback, item.state);
            }
            catch (Exception e)
            {
                AppLog.Error($"SynchronizationContext 跨线程卸载转交回调异常（已继续）: {e}", "SyncContext");
            }
        }
    }
}