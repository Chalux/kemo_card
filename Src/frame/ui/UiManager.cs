using Godot;
using KemoCard.Frame.Logging;
using KemoCard.Frame.Mvc;
using KemoCard.Frame.StateMachine;
using KemoCard.Frame.UI.Base;
using KemoCard.Frame.UI.Def;
using KemoCard.Frame.UI.States;
using KemoCard.Frame.Util;
using static Godot.Control;

namespace KemoCard.Frame.UI;

/// <summary>
/// UI 管理器接口
/// </summary>
public interface IUIManager
{
    Task<UIVo?> OpenAsync(string id, object? payload = null, UIOpenOpt? openOpt = null);
    Task<UIVo?> OpenAsync<TPayload>(UiId<TPayload> id, TPayload? payload = default, UIOpenOpt? openOpt = null);
    Task<UIVo?> OpenChildAsync(string childId, object? payload = null, UIOpenOpt? openOpt = null);
    void Close(string id);
    void CloseAllPop();
    void CloseAllByType(EUIType type);
    void CloseAllExclude(IReadOnlyList<string>? excludeIds = null);
    UIVo? GetUIVo(string id);
    BaseWin? GetWin(string id);
    T? GetWin<T>(string id) where T : BaseWin;
    UILayer? GetLayer(EUILayer layer);
    bool IsUITop(string id);
    string GetPath(string id);

    /// <summary>UI 导航栈</summary>
    UIStack NavStack { get; }
    /// <summary>返回上一级 UI（关闭当前，恢复上一个）</summary>
    Task<UIVo?> BackAsync();
}

/// <summary>
/// UI 管理器：门面角色，委托给 UILayerManager / UIVoRegistry / UIOpenCoordinator 等子组件。
/// </summary>
public partial class UIManager : Node, IUIManager
{
    // 工具视口、临时场景可以嵌套创建管理器，离场必须恢复仍存活的宿主。
    private static readonly List<UIManager> ActiveManagers = [];
    public static UIManager? Instance => ActiveManagers.Count == 0 ? null : ActiveManagers[^1];

    private void Activate()
    {
        if (ReferenceEquals(Instance, this)) return;
        ActiveManagers.Remove(this);
        ActiveManagers.Add(this);
    }

    /// <summary>
    /// 归属门面提供者：界面通过它取所属功能模块的门面。
    /// 由组合根注入；未注入时 <see cref="UIVo.OwnerModId"/> 相关取数会明确失败而非静默返回 null。
    /// </summary>
    public IUiFacadeProvider? FacadeProvider { get; private set; }
    internal Func<BaseDlg, IDialogPresentation>? DialogPresentationFactory { get; private set; }

    public EventDispatcher EventDispatcher { get; } = new();
    public UIStack NavStack { get; } = new();

    internal UILayerManager LayerManager { get; } = new();
    internal UIVoRegistry VoRegistry { get; private set; } = null!;
    internal UIOpenCoordinator OpenCoordinator { get; private set; } = null!;

    private UIRuntimeRegistry _registry = null!;
    private bool _inited;
    private TaskCompletionSource? _nextLoadFrame;
    internal int ResourcesPerFrame { get; private set; }
    private bool _updatingLayers;
    private bool _layersDirty;
    private GodotMainThreadSyncContext? _syncContext;
    private Control? _uiRoot;
    private Control? _uiTopRoot;
    private bool _ownsUiRoot;
    private bool _ownsUiTopRoot;

    public override void _Ready()
    {
        Activate();
        // 子组件（打开队列 / 缓存回收 / 同步上下文泵）都挂在 _Process 上：
        // 即使场景树暂停也要继续跑，否则暂停态界面中的 await 会一起冻住。
        ProcessMode = ProcessModeEnum.Always;
    }

    public override void _ExitTree()
    {
        var wasInited = _inited;
        _inited = false;
        ActiveManagers.Remove(this);

        var frame = _nextLoadFrame;
        _nextLoadFrame = null;
        frame?.TrySetCanceled();
        var sync = _syncContext;
        _syncContext = null;
        try
        {
            if (wasInited) ReleaseWindows();
        }
        finally
        {
            // 待处理请求先完成，随后在主线程排空续体。
            sync?.Uninstall();
        }
    }

