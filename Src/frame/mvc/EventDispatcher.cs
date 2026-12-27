using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace KemoCard.Frame.Mvc;

/// <summary>
/// 基于事件 CLR 类型的轻量分发器。同一实例可用于功能内部总线；全局总线使用 <see cref="GlobalEvents"/>。
/// 所有公开方法都通过 <see cref="_gate"/> 加锁，<see cref="Send{TPayload}"/> 在锁内快照、锁外派发以避免重入死锁。
/// </summary>
/// <remarks>
/// <para><b>线程模型：</b>设计目标为 Godot 主线程派发；公开 API 通过锁保证互斥安全。
/// <see cref="EventListener{TPayload}.IsActive"/>、静态日志器与失败模式使用 volatile 支撑跨线程可见性。</para>
/// <para><b>Event id 契约：</b>同一实例内，<c>int id</c> 应对应唯一 <typeparamref name="TPayload"/>。
/// 生成器以枚举整型值作为 id；每 Mod 独立 <see cref="BaseMod.InternalBus"/>，勿将不同载荷类型复用到同一 id。</para>
/// <para><b>Send 分配：</b>单监听器零分配且不经 boxing；多监听器仅在订阅集合变化后重建快照，经强类型 <c>Invoke</c> 派发。</para>
/// </remarks>
public sealed class EventDispatcher
{
    public static bool HasDecoratedMethods(Type type, EventBusScope? scope = null) =>
        EventDecoratorBinder.HasDecoratedMethods(type, scope);

    private static volatile IEventDispatcherLogger _logger = NullEventDispatcherLogger.Instance;
    private static volatile int _failureMode = (int)EventDispatchFailureMode.LogAndContinue;

    public static EventDispatchFailureMode FailureMode
    {
        get => (EventDispatchFailureMode)_failureMode;
        set => _failureMode = (int)value;
    }

    private static readonly object DefaultBindingOwner = new();

    private readonly object _gate = new();

    // 在 _gate 内写入；发布中的数组保持不变，嵌套派发可以看到最新订阅。
    private sealed class ListenerGroup
    {
        private readonly List<IEventListener> _items = [];
        private IEventListener[]? _snapshot;

        public int Count => _items.Count;
        public IEventListener this[int index] => _items[index];
        public List<IEventListener>.Enumerator GetEnumerator() => _items.GetEnumerator();
        public IEventListener[] Snapshot() => _snapshot ??= _items.ToArray();

        public void Add(IEventListener listener)
        {
            _items.Add(listener);
            _snapshot = null;
        }

        public void Remove(IEventListener listener)
        {
            if (_items.Remove(listener)) _snapshot = null;
        }
    }

    private readonly Dictionary<int, ListenerGroup> _handlers = [];
    private readonly Dictionary<object, Dictionary<int, List<IEventListener>>> _callerMap =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<DecoratedBindingKey, EventBinding> _decoratedBindings = [];
    private readonly Dictionary<DecoratedBindingKey, List<IEventListener>> _bindingListeners = [];
    private readonly Dictionary<IEventListener, HashSet<DecoratedBindingKey>> _listenerBindings =
        new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// 装饰器索引键：target / caller / owner 都按引用身份比较，
    /// 避免 record、string、boxed struct 等值相等对象被误认为同一订阅方。
    /// </summary>
    private readonly struct DecoratedBindingKey : IEquatable<DecoratedBindingKey>
    {
        public DecoratedBindingKey(object target, object caller, object owner, EventBusScope? scope)
        {
            Target = target;
            Caller = caller;
            Owner = owner;
            Scope = scope;
        }

        public object Target { get; }
        public object Caller { get; }
        public object Owner { get; }
        public EventBusScope? Scope { get; }

        public bool Equals(DecoratedBindingKey other) =>
            ReferenceEquals(Target, other.Target)
            && ReferenceEquals(Caller, other.Caller)
            && ReferenceEquals(Owner, other.Owner)
            && Scope == other.Scope;

        public override bool Equals(object? obj) => obj is DecoratedBindingKey other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(
            RuntimeHelpers.GetHashCode(Target),
            RuntimeHelpers.GetHashCode(Caller),
            RuntimeHelpers.GetHashCode(Owner),
            Scope);
    }

