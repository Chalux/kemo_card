using Godot;
using KemoCard.Frame.UI.Base;
using KemoCard.Frame.UI.Def;
using KemoCard.Frame.Logging;

namespace KemoCard.Frame.UI;

/// <summary>
/// 集中管理 UI 与 Mask 的动画状态及回调生命周期。
/// 消除分散在 UIVo 和多个 StateHandler 中的 ClearAnim/ClearMaskAnim 重复逻辑。
/// </summary>
public sealed class UIAnimController
{
    private readonly AnimationSlot _uiAnimation = new();
    private readonly AnimationSlot _maskAnimation = new();
    private BaseWin? _uiTarget;
    private BaseMask? _maskTarget;

    #region 动画入口

    /// <summary>注册 UI 动画清除回调</summary>
    public void SetAnimCallback(Action? callback) => _uiAnimation.SetCallback(callback);

    /// <summary>注册 Mask 动画清除回调</summary>
    public void SetMaskAnimCallback(Action? callback) => _maskAnimation.SetCallback(callback);

    /// <summary>清除 UI 动画并调用清除回调；同时把界面动效状态复位为 <see cref="EUIAnimState.None"/>。</summary>
    public void ClearAnim()
    {
        var target = _uiTarget;
        _uiTarget = null;
        _uiAnimation.Clear();
        ResetAnimState(target);
    }

    /// <summary>清除 Mask 动画并调用清除回调；同时把遮罩动效状态复位为 <see cref="EUIAnimState.None"/>。</summary>
    public void ClearMaskAnim()
    {
        var target = _maskTarget;
        _maskTarget = null;
        _maskAnimation.Clear();
        ResetAnimState(target);
    }

    /// <summary>开始打开动画</summary>
    public void StartOpenAnim(EAnimType animType, OpenTransitionData transition, BaseWin win, Action onDone)
    {
        if (animType == EAnimType.None || (animType == EAnimType.SkipReOpen && transition.IsAlreadyOpen))
        {
            ClearAnim();
            if (GodotObject.IsInstanceValid(win))
            {
                win.AnimState = EUIAnimState.None;
            }
            onDone();
            return;
        }

        ClearAnim();
        _uiTarget = win;
        _uiAnimation.Play(done =>
        {
            if (!GodotObject.IsInstanceValid(win))
            {
                done();
                return null;
            }
            win.AnimState = EUIAnimState.Open;
            return ((IWindowLifecycleInvoker)win).InvokeOpenAnim(done);
        }, () =>
        {
            if (GodotObject.IsInstanceValid(win))
            {
                win.AnimState = EUIAnimState.None;
                UIManager.InvokeCallback(
                    () => ((IWindowLifecycleInvoker)win).InvokeOpenAnimDone(),
                    win.UIVo?.Id ?? win.UIId,
                    "打开动画完成回调");
            }
            if (ReferenceEquals(_uiTarget, win))
            {
                _uiTarget = null;
            }
            onDone();
        });
    }

    /// <summary>开始 Mask 打开动画</summary>
    public void StartMaskOpenAnim(BaseMask mask, Action onDone)
    {
        ClearMaskAnim();
        _maskTarget = mask;
        _maskAnimation.Play(done =>
        {
            if (!GodotObject.IsInstanceValid(mask))
            {
                done();
                return null;
            }
            mask.AnimState = EUIAnimState.Open;
            return ((IMaskLifecycleInvoker)mask).InvokeMaskOpenAnim(done);
        }, () =>
        {
            if (GodotObject.IsInstanceValid(mask))
            {
                mask.AnimState = EUIAnimState.None;
                UIManager.InvokeCallback(
                    () => ((IMaskLifecycleInvoker)mask).InvokeMaskOpenAnimDone(),
                    mask.UIVo?.Id ?? "Mask",
                    "遮罩打开动画完成回调");
            }
            if (ReferenceEquals(_maskTarget, mask))
            {
                _maskTarget = null;
            }
            onDone();
        });
    }