    private void ReleaseWindows()
    {
        // 先清理 VO 引用的界面/遮罩与缓存节点，避免脱树缓存节点成为 ObjectDB 孤儿。
        foreach (var vo in SnapshotAllVos())
        {
            var ui = vo.Runtime.UI;
            var mask = vo.Runtime.Mask;
            try
            {
                FailPendingOpen(vo);
                vo.Load.Dispose();
                vo.Anim.ClearAnim();
                vo.Anim.ClearMaskAnim();
                vo.Runtime.HideBool.Destroy();
                vo.Runtime.RemoveFromNode();
            }
            catch (Exception ex)
            {
                AppLog.Error($"UI 管理器退出时清理UI<{vo.Id}> 失败（已继续清理）：{ex.Message}", "UI");
            }
            finally
            {
                vo.Runtime.UI = null;
                vo.Runtime.Mask = null;
                if (GodotObject.IsInstanceValid(mask) && !mask!.IsQueuedForDeletion())
                    mask.QueueFree();
                if (GodotObject.IsInstanceValid(ui) && !ui!.IsQueuedForDeletion())
                    ui.QueueFree();
            }
        }

        VoRegistry?.Clear();
        OpenCoordinator?.Clear();
        NavStack.Clear();
        EventDispatcher.OffAll();
        LayerManager.Clear();

        if (_ownsUiRoot && GodotObject.IsInstanceValid(_uiRoot) && !_uiRoot!.IsQueuedForDeletion())
            _uiRoot.QueueFree();
        if (_ownsUiTopRoot && GodotObject.IsInstanceValid(_uiTopRoot) && !_uiTopRoot!.IsQueuedForDeletion())
            _uiTopRoot.QueueFree();
        FacadeProvider = null;
        DialogPresentationFactory = null;
        _uiRoot = null;
        _uiTopRoot = null;
        _ownsUiRoot = false;
        _ownsUiTopRoot = false;
        _updatingLayers = false;
        _layersDirty = false;
    }

    public override void _Process(double delta)
    {
        var frame = _nextLoadFrame;
        _nextLoadFrame = null;
        frame?.TrySetResult();
        _syncContext?.Pump();
        if (!_inited) return;

        OpenCoordinator.Tick(delta);
        VoRegistry.Tick(delta);
    }

    public void Init(UIManagerInitOpt opt)
    {
        if (_inited)
        {
            AppLog.Error("UI 管理器已初始化，请勿重复初始化.", "UI");
            return;
        }

        if (opt.Registry is null)
        {
            AppLog.Error("UI 管理器: 缺少 UIRuntimeRegistry，无法初始化。", "UI");
            return;
        }

        // 先检查根容器来源，避免 StageRoot 为空时创建两个从未挂树的孤儿 Control。
        bool needsCreatedRoot = opt.UIRoot is null || opt.UITopRoot is null;
        bool needsAttach = (opt.UIRoot is not null && opt.UIRoot.GetParent() is null)
            || (opt.UITopRoot is not null && opt.UITopRoot.GetParent() is null);
        if (opt.StageRoot is null && (needsCreatedRoot || needsAttach))
        {
            AppLog.Error("UI 管理器: 未提供 StageRoot 且 UI 根容器未挂入场景树，无法初始化。", "UI");
            return;
        }

        Control uiRoot = opt.UIRoot ?? CreateFullScreenRoot("UIRoot");
        Control uiTopRoot = opt.UITopRoot ?? CreateFullScreenRoot("UITopRoot");
        if (uiRoot.GetParent() == null) opt.StageRoot!.AddChild(uiRoot);
        if (uiTopRoot.GetParent() == null) opt.StageRoot!.AddChild(uiTopRoot);

        _uiRoot = uiRoot;
        _uiTopRoot = uiTopRoot;
        _ownsUiRoot = opt.UIRoot is null;
        _ownsUiTopRoot = opt.UITopRoot is null;

        _registry = opt.Registry;
        ResourcesPerFrame = Math.Max(1, opt.ResourcesPerFrame);
        FacadeProvider = opt.FacadeProvider;
        DialogPresentationFactory = opt.DialogPresentationFactory;

        var handlers = opt.StateHandlers ?? CreateDefaultStateHandlers();
        VoRegistry = new UIVoRegistry(this, handlers);
        OpenCoordinator = new UIOpenCoordinator(this);
        LayerManager.Init(uiRoot, uiTopRoot, [.. opt.Layers], [.. opt.TopLayers], opt.LayerOpenOpts);

        // 归属校验需要组合根的已装配功能 Mod 清单。
        _registry.Validate(opt.KnownOwnerModIds);

        if (!IsInsideTree())
        {
            AppLog.Warning(
                "UI 管理器在加入场景树前调用了 Init：分帧预加载将退化为同步加载，超时检查与缓存Tick需待入树后运行。",
                "UI");
        }

        _syncContext = new GodotMainThreadSyncContext(static (callback, state) =>
            Callable.From(() => callback(state)).CallDeferred());
        _syncContext.Install();
        Activate();
        // 最后才置位：初始化中途失败不会留下「已初始化但子组件缺失」的半成品状态。
        _inited = true;
    }

