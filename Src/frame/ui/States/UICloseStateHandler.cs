using Godot;
using KemoCard.Frame.StateMachine;
using KemoCard.Frame.UI.Base;
using KemoCard.Frame.UI.Def;
using KemoCard.Frame.Logging;

namespace KemoCard.Frame.UI.States;

/// <summary>
/// 关闭 UI 状态处理器: 播放关闭动画
/// </summary>
public sealed class UICloseStateHandler : IStateHandler<EUIState, IUIStateContext>
{
    public EUIState State => EUIState.Close;

    public Action<EUIState, IUIStateContext?, object?>? OnEnter => OnEnterAction;
    public Action<EUIState, IUIStateContext?>? OnExit => null;

    public static void OnEnterAction(EUIState state, IUIStateContext? context, object? data)
    {
        UIVo? vo = context?.UIVo;
        if (vo == null) return;

        // 关闭耗时用 CloseStartTime 计量；CloseTime 只在 CloseDone 写一次（关闭完成时刻）。
        vo.Lifecycle.CloseStartTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // 出栈：与 UIOpenStateHandler 的 HideBelow 压栈配对，避免已关闭界面留在导航栈里。
        // Remove 幂等，BackAsync 已弹出的 id 再走关闭路径也不会误删下层界面。
        context?.UIManager.NavStack.Remove(vo.Id);

        BaseWin? ui = vo.Runtime.UI;
        if (ui == null || !GodotObject.IsInstanceValid(ui) || ui.IsQueuedForDeletion())
        {
            vo.Runtime.UI = null;
            vo.StateMachine.TransitionTo(EUIState.Destroy, context);
            return;
        }
        // 取消复用请求时仅退回缓存，不重复发关闭事件或播放关闭动画。
        if (vo.Lifecycle.ReopeningCache)
        {
            vo.Lifecycle.ReopeningCache = false;
            vo.Runtime.RemoveFromNode();
            if (vo.StateMachine.CurrentState == EUIState.Close)
                UICloseDoneStateHandler.CacheOrDestroy(vo, vo.Manager, context);
            return;
        }
        // 首次打开尚未完成：由 Destroy 统一离树并释放节点。
        if (!vo.Lifecycle.EnteredOpen)
        {
            vo.StateMachine.TransitionTo(EUIState.Destroy, context);
            return;
        }

        BaseMask? mask = vo.Runtime.Mask;
        if (mask != null && (!GodotObject.IsInstanceValid(mask) || mask.IsQueuedForDeletion()))
        {
            vo.Runtime.Mask = null;
            mask = null;
        }

        int remaining = mask == null ? 1 : 2;
        int requestFlag = vo.Load.PreLoadFlag;
        bool IsCurrentClose() => vo.StateMachine.CurrentState == EUIState.Close && requestFlag == vo.Load.PreLoadFlag;
        void OnAnimationDone()
        {
            if (!IsCurrentClose() || --remaining != 0) return;
            vo.StateMachine.TransitionTo(EUIState.CloseDone, context);
        }

        try
        {
            if (mask != null)
                vo.Anim.StartMaskCloseAnim(mask, OnAnimationDone);
            if (IsCurrentClose())
                vo.Anim.StartCloseAnim(vo.OpenOpt.EffectiveAnimType, ui, OnAnimationDone);
        }
        catch (Exception ex)
        {
            AppLog.Error($"UI<{vo.Id}> 关闭动画失败：{ex.Message}", "UI");
            if (!IsCurrentClose()) return;
            vo.Anim.ClearAnim();
            if (!IsCurrentClose()) return;
            vo.Anim.ClearMaskAnim();
            if (!IsCurrentClose()) return;
            ui.AnimState = EUIAnimState.None;
            if (mask != null) mask.AnimState = EUIAnimState.None;
            vo.StateMachine.TransitionTo(EUIState.CloseDone, context);
        }
    }
}