    /// <summary>
    /// 配置全局错误日志实现；应在应用启动时调用一次。
    /// </summary>
    public static void Configure(IEventDispatcherLogger logger)
    {
        _logger = logger ?? NullEventDispatcherLogger.Instance;
    }

    internal static void LogError(string message) => _logger.LogError(message);

    /// <summary>装饰器绑定索引数量；仅供测试断言空绑定不残留。</summary>
    internal int DecoratedBindingCount
    {
        get
        {
            lock (_gate)
            {
                return _decoratedBindings.Count;
            }
        }
    }

    /// <summary>监听器反向索引数量；仅供测试断言无残留。</summary>
    internal int ListenerBindingIndexCount
    {
        get
        {
            lock (_gate)
            {
                return _listenerBindings.Count;
            }
        }
    }

    /// <summary>检查指定 caller 是否在监听器索引中（用于 UI 离场前避免无谓的全表装饰器扫描）。</summary>
    public bool HasCaller(object? caller)
    {
        caller ??= EventConst.NoneCaller;
        lock (_gate)
        {
            return _callerMap.ContainsKey(caller);
        }
    }

    /// <summary>
    /// 注册监听器。<paramref name="caller"/> 为 <c>null</c> 时归一化为 <see cref="EventConst.NoneCaller"/>。
    /// 同一 key + handler + caller 已存在活跃 listener 时返回已有实例（不升级 Once 标志）。
    /// </summary>
    public IEventListener<TPayload> On<TPayload>(
        EventKey<TPayload> key,
        Action<TPayload, IEventListener<TPayload>> handler,
        object? caller,
        bool once = false) => OnCore(key, handler, caller, once, acquireBinding: false);

    internal IEventListener OnBound<TPayload>(
        EventKey<TPayload> key,
        Action<TPayload, IEventListener<TPayload>> handler,
        object? caller,
        bool once = false) => (IEventListener)OnCore(key, handler, caller, once, acquireBinding: true);

    private IEventListener<TPayload> OnCore<TPayload>(
        EventKey<TPayload> key,
        Action<TPayload, IEventListener<TPayload>> handler,
        object? caller,
        bool once,
        bool acquireBinding)
    {
        ArgumentNullException.ThrowIfNull(handler);
        caller ??= EventConst.NoneCaller;

        lock (_gate)
        {
            EnsurePayloadTypeContractLocked(key.Id, typeof(TPayload));

            if (TryFindActiveListener(key.Id, handler, caller, out EventListener<TPayload>? existing))
            {
                if (existing.Once != once)
                {
                    LogError(
                        $"Event listener duplicate registration with mismatched once flag for {key}: " +
                        $"existing Once={existing.Once}, requested Once={once}");
                }
                if (acquireBinding)
                {
                    ((IEventListener)existing).AcquireBinding();
                }
                return existing;
            }

            var listener = new EventListener<TPayload>(this, key, handler, caller, once);
            if (acquireBinding)
            {
                ((IEventListener)listener).AcquireBinding();
            }

            if (!_handlers.TryGetValue(key.Id, out var handlers))
            {
                _handlers[key.Id] = handlers = new();
            }
            handlers.Add(listener);

            if (!_callerMap.TryGetValue(caller, out var callerHandlers))
            {
                _callerMap[caller] = callerHandlers = [];
            }
            if (!callerHandlers.TryGetValue(key.Id, out var callerList))
            {
                callerHandlers[key.Id] = callerList = [];
            }
            callerList.Add(listener);

            return listener;
        }
    }

    public void Once<TPayload>(
        EventKey<TPayload> key,
        Action<TPayload, IEventListener<TPayload>> handler,
        object? caller)
        => On(key, handler, caller, true);

