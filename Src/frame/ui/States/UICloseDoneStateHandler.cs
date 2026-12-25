using Godot;
using KemoCard.Frame.StateMachine;
using KemoCard.Frame.UI.Base;
using KemoCard.Frame.UI.Def;

namespace KemoCard.Frame.UI.States;

public readonly struct UIClosePayload(UIVo vo)
{
    public UIVo Vo { get; } = vo;
}

/// <summary>
/// 关闭完成状态处理器: 进入缓存或销毁
/// </summary>
public sealed class UICloseDoneStateHandler : IStateHandler<EUIState, IUIStateContext>
{
    public EUIState State => EUIState.CloseDone;

    public Action<EUIState, IUIStateContext?, object?>? OnEnter => OnEnterAction;
    public Action<EUIState, IUIStateContext?>? OnExit => null;

    public static void OnEnterAction(EUIState state, IUIStateContext? context, object? data)
    {
        UIVo? vo = context?.UIVo;
        if (vo == null) return;

        UIManager? manager = context?.UIManager;
        if (manager == null) return;

        vo.Lifecycle.CloseTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        BaseWin? ui = vo.Runtime.UI;
        if (ui != null && GodotObject.IsInstanceValid(ui))
        {
            UIManager.InvokeCallback(() => ((IUILifecycleInvoker)ui).InvokeClose(), vo.Id, "关闭回调");
        }

        BaseMask? mask = vo.Runtime.Mask;
        if (mask != null && GodotObject.IsInstanceValid(mask))
        {
            UIManager.InvokeCallback(() => ((IUILifecycleInvoker)mask).InvokeMaskUIClose(), vo.Id, "遮罩界面关闭回调");
        }

        if (vo.StateMachine.CurrentState != EUIState.CloseDone)
        {
            return;
        }

        vo.Runtime.RemoveFromNode();

        // RemoveFromNode 会触发子类 OnExitTree / 框架解绑：回调里可能重入 Open/Close 改变状态，
        // 此时不得再沿用旧关闭流程把新状态打成缓存或销毁。
        if (vo.StateMachine.CurrentState != EUIState.CloseDone)
        {
            return;
        }

        if (vo.OpenOpt.EffectiveCacheTime == -1)
        {
            vo.Lifecycle.DestroyTime = -1;
            vo.StateMachine.TransitionTo(EUIState.Cache, context);
            manager.UpdateLayers();
        }
        else if (vo.OpenOpt.EffectiveCacheTime > 0)
        {
            vo.Lifecycle.DestroyTime = vo.Lifecycle.CloseTime + vo.OpenOpt.EffectiveCacheTime;
            vo.StateMachine.TransitionTo(EUIState.Cache, context);
            manager.UpdateLayers();
        }
        else
        {
            // Destroy 状态处理器自身会在 finally 里重算层级，这里避免重复调用 UpdateLayers。
            vo.Lifecycle.DestroyTime = vo.Lifecycle.CloseTime;
            vo.StateMachine.TransitionTo(EUIState.Destroy, context);
        }

        UIManager.InvokeCallback(
            () => manager.EventDispatcher.Send(UIEvent.Close, new UIClosePayload(vo)),
            vo.Id,
            "关闭事件派发");
    }
}
