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

    /// <summary>配置或更新宿主容器与预制体模板；若容器内已存在由代码/场景预先挂载的同类型子节点，可选择收编。</summary>
    public void Configure(
        Control? container,
        PackedScene? template,
        Action<T>? onCreated = null,
        Action<T>? onReset = null)
    {
        _container = container;
        _template = template;
        if (!ReferenceEquals(template, _failedTemplate))
            _failedTemplate = null;
        _onCreated = onCreated;
        _onReset = onReset;
    }

    /// <summary>确保池内至少有 <paramref name="count"/> 个实例，按需从模板实例化并挂入容器。</summary>
    public bool EnsureCount(int count)
    {
        if (count <= _items.Count)
            return true;

        if (_container == null || _template == null)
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
                _onReset?.Invoke(item);
                item.Visible = false;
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
                _onReset?.Invoke(item);
                item.Visible = false;
            }
        }
    }

    /// <summary>获取一个空闲（不可见或满足 <paramref name="isIdle"/>）的节点，没有则按需扩容并激活。</summary>
    public T? Acquire(Predicate<T>? isIdle = null)
    {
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

    /// <summary>取索引处的活跃项；越界或超出当前活跃数量时返回 null。</summary>
    public T? GetActive(int index) =>
        index >= 0 && index < ActiveCount && index < _items.Count ? _items[index] : null;

    /// <summary>在当前活跃项中查找首条匹配项（无 LINQ 分配）。</summary>
    public T? FindActive(Predicate<T> predicate)
    {
        var limit = Math.Min(ActiveCount, _items.Count);
        for (var i = 0; i < limit; i++)
        {
            var item = _items[i];
            if (predicate(item))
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
            _onReset?.Invoke(item);
            item.Visible = false;
        }
    }

    /// <summary>遍历池内全部已创建节点（用于 <c>OnExitTree</c> 清理委托或重绑回调）。</summary>
    public void ForEach(Action<T> action)
    {
        for (var i = 0; i < _items.Count; i++)
            action(_items[i]);
    }
}