    /// <summary>
    /// 扫描 <paramref name="target"/> 上标记了 <see cref="EventSubscribeAttribute"/> 的方法，
    /// 按各方法声明的事件枚举成员注册到本分发器。
    /// </summary>
    /// <remarks>
    /// <para><paramref name="caller"/> 缺省为 <paramref name="target"/>，便于 <see cref="OffCaller"/> 按界面
    /// 一次性清理；返回的 <see cref="EventBinding"/> 可精确取消本次登记而不影响其他 caller 订阅。</para>
    /// <para>单个方法签名不合法或事件契约缺失时只记日志并跳过，不阻断其余方法——
    /// 界面打开不该因一个装饰器写错而失败。</para>
    /// <para>方法发现结果按类型缓存；同一界面反复 InitEvent 不会重复反射。</para>
    /// <para><paramref name="bindingOwner"/> 区分绑定作用域：同一 UI 的两个 <c>BindingScope</c>
    /// 各自持有独立句柄，不会因为一方 UnbindAll 把另一方拆掉；不传时按 target+caller 幂等复用。</para>
    /// <para><paramref name="scopeFilter"/> 只注册指定 <see cref="EventBusScope"/> 的标注，
    /// 用于把 Owner / Global 事件分流到不同总线。</para>
    /// </remarks>
    public EventBinding BindDecorated(
        object target,
        object? caller = null,
        object? bindingOwner = null,
        EventBusScope? scopeFilter = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        caller ??= target;
        var key = new DecoratedBindingKey(
            target,
            caller,
            bindingOwner ?? DefaultBindingOwner,
            scopeFilter);

        EventBinding? stale = null;
        lock (_gate)
        {
            if (_decoratedBindings.TryGetValue(key, out var existing))
            {
                if (existing.IsActive && existing.AllListenersActive)
                {
                    return existing;
                }

                // 监听器可能被 Off/OffId 或 Once 在索引之外移除了；旧句柄不能再直接复用。
                UnindexDecoratedBindingLocked(key);
                stale = existing;
            }
        }

        // 反射扫描 / 取消旧绑定不在分发器锁内执行，避免长时间阻塞其他事件操作。
        stale?.Off();

        var binding = EventDecoratorBinder.Bind(this, target, caller, scopeFilter);

        // 没有装饰器方法的 UI（绝大多数 BaseCmp）不进入索引：否则索引会强引用已释放的节点，
        // 而调用方只在 Count > 0 时登记解绑，这条空绑定永远没有生命周期来清理。
        if (binding.Count == 0)
        {
            return binding;
        }

        binding.OffCompleted = () =>
        {
            lock (_gate)
            {
                if (_decoratedBindings.TryGetValue(key, out var current) && ReferenceEquals(current, binding))
                {
                    UnindexDecoratedBindingLocked(key);
                }
            }
        };

        EventBinding? concurrentStale = null;
        EventBinding? winner = null;
        lock (_gate)
        {
            if (_decoratedBindings.TryGetValue(key, out var current))
            {
                if (current.IsActive && current.AllListenersActive)
                {
                    winner = current;
                }
                else
                {
                    UnindexDecoratedBindingLocked(key);
                    concurrentStale = current;
                }
            }

            if (winner is null)
            {
                IndexDecoratedBindingLocked(key, binding);
            }
        }

        if (winner is not null)
        {
            binding.Off();
            return winner;
        }

        concurrentStale?.Off();
        return binding;
    }

    public void Send<TPayload>(EventKey<TPayload> key, TPayload data)
    {
        IEventListener[]? snapshot = null;
        EventListener<TPayload>? singleListener = null;

        lock (_gate)
        {
            if (!_handlers.TryGetValue(key.Id, out var handlers) || handlers.Count == 0)
            {
                return;
            }

            if (handlers.Count == 1 && handlers[0] is EventListener<TPayload> single)
            {
                singleListener = single;
            }
            else
            {
                snapshot = handlers.Snapshot();
            }
        }

        if (singleListener != null)
        {
            singleListener.Invoke(data);
            return;
        }

        for (var i = 0; i < snapshot!.Length; i++)
        {
            if (snapshot[i] is EventListener<TPayload> typed)
            {
                typed.Invoke(data);
            }
            else
            {
                snapshot[i].InvokeUntyped(data);
            }
        }
    }

    /// <summary>
    /// 检查是否存在匹配的 listener。
    /// <paramref name="caller"/> 为 <c>null</c> 表示不按 caller 过滤；
    /// 要匹配 <see cref="EventConst.NoneCaller"/> 注册的 listener，需显式传入 <see cref="EventConst.NoneCaller"/>。
    /// </summary>
    public bool Has<TPayload>(
        EventKey<TPayload> key,
        Action<TPayload, IEventListener<TPayload>>? handler = null,
        object? caller = null)
    {
        lock (_gate)
        {
            if (!_handlers.TryGetValue(key.Id, out var handlers) || handlers.Count == 0)
            {
                return false;
            }

            if (handler == null && caller == null)
            {
                foreach (var obj in handlers)
                {
                    if (obj is EventListener<TPayload> e && e.IsActive)
                    {
                        return true;
                    }
                }
                return false;
            }

            foreach (var obj in handlers)
            {
                if (obj is not EventListener<TPayload> e)
                {
                    continue;
                }
                if (!e.IsActive)
                {
                    continue;
                }
                if (handler != null && !Equals(handler, e.Handler))
                {
                    continue;
                }
                if (caller != null && !ReferenceEquals(caller, e.Caller))
                {
                    continue;
                }
                return true;
            }

            return false;
        }
    }