    internal Task NextLoadFrame(CancellationToken token)
    {
        if (!_inited) return Task.FromCanceled(new CancellationToken(true));
        if (token.IsCancellationRequested) return Task.FromCanceled(token);
        if (!IsInsideTree() || !IsProcessing()) return Task.CompletedTask;
        _nextLoadFrame ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return _nextLoadFrame.Task.WaitAsync(token);
    }

    /// <summary>按路由预热场景。由调用方持有返回数组，释放后允许引擎回收资源。</summary>
    public Task<Resource?[]> PrewarmAsync(IEnumerable<string> ids, CancellationToken token = default)
    {
        if (!_inited) throw new InvalidOperationException("请先初始化 UI 管理器。");
        ArgumentNullException.ThrowIfNull(ids);
        return UIResourceLoader.LoadBatchesAsync(ids.Distinct(StringComparer.Ordinal).Select(GetPath),
            ResourcesPerFrame, NextLoadFrame, token);
    }

    #region 打开/关闭
    public Task<UIVo?> OpenAsync<TPayload>(UiId<TPayload> id, TPayload? payload = default, UIOpenOpt? openOpt = null)
    {
        return OpenAsync(id.Value, payload, openOpt);
    }

    public Task<UIVo?> OpenAsync(string id, object? payload = null, UIOpenOpt? openOpt = null)
    {
        TaskCompletionSource<UIVo?> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // 未初始化时 _registry 为 null：宁可返回失败任务 + 明确日志，也不要 NullReferenceException。
        if (!_inited)
        {
            AppLog.Error($"UI 管理器: 尚未初始化，无法打开UI<{id}>。", "UI");
            InvokeCallback(openOpt?.OnFail, id, "打开失败回调");
            tcs.SetResult(null);
            return tcs.Task;
        }

        UIRuntimeEntry? entry = _registry.Get(id);
        if (entry == null)
        {
            AppLog.Error($"UI 管理器: 打开UI<{id}> 失败, 路由未注册", "UI");
            InvokeOpenFail(null, null, openOpt, id);
            tcs.SetResult(null);
            return tcs.Task;
        }

        UILayer? layer = ResolveLayer(entry, openOpt, out string? failReason);
        if (failReason != null)
        {
            AppLog.Error(failReason, "UI");
            InvokeOpenFail(entry, layer, openOpt, id);
            tcs.SetResult(null);
            return tcs.Task;
        }

        UIOpenOpt finalOpt = MergeOpenOpt(entry, layer, openOpt);

        bool skipOpen = false;
        if (finalOpt.SkipOpenCheck is { } skipOpenCheck)
        {
            try
            {
                skipOpen = skipOpenCheck(payload);
            }
            catch (Exception ex)
            {
                AppLog.Error($"UI 管理器: 打开UI<{id}> 的 SkipOpenCheck 异常，按打开失败处理：{ex.Message}", "UI");
                skipOpen = true;
            }
        }

        if (skipOpen)
        {
            UIManager.InvokeCallback(finalOpt.OnFail, id, "打开失败回调");
            tcs.SetResult(null);
            return tcs.Task;
        }

        UIVo vo = VoRegistry.GetOrCreate(id, entry.Type, entry.OwnerModId, payload);

        // 被后续请求取代不等于成功打开：先触发旧请求的 OnFail / 使其任务失败，再失效旧轮次。
        int preLoadFlagBefore = vo.Load.PreLoadFlag;
        bool hadPendingOpen = vo.OpenTaskSource != null;
        FailPendingOpen(vo);
        // OnFail 回调可能同步重入 OpenAsync/Close 同一界面：不得继续覆盖重入请求或已关闭/销毁的 VO。
        if (hadPendingOpen && (vo.Load.PreLoadFlag != preLoadFlagBefore
            || vo.OpenTaskSource != null || !ReferenceEquals(VoRegistry.Get(id), vo)))
        {
            InvokeCallback(finalOpt.OnFail, id, "打开失败回调");
            return Task.FromResult<UIVo?>(null);
        }
        vo.Load.BeginRequest();
        vo.Anim.ClearAnim();
        vo.Anim.ClearMaskAnim();

        // 必须写回：状态处理器（层级挂载 / 遮罩 / 动画 / 缓存 / 回调）统一读 vo.OpenOpt，
        // 不写回会让 MergeOpenOpt 的结果被丢弃，整个 UIOpenOpt 参数体系失效，且 await OpenAsync 永不返回。
        vo.OpenOpt = finalOpt;

        vo.Payload = payload;
        vo.OpenTaskSource = tcs;

        Action<IUIVoHandle>? userOnOpen = finalOpt.OnOpen;
        Action? userOnFail = finalOpt.OnFail;
        finalOpt.OnOpen = opened =>
        {
            finalOpt.OnOpen = null;
            finalOpt.OnFail = null;
            vo.CompleteOpen(vo, tcs);
            InvokeCallback(() => userOnOpen?.Invoke(opened), id, "打开成功回调");
        };
        finalOpt.OnFail = () =>
        {
            finalOpt.OnOpen = null;
            finalOpt.OnFail = null;
            vo.CompleteOpen(null, tcs);
            InvokeCallback(userOnFail, id, "打开失败回调");
        };

        if (entry.Type is EUIType.Pge or EUIType.Pop)
        {
            vo.StateMachine.TransitionTo(EUIState.Load, vo);
            return tcs.Task;
        }

        OpenCoordinator.EnqueueOpen(vo);
        return tcs.Task;
    }

