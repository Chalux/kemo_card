using Godot;
using KemoCard.Frame.StateMachine;
using KemoCard.Frame.UI.Base;
using KemoCard.Frame.UI.Def;
using KemoCard.Frame.Logging;

namespace KemoCard.Frame.UI.States;

public readonly struct UIOpenPayload(UIVo vo)
{
    public UIVo Vo { get; } = vo;
}

/// <summary>
/// 打开 UI 状态处理器: 初始化事件、播放动画、派发事件
/// </summary>
public sealed class UIOpenStateHandler : IStateHandler<EUIState, IUIStateContext>
{
    public EUIState State => EUIState.Open;

    public Action<EUIState, IUIStateContext?, object?>? OnEnter => OnEnterAction;
    public Action<EUIState, IUIStateContext?>? OnExit => null;

    public static void OnEnterAction(EUIState state, IUIStateContext? context, object? data)
    {
        if (context == null) return;
        UIVo vo = context.UIVo;
        UIManager manager = context.UIManager;
        BaseWin? ui = vo.Runtime.UI;
        if (ui == null || !GodotObject.IsInstanceValid(ui) || ui.IsQueuedForDeletion())
        {
            AppLog.Error($"UI<{vo.Id}> 打开失败：窗口节点不存在或已失效。", "UI");
            if (vo.StateMachine.CurrentState == EUIState.Open)
            {
                vo.StateMachine.TransitionTo(EUIState.Destroy, context);
                context.OpenNext();
            }
            return;
        }
        BaseWin win = ui;
        int requestFlag = vo.Load.PreLoadFlag;
        var openOpt = vo.OpenOpt;
        var task = vo.OpenTaskSource;
        bool IsCurrentRequest() => vo.StateMachine.CurrentState == EUIState.Open && requestFlag == vo.Load.PreLoadFlag;
        // 打开成功已交付给调用方（Task 完成）后，任何异常都不再把界面打成失败。
        bool published = false;
        manager.OpenCoordinator.MarkDispatchingOpen(vo);

        try
        {
            vo.Lifecycle.ReopeningCache = false;
            vo.Lifecycle.EnteredOpen = true;
            vo.Lifecycle.OpenTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            // 规格 ui-manager §HideBelow：全屏界面（HideBelow = true）打开时自动压入导航栈，
            // 供 BackAsync 关闭当前并恢复上一层。重开已打开窗口也必须提顶；若改以 HideBelow=false 重开则移出。
            manager.NavStack.Remove(vo.Id);
            if (vo.OpenOpt.EffectiveHideBelow)
            {
                manager.NavStack.Push(vo.Id);
            }

            if (vo.Runtime.Mask is { } cachedMask
                && (!GodotObject.IsInstanceValid(cachedMask) || cachedMask.IsQueuedForDeletion()))
            {
                vo.Runtime.Mask = null;
            }

            // 挂载是流程必需项，不能由「过渡数据是否为空」隐式决定：
            // 首开由 Create 挂载、缓存重开由 Load 挂载，这里只兜住「本应已挂树却没挂」的异常路径。
            if (win.GetParent() == null)
            {
                vo.Runtime.AddToNode();
            }

            win.Payload = vo.Payload;
            var onOpenBefore = openOpt.OnOpenBefore;
            openOpt.OnOpenBefore = null;
            UIManager.InvokeCallback(() => onOpenBefore?.Invoke(vo), vo.Id, "打开前回调");
            if (!IsCurrentRequest()) return;

            // 进缓存时 RemoveChild 会触发 _ExitTree → Binder.UnbindAll 卸掉 OnClicks；重开也必须重新 InitEvent。
            // 先 ResetBindings 再 InitEvent：**已打开状态下的再次 Open** 不经过离场，旧订阅还活着，
            // 不清账就会重复订阅（Godot: "Signal 'pressed' is already connected"，账本还会留下解不掉的条目）。
            if (vo.Runtime.Mask is IMaskLifecycleInvoker maskInvoker)
            {
                maskInvoker.InvokeResetBindings();
                maskInvoker.InvokeInitEvent();
            }

            IWindowLifecycleInvoker winInvoker = (IWindowLifecycleInvoker)win;
            winInvoker.InvokeResetBindings();
            winInvoker.InvokeInitEvent();

            if (!IsCurrentRequest())
            {
                return;
            }

            if (vo.Runtime.Mask != null)
            {
                vo.Anim.StartMaskOpenAnim(vo.Runtime.Mask, () => { });
                ((IMaskLifecycleInvoker)vo.Runtime.Mask).InvokeMaskOpen();
            }

            ((IWindowLifecycleInvoker)win).InvokeOpen();
            ((IMaskLifecycleInvoker?)vo.Runtime.Mask)?.InvokeMaskUIOpen();

            if (!IsCurrentRequest())
            {
                return;
            }

            OpenTransitionData transitionData = data is OpenTransitionData transition ? transition : default;
            vo.Runtime.UpdateVisible();
            if (!IsCurrentRequest()) return;
            vo.Anim.StartOpenAnim(vo.OpenOpt.EffectiveAnimType, transitionData, win,
                () => manager.UpdateLayers());

            if (!IsCurrentRequest()) return;
            // 成功状态先交付；事件/观察回调重入不能把已经打开的请求改成失败。
            vo.CompleteOpen(vo, task);
            published = true;
            // 订阅者抛异常不能把已完成的打开请求打成失败：走统一回调保护，异常只记日志。
            UIManager.InvokeCallback(() => manager.EventDispatcher.Send(UIEvent.Open, new(vo)), vo.Id, "打开事件派发");
            UIManager.InvokeCallback(() => openOpt.OnOpen?.Invoke(vo), vo.Id, "打开成功回调");
        }
        catch (Exception ex)
        {
            AppLog.Error($"UI<{vo.Id}> 打开生命周期失败：{ex.Message}", "UI");
            // published 之后界面已交付成功，回调异常不得再销毁它（见 ui 框架审查 H1）。
            if (!published && IsCurrentRequest()) vo.StateMachine.TransitionTo(EUIState.Destroy, context);
        }
        finally
        {
            manager.OpenCoordinator.ClearDispatchingOpen(vo);
            manager.OpenCoordinator.ResetCurrentOpening(vo, requestFlag);
            context.OpenNext();
        }
    }
}