    /// <summary>
    /// 移除 listener，语义与 <see cref="Has"/> 对齐：
    /// 无 handler/caller 时移除该 key 下全部 listener；
    /// 仅 handler 时移除所有 caller 上匹配的 handler；
    /// 指定 caller 时仅在该 caller 范围内移除。
    /// </summary>
    public void Off<TPayload>(
        EventKey<TPayload> key,
        Action<TPayload, IEventListener<TPayload>>? handler = null,
        object? caller = null)
    {
        List<IEventListener>? removedBound = null;
        lock (_gate)
        {
            if (handler == null && caller == null)
            {
                OffIdCoreCollectBound(key.Id, ref removedBound);
            }
            else if (caller == null)
            {
                if (!_handlers.TryGetValue(key.Id, out var handlers) || handlers.Count == 0)
                {
                    return;
                }

                for (int i = handlers.Count - 1; i >= 0; i--)
                {
                    if (handlers[i] is not EventListener<TPayload> e)
                    {
                        continue;
                    }
                    if (handler != null && !Equals(handler, e.Handler))
                    {
                        continue;
                    }
                    if (((IEventListener)e).BindingRefs > 0)
                    {
                        (removedBound ??= []).Add(e);
                    }
                    RemoveListenerInternal(e, key.Id);
                }
            }
            else
            {
                if (!_callerMap.TryGetValue(caller, out var callerHandlers) || callerHandlers.Count == 0)
                {
                    return;
                }
                if (!callerHandlers.TryGetValue(key.Id, out var callerList) || callerList.Count == 0)
                {
                    return;
                }

                for (int i = callerList.Count - 1; i >= 0; i--)
                {
                    if (callerList[i] is not EventListener<TPayload> e)
                    {
                        continue;
                    }
                    if (handler != null && !Equals(handler, e.Handler))
                    {
                        continue;
                    }
                    if (((IEventListener)e).BindingRefs > 0)
                    {
                        (removedBound ??= []).Add(e);
                    }
                    RemoveListenerInternal(e, key.Id);
                }
            }
        }

        if (removedBound is not null)
        {
            PruneDecoratedBindingsForListeners(removedBound);
        }
    }

    public void OffId(int id)
    {
        List<IEventListener>? removedBound = null;
        lock (_gate)
        {
            OffIdCoreCollectBound(id, ref removedBound);
        }

        if (removedBound is not null)
        {
            PruneDecoratedBindingsForListeners(removedBound);
        }
    }

    public void OffCaller(object? caller)
    {
        caller ??= EventConst.NoneCaller;
        List<EventBinding>? decorated = null;

        lock (_gate)
        {
            if (_callerMap.TryGetValue(caller, out var callerHandlers) && callerHandlers.Count > 0)
            {
                foreach (var entry in callerHandlers)
                {
                    var id = entry.Key;
                    var listeners = entry.Value;
                    if (!_handlers.TryGetValue(id, out var handlers))
                    {
                        continue;
                    }
                    for (int i = listeners.Count - 1; i >= 0; i--)
                    {
                        var listener = listeners[i];
                        listener.Deactivate();
                        handlers.Remove(listener);
                    }
                    if (handlers.Count == 0)
                    {
                        _handlers.Remove(id);
                    }
                }
                _callerMap.Remove(caller);
            }

            // 装饰器句柄同样按 caller 清理；Off() 要锁 _gate，必须放到锁外执行。
            if (_decoratedBindings.Count == 0)
            {
                return;
            }

            List<DecoratedBindingKey>? removeKeys = null;
            foreach (var entry in _decoratedBindings)
            {
                if (ReferenceEquals(entry.Key.Caller, caller))
                {
                    (removeKeys ??= []).Add(entry.Key);
                }
            }

            if (removeKeys is not null)
            {
                decorated = [];
                foreach (var key in removeKeys)
                {
                    if (UnindexDecoratedBindingLocked(key, out var binding))
                    {
                        decorated.Add(binding);
                    }
                }
            }
        }

        if (decorated is not null)
        {
            foreach (var binding in decorated)
            {
                binding.Off();
            }
        }
    }

