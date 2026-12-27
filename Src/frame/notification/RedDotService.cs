using KemoCard.Frame.Logging;
using KemoCard.Frame.Mvc;

namespace KemoCard.Frame.Notification;

/// <summary>纯托管红点门面。由宿主提供延迟刷新调度，或手动调用 Flush。</summary>
public static class RedDotService
{
    private static readonly RedDotGraph Graph = new(PublishChanges, PublishDetached, ScheduleFlush);
    private static readonly Dictionary<string, SubscriptionBucket> SubscribersById = new(StringComparer.Ordinal);
    private static Func<bool>? _requestFlush;
    private static bool _flushScheduled;
    private static bool _initialized;

    private sealed class SubscriptionBucket
    {
        public readonly List<IdSubscription> Items = [];
        public IdSubscription[]? Snapshot;
    }

    /// <summary>
    /// 按节点 ID 定向订阅红点变化（O(1) 分桶，避免全屏组件被无关节点广播触发）。
    /// 返回的 <see cref="IDisposable"/> 可重复调用 <c>Dispose()</c> 取消订阅。
    /// </summary>
    public static IDisposable Subscribe(string id, Action<RedDotChangedPayload> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(handler);

        if (!SubscribersById.TryGetValue(id, out var bucket))
        {
            SubscribersById[id] = bucket = new SubscriptionBucket();
        }

        var subscription = new IdSubscription(id, handler);
        bucket.Items.Add(subscription);
        bucket.Snapshot = null;
        return subscription;
    }

    private static void Unsubscribe(string id, IdSubscription subscription)
    {
        if (!SubscribersById.TryGetValue(id, out var bucket))
        {
            return;
        }

        // 按引用移除：同委托多次订阅时只移除当前句柄对应的条目。
        for (var i = 0; i < bucket.Items.Count; i++)
        {
            if (ReferenceEquals(bucket.Items[i], subscription))
            {
                bucket.Items.RemoveAt(i);
                bucket.Snapshot = null;
                break;
            }
        }

        if (bucket.Items.Count == 0)
        {
            SubscribersById.Remove(id);
        }
    }

    private sealed class IdSubscription(string id, Action<RedDotChangedPayload> handler) : IDisposable
    {
        private Action<RedDotChangedPayload>? _handler = handler;

        public void Invoke(RedDotChangedPayload payload)
        {
            var h = Volatile.Read(ref _handler);
            h?.Invoke(payload);
        }

        public void Dispose()
        {
            var h = Interlocked.Exchange(ref _handler, null);
            if (h is not null)
            {
                Unsubscribe(id, this);
            }
        }
    }

    private static void DispatchToIdSubscribers(RedDotChangedPayload payload)
    {
        if (!SubscribersById.TryGetValue(payload.Id, out var bucket) || bucket.Items.Count == 0)
        {
            return;
        }

        // 缓存不可变快照并由 IdSubscription.Invoke 检查活跃性：回调内 Dispose 的后续订阅不会被调用。
        var snapshot = bucket.Snapshot ??= bucket.Items.ToArray();
        for (var i = 0; i < snapshot.Length; i++)
        {
            try
            {
                snapshot[i].Invoke(payload);
            }
            catch (Exception ex)
            {
                AppLog.Error($"红点订阅回调失败 {payload.Id}：{ex.Message}", "RedDot");
            }
        }
    }

    /// <summary>
    /// 红点系统独立的事件总线。状态变化时向自身、祖先（父级）和后代（子级）发布
    /// <see cref="RedDotEvents.Changed"/>；不属于 <see cref="GlobalEvents.Bus"/>，也不属于任何 Mod。
    /// </summary>
    public static EventDispatcher Events { get; } = new();

    /// <summary>
    /// 清理所有注册节点、脏标记和挂起的父子关系。
    /// 不清理 <see cref="Events"/>（由订阅方负责解绑，避免断开仍在树上的红点显示组件）。
    /// </summary>
    public static void Configure()
    {
        Graph.Clear();

        _initialized = true;
    }

    /// <summary>调度器成功提交异步刷新时返回 true。切换宿主时重新检查未完成工作。</summary>
    public static void SetScheduler(Func<bool>? requestFlush)
    {
        _requestFlush = requestFlush;
        _flushScheduled = false;
        if (Graph.HasPendingWork) ScheduleFlush();
    }

    public static void RegisterNode(string id, params (Action subscribe, Action unsubscribe)[] triggers) =>
        RegisterNodeInternal(id, null, RedDotOverride.None, triggers);

    public static void RegisterNode(
        string id,
        Func<bool>? checkFunc,
        params (Action subscribe, Action unsubscribe)[] triggers) =>
        RegisterNodeInternal(id, checkFunc, RedDotOverride.None, triggers);

    public static void RegisterNode(
        string id,
        RedDotOverride @override,
        Func<bool>? checkFunc,
        params (Action subscribe, Action unsubscribe)[] triggers) =>
        RegisterNodeInternal(id, checkFunc, @override, triggers);

