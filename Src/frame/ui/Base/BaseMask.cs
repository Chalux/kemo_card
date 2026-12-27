using Godot;
using KemoCard.Frame.Mvc;
using KemoCard.Frame.UI.Def;

namespace KemoCard.Frame.UI.Base;

/// <summary>
/// 遮罩基类，管理遮罩的动画和事件。
/// </summary>
/// <remarks>
/// 遮罩不是 <see cref="BaseUI"/> 子类（需继承 <c>Control</c>），因此
/// 自行组合 <see cref="BindingScope"/> 并收敛 <c>_ExitTree</c>，语义与 <see cref="BaseUI"/> 一致。
/// </remarks>
public abstract partial class BaseMask : Control, IMaskLifecycleInvoker
{
    /// <summary>订阅登记簿：任何订阅都必须经此登记，离场统一解绑。</summary>
    protected BindingScope Binder { get; } = new();

    public UIVo? UIVo { get; set; }
    public EUIAnimState AnimState { get; set; } = EUIAnimState.None;

    /// <summary>
    /// 取「本遮罩所属功能」的门面。语义与 <c>BaseWin.Facade&lt;T&gt;()</c> 一致。
    /// </summary>
    protected TFacade Facade<TFacade>() where TFacade : class
    {
        if (UIVo is null)
        {
            throw new InvalidOperationException("遮罩尚未绑定 UIVo，无法解析归属门面。");
        }

        return UIVo.ResolveFacade<TFacade>("遮罩");
    }

    public virtual void Init(UIVo uiVo) { }

    /// <summary>
    /// 每次打开都会调用，用于（重新）登记订阅。离场解绑由 <see cref="Binder"/> 负责。
    /// </summary>
    public virtual void InitEvent() { }

    /// <summary>框架唯一离场入口。<b>sealed：子类不得 override</b> — 请改 override <see cref="OnExitTree"/>。</summary>
    public sealed override void _ExitTree()
    {
        try { OnExitTree(); }
        finally
        {
            Binder.UnbindAll();
            if (GlobalEvents.Bus.HasCaller(this))
                GlobalEvents.Bus.OffCaller(this);
            base._ExitTree();
        }
    }

    /// <summary>框架级离场生命周期：子类只做非订阅类清理。</summary>
    protected virtual void OnExitTree() { }

    protected virtual void OnOpen() { }
    protected virtual void OnUIOpen() { }
    protected virtual Action? OnOpenAnim(Action done) { done(); return null; }
    protected virtual void OnOpenAnimDone() { }
    protected virtual void OnClose() { }
    protected virtual void OnUIClose() { }
    protected virtual Action? OnCloseAnim(Action done) { done(); return null; }
    protected virtual void OnUIDestroy() { }

    #region IMaskLifecycleInvoker 显式实现
    void IMaskLifecycleInvoker.InvokeResetBindings() => Binder.UnbindAll();
    void IMaskLifecycleInvoker.InvokeInitEvent()
    {
        InitEvent();
        // 与 BaseWin 同一收口：遮罩上的装饰器订阅也随 InitEvent 绑定、随离场解绑。
        Binder.BindOwnerDecorated(UIVo, this);
        BindingScopeEvents.RebindDescendantDecoratedEvents(this);
    }
    void IMaskLifecycleInvoker.InvokeMaskOpen() => OnOpen();
    void IMaskLifecycleInvoker.InvokeMaskUIOpen() => OnUIOpen();
    void IMaskLifecycleInvoker.InvokeMaskOpenAnimDone() => OnOpenAnimDone();
    void IMaskLifecycleInvoker.InvokeMaskClose() => OnClose();
    void IMaskLifecycleInvoker.InvokeMaskUIClose() => OnUIClose();
    void IMaskLifecycleInvoker.InvokeMaskUIDestroy() => OnUIDestroy();
    Action? IMaskLifecycleInvoker.InvokeMaskOpenAnim(Action done) => OnOpenAnim(done);
    Action? IMaskLifecycleInvoker.InvokeMaskCloseAnim(Action done) => OnCloseAnim(done);
    #endregion
}