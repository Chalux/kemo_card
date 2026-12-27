using Godot;
using KemoCard.Frame.Logging;

namespace KemoCard.Frame.UI;

/// <summary>
/// 动态 UI 列表节点池：按需从存盘 <see cref="PackedScene"/> 预制体实例化子控件并复用，
/// 超出当前数据量的节点通过 <c>Visible = false</c> 隐藏而非反复 <c>QueueFree</c> / 重建，
/// 同时保持节点挂载在父容器内，避免孤儿节点造成 ObjectDB 泄漏。
/// </summary>
public sealed class UiNodePool<T> where T : Control
{
    private readonly List<T> _items = [];
    private Control? _container;
    private PackedScene? _template;
    private PackedScene? _failedTemplate;
    private Action<T>? _onCreated;
    private Action<T>? _onReset;

    public UiNodePool() { }

    public UiNodePool(
        Control? container,
        PackedScene? template,
        Action<T>? onCreated = null,
        Action<T>? onReset = null)
    {
        Configure(container, template, onCreated, onReset);
    }

    public int ActiveCount { get; private set; }
    public int PoolCount => _items.Count;
    public IReadOnlyList<T> Items => _items;

    /// <summary>配置或更新宿主容器与预制体模板；更换容器或模板时释放旧实例，仅更新回调时保留现有池项。</summary>
    public void Configure(
        Control? container,
        PackedScene? template,
        Action<T>? onCreated = null,
        Action<T>? onReset = null)
    {
        bool containerChanged = !ReferenceEquals(_container, container);
        bool templateChanged = !ReferenceEquals(_template, template);
        if (containerChanged || templateChanged)
        {
            ReleaseAllItems();
            _failedTemplate = null;
        }

        _container = container;
        _template = template;
        _onCreated = onCreated;
        _onReset = onReset;
    }

    /// <summary>确保池内至少有 <paramref name="count"/> 个实例，按需从模板实例化并挂入容器。</summary>
    public bool EnsureCount(int count)
    {
        PruneInvalidItems();
        if (count <= _items.Count)
            return true;

        if (_container == null || !GodotObject.IsInstanceValid(_container) || _template == null)
        {
            AppLog.Warning(
                $"UiNodePool<{typeof(T).Name}> 缺少容器或预制体模板，无法扩容至 {count}。",
                "UI");
            return false;
        }

        if (ReferenceEquals(_template, _failedTemplate))
            return false;

        while (_items.Count < count)
        {
            var node = _template.Instantiate();
            if (node is not T typed)
            {
                if (node is not null)
                {
                    AppLog.Warning(
                        $"UiNodePool<{typeof(T).Name}> 模板根类型不匹配：{node.GetType().Name}。",
                        "UI");
                    node.Free();
                }
                else
                {
                    AppLog.Warning(
                        $"UiNodePool<{typeof(T).Name}> 模板实例化为空（场景为空或损坏）。",
                        "UI");
                }

                // 锁存失败：同一模板不再反复实例化 / 刷日志，直到 Configure 换模板。
                _failedTemplate = _template;
                return false;
            }

            // 新池项默认隐藏：由 Sync / Acquire 决定何时显示，避免 EnsureCount 造成未绑定项闪现。
            typed.Visible = false;
            _container.AddChild(typed);
            _items.Add(typed);
            _onCreated?.Invoke(typed);
        }

        return true;
    }

    /// <summary>按数据列表同步所有子项：活跃项绑定数据并显示，多余项复位并隐藏。</summary>
    public void Sync<TData>(IReadOnlyList<TData> data, Action<T, TData, int> bind)
    {
        var count = data.Count;
        EnsureCount(count);
        var bound = Math.Min(count, _items.Count);
        ActiveCount = bound;

        for (var i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (i < bound)
            {
                item.Visible = true;
                bind(item, data[i], i);
            }
            else
            {
                if (item.Visible)
                {
                    _onReset?.Invoke(item);
                    item.Visible = false;
                }
            }
        }
    }

    /// <summary>按数量同步子项：活跃项按索引绑定并显示，多余项复位并隐藏。</summary>
    public void SyncCount(int count, Action<T, int> bind)
    {
        var target = Math.Max(0, count);
        EnsureCount(target);
        var bound = Math.Min(target, _items.Count);
        ActiveCount = bound;

        for (var i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (i < bound)
            {
                item.Visible = true;
                bind(item, i);
            }
            else
            {
                if (item.Visible)
                {
                    _onReset?.Invoke(item);
                    item.Visible = false;
                }
            }
        }
    }

    /// <summary>获取一个空闲（不可见或满足 <paramref name="isIdle"/>）的节点，没有则按需扩容并激活。</summary>
    public T? Acquire(Predicate<T>? isIdle = null)
    {
        PruneInvalidItems();
        for (var i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (isIdle != null ? isIdle(item) : !item.Visible)
            {
                item.Visible = true;
                if (i >= ActiveCount)
                    ActiveCount = i + 1;
                return item;
            }
        }

        var nextIndex = _items.Count;
        if (!EnsureCount(nextIndex + 1))
            return null;

        var created = _items[nextIndex];
        created.Visible = true;
        ActiveCount = Math.Max(ActiveCount, nextIndex + 1);
        return created;
    }