    public Task<UIVo?> OpenChildAsync(string childId, object? payload = null, UIOpenOpt? openOpt = null)
    {
        if (!_inited)
        {
            AppLog.Error($"UI 管理器: 尚未初始化，无法打开子UI<{childId}>。", "UI");
            InvokeCallback(openOpt?.OnFail, childId, "打开失败回调");
            return Task.FromResult<UIVo?>(null);
        }

        string? parent = _registry.GetParentId(childId);
        if (parent == null)
        {
            AppLog.Error($"UI 管理器: 打开子UI<{childId}> 失败，无父路由。回退为普通 OpenAsync", "UI");
            return OpenAsync(childId, payload, openOpt);
        }

        HashSet<string> visited = [];
        string cur = childId;
        // 合法 null 载荷保持 null，不能伪造空 object 污染父界面 Payload 类型。
        object? voForCur = payload;
        // 调用方未指定时不传默认实例：DefaultUIOpenOpt.Value 每个标量都非空，会覆盖父配置与父界面 BaseOpenOpt。
        UIOpenOpt? optForRoot = openOpt;

        while (true)
        {
            if (!visited.Add(cur))
            {
                AppLog.Error($"UI 管理器: 路由存在环，终止于：<{childId}> 。", "UI");
                InvokeOpenFail(_registry.Get(childId), null, openOpt, childId);
                return Task.FromResult<UIVo?>(null);
            }

            UIRouteMeta? curMeta = _registry.Get(cur)?.RouteMeta;
            string? curParent = _registry.GetParentId(cur);
            if (curParent == null)
            {
                return OpenAsync(cur, voForCur, optForRoot);
            }

            // 必须复制：ParentOpenPayload 是启动期注册的共享实例，就地写 pgeId 会污染同路由的后续打开；
            // 非字典载荷原样透传（不能替换成空字典，否则父界面拿不到载荷）。
            if (curMeta?.ParentOpenPayload is Dictionary<string, object?> sharedPayload)
            {
                Dictionary<string, object?> voDict = new(sharedPayload);
                if (voDict.ContainsKey(UIConsts.RoutePageIdKey))
                {
                    voDict[UIConsts.RoutePageIdKey] = cur;
                }
                voForCur = voDict;
            }

            string? grand = _registry.GetParentId(curParent);
            if (grand == null)
            {
                // 只在有实际父级配置/调用方选项时传入；均为空时传 null 让 OpenAsync 走正常默认合并。
                UIOpenOpt? finalOpt = curMeta?.ParentOpenOpt?.Clone();
                if (finalOpt is null)
                {
                    return OpenAsync(curParent, voForCur, optForRoot);
                }
                finalOpt.MergeFrom(optForRoot);
                return OpenAsync(curParent, voForCur, finalOpt);
            }

            cur = curParent;
        }
    }

