using KemoCard.Frame.Logging;

namespace KemoCard.Frame.Notification;

/// <summary>
/// 纯托管红点图（零 Godot 依赖）：承载节点表、父子拓扑与防环、挂起关系解析及脏/刷新批处理。
/// </summary>
internal sealed class RedDotGraph
{
    private readonly Dictionary<string, RedDotNode> _nodes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _dirtyIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _refreshIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _pendingParents = new(StringComparer.Ordinal);
    private readonly Action<List<RedDotNode>> _publishChanges;
    private readonly Action<string, IReadOnlyList<RedDotNode>> _publishDetached;
    private readonly Action _scheduleFlush;
    private bool _configuring;

    internal RedDotGraph(
        Action<List<RedDotNode>> publishChanges,
        Action<string, IReadOnlyList<RedDotNode>> publishDetached,
        Action scheduleFlush)
    {
        _publishChanges = publishChanges;
        _publishDetached = publishDetached;
        _scheduleFlush = scheduleFlush;
    }

    internal bool HasPendingWork => _dirtyIds.Count > 0 || _refreshIds.Count > 0;

    internal bool IsCurrent(RedDotNode node) =>
        _nodes.TryGetValue(node.Id, out var current) && ReferenceEquals(current, node);

    internal void Clear()
    {
        if (_configuring)
        {
            return;
        }

        _configuring = true;
        try
        {
            var nodes = _nodes.Values.ToList();
            var active = nodes.Where(static node => node.Active).ToList();

            // 先完成结构性清理，再执行触发器反订阅与 inactive 广播：
            // 回调里若重新 RegisterNode，新节点会进入已经清空的字典，不会被随后清掉。
            _nodes.Clear();
            _dirtyIds.Clear();
            _refreshIds.Clear();
            _pendingParents.Clear();

            foreach (var node in nodes)
            {
                RunUnsubscribers(node);
            }

            foreach (var node in active)
            {
                node.Active = false;
                if (!_nodes.ContainsKey(node.Id))
                {
                    _publishDetached(node.Id, Array.Empty<RedDotNode>());
                }
            }
        }
        finally
        {
            _configuring = false;
        }
    }

