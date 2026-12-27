using Godot;
using KemoCard.Frame.Mvc;
using KemoCard.Frame.UI.Def;

namespace KemoCard.Frame.UI.Base;

/// <summary>
/// 组件基类（属 BaseUI 家族，因此自动获得 <see cref="BaseUI.Binder"/> 与统一离场解绑）。
/// </summary>
public abstract partial class BaseCmp : BaseUI
{
    /// <summary>
    /// 组件装饰器订阅的独立账本：窗口已挂载时再次 Open 不会重走组件的
    /// <c>_EnterTree</c>，由所属窗口在 <c>InitEvent</c> 后调用
    /// <see cref="RebindDecoratedEvents"/> 切到当前功能总线。
    /// </summary>
    private readonly BindingScope _decoratedBinder = new();
    private readonly List<EventBinding> _decoratedBindings = [];
    private UIVo? _boundOwnerVo;
    private EventDispatcher? _boundOwnerBus;
    private bool? _hasDecoratedMethods;

    public override EUIType UIType => EUIType.Cmp;
    public override string UIId => GetType().Name;
    public override string UIDir => string.Empty;

    /// <summary>
    /// 每次进树都会调用（首次进树与「缓存取回后重新挂载」都算），用于重新登记订阅。
    /// </summary>
    /// <remarks>
    /// <para><b>必须挂在 <c>_EnterTree</c> 而不是 <c>_Ready</c>：</b>Godot 的 <c>_Ready</c>
    /// 「每个节点只会被调用一次」，界面进缓存走的是 <c>RemoveChild</c>，重开时 <c>AddChild</c>
    /// <b>不会</b>再触发 <c>_Ready</c>（除非显式 <c>RequestReady()</c>，全仓无此调用）。
    /// 挂在 <c>_Ready</c> 上会导致组件订阅在上一次离场时被 <c>Binder</c> 解绑后永不再登记。</para>
    /// <para>离场解绑由 <see cref="BaseUI.Binder"/> 负责，这里无需（也不应）自行复位任何守卫。</para>
    /// </remarks>
    protected virtual void InitEvent() { }

    public sealed override void _EnterTree()
    {
        base._EnterTree();
        InitEvent();
        // 组件没有自己的 UIVo：沿父链取所属界面，把装饰器订阅挂到该界面的总线上。
        var ownerVo = BindingScopeEvents.FindOwnerVo(this);
        RebindDecoratedEvents(ownerVo, BindingScopeEvents.ResolveOwnerBus(ownerVo));
    }

    /// <summary>
    /// 仅重建装饰器订阅（不动 <see cref="BaseUI.Binder"/> 里的其他订阅）。
    /// 由组件进树或所属窗口再次 InitEvent 时调用，确保宿主替换归属控制器后仍监听新总线。
    /// </summary>
    internal void RebindDecoratedEvents(UIVo? ownerVo, EventDispatcher? ownerBus)
    {
        bool hasDecorated = _hasDecoratedMethods
            ??= BindingScopeEvents.HasAnyDecoratedMethods(this);
        if (!hasDecorated)
        {
            _decoratedBinder.UnbindAll();
            _boundOwnerVo = ownerVo;
            _boundOwnerBus = ownerBus;
            return;
        }

        if (_decoratedBinder.Count > 0
            && ReferenceEquals(_boundOwnerVo, ownerVo)
            && ReferenceEquals(_boundOwnerBus, ownerBus)
            && AreDecoratedBindingsReusable())
        {
            // 刚在 _EnterTree 绑好的同一总线（首次打开/缓存重开）或归属总线未变，且监听器未被 Once/Off 移除：
            // 无需重复解绑/重绑。Once 触发后 AllListenersActive 会变 false，重开时走下方重建。
            return;
        }

        _decoratedBinder.UnbindAll();
        _decoratedBindings.Clear();
        _boundOwnerVo = ownerVo;
        _boundOwnerBus = ownerBus;
        _decoratedBinder.BindOwnerDecorated(ownerVo, this, _decoratedBindings);
    }

    /// <summary>
    /// 所属功能总线已切换（例如宿主重新创建归属控制器）时的重绑钩子。
    /// 普通 <see cref="BaseUI.Binder"/> 总线订阅不会自动迁移；需要跟随 owner 重建的组件
    /// 可 override 本方法（在确认 <see cref="InitEvent"/> 可重复执行后，可先 Binder.UnbindAll() 再 InitEvent()）。
    /// </summary>
    protected virtual void OnOwnerRebind() { }

    private bool AreDecoratedBindingsReusable()
    {
        if (_decoratedBindings.Count == 0)
            return true;
        foreach (var binding in _decoratedBindings)
        {
            if (!binding.IsActive || !binding.AllListenersActive)
                return false;
        }

        return true;
    }

    internal void RebindForOwnerChange(UIVo? ownerVo, EventDispatcher? ownerBus)
    {
        bool ownerChanged = !ReferenceEquals(_boundOwnerVo, ownerVo)
            || !ReferenceEquals(_boundOwnerBus, ownerBus);
        RebindDecoratedEvents(ownerVo, ownerBus);
        if (ownerChanged)
        {
            OnOwnerRebind();
        }
    }

    protected sealed override void OnExitTreeComplete()
    {
        _decoratedBinder.UnbindAll();
        _decoratedBindings.Clear();
        _boundOwnerVo = null;
        _boundOwnerBus = null;
        base.OnExitTreeComplete();
    }
}