    public void Close(string id)
    {
        if (!_inited) return;
        UIVo? vo = VoRegistry.Get(id);
        if (vo == null) return;

        OpenCoordinator.ResetCurrentOpening(vo);
        bool removedFromQueue = OpenCoordinator.RemoveFromQueue(vo);

        int preLoadFlagBefore = vo.Load.PreLoadFlag;
        bool hadPendingOpen = vo.OpenTaskSource != null;
        if (hadPendingOpen)
        {
            // 加载/队列中的打开请求被关闭：触发原请求 OnFail 并使任务返回 null。
            FailPendingOpen(vo);
            // OnFail 回调可能同步重入 OpenAsync（重试）/Close / 注销：不要继续关闭外层已失效的请求目标。
            if (vo.Load.PreLoadFlag != preLoadFlagBefore
                || vo.OpenTaskSource != null || !ReferenceEquals(VoRegistry.Get(id), vo))
            {
                OpenCoordinator.OpenNext();
                return;
            }
        }

        // 已在关闭流程（Close / CloseDone / Cache / Destroy）时不得再次 Load.Cancel：
        // 否则 PreLoadFlag 变化会让关闭动画回调 IsCurrentClose() 失配，界面卡在 Close 直到超时强杀。
        // 例外：若该 VO 刚刚从待重开队列被移除且处于 Close 态，其原关闭动画已在 OpenAsync 排队前被取消，
        // 必须直接收尾转入 CloseDone，避免在屏幕上冻结直至看门狗强杀。
        if (vo.IsClose)
        {
            if (vo.StateMachine.CurrentState == EUIState.Close && removedFromQueue)
            {
                vo.StateMachine.TransitionTo(EUIState.CloseDone, vo);
            }
            else if (vo.StateMachine.CurrentState != EUIState.Close)
            {
                vo.Load.Cancel();
            }
            OpenCoordinator.OpenNext();
            return;
        }

        vo.CompleteOpen(null);
        vo.Load.Cancel();
        vo.StateMachine.TransitionTo(EUIState.Close, vo);
        OpenCoordinator.OpenNext();
    }

    public void CloseAllPop()
    {
        if (!_inited) return;
        // 快照：Close → Destroy 会同步从 VoRegistry 删除条目，直接枚举 Map.Values 会抛
        // InvalidOperationException: Collection was modified。
        foreach (var vo in SnapshotOpenVos())
        {
            if (vo.Type == EUIType.Pop)
                Close(vo.Id);
        }
    }

    public void CloseAllByType(EUIType type)
    {
        if (!_inited) return;
        foreach (var vo in SnapshotOpenVos())
        {
            if (vo.Type == type)
                Close(vo.Id);
        }
    }

    public void CloseAllExclude(IReadOnlyList<string>? excludeIds = null)
    {
        if (!_inited) return;
        excludeIds ??= [];
        HashSet<string> excludes = new(excludeIds, StringComparer.Ordinal);
        foreach (var vo in SnapshotOpenVos())
        {
            bool isTop = vo.Runtime.Layer?.IsTop == true
                || (vo.Runtime.Layer is null && vo.OpenOpt.Layer.HasValue
                    && LayerManager.GetLayer(vo.OpenOpt.Layer.Value)?.IsTop == true);
            if (isTop) continue;
            if (excludes.Contains(vo.Id)) continue;
            Close(vo.Id);
        }
    }

    /// <summary>
    /// 取出当前已打开/正在加载或排队的界面快照，供批量关闭使用（关闭过程中注册表会被修改）。
    /// </summary>
    private List<UIVo> SnapshotOpenVos()
    {
        List<UIVo> result = [];
        if (!_inited) return result;
        foreach (var vo in VoRegistry.Map.Values)
        {
            // 仅排除已缓存/已销毁；Wait/Load/PreLoad/Create/Open/Close/CloseDone 都应纳入批量关闭。
            if (vo.StateMachine.CurrentState is not (EUIState.Cache or EUIState.Destroy))
            {
                result.Add(vo);
            }
        }
        return result;
    }

    private List<UIVo> SnapshotAllVos()
    {
        List<UIVo> result = [];
        if (VoRegistry is null) return result;
        foreach (var vo in VoRegistry.Map.Values)
        {
            result.Add(vo);
        }
        return result;
    }

    /// <summary>
    /// 取出某功能 Mod 名下全部界面（含已关闭仍在缓存的），供批量关闭 / 注销使用。
    /// </summary>
    private List<UIVo> SnapshotVosByOwner(string ownerModId)
    {
        List<UIVo> result = [];
        if (!_inited) return result;
        foreach (var vo in VoRegistry.Map.Values)
        {
            if (string.Equals(vo.OwnerModId, ownerModId, StringComparison.Ordinal))
            {
                result.Add(vo);
            }
        }
        return result;
    }