    internal void OffListener<TPayload>(EventListener<TPayload> listener)
    {
        if (listener.Owner != this)
        {
            return;
        }
        bool shouldPrune;
        lock (_gate)
        {
            shouldPrune = ((IEventListener)listener).BindingRefs > 0 && _listenerBindings.ContainsKey(listener);
            RemoveListenerInternal(listener, listener.Key.Id);
        }

        if (shouldPrune)
        {
            PruneDecoratedBindingsForListener(listener);
        }
    }

    /// <summary>装饰器绑定释放引用；在锁内完成引用计数递减与移除，消除与并发 OnBound 的竞态。</summary>
    internal void ReleaseBoundListener(IEventListener listener)
    {
        lock (_gate)
        {
            if (listener.DecrementBindingRef() <= 0 && listener.IsActive)
            {
                RemoveListenerInternal(listener, listener.EventId);
            }
        }
    }

    public void OffAll()
    {
        EventBinding[]? decorated;
        lock (_gate)
        {
            foreach (var handlers in _handlers.Values)
            {
                foreach (var listener in handlers)
                {
                    listener.Deactivate();
                }
            }
            _handlers.Clear();
            _callerMap.Clear();
            decorated = _decoratedBindings.Count > 0 ? [.. _decoratedBindings.Values] : null;
            _decoratedBindings.Clear();
            _bindingListeners.Clear();
            _listenerBindings.Clear();
        }

        if (decorated is not null)
        {
            foreach (var binding in decorated)
            {
                binding.Off();
            }
        }
    }

    #region private methods
    private void IndexDecoratedBindingLocked(DecoratedBindingKey key, EventBinding binding)
    {
        var listeners = new List<IEventListener>();
        binding.CopyListenersTo(listeners);
        _decoratedBindings[key] = binding;
        _bindingListeners[key] = listeners;
        for (int i = 0; i < listeners.Count; i++)
        {
            var listener = listeners[i];
            if (!_listenerBindings.TryGetValue(listener, out var keys))
            {
                _listenerBindings[listener] = keys = [];
            }
            keys.Add(key);
        }
    }

    private bool UnindexDecoratedBindingLocked(DecoratedBindingKey key) =>
        UnindexDecoratedBindingLocked(key, out _);

    private bool UnindexDecoratedBindingLocked(DecoratedBindingKey key, out EventBinding binding)
    {
        if (!_decoratedBindings.Remove(key, out binding!))
        {
            return false;
        }

        if (_bindingListeners.Remove(key, out var listeners))
        {
            for (int i = 0; i < listeners.Count; i++)
            {
                var listener = listeners[i];
                if (_listenerBindings.TryGetValue(listener, out var keys))
                {
                    keys.Remove(key);
                    if (keys.Count == 0)
                    {
                        _listenerBindings.Remove(listener);
                    }
                }
            }
        }

        return true;
    }

    /// <summary>
    /// 经反向索引精确回收单个失效监听器关联的装饰器句柄，避免全表扫描。
    /// </summary>
    private void PruneDecoratedBindingsForListener(IEventListener listener)
    {
        List<EventBinding>? stale = null;
        lock (_gate)
        {
            if (!_listenerBindings.TryGetValue(listener, out var keys) || keys.Count == 0)
            {
                return;
            }

            List<DecoratedBindingKey>? toRemove = null;
            foreach (var key in keys)
            {
                if (_decoratedBindings.TryGetValue(key, out var binding)
                    && (!binding.IsActive || !binding.HasActiveListeners))
                {
                    (toRemove ??= []).Add(key);
                }
            }

            if (toRemove is null)
            {
                return;
            }

            stale = new List<EventBinding>(toRemove.Count);
            foreach (var key in toRemove)
            {
                if (UnindexDecoratedBindingLocked(key, out var binding))
                {
                    stale.Add(binding);
                }
            }
        }

        foreach (var binding in stale)
        {
            binding.Off();
        }
    }

