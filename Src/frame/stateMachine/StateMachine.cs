namespace KemoCard.Frame.StateMachine;

/// <summary>
/// 泛型状态机，管理 TState 的状态流转与 TContext 上下文交互。
/// 通过 Configure 注册各状态的进入/退出回调，通过 TransitionTo 执行状态切换。
/// </summary>
public sealed class StateMachine<TState, TContext> : IStateMachine<TState, TContext>
    where TState : notnull, Enum
    where TContext : notnull
{
    private TState _currentState = default!;
    private TState _lastEnteredState = default!;
    private bool _hasState;
    private bool _entered;
    private int _version;
    private readonly Dictionary<TState, StateConfig> _configs = [];

    public TState CurrentState => _currentState;

    /// <summary>
    /// 配置指定状态的进入和退出回调
    /// </summary>
    /// <param name="state">目标状态</param>
    /// <param name="onEnter">进入该状态时触发，参数：(来源状态, 上下文, 附加数据)</param>
    /// <param name="onExit">离开该状态时触发，参数：(目标状态, 上下文)</param>
    public void Configure(TState state, Action<TState, TContext?, object?>? onEnter, Action<TState, TContext?>? onExit = null)
    {
        _configs[state] = new StateConfig(state, onEnter, onExit);
    }

    /// <summary>
    /// 设置初始状态（不触发回调）
    /// </summary>
    public void SetInitialState(TState state)
    {
        _currentState = state;
        _lastEnteredState = state;
        _hasState = true;
        _entered = true;
    }

    /// <summary>
    /// 执行状态切换：先切到目标状态，再依次触发旧状态 OnExit、新状态 OnEnter。
    /// </summary>
    /// <remarks>
    /// <para>状态在 OnExit <b>之前</b>写入：OnExit 里读 <see cref="CurrentState"/> 才是「正在切往哪」，
    /// 也避免 OnExit 抛异常时状态机停在旧状态、与新状态回调已执行的事实矛盾。</para>
    /// <para><b>重入保护：</b>若 OnExit 内部再次调用 <see cref="TransitionTo"/>，内层切换会接管本次流转
    /// （跳过从未进入的目标状态退出/进入），外层检测到版本变化后直接返回，避免出现
    /// 「对未进入过的状态调用 OnExit，再在其后补调 OnEnter」的错序回调。</para>
    /// <para><b>无迁移表</b>：任意状态可跳到任意状态，调用方负责保证路径合法。</para>
    /// </remarks>
    /// <param name="targetState">目标状态</param>
    /// <param name="context">状态上下文</param>
    /// <param name="data">传递给目标状态进入回调的附加数据</param>
    public void TransitionTo(TState targetState, TContext? context = default, object? data = null)
    {
        int version = ++_version;
        bool mayExit = _hasState && _entered;
        TState prevState = _currentState;
        TState fromState = _lastEnteredState;

        _currentState = targetState;
        _hasState = true;
        _entered = false;

        if (mayExit && _configs.TryGetValue(prevState, out var prevConfig) && prevConfig.OnExit is not null)
        {
            prevConfig.OnExit(targetState, context);
        }

        // OnExit 内重入切换已接管：新状态由内层完成 Enter，不得再对旧目标补调 OnEnter。
        if (version != _version)
        {
            return;
        }

        _lastEnteredState = targetState;
        _entered = true;
        if (_configs.TryGetValue(targetState, out var targetConfig) && targetConfig.OnEnter is not null)
        {
            targetConfig.OnEnter(fromState, context, data);
        }
    }

    /// <summary>
    /// 触发当前状态的进入回调，一般用于首次启动或重新进入已有状态
    /// </summary>
    public void Enter(TState from, TContext? context = default, object? data = null)
    {
        _version++;
        _lastEnteredState = _currentState;
        _hasState = true;
        _entered = true;
        if (_configs.TryGetValue(_currentState, out var config) && config.OnEnter is not null)
        {
            config.OnEnter(from, context, data);
        }
    }

    private sealed class StateConfig(TState state, Action<TState, TContext?, object?>? onEnter, Action<TState, TContext?>? onExit) : IStateHandler<TState, TContext>
    {
        public TState State => state;
        public Action<TState, TContext?, object?>? OnEnter => onEnter;
        public Action<TState, TContext?>? OnExit => onExit;
    }

    /// <summary>清理全部配置与当前状态；已进入状态会先收到一次 OnExit 回调。</summary>
    public void ClearState()
    {
        Action<TState, TContext?>? onExit = null;
        if (_hasState && _entered && _configs.TryGetValue(_currentState, out var config))
        {
            onExit = config.OnExit;
        }

        // 先复位内部状态再触发 OnExit，确保 OnExit 抛异常或重入时不会重复清理或残留脏状态。
        _version++;
        _currentState = default!;
        _lastEnteredState = default!;
        _hasState = false;
        _entered = false;
        _configs.Clear();

        onExit?.Invoke(default!, default);
    }

    public IEnumerable<IStateHandler<TState, TContext>> GetConfigHandlers()
    {
        return _configs.Values;
    }
}