    /// <summary>
    /// 使当前挂起的 OpenAsync 请求失败：经其包装后的 OnFail 完成 Task 并回调业务，
    /// 避免请求被 Close / 覆盖 / 注销时静默丢失 OnFail。
    /// </summary>
    private static void FailPendingOpen(UIVo vo)
    {
        var task = vo.OpenTaskSource;
        if (task is null)
        {
            return;
        }

        // 先摘除旧 task 引用：OnFail 回调可能重入 OpenAsync 建立新请求，不能被随后的收尾误清。
        if (ReferenceEquals(vo.OpenTaskSource, task))
        {
            vo.OpenTaskSource = null;
        }
        var onFail = vo.OpenOpt.OnFail;
        vo.OpenOpt.OnOpen = null;
        vo.OpenOpt.OnFail = null;
        if (onFail is not null)
        {
            InvokeCallback(onFail, vo.Id, "打开失败回调");
        }
        task.TrySetResult(null);
    }

    /// <summary>
    /// 关闭某功能模块的全部界面。
    /// </summary>
    /// <param name="ownerModId">功能 Mod id。</param>
    /// <param name="destroy">
    /// <c>true</c> 表示关闭即销毁、不留缓存（例如会话结束时释放界面）；
    /// <c>false</c> 走常规缓存语义。
    /// </param>
    public void CloseByOwner(string ownerModId, bool destroy = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerModId);
        if (!_inited) return;

