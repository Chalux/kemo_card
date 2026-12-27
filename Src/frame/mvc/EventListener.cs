using System;
using System.Threading;

namespace KemoCard.Frame.Mvc;

/// <summary>
/// 非泛型监听器视图，供 <see cref="EventDispatcher"/> 以统一方式存储、卸载与派发，
/// 避免按 <c>EventListener&lt;object&gt;</c> 强转导致的运行时异常。
/// </summary>
internal interface IEventListener
{
    EventDispatcher Owner { get; }
    object Caller { get; }
    int EventId { get; }
    Type PayloadType { get; }
    bool IsActive { get; }
    bool Once { get; }
    void Deactivate();
    void Off();
    void AcquireBinding();
    void ReleaseBinding();
    int BindingRefs { get; }
    int DecrementBindingRef();
    void InvokeUntyped(object? payload);
}

/// <summary>
/// 对外暴露的监听器只读视图。外部通过此接口访问 Key、Caller、IsActive 及调用 Off() 取消订阅。
/// </summary>
public interface IEventListener<TPayload>
{
    EventKey<TPayload> Key { get; }
    object Caller { get; }
    bool Once { get; }
    bool IsActive { get; }
    void Off();
}

internal sealed class EventListener<TPayload> : IEventListener, IEventListener<TPayload>
{
    private volatile bool _isActive = true;
    private int _bindingRefs;

    public EventDispatcher Owner { get; init; }
    public EventKey<TPayload> Key { get; init; }
    public Action<TPayload, IEventListener<TPayload>> Handler { get; init; }
    public object Caller { get; init; }
    public bool Once { get; init; }

    public bool IsActive
    {
        get => _isActive;
        internal set => _isActive = value;
    }

    int IEventListener.EventId => Key.Id;
    Type IEventListener.PayloadType => typeof(TPayload);

    internal EventListener(EventDispatcher owner, EventKey<TPayload> key, Action<TPayload, IEventListener<TPayload>> handler, object caller, bool once)
    {
        Owner = owner;
        Key = key;
        Handler = handler;
        Caller = caller;
        Once = once;
        IsActive = true;
    }

    internal void Invoke(TPayload payload)
    {
        bool once = Once;
        if (once)
        {
            if (!Owner.TryClaimOnce(this))
            {
                return;
            }
        }
        else if (!IsActive)
        {
            return;
        }

        try
        {
            try
            {
                Handler.Invoke(payload, this);
            }
            catch (Exception e)
            {
                EventDispatcher.LogError($"Event listener {Key} failed to invoke: {e}");
                if (EventDispatcher.FailureMode == EventDispatchFailureMode.Throw)
                {
                    throw;
                }
            }
        }
        finally
        {
            // 必须放 finally：Throw 模式下回调异常也要清掉已失效的 Once 监听器，避免永久泄漏。
            if (once)
            {
                Owner.OffListener(this);
            }
        }
    }

    void IEventListener.Deactivate() => IsActive = false;

    void IEventListener.Off() => Owner.OffListener(this);

    void IEventListener.AcquireBinding() => Interlocked.Increment(ref _bindingRefs);

    int IEventListener.BindingRefs => Volatile.Read(ref _bindingRefs);

    int IEventListener.DecrementBindingRef() => Interlocked.Decrement(ref _bindingRefs);

    void IEventListener.ReleaseBinding()
    {
        Owner.ReleaseBoundListener(this);
    }

    void IEventListener.InvokeUntyped(object? payload)
    {
        if (payload is null)
        {
            if (default(TPayload) is null)
            {
                Invoke(default!);
                return;
            }

            EventDispatcher.LogError(
                $"Event payload is null for {Key}, but payload type {typeof(TPayload)} is a non-nullable value type.");
            return;
        }
        if (payload is TPayload typed)
        {
            Invoke(typed);
            return;
        }
        EventDispatcher.LogError($"Event payload type mismatch for {Key}: expected {typeof(TPayload)}, got {payload.GetType()}");
    }

    public void Off() => Owner.OffListener(this);
}

public static class EventConst
{
    public static readonly object NoneCaller = new();
}