using KemoCard.Frame.UI.Def;

namespace KemoCard.Frame.UI.Base;

/// <summary>
/// 遮罩类生命周期调用接口。
/// 由 <see cref="BaseMask"/> 显式实现，确保生命周期方法仅对框架（状态处理器）可见。
/// </summary>
public interface IMaskLifecycleInvoker
{
    void InvokeResetBindings();
    void InvokeInitEvent();
    void InvokeMaskOpen();
    void InvokeMaskUIOpen();
    void InvokeMaskOpenAnimDone();
    void InvokeMaskClose();
    void InvokeMaskUIClose();
    void InvokeMaskUIDestroy();
    Action? InvokeMaskOpenAnim(Action done);
    Action? InvokeMaskCloseAnim(Action done);

    EUIAnimState AnimState { get; set; }
}