        foreach (var vo in SnapshotVosByOwner(ownerModId))
        {
            // 已关闭缓存按自身期限保留；卸载用 UnregisterOwner 清除。
            if (vo.StateMachine.CurrentState is EUIState.Cache or EUIState.Destroy)
            {
                continue;
            }

            if (destroy)
            {
                // OpenOpt 是每个 UIVo 自己的克隆（见 OpenAsync 的写回），改它不会污染注册表默认值。
                vo.OpenOpt.CacheTime = 0;
            }

            Close(vo.Id);
        }
    }

    /// <summary>
    /// 注销某功能 Mod 的全部界面（连 <see cref="UIVo"/> 一并移除），防止 Mod 卸载后残留缓存实例。
    /// 解绑订阅由各节点离场时的 <c>BindingScope</c> 负责，此处无需额外清理。
    /// </summary>
    public void UnregisterOwner(string ownerModId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerModId);
        if (!_inited) return;

        var vos = SnapshotVosByOwner(ownerModId);
        // 先删除声明与所有调度项，清理回调不能重新排入这个 owner。
        _registry.UnregisterOwner(ownerModId);
        foreach (var vo in vos)
        {
            OpenCoordinator.ResetCurrentOpening(vo);
            OpenCoordinator.RemoveFromQueue(vo);
        }
        try
        {
            foreach (var vo in vos)
            {
                FailPendingOpen(vo);
                if (vo.IsOpen)
                {
                    vo.OpenOpt.CacheTime = 0;
                    vo.Load.Cancel();
                    vo.StateMachine.TransitionTo(EUIState.Close, vo);
                }
                else if (vo.StateMachine.CurrentState != EUIState.Destroy)
                {
                    vo.StateMachine.TransitionTo(EUIState.Destroy, vo);
                }
            }
        }
        finally { OpenCoordinator.OpenNext(); }
    }

    public async Task<UIVo?> BackAsync()
    {
        if (!_inited || NavStack.Count < 2) return null;

        string? currentId = NavStack.Top;
        string? prevId = NavStack.Back();

        if (currentId != null) Close(currentId);

        while (prevId != null)
        {
            UIVo? existing = VoRegistry.Get(prevId);
            if (existing != null && existing.IsOpen) return existing;

            UIRuntimeEntry? entry = _registry.Get(prevId);
            if (entry != null)
            {
                return await OpenAsync(prevId, null, null);
            }

            // 已注销的栈项直接弹出跳过，避免永久卡在栈顶。
            NavStack.Remove(prevId);
            prevId = NavStack.Top;
        }

        return null;
    }
    #endregion

    #region 查询
    public UIVo? GetUIVo(string id) => _inited ? VoRegistry.Get(id) : null;

    public BaseWin? GetWin(string id)
    {
        if (!_inited) return null;
        UIVo? vo = VoRegistry.Get(id);
        return vo != null && vo.IsOpen && vo.Runtime.UI is { } ui && GodotObject.IsInstanceValid(ui) ? ui : null;
    }

    public T? GetWin<T>(string id) where T : BaseWin
    {
        if (!_inited) return null;
        UIVo? vo = VoRegistry.Get(id);
        return vo != null && vo.IsOpen && vo.Runtime.UI is { } ui && GodotObject.IsInstanceValid(ui)
            ? ui as T
            : null;
    }

    public UILayer? GetLayer(EUILayer id) => _inited ? LayerManager.GetLayer(id) : null;

    public bool IsUITop(string id)
    {
        if (!_inited) return false;
        UIVo? vo = VoRegistry.Get(id);
        if (vo is null || !vo.IsOpen) return false;

        UILayer? ownLayer = vo.Runtime.Layer;
        if (ownLayer is null || !GodotObject.IsInstanceValid(ownLayer)) return false;

        var allLayers = LayerManager.GetAllLayers();
        int layerIdx = Array.IndexOf(allLayers, ownLayer.Type);
        if (layerIdx < 0) return false;

        for (int i = layerIdx + 1; i < allLayers.Length; i++)
        {
            UILayer? upperLayer = LayerManager.GetLayer(allLayers[i]);
            if (upperLayer == null || !GodotObject.IsInstanceValid(upperLayer)) continue;

            IReadOnlyList<BaseWin> upper = upperLayer.UISort;
            for (int j = 0; j < upper.Count; j++)
            {
                BaseWin ui = upper[j];
                if (!GodotObject.IsInstanceValid(ui)) continue;
                if (ui.UIVo?.OpenOpt.EffectiveNoCover != true)
                {
                    return false;
                }
            }
        }

        string? topId = null;
        IReadOnlyList<BaseWin> layerUIs = ownLayer.UISort;
        for (int i = 0; i < layerUIs.Count; i++)
        {
            BaseWin ui = layerUIs[i];
            if (!GodotObject.IsInstanceValid(ui)) continue;
            if (ui.UIVo?.OpenOpt.EffectiveNoCover == true) continue;
            topId = IdOf(ui);
        }

        return topId is not null && string.Equals(topId, id, StringComparison.Ordinal);
    }

    /// <summary>界面标识统一取 UIVo.Id；未绑定 UIVo 时才退回 BaseUI.UIId。</summary>
    private static string IdOf(BaseWin ui) => ui.UIVo?.Id ?? ui.UIId;

    public string GetPath(string id) => _inited ? _registry.ResolveScenePath(id) : "";
    #endregion

    #region 内部方法
    internal void OpenNext()
    {
        if (_inited) OpenCoordinator.OpenNext();
    }

    /// <summary>
    /// 立即重算层级可见性；重入调用不丢弃而是置脏标记，在本轮结束后收敛重算。
    /// </summary>
    /// <remarks>
    /// 必须同步：打开/关闭动画结束、销毁、重新挂载等调用点都要<em>本轮内</em>看到最终可见性，
    /// 否则同一次 <c>OpenAsync</c> 的后续逻辑（IsUITop、下一次打开、业务在 await 之后读 Visible）会读到过期状态。
    /// </remarks>
    internal void UpdateLayers()
    {
        if (!_inited) return;
        if (_updatingLayers)
        {
            _layersDirty = true;
            return;
        }

        _updatingLayers = true;
        try
        {
            int iterations = 0;
            do
            {
                _layersDirty = false;
                LayerManager.UpdateLayers();
                if (++iterations >= 32)
                {
                    AppLog.Error("UI 层级更新重入超过上限，已终止本轮收敛。", "UI");
                    break;
                }
            } while (_layersDirty);
        }
        finally
        {
            _updatingLayers = false;
            _layersDirty = false;
        }
    }

    internal static void InvokeCallback(Action? callback, string id, string stage)
    {
        try { callback?.Invoke(); }
        catch (Exception ex) { AppLog.Error($"UI<{id}> {stage}失败：{ex.Message}", "UI"); }
    }

    /// <summary>
    /// 打开流程在「注册表查不到路由 / 层级解析失败」这类早期失败时，也要回调 <b>合并后</b> 的 OnFail：
    /// 调用点那份只是 merge 的一层，注册表与层级默认值同样可能声明了失败处理。
    /// </summary>
    private static void InvokeOpenFail(UIRuntimeEntry? entry, UILayer? layer, UIOpenOpt? openOpt, string id)
    {
        UIOpenOpt merged = entry != null ? MergeOpenOpt(entry, layer, openOpt) : openOpt ?? DefaultUIOpenOpt.Value;
        InvokeCallback(merged.OnFail, id, "打开失败回调");
    }

    private static IEnumerable<IStateHandler<EUIState, IUIStateContext>> CreateDefaultStateHandlers()
    {
        yield return new UILoadStateHandler();
        yield return new UIPreLoadStateHandler();
        yield return new UICreateStateHandler();
        yield return new UIOpenStateHandler();
        yield return new UICloseStateHandler();
        yield return new UICloseDoneStateHandler();
        yield return new UIDestroyStateHandler();
    }

    private UILayer? ResolveLayer(UIRuntimeEntry entry, UIOpenOpt? openOpt, out string? failReason)
    {
        failReason = null;
        if (!_inited)
        {
            failReason = $"UI 管理器: 尚未初始化，无法解析UI<{entry.Id}>层级。";
            return null;
        }
        switch (entry.Type)
        {
            case EUIType.Win:
            case EUIType.Dlg:
                {
                    EUILayer? layerId = openOpt?.Layer ?? entry.OpenOpt?.Layer ?? entry.BaseOpenOpt?.Layer ?? DefaultUIOpenOpt.Value.Layer!;
                    UILayer? layer = LayerManager.GetLayer((EUILayer)layerId);
                    if (layer == null)
                        failReason = $"UI 管理器: 打开UI<{entry.Id}> 失败，层级<{layerId}> 不存在。";
                    return layer;
                }
            case EUIType.Pge:
                if (openOpt?.Parent == null || !GodotObject.IsInstanceValid(openOpt.Parent))
                    failReason = $"UI 管理器: 打开UI<{entry.Id}> 失败，父UI不存在。";
                return null;
            case EUIType.Pop:
                {
                    if (openOpt?.Pop?.Target == null || !GodotObject.IsInstanceValid(openOpt.Pop.Target))
                    {
                        failReason = $"UI 管理器: 打开UI<{entry.Id}> 失败，气泡参数Target不存在。";
                        return null;
                    }
                    // 调用方显式指定 Layer 时优先；否则按 Target 所在层级解析，最后回退注册表配置/Pop 层。
                    EUILayer? explicitLayer = openOpt.Layer ?? entry.OpenOpt?.Layer;
                    UILayer? layer = explicitLayer != null
                        ? LayerManager.GetLayer(explicitLayer.Value)
                        : UILayerManager.FindLayerForNode(openOpt.Pop.Target)
                            ?? LayerManager.GetLayer(entry.BaseOpenOpt?.Layer ?? EUILayer.Pop);
                    if (layer == null)
                    {
                        failReason = $"UI 管理器: 打开UI<{entry.Id}> 失败，气泡层级不存在。";
                    }
                    return layer;
                }
            default:
                failReason = $"UI 管理器: 打开UI<{entry.Id}> 失败，类型<{entry.Type}> 不支持打开。";
                return null;
        }
    }

    private static UIOpenOpt MergeOpenOpt(UIRuntimeEntry entry, UILayer? layer, UIOpenOpt? openOpt)
    {
        var result = DefaultUIOpenOpt.Value.Clone();
        result.MergeFrom(entry.BaseOpenOpt);
        result.MergeFrom(layer?.OpenOpt);
        result.MergeFrom(entry.OpenOpt);
        result.MergeFrom(openOpt);
        if (layer != null) result.Layer = layer.Type;
        return result;
    }

    private static Control CreateFullScreenRoot(string name)
    {
        var root = new Control
        {
            Name = name,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        // C# 中赋值 AnchorsPreset 属性无效，必须用 SetAnchorsAndOffsetsPreset
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        return root;
    }
    #endregion
}

