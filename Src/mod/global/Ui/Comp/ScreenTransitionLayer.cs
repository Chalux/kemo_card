using KemoCard.Domain.Presentation;
using Godot;
using KemoCard.Frame.UI;

namespace KemoCard.Mod.Global.Ui.Comp;

public enum EScreenTransitionStyle
{
    DiamondWipe = 0,
    CombatSlash = 1,
    MistIris = 2,
}

/// <summary>
/// 全局屏幕转场幕布组件：非阻塞揭幕演出，不拦截鼠标输入，不阻塞界面状态切换。
/// </summary>
public partial class ScreenTransitionLayer : Control
{
    public static ScreenTransitionLayer? Current { get; private set; }

    [Export] private ColorRect? _curtain;

    private Tween? _tween;
    private ShaderMaterial? _mat;

    public override void _EnterTree()
    {
        base._EnterTree();
        Current = this;
        _mat = _curtain?.Material as ShaderMaterial;
    }

    public override void _ExitTree()
    {
        _tween?.Kill();
        _tween = null;
        if (Current == this)
            Current = null;
        base._ExitTree();
    }

    public void PlayReveal(EScreenTransitionStyle style, float duration = 0.38f)
    {
        if (_curtain is null || _mat is null || !UiJuice.CanAnimate(this) || duration <= 0f)
        {
            if (_curtain is not null)
                _curtain.Visible = false;
            return;
        }

        _tween?.Kill();
        _mat.SetShaderParameter("style", (int)style);
        _mat.SetShaderParameter("enable_fx", PresentationSettings.HighVisualEffectsEnabled ? 1f : 0f);
        _mat.SetShaderParameter("progress", 1f);
        _curtain.Visible = true;

        _tween = CreateTween();
        _tween.TweenMethod(
                Callable.From<float>(v =>
                {
                    if (_mat is not null && GodotObject.IsInstanceValid(_mat))
                        _mat.SetShaderParameter("progress", v);
                }),
                1f, 0f, duration)
            .SetTrans(Tween.TransitionType.Cubic)
            .SetEase(Tween.EaseType.Out);
        _tween.TweenCallback(Callable.From(() =>
        {
            _tween = null;
            if (_curtain is not null && GodotObject.IsInstanceValid(_curtain))
                _curtain.Visible = false;
        }));
    }
}
