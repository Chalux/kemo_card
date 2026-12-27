using KemoCard.Frame.UI.Def;

namespace KemoCard.Frame.UI.Base;

public abstract partial class BaseWin : BaseUI, IWindowLifecycleInvoker
{
    public UIVo? UIVo { get; set; }
    public object? Payload { get; set; }
    public EUIAnimState AnimState { get; set; } = EUIAnimState.None;

    public override EUIType UIType => EUIType.Win;

    /// <summary>
    /// 取「本界面所属功能」的门面（通常是该功能的 Controller）。
    /// </summary>
    /// <remarks>
    /// 界面必须通过这里取数，避免直接依赖组合根服务跨功能取数
    /// 类型不符时明确抛错，而不是静默拿到别的功能的对象。
    /// </remarks>
    /// <exception cref="InvalidOperationException">未绑定 UIVo / 组合根未注入提供者 / 功能无门面 / 类型不匹配。</exception>
    protected TFacade Facade<TFacade>() where TFacade : class
    {
        if (UIVo is null)
        {
            throw new InvalidOperationException($"界面<{UIId}> 尚未绑定 UIVo，无法解析归属门面。");
        }

        return UIVo.ResolveFacade<TFacade>($"界面<{UIId}> ");
    }

    /// <summary>
    /// 以强类型读取 Payload。不使用泛型 Godot 子类，避免 ScriptManagerBridge 热重载重复注册。
    /// </summary>
    protected TPayload GetTypedPayload<TPayload>()
    {
        if (Payload is TPayload typed)
        {
            return typed;
        }

        throw new InvalidOperationException(
            $"UI<{UIId}> 的 Payload 类型与期望不匹配，期望 {typeof(TPayload).Name}，实际 {Payload?.GetType().Name ?? "null"}");
    }

    /// <summary>
    /// 以强类型写入 Payload。
    /// </summary>
    protected void SetTypedPayload<TPayload>(TPayload value) => Payload = value;

    /// <summary>
    /// 基类默认打开参数，按 <see cref="UIType"/> 从 <see cref="DefaultUIOpenOpt.ForType"/> 取得。
    /// 与 <c>UIRegistration</c> 工厂共用同一份定义，避免两处各写一份而漂移。
    /// </summary>
    public override UIOpenOpt? BaseOpenOpt => DefaultUIOpenOpt.ForType(UIType);

    #region 生命周期（子类 override）
    protected virtual void OnPreLoad(Action done, Action fail) => done();
    protected virtual void OnCreate() { }
    protected virtual void InitEvent() { }
    protected abstract void OnOpen();
    protected virtual void UpdateView() { }

    protected virtual Action? OnOpenAnim(Action done)
    {
        done();
        return null;
    }

    protected virtual void OnOpenAnimDone() { }

    protected virtual Action? OnCloseAnim(Action done)
    {
        done();
        return null;
    }

    protected virtual void OnClose() { }
    protected virtual void OnLayerVisibleUpdate() { }
    #endregion

    #region IWindowLifecycleInvoker 显式实现
    void IWindowLifecycleInvoker.InvokePreLoad(Action done, Action fail) => OnPreLoad(done, fail);
    void IWindowLifecycleInvoker.InvokeCreate() => OnCreate();
    void IWindowLifecycleInvoker.InvokeResetBindings() => ResetBindings();
    void IWindowLifecycleInvoker.InvokeInitEvent()
    {
        InitEvent();
        // 装饰器订阅由框架统一收口：跟随本次 InitEvent 绑定，离场/重开时随 Binder 一起解绑。
        Binder.BindOwnerDecorated(UIVo, this);
        // 已挂载窗口再次 Open 不会让子组件重走 _EnterTree；显式把它们切到当前总线。
        BindingScopeEvents.RebindDescendantDecoratedEvents(this);
    }
    void IWindowLifecycleInvoker.InvokeOpen() => OnOpen();
    Action? IWindowLifecycleInvoker.InvokeOpenAnim(Action done) => OnOpenAnim(done);
    Action? IWindowLifecycleInvoker.InvokeCloseAnim(Action done) => OnCloseAnim(done);
    void IWindowLifecycleInvoker.InvokeClose() => OnClose();
    void IWindowLifecycleInvoker.InvokeLayerVisibleUpdate() => OnLayerVisibleUpdate();
    void IWindowLifecycleInvoker.InvokeOpenAnimDone() => OnOpenAnimDone();
    #endregion

    public void Close()
    {
        UIVo? vo = UIVo;
        if (vo != null)
        {
            vo.Manager.Close(vo.Id);
            return;
        }

        if (!string.IsNullOrEmpty(UIId))
        {
            UIManager.Instance?.Close(UIId);
        }
    }

    public bool IsUITop()
    {
        UIVo? vo = UIVo;
        return vo != null ? vo.Manager.IsUITop(vo.Id) : UIManager.Instance?.IsUITop(UIId) ?? false;
    }
}