    private void PruneDecoratedBindingsForListeners(List<IEventListener> removedListeners)
    {
        List<EventBinding>? stale = null;
        lock (_gate)
        {
            if (_decoratedBindings.Count == 0 || _listenerBindings.Count == 0)
            {
                return;
            }

            HashSet<DecoratedBindingKey>? toRemove = null;
            for (int i = 0; i < removedListeners.Count; i++)
            {
                if (!_listenerBindings.TryGetValue(removedListeners[i], out var keys) || keys.Count == 0)
                {
                    continue;
                }

                foreach (var key in keys)
                {
                    if (_decoratedBindings.TryGetValue(key, out var binding)
                        && (!binding.IsActive || !binding.HasActiveListeners))
                    {
                        (toRemove ??= []).Add(key);
                    }
                }
            }

            if (toRemove is null)
            {
                return;
            }

            stale = new List<EventBinding>(toRemove.Count);
            foreach (var key in toRemove)
            {
                if (UnindexDecoratedBindingLocked(key, out var binding))
                {
                    stale.Add(binding);
                }
            }
        }

        foreach (var binding in stale)
        {
            binding.Off();
        }
    }

    private void EnsurePayloadTypeContractLocked(int eventId, Type payloadType)
    {
        if (!_handlers.TryGetValue(eventId, out var handlers) || handlers.Count == 0)
        {
            return;
        }

        foreach (var listener in handlers)
        {
            if (listener.PayloadType == payloadType)
            {
                continue;
            }
            if (!listener.IsActive)
            {
                continue;
            }

            throw new InvalidOperationException(
                $"Event id {eventId} is already bound to payload type {listener.PayloadType.Name}, cannot register {payloadType.Name}.");
        }
    }

    internal bool TryClaimOnce<TPayload>(EventListener<TPayload> listener)
    {
        lock (_gate)
        {
            if (!listener.IsActive)
            {
                return false;
            }
            listener.IsActive = false;
            return true;
        }
    }

    private bool TryFindActiveListener<TPayload>(
        int id,
        Action<TPayload, IEventListener<TPayload>> handler,
        object caller,
        out EventListener<TPayload> existing)
    {
        existing = null!;
        if (!_handlers.TryGetValue(id, out var handlers) || handlers.Count == 0)
        {
            return false;
        }

        foreach (var obj in handlers)
        {
            if (obj is not EventListener<TPayload> e)
            {
                continue;
            }
            if (!e.IsActive)
            {
                continue;
            }
            if (!Equals(e.Handler, handler))
            {
                continue;
            }
            if (!ReferenceEquals(e.Caller, caller))
            {
                continue;
            }
            existing = e;
            return true;
        }

        return false;
    }

    private void OffIdCoreCollectBound(int id, ref List<IEventListener>? removedBound)
    {
        if (!_handlers.TryGetValue(id, out var handlers) || handlers.Count == 0)
        {
            return;
        }
        for (int i = handlers.Count - 1; i >= 0; i--)
        {
            var listener = handlers[i];
            if (listener.BindingRefs > 0 && _listenerBindings.ContainsKey(listener))
            {
                (removedBound ??= []).Add(listener);
            }
            listener.Deactivate();
            CleanCallerMap(listener.Caller, id, listener);
        }

        _handlers.Remove(id);
    }

    private void RemoveListenerInternal(IEventListener listener, int id)
    {
        listener.Deactivate();

        if (_handlers.TryGetValue(id, out var handlers) && handlers.Count > 0)
        {
            handlers.Remove(listener);
            if (handlers.Count == 0)
            {
                _handlers.Remove(id);
            }
        }
        CleanCallerMap(listener.Caller, id, listener);
    }

    private void CleanCallerMap(object caller, int id, IEventListener listener)
    {
        caller ??= EventConst.NoneCaller;
        if (!_callerMap.TryGetValue(caller, out var callerHandlers) || callerHandlers.Count == 0)
        {
            return;
        }
        if (callerHandlers.TryGetValue(id, out var callerList) && callerList.Count > 0)
        {
            callerList.Remove(listener);
            if (callerList.Count == 0)
            {
                callerHandlers.Remove(id);
            }
        }
        if (callerHandlers.Count == 0)
        {
            _callerMap.Remove(caller);
        }
    }
    #endregion
}