    internal void RegisterNode(
        string id,
        Func<bool>? checkFunc,
        RedDotOverride @override,
        (Action subscribe, Action unsubscribe)[] triggers)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("红点节点 id 不能为空。", nameof(id));
        }

        _nodes.TryGetValue(id, out var snapshotBeforeCallbacks);
        var node = new RedDotNode(id, checkFunc, @override);

        // 先把新节点的事件触发器订阅完成再替换旧节点：subscribe 抛异常时回滚新订阅并保留旧节点。
        try
        {
            foreach (var (subscribe, unsubscribe) in triggers)
            {
                subscribe();
                node.EventSubscriptions.Add(unsubscribe);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"红点触发器订阅失败（已回滚）：{id}: {ex.Message}", "RedDot");
            RunUnsubscribers(node);
            return;
        }

        if (checkFunc != null)
        {
            if (!TryRunCheck(checkFunc, id, out bool initialCheck))
            {
                RunUnsubscribers(node);
                return;
            }
            node.LastEvaluated = initialCheck;
        }

        // 回调（subscribe / checkFunc）期间可能同步重入注册/注销了同 id 节点：
        // 若表内现状已不再是进入时的 snapshotBeforeCallbacks，说明有更新的权威操作已提交，
        // 必须回滚本次刚创建的触发器而绝不能静默覆写新节点。
        _nodes.TryGetValue(id, out var currentAfterCallbacks);
        if (!ReferenceEquals(currentAfterCallbacks, snapshotBeforeCallbacks))
        {
            AppLog.Warning($"红点注册 {id} 期间发生同 id 重入变更，放弃旧注册并回滚其触发器。", "RedDot");
            RunUnsubscribers(node);
            return;
        }

        var previous = currentAfterCallbacks;
        if (previous is not null)
        {
            RunUnsubscribers(previous);

            if (previous.Parent is { IsRemoving: true } removingParent)
            {
                removingParent.Children.Remove(previous);
            }
            else if (previous.Parent is not null)
            {
                var siblings = previous.Parent.Children;
                var index = siblings.IndexOf(previous);
                if (index >= 0)
                {
                    siblings[index] = node;
                }
                else
                {
                    siblings.Add(node);
                }

                node.Parent = previous.Parent;
            }

            foreach (var child in previous.Children)
            {
                child.Parent = node;
                node.Children.Add(child);
            }

            previous.Children.Clear();
            previous.Parent = null;
        }

        _nodes[id] = node;

        List<RedDotNode>? detachedParents = null;
        if (_pendingParents.TryGetValue(id, out var pendingParentId)
            && _nodes.TryGetValue(pendingParentId, out var parentNode))
        {
            _pendingParents.Remove(id);
            var oldParent = node.Parent;
            if (TryLink(node, parentNode))
            {
                if (oldParent is not null && !ReferenceEquals(oldParent, parentNode))
                {
                    (detachedParents ??= []).Add(oldParent);
                }
            }
            else
            {
                AppLog.Error($"红点挂起父子关系拒绝成环：{id} → {pendingParentId}", "RedDot");
            }
        }

        var pendingChildOldParents = ApplyPendingChildren(id);
        if (pendingChildOldParents is not null)
        {
            (detachedParents ??= []).AddRange(pendingChildOldParents);
        }

        var previousActive = previous?.Active ?? false;
        if (@override != RedDotOverride.None)
        {
            node.Active = @override == RedDotOverride.ForceActive;
        }
        else
        {
            EvaluateActive(node);
        }

        var changes = new List<RedDotNode>();
        if (node.Active != previousActive)
        {
            changes.Add(node);
            EvaluateAncestors(node, changes);
        }

        // 先完成旧父级重算，再统一发布变更，避免观察者读到过期的旧父级 Active=true。
        if (detachedParents is not null)
        {
            var seenDetached = new HashSet<string>(StringComparer.Ordinal);
            foreach (var oldParent in detachedParents)
            {
                if (!seenDetached.Add(oldParent.Id) || !IsCurrent(oldParent))
                {
                    continue;
                }

                var prevOld = oldParent.Active;
                EvaluateActive(oldParent);
                if (prevOld != oldParent.Active)
                {
                    changes.Add(oldParent);
                    EvaluateAncestors(oldParent, changes);
                }
            }
        }

        _publishChanges(changes);
    }

    internal void RegisterParent(string childId, string parentId)
    {
        if (string.IsNullOrWhiteSpace(childId))
        {
            throw new ArgumentException("红点子节点 id 不能为空。", nameof(childId));
        }
        if (string.IsNullOrWhiteSpace(parentId))
        {
            throw new ArgumentException("红点父节点 id 不能为空。", nameof(parentId));
        }

        if (string.Equals(childId, parentId, StringComparison.Ordinal))
        {
            AppLog.Error($"红点父子关系拒绝自环：{childId}", "RedDot");
            return;
        }

        var childExists = _nodes.TryGetValue(childId, out var child);
        var parentExists = _nodes.TryGetValue(parentId, out var parent);

        if (childExists && parentExists)
        {
            if (child!.Parent == parent)
            {
                _pendingParents.Remove(childId);
                return;
            }

            var oldParent = child.Parent;
            if (!TryLink(child, parent!))
            {
                _pendingParents.Remove(childId);
                AppLog.Error($"红点父子关系拒绝成环：{childId} → {parentId}", "RedDot");
                return;
            }

            _pendingParents.Remove(childId);
            var changes = new List<RedDotNode>();
            if (oldParent is not null && !ReferenceEquals(oldParent, parent))
            {
                var prevOld = oldParent.Active;
                EvaluateActive(oldParent);
                if (prevOld != oldParent.Active)
                {
                    changes.Add(oldParent);
                    EvaluateAncestors(oldParent, changes);
                }
            }

            var prevNew = parent!.Active;
            EvaluateActive(parent);
            if (prevNew != parent.Active)
            {
                changes.Add(parent);
                EvaluateAncestors(parent, changes);
            }

            _publishChanges(changes);
        }
        else
        {
            _pendingParents[childId] = parentId;
        }
    }

    internal bool IsActive(string id) =>
        !string.IsNullOrWhiteSpace(id) && _nodes.TryGetValue(id, out var node) && node.Active;

    internal void SetOverride(string id, RedDotOverride @override)
    {
        if (string.IsNullOrWhiteSpace(id) || !_nodes.TryGetValue(id, out var node))
        {
            return;
        }

        if (node.Override == @override)
        {
            return;
        }

        node.Override = @override;
        MarkDirty(node);
    }

    internal void UnregisterNode(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        var detached = new List<(string Id, List<RedDotNode> Ancestors)>();
        var remainingChanged = new List<RedDotNode>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        UnregisterNodeCore(id, visited, detached, remainingChanged);

        // 全部子节点与父链摘除/重算完毕后再统一广播，消除中间态。
        foreach (var (detachedId, ancestors) in detached)
        {
            if (!_nodes.ContainsKey(detachedId))
            {
                _publishDetached(detachedId, ancestors);
            }
        }

        if (remainingChanged.Count > 0)
        {
            _publishChanges(remainingChanged);
        }
    }

    private void UnregisterNodeCore(
        string id,
        HashSet<string> visited,
        List<(string Id, List<RedDotNode> Ancestors)> detached,
        List<RedDotNode> remainingChanged)
    {
        if (!visited.Add(id)
            || !_nodes.TryGetValue(id, out var node)
            || node.IsRemoving)
        {
            return;
        }

        node.IsRemoving = true;
        try
        {
            ClearPendingFor(id);
            var children = node.Children.ToArray();

            // 在拆链前收集仍然存活的祖先快照，确保即使父级聚合状态未变也能收到子级删除通知。
            var ancestors = new List<RedDotNode>();
            if (node.Active)
            {
                var visitedAnc = new HashSet<string>(StringComparer.Ordinal) { node.Id };
                for (var anc = node.Parent; anc is not null && visitedAnc.Add(anc.Id); anc = anc.Parent)
                {
                    if (!anc.IsRemoving)
                    {
                        ancestors.Add(anc);
                    }
                }
            }

            // 先递归移除后代，保证父链在广播前已处于一致终态。
            foreach (var child in children)
            {
                if (_nodes.TryGetValue(child.Id, out var registered)
                    && ReferenceEquals(registered, child)
                    && ReferenceEquals(child.Parent, node))
                {
                    UnregisterNodeCore(child.Id, visited, detached, remainingChanged);
                }
                else if (registered is not null && ReferenceEquals(registered.Parent, node))
                {
                    registered.Parent = null;
                    node.Children.Remove(registered);
                }
            }

            if (node.Active)
            {
                node.Active = false;
                detached.Add((node.Id, ancestors));
            }

            RunUnsubscribers(node);

            var parent = node.Parent;
            parent?.Children.Remove(node);
            node.Parent = null;
            foreach (var remaining in node.Children)
            {
                if (ReferenceEquals(remaining.Parent, node))
                {
                    remaining.Parent = null;
                }
            }
            node.Children.Clear();

            if (_nodes.TryGetValue(id, out var current) && ReferenceEquals(current, node))
            {
                _nodes.Remove(id);
            }

            if (parent is not null && !parent.IsRemoving && IsCurrent(parent))
            {
                var prev = parent.Active;
                EvaluateActive(parent);
                if (prev != parent.Active)
                {
                    remainingChanged.Add(parent);
                    EvaluateAncestors(parent, remainingChanged);
                }
            }
        }
        finally
        {
            node.IsRemoving = false;
        }
    }

    internal void UnregisterParent(string childId, string parentId)
    {
        if (string.IsNullOrWhiteSpace(childId) || string.IsNullOrWhiteSpace(parentId))
        {
            return;
        }

        RemovePendingParent(childId, parentId);
        if (!_nodes.TryGetValue(childId, out var child) || !_nodes.TryGetValue(parentId, out var parent))
        {
            return;
        }

        if (child.Parent != parent)
        {
            return;
        }

        parent.Children.Remove(child);
        child.Parent = null;
        ReevaluateWithNotifications(parent);
    }

    internal void MarkDirty(RedDotNode node)
    {
        if (_dirtyIds.Add(node.Id))
        {
            _scheduleFlush();
        }
    }

    internal void Refresh(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        if (_nodes.TryGetValue(id, out var node))
        {
            if (node.CheckFunc != null)
            {
                _refreshIds.Add(id);
            }
            MarkDirty(node);
        }
    }

    internal void FlushAll()
    {
        if (_dirtyIds.Count == 0 && _refreshIds.Count == 0)
        {
            return;
        }

        var initialStates = new Dictionary<string, bool>(StringComparer.Ordinal);
        var evaluatedOrder = new List<string>();
        var passGuard = Math.Max(1, _nodes.Count * 2 + 1);
        var pass = 0;

        while (_dirtyIds.Count > 0 || _refreshIds.Count > 0)
        {
            if (++pass > passGuard)
            {
                AppLog.Error($"红点刷新超过 {passGuard} 层，疑似父子关系成环；已丢弃剩余脏标记。", "RedDot");
                _dirtyIds.Clear();
                _refreshIds.Clear();
                break;
            }

            EvaluateRefreshes();
            if (_dirtyIds.Count == 0)
            {
                break;
            }

            var ids = _dirtyIds.ToList();
            _dirtyIds.Clear();

            foreach (var id in ids)
            {
                if (!_nodes.TryGetValue(id, out var node))
                {
                    continue;
                }

                if (initialStates.TryAdd(id, node.Active))
                {
                    evaluatedOrder.Add(id);
                }

                var previous = node.Active;
                EvaluateActive(node);
                if (previous != node.Active && node.Parent is not null)
                {
                    _dirtyIds.Add(node.Parent.Id);
                }
            }
        }

        List<RedDotNode>? changed = null;
        foreach (var id in evaluatedOrder)
        {
            if (_nodes.TryGetValue(id, out var node) && node.Active != initialStates[id])
            {
                (changed ??= []).Add(node);
            }
        }

        if (changed is not null)
        {
            _publishChanges(changed);
        }
    }

    internal void Nudge(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || !_nodes.TryGetValue(id, out var node))
        {
            return;
        }

        if (node.CheckFunc != null && TryRunCheck(node.CheckFunc, id, out bool result))
        {
            node.LastEvaluated = result;
        }
        if (node.Override == RedDotOverride.None)
        {
            MarkDirty(node);
        }
    }

    internal RedDotNode? InternalGetNode(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }
        _nodes.TryGetValue(id, out var node);
        return node;
    }

    internal void InternalAddNodeDirect(RedDotNode node) => _nodes[node.Id] = node;

    private void EvaluateRefreshes()
    {
        if (_refreshIds.Count == 0)
        {
            return;
        }

        string[] ids = [.. _refreshIds];
        _refreshIds.Clear();
        foreach (var id in ids)
        {
            if (_nodes.TryGetValue(id, out var node) && node.CheckFunc != null
                && TryRunCheck(node.CheckFunc, id, out bool result))
            {
                node.LastEvaluated = result;
            }
        }
    }

    private static void EvaluateActive(RedDotNode node)
    {
        if (node.IsRemoving)
        {
            node.Active = false;
            return;
        }

        if (node.Override == RedDotOverride.ForceActive)
        {
            node.Active = true;
            return;
        }
        if (node.Override == RedDotOverride.ForceInactive)
        {
            node.Active = false;
            return;
        }

        if (node.CheckFunc != null && node.LastEvaluated)
        {
            node.Active = true;
            return;
        }

        var childrenActive = false;
        for (var i = 0; i < node.Children.Count; i++)
        {
            if (node.Children[i].Active)
            {
                childrenActive = true;
                break;
            }
        }
        node.Active = childrenActive;
    }

    private void ReevaluateWithNotifications(RedDotNode node)
    {
        var changes = new List<RedDotNode>();
        var previous = node.Active;
        EvaluateActive(node);
        if (previous == node.Active)
        {
            return;
        }

        changes.Add(node);
        EvaluateAncestors(node, changes);
        _publishChanges(changes);
    }

    private static void EvaluateAncestors(RedDotNode node, List<RedDotNode> changes)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal) { node.Id };
        for (var current = node.Parent; current is not null && visited.Add(current.Id); current = current.Parent)
        {
            var previous = current.Active;
            EvaluateActive(current);
            if (previous == current.Active)
            {
                break;
            }

            changes.Add(current);
        }
    }

    private List<RedDotNode>? ApplyPendingChildren(string parentId)
    {
        if (!_nodes.TryGetValue(parentId, out var parent))
        {
            return null;
        }

        List<string>? childIds = null;
        foreach (var entry in _pendingParents)
        {
            if (entry.Value == parentId)
            {
                (childIds ??= []).Add(entry.Key);
            }
        }

        if (childIds is null)
        {
            return null;
        }

        List<RedDotNode>? oldParents = null;
        foreach (var childId in childIds)
        {
            if (!_nodes.TryGetValue(childId, out var child))
            {
                continue;
            }

            var oldParent = child.Parent;
            if (!TryLink(child, parent))
            {
                AppLog.Error($"红点挂起父子关系拒绝成环：{childId} → {parentId}", "RedDot");
                RemovePendingParent(childId, parentId);
                continue;
            }

            RemovePendingParent(childId, parentId);

            if (oldParent is not null && !ReferenceEquals(oldParent, parent))
            {
                (oldParents ??= []).Add(oldParent);
            }
        }

        return oldParents;
    }

    private static bool TryLink(RedDotNode child, RedDotNode parent)
    {
        if (child.IsRemoving || parent.IsRemoving || ReferenceEquals(child, parent))
        {
            return false;
        }

        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (var ancestor = parent; ancestor is not null && visited.Add(ancestor.Id); ancestor = ancestor.Parent)
        {
            if (ReferenceEquals(ancestor, child))
            {
                return false;
            }
        }

        if (!ReferenceEquals(child.Parent, parent))
        {
            child.Parent?.Children.Remove(child);
            child.Parent = parent;
        }

        if (!parent.Children.Contains(child))
        {
            parent.Children.Add(child);
        }

        return true;
    }

    private void ClearPendingFor(string id)
    {
        _pendingParents.Remove(id);

        List<string>? staleChildren = null;
        foreach (var entry in _pendingParents)
        {
            if (entry.Value == id)
            {
                (staleChildren ??= []).Add(entry.Key);
            }
        }

        if (staleChildren is not null)
        {
            foreach (var childId in staleChildren)
            {
                _pendingParents.Remove(childId);
            }
        }
    }

    private void RemovePendingParent(string childId, string parentId)
    {
        if (_pendingParents.TryGetValue(childId, out var pending) && pending == parentId)
        {
            _pendingParents.Remove(childId);
        }
    }

    private static void RunUnsubscribers(RedDotNode node)
    {
        var unsubscribers = node.EventSubscriptions.ToArray();
        node.EventSubscriptions.Clear();
        foreach (var unsub in unsubscribers)
        {
            try
            {
                unsub();
            }
            catch (Exception ex)
            {
                AppLog.Error($"红点触发器反订阅失败（已继续清理）：{ex.Message}", "RedDot");
            }
        }
    }

    private static bool TryRunCheck(Func<bool> checkFunc, string id, out bool result)
    {
        try
        {
            result = checkFunc();
            return true;
        }
        catch (Exception ex)
        {
            result = false;
            AppLog.Error($"红点检查函数执行失败 {id}：{ex.Message}", "RedDot");
            return false;
        }
    }
}
