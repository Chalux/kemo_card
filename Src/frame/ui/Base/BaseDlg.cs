using Godot;
using KemoCard.Frame.UI.Def;

namespace KemoCard.Frame.UI.Base;

/// <summary>
/// 对话框基类：统一提供借鉴 100bcards.com 的 <c>sheet</c> 滑入展开入场动效（不阻塞关闭与非树单测）。
/// </summary>
public abstract partial class BaseDlg : BaseWin
{
    public override EUIType UIType => EUIType.Dlg;

    private Tween? _openAnimTween;

    protected override Action? OnOpenAnim(Action done)
    {
        if (!UiJuice.CanAnimate(this))
        {
            done();
            return null;
        }

        _openAnimTween?.Kill();
        _openAnimTween = UiJuice.PlaySheetEnter(this, offsetY: 24f, startScale: 0.96f, duration: 0.26f, onFinished: () =>
        {
            _openAnimTween = null;
            done();
        });

        return () =>
        {
            _openAnimTween?.Kill();
            _openAnimTween = null;
            UiJuice.ResetVisual(this);
        };
    }

    protected override void OnExitTree()
    {
        _openAnimTween?.Kill();
        _openAnimTween = null;
        UiJuice.ResetVisual(this);
        base.OnExitTree();
    }
}