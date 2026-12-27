using KemoCard.Frame.StateMachine;
using KemoCard.Frame.UI.Base;
using KemoCard.Frame.UI.Def;
using KemoCard.Frame.UI.States;

namespace KemoCard.Frame.UI;

/// <summary>
/// 界面数据，作为多个子对象的组合容器，管理界面流程和状态机。
/// 改进后拆分为: Lifecycle / Runtime / Load / Anim 四个职责单一的子对象。
/// </summary>
public sealed class UIVo : IUIStateContext, IUIVoHandle
{
    public readonly StateMachine<EUIState, IUIStateContext> StateMachine = new();

    public string Id { get; }

    /// <summary>归属功能 Mod 的 id：界面只允许通过它取自己功能的门面。</summary>
    public string OwnerModId { get; }

    public EUIType Type { get; }
    public object? Payload { get; set; }
    public UIOpenOpt OpenOpt { get; set; }
    public UIManager Manager { get; }

    /// <summary>生命周期时间戳</summary>
    public UILifecycleState Lifecycle { get; } = new();

    /// <summary>运行时引用（UI节点、遮罩、层级）</summary>
    public UIRuntimeData Runtime { get; }

    /// <summary>异步加载上下文</summary>
    public UILoadContext Load { get; } = new();

    /// <summary>动画管理</summary>
    public UIAnimController Anim { get; } = new();

    /// <summary>UI 节点（委托到 Runtime.UI）</summary>
    public BaseWin? UI { get => Runtime.UI; set => Runtime.UI = value; }
    /// <summary>遮罩节点（委托到 Runtime.Mask）</summary>
    public BaseMask? Mask { get => Runtime.Mask; set => Runtime.Mask = value; }
    /// <summary>所在层级（委托到 Runtime.Layer）</summary>
    public UILayer? Layer { get => Runtime.Layer; set => Runtime.Layer = value; }

    internal TaskCompletionSource<UIVo?>? OpenTaskSource { get; set; }

    UIVo IUIStateContext.UIVo => this;
    UIManager IUIStateContext.UIManager => Manager;

    /// <summary>是否处于「已打开」状态（Create / Open）。</summary>
    /// <remarks>显式枚举而非枚举区间：区间依赖 <see cref="EUIState"/> 的声明顺序，插值即静默改语义。</remarks>
    public bool IsOpen => StateMachine.CurrentState is EUIState.Create or EUIState.Open;

    /// <summary>是否已进入关闭流程（Close / CloseDone / Cache / Destroy，即幂等的「不再视为打开」）。</summary>
    public bool IsClose => StateMachine.CurrentState
        is EUIState.Close or EUIState.CloseDone or EUIState.Cache or EUIState.Destroy;

    public UIVo(string id, EUIType type, string ownerModId, object? payload, UIManager manager,
        IEnumerable<IStateHandler<EUIState, IUIStateContext>> handlers, UIOpenOpt? openOpt = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerModId);
        Id = id;
        OwnerModId = ownerModId;
        Type = type;
        Payload = payload;
        Manager = manager;
        OpenOpt = openOpt?.Clone() ?? DefaultUIOpenOpt.Value.Clone();
        Runtime = new UIRuntimeData(this);

        foreach (var handler in handlers)
        {
            StateMachine.Configure(handler.State, handler.OnEnter, handler.OnExit);
        }
        StateMachine.SetInitialState(EUIState.Wait);
    }

    public void OpenNext()
    {
        Manager.OpenNext();
    }

    internal void CompleteOpen(UIVo? result, TaskCompletionSource<UIVo?>? source = null)
    {
        source ??= OpenTaskSource;
        if (ReferenceEquals(OpenTaskSource, source)) OpenTaskSource = null;
        source?.TrySetResult(result);
    }

    internal TFacade ResolveFacade<TFacade>(string subject) where TFacade : class
    {
        if (string.IsNullOrEmpty(OwnerModId))
        {
            throw new InvalidOperationException($"{subject}尚未绑定 OwnerModId，无法解析归属门面。");
        }

        var provider = Manager.FacadeProvider;
        if (provider is null)
        {
            throw new InvalidOperationException($"{subject}取门面失败：组合根未注入 IUiFacadeProvider。");
        }

        var facade = provider.ResolveUiFacade(OwnerModId);
        if (facade is null)
        {
            throw new InvalidOperationException($"{subject}取门面失败：功能 '{OwnerModId}' 未提供门面。");
        }

        if (facade is not TFacade typed)
        {
            throw new InvalidOperationException(
                $"{subject}取门面类型不匹配：功能 '{OwnerModId}' 提供的是 "
                + $"{facade.GetType().Name}，期望 {typeof(TFacade).Name}；界面只能访问自己归属功能的门面。");
        }

        return typed;
    }
}