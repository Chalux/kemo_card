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
            vo.Runtime.LoadedMaskPath = null;
        }

        string? expectedMaskPath = null;
        if (vo.OpenOpt.Mask != null && !string.IsNullOrEmpty(vo.OpenOpt.Mask.Runtime))
        {
            expectedMaskPath = context?.UIManager.GetPath(vo.OpenOpt.Mask.Runtime);
            if (string.IsNullOrEmpty(expectedMaskPath))
            {
                expectedMaskPath = null;
            }
        }

        // 遮罩被取消时及时释放旧遮罩；遮罩路径变化或缺失时走冷加载重建。
        if (hasCache && expectedMaskPath == null && vo.Runtime.Mask != null)
        {
            var oldMask = vo.Runtime.Mask;
            vo.Runtime.Mask = null;
            vo.Runtime.LoadedMaskPath = null;
            if (GodotObject.IsInstanceValid(oldMask))
            {
                oldMask.GetParent()?.RemoveChild(oldMask);
                if (!oldMask.IsQueuedForDeletion())
                    oldMask.QueueFree();
            }
        }

        bool maskExpected = expectedMaskPath != null;
        bool maskMismatch = maskExpected
            && (vo.Runtime.Mask == null || !GodotObject.IsInstanceValid(vo.Runtime.Mask)
                || vo.Runtime.Mask.IsQueuedForDeletion()
                || !string.Equals(vo.Runtime.LoadedMaskPath, expectedMaskPath, StringComparison.Ordinal));
        if (hasCache && maskMismatch)
        {
            BaseWin? staleUi = vo.Runtime.UI;
            if (staleUi != null && GodotObject.IsInstanceValid(staleUi))
            {
                staleUi.GetParent()?.RemoveChild(staleUi);
                if (!staleUi.IsQueuedForDeletion())
                    staleUi.QueueFree();
            }
            if (vo.Runtime.Mask is { } staleMask && GodotObject.IsInstanceValid(staleMask))
            {
                staleMask.GetParent()?.RemoveChild(staleMask);
                if (!staleMask.IsQueuedForDeletion())
                    staleMask.QueueFree();
            }
            vo.Runtime.UI = null;
            vo.Runtime.Mask = null;
            vo.Runtime.LoadedMaskPath = null;
            hasCache = false;
        }

        vo.Lifecycle.ReopeningCache = hasCache &&
            (fromState == EUIState.Cache || vo.Lifecycle.ReopeningCache);
        // 被新请求替代的首次预加载已持有节点，但尚未执行 Create，不能跳过初始化。
        if (hasCache && fromState == EUIState.PreLoad && !vo.Lifecycle.ReopeningCache && !vo.Lifecycle.EnteredOpen)
        {
            vo.StateMachine.TransitionTo(EUIState.PreLoad, context, OpenTransitionData.FirstOpen);
            return;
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

        vo.Lifecycle.EnteredOpen = false;
        vo.Lifecycle.OpenTime = 0;
        _ = LoadAsync(context);
    }

    private static async Task LoadAsync(IUIStateContext? context)
    {
        UIVo? vo = context?.UIVo;
        if (vo == null) return;

        UIManager? manager = context?.UIManager;
        if (manager == null) return;

        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        int loadFlag = vo.Load.IncrementLoadFlag();
        var token = vo.Load.LoadToken.Token;

        try
        {
            List<string> scenePaths = [manager.GetPath(vo.Id)];
            string[]? preloadPaths = null;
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
                    preloadPaths = extra;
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
                Resource?[] preloads = await UIResourceLoader.LoadBatchesAsync(preloadPaths, manager.ResourcesPerFrame, manager.NextLoadFrame, token);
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
                    vo.Runtime.LoadedMaskPath = scenePaths[1];
                }
                else
                {
                    vo.Runtime.LoadedMaskPath = null;
                    maskNode?.QueueFree();
                }
            }
            else
            {
                vo.Runtime.LoadedMaskPath = null;
            }

            vo.Lifecycle.LastColdLoadDuration = System.Diagnostics.Stopwatch.GetElapsedTime(started);
            // 冷加载实例化了全新的 BaseWin/BaseMask，必须走 FirstOpen → Create 完成 OnCreate 与 mask.Init。
            vo.StateMachine.TransitionTo(EUIState.PreLoad, context, OpenTransitionData.FirstOpen);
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
