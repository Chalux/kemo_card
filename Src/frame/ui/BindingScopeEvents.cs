using Godot;
using KemoCard.Frame.Logging;
using KemoCard.Frame.Mvc;
using KemoCard.Frame.UI.Base;

namespace KemoCard.Frame.UI;

/// <summary>
/// <see cref="BindingScope"/> 的事件总线糖：把 <see cref="EventSubscribeAttribute"/> 标注的方法
/// 收进界面订阅账本，使装饰器订阅与 Godot 信号拥有同一条生命周期。
/// </summary>
public static class BindingScopeEvents
{
    /// <summary>
    /// 扫描 <paramref name="target"/> 上的装饰器方法并登记到 <paramref name="bus"/>；
    /// 解绑动作进入账本，离场或框架重新 <c>InitEvent</c> 前统一取消。
    /// </summary>
    /// <param name="scope">界面订阅账本。</param>
    /// <param name="bus">要订阅的事件总线。</param>
    /// <param name="target">被扫描的实例（通常是界面自身）。</param>
    /// <param name="caller">登记 caller；缺省为 <paramref name="target"/>。</param>
    /// <param name="scopeFilter">只绑定指定 <see cref="EventBusScope"/> 的标注；缺省只绑 Owner。传 null 表示全部。</param>
    /// <returns>本次批量登记句柄；没有装饰器方法时 <see cref="EventBinding.Count"/> 为 0，不占用账本条目。</returns>
    public static EventBinding BindDecorated(
        this BindingScope scope,
        EventDispatcher bus,
        object target,
        object? caller = null,
        EventBusScope? scopeFilter = EventBusScope.Owner)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(target);

        var binding = bus.BindDecorated(
            target,
            caller ?? target,
            bindingOwner: scope,
            scopeFilter: scopeFilter);
        if (binding.Count > 0)
        {
            scope.Add(binding.Off);
        }