    /// <summary>开始关闭动画</summary>
    public void StartCloseAnim(EAnimType animType, BaseWin win, Action onDone)
    {
        if (animType == EAnimType.None)
        {
            ClearAnim();
            if (GodotObject.IsInstanceValid(win))
            {
                win.AnimState = EUIAnimState.None;
            }
            onDone();
            return;
        }

        ClearAnim();
        _uiTarget = win;
        _uiAnimation.Play(done =>
        {
            if (!GodotObject.IsInstanceValid(win))
            {
                done();
                return null;
            }
            win.AnimState = EUIAnimState.Close;
            return ((IWindowLifecycleInvoker)win).InvokeCloseAnim(done);
        }, () =>
        {
            if (GodotObject.IsInstanceValid(win))
            {
                win.AnimState = EUIAnimState.None;
            }
            if (ReferenceEquals(_uiTarget, win))
            {
                _uiTarget = null;
            }
            onDone();
        });
    }

    /// <summary>开始 Mask 关闭动画</summary>
    public void StartMaskCloseAnim(BaseMask mask, Action onCloseDone)
    {
        ClearMaskAnim();
        _maskTarget = mask;
        _maskAnimation.Play(done =>
        {
            if (!GodotObject.IsInstanceValid(mask))
            {
                done();
                return null;
            }
            mask.AnimState = EUIAnimState.Close;
            return ((IMaskLifecycleInvoker)mask).InvokeMaskCloseAnim(done);
        }, () =>
        {
            if (GodotObject.IsInstanceValid(mask))
            {
                mask.AnimState = EUIAnimState.None;
                UIManager.InvokeCallback(
                    () => ((IMaskLifecycleInvoker)mask).InvokeMaskClose(),
                    mask.UIVo?.Id ?? "Mask",
                    "遮罩关闭回调");
            }
            if (ReferenceEquals(_maskTarget, mask))
            {
                _maskTarget = null;
            }
            onCloseDone();
        });
    }

    #endregion

    private static void ResetAnimState(BaseWin? win)
    {
        if (win is not null && GodotObject.IsInstanceValid(win))
        {
            win.AnimState = EUIAnimState.None;
        }
    }

    private static void ResetAnimState(BaseMask? mask)
    {
        if (mask is not null && GodotObject.IsInstanceValid(mask))
        {
            mask.AnimState = EUIAnimState.None;
        }
    }

    /// <summary>一次动画的取消账本；回调只能完成当前动画且只完成一次。</summary>
    private sealed class AnimationSlot
    {
        private Action? _cancel;
        private int _version;

        public void SetCallback(Action? callback)
        {
            int version = Clear();
            if (version == _version) _cancel = callback;
        }

        public int Clear()
        {
            int version = ++_version;
            var cancel = _cancel;
            _cancel = null;
            try { cancel?.Invoke(); }
            catch (Exception ex) { AppLog.Error($"UI 动画取消失败：{ex.Message}", "UI"); }
            return version;
        }

        public void Play(Func<Action, Action?> play, Action onDone)
        {
            int version = Clear();
            if (version != _version) return;
            bool completed = false;
            Action? cancel = play(() =>
            {
                if (version != _version || completed) return;
                completed = true;
                // 动画正常完成后必须清空取消句柄：避免后续关闭/销毁调用 Clear() 时误触发已完成的打开动画复位逻辑。
                _cancel = null;
                onDone();
            });
            if (version == _version && !completed)
            {
                _cancel = cancel;
            }
            else if (version != _version)
            {
                // 同步完成回调可能启动另一轮动画；旧取消句柄不能覆盖它。
                try { cancel?.Invoke(); }
                catch (Exception ex) { AppLog.Error($"UI 动画取消失败：{ex.Message}", "UI"); }
            }
        }
    }
}