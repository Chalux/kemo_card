using Godot;
using KemoCard.Frame.StateMachine;
using KemoCard.Frame.UI.Base;
using KemoCard.Frame.UI.Def;
using KemoCard.Frame.Util;
using KemoCard.Frame.Logging;

namespace KemoCard.Frame.UI.States;

/// <summary>
/// 加载 UI 状态处理器: 异步加载场景 + 遮罩资源
/// </summary>
public sealed class UILoadStateHandler : IStateHandler<EUIState, IUIStateContext>
{
    public EUIState State => EUIState.Load;

    public Action<EUIState, IUIStateContext?, object?>? OnEnter => OnEnterFunc;
    public Action<EUIState, IUIStateContext?>? OnExit => null;

    private void OnEnterFunc(EUIState fromState, IUIStateContext? context, object? payload = null)
    {
        UIVo? vo = context?.UIVo;
        if (vo == null) return;
        vo.Lifecycle.LoadTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        bool hasCache = vo.Runtime.UI != null && GodotObject.IsInstanceValid(vo.Runtime.UI);
        if (hasCache && vo.Runtime.UI!.IsQueuedForDeletion())
        {
            vo.Runtime.UI = null;
            hasCache = false;
        }

        // 缓存命中时一并校验遮罩有效性：已释放/待删除的遮罩不能继续复用。
        if (vo.Runtime.Mask is { } cachedMask
            && (!GodotObject.IsInstanceValid(cachedMask) || cachedMask.IsQueuedForDeletion()))
        {
            vo.Runtime.Mask = null;
        }

        // 需要遮罩但缓存遮罩缺失/失效时，不能走“只挂载旧 UI”的缓存快路径，转为冷加载重建。
        bool maskExpected = vo.OpenOpt.Mask != null && !string.IsNullOrEmpty(vo.OpenOpt.Mask.Runtime);
        bool maskMissing = maskExpected
            && (vo.Runtime.Mask == null || !GodotObject.IsInstanceValid(vo.Runtime.Mask)
                || vo.Runtime.Mask.IsQueuedForDeletion());
        if (hasCache && maskMissing)
        {
            BaseWin? staleUi = vo.Runtime.UI;
            if (staleUi != null && GodotObject.IsInstanceValid(staleUi))
            {
                staleUi.GetParent()?.RemoveChild(staleUi);
                if (!staleUi.IsQueuedForDeletion())
                    staleUi.QueueFree();
            }
            vo.Runtime.UI = null;
            hasCache = false;
        }

        switch (fromState)
        {
            case EUIState.Cache:
                if (hasCache)
                {
                    vo.Runtime.AddToNode();
                    vo.StateMachine.TransitionTo(EUIState.PreLoad, context, OpenTransitionData.Reopen);
                    return;
                }
                break;
            default:
                if (hasCache)
                {
                    vo.Runtime.AddToNode();
                    OpenTransitionData reopenTag = fromState switch
                    {
                        EUIState.Close => OpenTransitionData.CloseOpen,
                        EUIState.Open => OpenTransitionData.AlreadyOpen,
                        _ => OpenTransitionData.Reopen,
                    };
                    vo.StateMachine.TransitionTo(EUIState.PreLoad, context, reopenTag);
                    return;
                }
                break;
        }

        _ = LoadAsync(context, fromState);
    }

    private static async Task LoadAsync(IUIStateContext? context, EUIState fromState)
    {
        UIVo? vo = context?.UIVo;
        if (vo == null) return;

        UIManager? manager = context?.UIManager;
        if (manager == null) return;

        int loadFlag = vo.Load.IncrementLoadFlag();
        var token = vo.Load.LoadToken.Token;

        try
        {
            List<string> scenePaths = [manager.GetPath(vo.Id)];
            List<string>? preloadPaths = null;
            vo.Load.HasMaskLoaded = false;
            // 真正走冷加载时替换上一轮预加载资源引用；缓存命中不经过这里，保留旧引用供复用。
            vo.Load.PreloadedResources.Clear();

            if (vo.OpenOpt.Mask != null && !string.IsNullOrEmpty(vo.OpenOpt.Mask.Runtime))
            {
                string? maskPath = manager.GetPath(vo.OpenOpt.Mask.Runtime);
                if (!string.IsNullOrEmpty(maskPath))
                {
                    vo.Load.HasMaskLoaded = true;
                    scenePaths.Add(maskPath);
                }
            }

            if (vo.OpenOpt.PreLoadResList != null)
            {
                string[]? extra = vo.OpenOpt.PreLoadResList(vo);
                if (extra is not null && extra.Length > 0)
                {
                    preloadPaths = [.. extra];
                }
            }

            PackedScene?[] scenes = await UIResourceLoader.LoadScenesAsync(scenePaths, token);
            if (loadFlag != vo.Load.LoadFlag || vo.StateMachine.CurrentState != EUIState.Load)
            {
                return;
            }

            if (scenes.Length == 0 || scenes[0] == null)
            {
                AppLog.Error($"UI 管理器: 加载UI<{vo.Id}> 失败，资源<{string.Join(",", scenePaths)}> 不存在。", "UI");
                vo.StateMachine.TransitionTo(EUIState.Destroy, context);
                context?.OpenNext();
                return;
            }

            if (preloadPaths is not null)
            {
                Resource?[] preloads = await UIResourceLoader.LoadResourcesAsync(preloadPaths, token);
                if (loadFlag != vo.Load.LoadFlag || vo.StateMachine.CurrentState != EUIState.Load)
                {
                    return;
                }

                vo.Load.PreloadedResources.Clear();
                foreach (Resource? resource in preloads)
                {
                    if (resource is not null)
                    {
                        vo.Load.PreloadedResources.Add(resource);
                    }
                }
            }

            Node? node = scenes[0]!.Instantiate();
            if (node is not BaseWin win)
            {
                AppLog.Error($"UI 管理器: 加载UI<{vo.Id}> 失败，根节点不是BaseWin。", "UI");
                node?.QueueFree();
                vo.StateMachine.TransitionTo(EUIState.Destroy, context);
                context?.OpenNext();
                return;
            }

            vo.Runtime.UI = win;
            win.UIVo = vo;

            if (vo.Load.HasMaskLoaded && scenes.Length > 1 && scenes[1] != null)
            {
                Node? maskNode = scenes[1]!.Instantiate();
                if (maskNode is BaseMask mask)
                {
                    vo.Runtime.Mask = mask;
                }
                else
                {
                    maskNode?.QueueFree();
                }
            }

            OpenTransitionData transitionData = fromState == EUIState.Close
                ? OpenTransitionData.CloseOpen
                : OpenTransitionData.FirstOpen;
            vo.StateMachine.TransitionTo(EUIState.PreLoad, context, transitionData);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            if (loadFlag != vo.Load.LoadFlag || vo.StateMachine.CurrentState != EUIState.Load) return;
            AppLog.Error($"UI 管理器: 加载UI<{vo.Id}> 失败，{e.Message}", "UI");
            vo.StateMachine.TransitionTo(EUIState.Destroy, context);
            context?.OpenNext();
        }
    }
}
