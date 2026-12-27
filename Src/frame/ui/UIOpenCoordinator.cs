using Godot;
using KemoCard.Frame.Logging;
using KemoCard.Frame.UI.Def;
using KemoCard.Frame.UI.States;

namespace KemoCard.Frame.UI;

/// <summary>
/// UI 打开协调器：管理打开队列、当前打开项、并发控制及加载超时检查。
/// 从 UIManager 中拆分出的独立组件。
/// </summary>
public sealed class UIOpenCoordinator(UIManager manager)
{
    private readonly List<UIVo> _openQueue = [];
    private readonly Dictionary<UIVo, int> _dispatchingCounts = [];
    private UIVo? _currOpening;

    public UIVo? CurrentOpening => _currOpening;

    internal void MarkDispatchingOpen(UIVo vo)
    {
        _dispatchingCounts[vo] = _dispatchingCounts.TryGetValue(vo, out var count) ? count + 1 : 1;
    }

    internal void ClearDispatchingOpen(UIVo vo)
    {
        if (!_dispatchingCounts.TryGetValue(vo, out var count))
        {
            return;
        }

        if (count <= 1)
        {
            _dispatchingCounts.Remove(vo);
        }
        else
        {
            _dispatchingCounts[vo] = count - 1;
        }
    }

    private bool IsDispatchingOpen(UIVo vo) => _dispatchingCounts.ContainsKey(vo);

    /// <summary>该 VO 是否正在排队或当前打开中（供缓存到期校验跳过在途请求）。</summary>
    public bool IsPending(UIVo vo)
    {
        if (ReferenceEquals(_currOpening, vo))
        {
            return true;
        }

        for (int i = 0; i < _openQueue.Count; i++)
        {
            if (ReferenceEquals(_openQueue[i], vo))
            {
                return true;
            }
        }

        return false;
    }

    public void EnqueueOpen(UIVo vo)
    {
        _openQueue.Remove(vo);
        if (ReferenceEquals(_currOpening, vo))
        {
            _currOpening = null;
        }
        _openQueue.Add(vo);
        OpenNext();
    }

    public void OpenNext()
    {
        if (_currOpening != null)
        {
            switch (_currOpening.StateMachine.CurrentState)
            {
                case EUIState.Load:
                case EUIState.PreLoad:
                case EUIState.Create:
                    return;
                case EUIState.Open when IsDispatchingOpen(_currOpening):
                    return;
                default:
                    _currOpening = null;
                    break;
            }
        }

        while (_openQueue.Count > 0)
        {
            UIVo vo = _openQueue[0];
            _openQueue.RemoveAt(0);
            if (vo.StateMachine.CurrentState == EUIState.Destroy) continue;
            _currOpening = vo;
            vo.StateMachine.TransitionTo(EUIState.Load, vo);
            return;
        }
    }

    public bool RemoveFromQueue(UIVo vo)
    {
        return _openQueue.Remove(vo);
    }

    private double _timeoutElapsed;

    internal void Tick(double delta)
    {
        _timeoutElapsed += delta;
        if (_timeoutElapsed < 0.2) return;
        _timeoutElapsed = 0;
        CheckLoadTimeout();
    }

    public void CheckLoadTimeout()
    {
        var uiManager = manager;
        if (uiManager?.VoRegistry is null)
        {
            return;
        }

        // 先做无分配扫描：常规帧几乎没有 Load/PreLoad 中的界面，避免每帧分配快照数组。
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        List<UIVo>? timedOut = null;
        foreach (var vo in uiManager.VoRegistry.Map.Values)
        {
            if (vo.StateMachine.CurrentState is not (EUIState.Load or EUIState.PreLoad))
            {
                continue;
            }
            if (vo.Lifecycle.LoadTime == 0)
            {
                continue;
            }

            long elapsed = now - vo.Lifecycle.LoadTime;
            if (elapsed <= UIConsts.UI_LOAD_TIMEOUT_MS)
            {
                continue;
            }

            (timedOut ??= []).Add(vo);
        }

        if (timedOut is null)
        {
            return;
        }

        foreach (var vo in timedOut)
        {
            if (vo.StateMachine.CurrentState is not (EUIState.Load or EUIState.PreLoad))
            {
                continue;
            }

            long elapsed = now - vo.Lifecycle.LoadTime;
            AppLog.Error($"UI 管理器: 加载UI<{vo.Id}> 超时（{elapsed}ms），强制销毁。", "UI");
            vo.StateMachine.TransitionTo(EUIState.Destroy, vo);
            ResetCurrentOpening(vo);
            OpenNext();
        }
    }

    internal void ResetCurrentOpening(UIVo vo, int expectedPreLoadFlag)
    {
        if (ReferenceEquals(_currOpening, vo) && vo.Load.PreLoadFlag == expectedPreLoadFlag)
        {
            _currOpening = null;
        }
    }

    public void ResetCurrentOpening(UIVo vo)
    {
        _dispatchingCounts.Remove(vo);
        if (ReferenceEquals(_currOpening, vo)) _currOpening = null;
    }

    /// <summary>清空打开队列与当前项（管理器离场时避免残留引用）。</summary>
    public void Clear()
    {
        _timeoutElapsed = 0;
        _openQueue.Clear();
        _currOpening = null;
        _dispatchingCounts.Clear();
    }
}