    /// <summary>
    /// 归还一个通过 <see cref="Acquire"/> 取出的活跃项：复位并隐藏，同时与前缀末项交换并收缩 ActiveCount。
    /// 采用末尾交换回收（不保持原列表顺序），适用于无序节点池。
    /// </summary>
    public void Release(T? item)
    {
        if (item is null || !GodotObject.IsInstanceValid(item))
        {
            return;
        }

        int index = -1;
        for (int i = 0; i < _items.Count; i++)
        {
            if (ReferenceEquals(_items[i], item))
            {
                index = i;
                break;
            }
        }
        if (index < 0 || index >= ActiveCount || !item.Visible)
        {
            return;
        }

        _onReset?.Invoke(item);
        item.Visible = false;

        // 活跃项语义是 [0, ActiveCount) 的前缀：释放中间项时与当前前缀末项交换并收缩，
        // 避免留下“ActiveCount 内却隐藏”的空洞（调用方按索引遍历会拿到已释放项）。
        int lastActive = Math.Min(ActiveCount, _items.Count) - 1;
        while (lastActive >= 0
            && (!GodotObject.IsInstanceValid(_items[lastActive]) || !_items[lastActive].Visible))
        {
            lastActive--;
        }
        if (lastActive > index)
        {
            bool canMove = _container is not null && GodotObject.IsInstanceValid(_container)
                && _items[index].GetParent() == _container && _items[lastActive].GetParent() == _container;
            int childIdx = canMove ? _items[index].GetIndex() : -1;
            int lastChildIdx = canMove ? _items[lastActive].GetIndex() : -1;

            (_items[index], _items[lastActive]) = (_items[lastActive], _items[index]);
            if (canMove && childIdx >= 0 && lastChildIdx >= 0 && childIdx != lastChildIdx)
            {
                // 使用真实子节点索引交换，避免混合容器内与静态兄弟节点错位。
                if (childIdx < lastChildIdx)
                {
                    _container!.MoveChild(_items[index], childIdx);
                    _container.MoveChild(_items[lastActive], lastChildIdx);
                }
                else
                {
                    _container!.MoveChild(_items[lastActive], lastChildIdx);
                    _container.MoveChild(_items[index], childIdx);
                }
            }
        }
        ActiveCount = lastActive >= index ? lastActive : Math.Max(0, ActiveCount - 1);
        while (ActiveCount > 0
            && (ActiveCount > _items.Count || !GodotObject.IsInstanceValid(_items[ActiveCount - 1])
                || !_items[ActiveCount - 1].Visible))
        {
            ActiveCount--;
        }
    }

    /// <summary>取索引处的活跃项；越界、超出当前活跃数量或已隐藏时返回 null。</summary>
    public T? GetActive(int index) =>
        index >= 0 && index < ActiveCount && index < _items.Count
        && GodotObject.IsInstanceValid(_items[index]) && _items[index].Visible
            ? _items[index]
            : null;

    /// <summary>在当前活跃项中查找首条匹配项（无 LINQ 分配）。</summary>
    public T? FindActive(Predicate<T> predicate)
    {
        var limit = Math.Min(ActiveCount, _items.Count);
        for (var i = 0; i < limit; i++)
        {
            var item = _items[i];
            if (GodotObject.IsInstanceValid(item) && item.Visible && predicate(item))
                return item;
        }

        return null;
    }

    /// <summary>复位并隐藏所有池内节点。</summary>
    public void HideAll()
    {
        ActiveCount = 0;
        for (var i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (!GodotObject.IsInstanceValid(item))
            {
                continue;
            }
            if (item.Visible)
            {
                _onReset?.Invoke(item);
            }
            item.Visible = false;
        }
    }

    /// <summary>遍历池内全部已创建节点（用于 <c>OnExitTree</c> 清理委托或重绑回调）。</summary>
    public void ForEach(Action<T> action)
    {
        PruneInvalidItems();
        for (var i = 0; i < _items.Count; i++)
            action(_items[i]);
    }

    private void ReleaseAllItems()
    {
        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (!GodotObject.IsInstanceValid(item))
            {
                continue;
            }
            if (item.Visible)
            {
                _onReset?.Invoke(item);
            }
            item.GetParent()?.RemoveChild(item);
            if (!item.IsQueuedForDeletion())
            {
                item.QueueFree();
            }
        }
        _items.Clear();
        ActiveCount = 0;
    }

    private void PruneInvalidItems()
    {
        bool removed = false;
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            if (!GodotObject.IsInstanceValid(_items[i]))
            {
                _items.RemoveAt(i);
                removed = true;
            }
        }
        if (removed)
        {
            RecalculateActiveCount();
        }
    }

    private void RecalculateActiveCount()
    {
        int count = 0;
        for (int i = 0; i < _items.Count; i++)
        {
            if (GodotObject.IsInstanceValid(_items[i]) && _items[i].Visible)
            {
                count = i + 1;
            }
        }
        ActiveCount = Math.Min(ActiveCount, count);
    }
}