public sealed class UIManagerInitOpt
{
    public int ResourcesPerFrame { get; init; } = 8;
    public required UIRuntimeRegistry Registry { get; init; }
    public Control? StageRoot { get; init; }
    public Control? UIRoot { get; init; }
    public Control? UITopRoot { get; init; }
    public required IEnumerable<EUILayer> Layers { get; init; }
    public required IEnumerable<EUILayer> TopLayers { get; init; }
    public Dictionary<EUILayer, UIOpenOpt>? LayerOpenOpts { get; init; }
    public IEnumerable<IStateHandler<EUIState, IUIStateContext>>? StateHandlers { get; init; }

    /// <summary>归属门面提供者（组合根注入）。</summary>
    public IUiFacadeProvider? FacadeProvider { get; init; }
    public Func<BaseDlg, IDialogPresentation>? DialogPresentationFactory { get; init; }

    /// <summary>组合根已装配的功能模块 id 清单，用于归属校验。传 null 跳过该项校验。</summary>
    public IReadOnlyCollection<string>? KnownOwnerModIds { get; init; }
}

public static class UIEvent
{
    public static readonly EventKey<UIOpenPayload> Open = new((int)EUIEvent.Open);
    public static readonly EventKey<UIClosePayload> Close = new((int)EUIEvent.Close);
}