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
    private UIVo? _currOpening;

    public UIVo? CurrentOpening => _currOpening;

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

    public void RemoveFromQueue(UIVo vo)
    {
        _openQueue.Remove(vo);
    }

    public void CheckLoadTimeout()
    {
        var uiManager = manager;
        if (uiManager?.VoRegistry is null)
        {
            return;
        }

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        // 覆盖全部处于 Load / PreLoad 的 VO（含 Pge/Pop 直通打开，它们不经过 _currOpening 队列）。
        UIVo[] snapshot = [.. uiManager.VoRegistry.Map.Values];
        foreach (var vo in snapshot)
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

            AppLog.Error($"UI 管理器: 加载UI<{vo.Id}> 超时（{elapsed}ms），强制销毁。", "UI");
            vo.StateMachine.TransitionTo(EUIState.Destroy, vo);
            ResetCurrentOpening(vo);
            OpenNext();
        }
    }

    public void ResetCurrentOpening(UIVo vo)
    {
        if (ReferenceEquals(_currOpening, vo)) _currOpening = null;
    }

    /// <summary>清空打开队列与当前项（管理器离场时避免残留引用）。</summary>
    public void Clear()
    {
        _openQueue.Clear();
        _currOpening = null;
    }
}