    private static void RegisterNodeInternal(
        string id,
        Func<bool>? checkFunc,
        RedDotOverride @override,
        (Action subscribe, Action unsubscribe)[] triggers)
    {
        if (!_initialized)
        {
            Configure();
        }

        Graph.RegisterNode(id, checkFunc, @override, triggers);
    }

    public static void RegisterParent(string childId, string parentId)
    {
        if (!_initialized)
        {
            Configure();
        }

        Graph.RegisterParent(childId, parentId);
    }

    public static bool IsActive(string id) => Graph.IsActive(id);

    public static void SetOverride(string id, RedDotOverride @override) => Graph.SetOverride(id, @override);

    public static void UnregisterNode(string id) => Graph.UnregisterNode(id);

    public static void UnregisterParent(string childId, string parentId) => Graph.UnregisterParent(childId, parentId);

    public static void Refresh(string id) => Graph.Refresh(id);

    internal static void MarkDirty(RedDotNode node) => Graph.MarkDirty(node);

    internal static void Nudge(string id) => Graph.Nudge(id);

    public static void Flush()
    {
        _flushScheduled = false;
        Graph.FlushAll();
    }

    internal static RedDotNode? InternalGetNode(string id) => Graph.InternalGetNode(id);

    internal static void InternalAddNodeDirect(RedDotNode node) => Graph.InternalAddNodeDirect(node);

    private static void ScheduleFlush()
    {
        if (_flushScheduled || _requestFlush is null) return;
        _flushScheduled = _requestFlush();
    }

    /// <summary>
    /// 先发全部自身变化，再发父级/子级关联通知；同一批次内按 (TargetId, SourceId, Scope) 去重，
    /// 避免重复派发同时保留不同源节点对祖先/后代的语义通知。
    /// </summary>
    private static void PublishChanges(List<RedDotNode> changed)
    {
        if (changed.Count == 0)
        {
            return;
        }

        var emitted = new HashSet<(string Id, string SourceId, RedDotChangeScope Scope)>();
        foreach (var node in changed)
        {
            if (emitted.Add((node.Id, node.Id, RedDotChangeScope.Self)))
            {
                Publish(node, node, RedDotChangeScope.Self);
            }
        }

        foreach (var node in changed)
        {
            PublishRelated(node, emitted);
        }
    }

    private static void PublishRelated(RedDotNode node, HashSet<(string Id, string SourceId, RedDotChangeScope Scope)> emitted)
    {
        var visitedAncestors = new HashSet<string>(StringComparer.Ordinal);
        for (var parent = node.Parent;
             parent is not null && visitedAncestors.Add(parent.Id);
             parent = parent.Parent)
        {
            if (emitted.Add((parent.Id, node.Id, RedDotChangeScope.Ancestor)))
            {
                Publish(parent, node, RedDotChangeScope.Ancestor);
            }
        }

        PublishDescendants(node, node, emitted);
    }

    private static void Publish(RedDotNode target, RedDotNode source, RedDotChangeScope scope)
    {
        // 只对仍在节点表且仍是当前实例的节点广播：已注销或已被同 id 新实例替换的节点不得误播。
        if (!Graph.IsCurrent(target))
        {
            return;
        }

        var payload = new RedDotChangedPayload
        {
            Id = target.Id,
            Active = target.Active,
            SourceId = source.Id,
            Scope = scope,
        };
        DispatchToIdSubscribers(payload);
        Events.Send(RedDotEvents.Changed, payload);
    }

    private static void PublishDetached(string id, IReadOnlyList<RedDotNode> ancestors)
    {
        var selfPayload = new RedDotChangedPayload
        {
            Id = id,
            Active = false,
            SourceId = id,
            Scope = RedDotChangeScope.Self,
        };
        DispatchToIdSubscribers(selfPayload);
        Events.Send(RedDotEvents.Changed, selfPayload);

        for (var i = 0; i < ancestors.Count; i++)
        {
            var ancestor = ancestors[i];
            if (!Graph.IsCurrent(ancestor))
            {
                continue;
            }

            var ancPayload = new RedDotChangedPayload
            {
                Id = ancestor.Id,
                Active = ancestor.Active,
                SourceId = id,
                Scope = RedDotChangeScope.Ancestor,
            };
            DispatchToIdSubscribers(ancPayload);
            Events.Send(RedDotEvents.Changed, ancPayload);
        }
    }

    private static void PublishDescendants(
        RedDotNode node,
        RedDotNode source,
        HashSet<(string Id, string SourceId, RedDotChangeScope Scope)> emitted)
    {
        if (node.Children.Count == 0)
        {
            return;
        }

        var pending = new Stack<RedDotNode>(node.Children);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (pending.Count > 0)
        {
            var child = pending.Pop();
            if (!visited.Add(child.Id))
            {
                continue;
            }

            if (emitted.Add((child.Id, source.Id, RedDotChangeScope.Descendant)))
            {
                Publish(child, source, RedDotChangeScope.Descendant);
            }

            if (child.Children.Count > 0)
            {
                foreach (var grandChild in child.Children.ToArray())
                {
                    pending.Push(grandChild);
                }
            }
        }
    }
}