        return binding;
    }

    /// <summary>
    /// 把 <paramref name="target"/> 上的装饰器方法分流绑定：
    /// <see cref="EventBusScope.Global"/> → <see cref="GlobalEvents.Bus"/>，
    /// <see cref="EventBusScope.Owner"/> → 归属功能总线（门面实现 <see cref="IEventBusProvider"/> 时）。
    /// </summary>
    /// <remarks>
    /// <para>由框架在 <c>InitEvent</c> 之后自动调用。界面尚未绑定 <see cref="UIVo"/>（编辑器预览、
    /// 独立实例化）或归属门面不提供总线时，Global 事件仍可绑定，Owner 事件会给出明确警告。</para>
    /// <para>按作用域过滤避免把跨功能事件注册到归属 Mod 的 id 空间：各枚举表的事件 id 都从 0 开始，
    /// 混绑会触发载荷类型冲突。</para>
    /// <para>登记与解绑走 <see cref="BindingScope"/>：缓存重开时 <c>InvokeResetBindings</c> 先清账，
    /// 不会积累重复订阅。</para>
    /// </remarks>
    public static void BindOwnerDecorated(
        this BindingScope scope,
        UIVo? vo,
        object target,
        List<EventBinding>? trackBindings = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(target);

        // Global 作用域不依赖归属解析；没有 Global 标注时得到空句柄且不占账本。
        var globalBinding = scope.BindDecorated(GlobalEvents.Bus, target, scopeFilter: EventBusScope.Global);
        if (globalBinding.Count > 0)
            trackBindings?.Add(globalBinding);

        if (vo is null || string.IsNullOrEmpty(vo.OwnerModId))
        {
            WarnUnresolvedOwner(target, "尚未绑定 UIVo / OwnerModId");
            return;
        }

        var provider = vo.Manager.FacadeProvider;
        var facade = provider?.ResolveUiFacade(vo.OwnerModId);
        if (facade is not IEventBusProvider busProvider)
        {
            WarnUnresolvedOwner(target, provider is null
                ? "组合根未注入 IUiFacadeProvider"
                : $"功能 '{vo.OwnerModId}' 未提供 IEventBusProvider");
            return;
        }

        var ownerBinding = scope.BindDecorated(busProvider.EventBus, target, scopeFilter: EventBusScope.Owner);
        if (ownerBinding.Count > 0)
            trackBindings?.Add(ownerBinding);
    }

    /// <summary>解析界面归属功能总线；未绑定 / 未提供时返回 null（不产生告警，供重绑去重比较）。</summary>
    internal static EventDispatcher? ResolveOwnerBus(UIVo? vo)
    {
        if (vo is null || string.IsNullOrEmpty(vo.OwnerModId))
        {
            return null;
        }

        var facade = vo.Manager.FacadeProvider?.ResolveUiFacade(vo.OwnerModId);
        return facade is IEventBusProvider provider ? provider.EventBus : null;
    }

    internal static bool HasAnyDecoratedMethods(object target)
    {
        return EventDispatcher.HasDecoratedMethods(target.GetType());
    }

    private static void WarnUnresolvedOwner(object target, string reason)
    {
        if (!EventDispatcher.HasDecoratedMethods(target.GetType(), EventBusScope.Owner))
        {
            return;
        }

        AppLog.Warning(
            $"UI<{target.GetType().Name}> 声明了 Owner 作用域的 [EventSubscribe]，但{reason}，装饰器订阅未绑定。",
            "UI");
    }

    private static List<BaseCmp>? _rebindScratch;

    /// <summary>
    /// 重建 <paramref name="root"/> 子树内所有 <see cref="BaseCmp"/> 的装饰器订阅。
    /// 由窗口在每次 <c>InitEvent</c> 后调用：已挂载窗口再次 Open 时子组件不会重走
    /// <c>_EnterTree</c>，必须显式切到当前功能总线。
    /// </summary>
    internal static void RebindDescendantDecoratedEvents(Node root)
    {
        UIVo? ownerVo = root switch
        {
            BaseWin win => win.UIVo,
            BaseMask mask => mask.UIVo,
            _ => FindOwnerVo(root),
        };
        EventDispatcher? ownerBus = ResolveOwnerBus(ownerVo);

        // 复用扁平收集列表，避免在每个容器节点上分配 Node[]；重入时临时分配独立列表。
        var borrowed = _rebindScratch;
        _rebindScratch = null;
        var targets = borrowed ?? [];
        try
        {
            CollectDescendantComponents(root, targets);
            for (int i = 0; i < targets.Count; i++)
            {
                BaseCmp component = targets[i];
                if (!GodotObject.IsInstanceValid(component))
                {
                    continue;
                }

                component.RebindForOwnerChange(ownerVo, ownerBus);
            }
        }
        finally
        {
            targets.Clear();
            _rebindScratch ??= targets;
        }
    }

    private static void CollectDescendantComponents(Node root, List<BaseCmp> targets)
    {
        int childCount = root.GetChildCount();
        for (int i = 0; i < childCount; i++)
        {
            Node child = root.GetChild(i);
            if (!GodotObject.IsInstanceValid(child) || child is BaseWin or BaseMask)
            {
                continue;
            }

            if (child is BaseCmp component)
            {
                targets.Add(component);
            }

            if (child.GetChildCount() > 0)
            {
                CollectDescendantComponents(child, targets);
            }
        }
    }

    /// <summary>
    /// 沿父链寻找最近的界面归属（<see cref="BaseWin"/> / <see cref="BaseMask"/>）。
    /// 组件类（<see cref="BaseCmp"/>）没有自己的 <see cref="UIVo"/>，靠它取得所属界面的总线。
    /// </summary>
    /// <remarks>
    /// 命中最近的界面根就返回（<see cref="UIVo"/> 可能为 null），不会再向上找到外层界面的归属；
    /// 否则手动实例化 / 尚未绑定 UIVo 的内层窗口会把组件的事件绑到外层功能总线上。
    /// </remarks>
    internal static UIVo? FindOwnerVo(Node node)
    {
        for (var current = node.GetParent(); current is not null; current = current.GetParent())
        {
            switch (current)
            {
                case BaseWin win:
                    return win.UIVo;
                case BaseMask mask:
                    return mask.UIVo;
            }
        }

        return null;
    }
}