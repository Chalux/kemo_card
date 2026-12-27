using KemoCard.Frame.UI.Def;

namespace KemoCard.Frame.UI.Base;

/// <summary>
/// 窗口类（Win / Dlg / Pge / Pop）生命周期调用接口。
/// 由 <see cref="BaseWin"/> 显式实现，确保生命周期方法仅对框架（状态处理器）可见。
/// </summary>
public interface IWindowLifecycleInvoker
{
    void InvokePreLoad(Action done, Action fail);
    void InvokeCreate();

    /// <summary>
    /// 清空上一轮的订阅账本。<b>框架在每次 <see cref="InvokeInitEvent"/> 之前调用</b>。
    /// </summary>
    /// <remarks>
    /// 订阅的常规解绑时机是节点离场（<c>_ExitTree</c> → <c>BindingScope.UnbindAll</c>），
    /// 但「界面已经处于打开状态时再次 Open」不经过离场，旧订阅仍然活着。
    /// 先解绑再登记，使 <see cref="InvokeInitEvent"/> 成为幂等操作。
    /// </remarks>
    void InvokeResetBindings();

    void InvokeInitEvent();
    void InvokeOpen();
    void InvokeOpenAnimDone();
    void InvokeClose();
    void InvokeLayerVisibleUpdate();
    Action? InvokeOpenAnim(Action done);
    Action? InvokeCloseAnim(Action done);

    EUIAnimState AnimState { get; set; }
}