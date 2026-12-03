using Godot;
using KemoCard.Frame.UI;

namespace KemoCard.Mod.Global.Ui.Toast;

/// <summary>
/// 单条 Toast 节点：负责文案填充与「弹入 + 停留后上移淡出」动画，动画完成回调交给池回收。
/// 位移动画作用于内部视觉容器，避免与父级 <see cref="VBoxContainer"/> 排版互相覆盖。
/// </summary>
public partial class ToastItem : Control
{
    [Export] private Control? _visual;
    [Export] private Label? _lblText;

    private Tween? _enterTween;
    private Tween? _tween;
    private Vector2 _baseVisualPosition;
    private bool _capturedBasePosition;

    public override void _Ready()
    {
        Modulate = Colors.White;
        CaptureBasePosition();
    }

    /// <summary>填充翻译后的文案并播放轻快弹入（借鉴 100bcards 胶囊提示）。</summary>
    public void ShowText(string text)
    {
        StopAndReset();
        Visible = true;
        if (_lblText != null)
        {
            _lblText.AutoTranslateMode = AutoTranslateModeEnum.Disabled;
            _lblText.Text = text;
        }

        var target = _visual ?? this;
        if (UiJuice.CanAnimate(target))
        {
            _enterTween = UiJuice.PlaySheetEnter(target, offsetY: 12f, startScale: 0.9f, duration: 0.20f);
        }
    }

    /// <summary>
    /// 播放生命周期动画：延迟 <paramref name="stayMs"/> 后，并行上移 <paramref name="risePx"/> 与淡出 <paramref name="fadeMs"/>。
    /// 完成后回调 <paramref name="onRecycle"/>。
    /// </summary>
    public void PlayRecycle(float stayMs, float fadeMs, float risePx, Action onRecycle)
    {
        CaptureBasePosition();
        _tween?.Kill();
        var target = _visual ?? this;
        var startY = _visual != null ? _baseVisualPosition.Y : Position.Y;

        _tween = CreateTween();
        _tween.TweenInterval(stayMs / 1000f);
        _tween.SetParallel();
        _tween.TweenProperty(target, "modulate:a", 0f, fadeMs / 1000f)
            .SetTrans(Tween.TransitionType.Cubic)
            .SetEase(Tween.EaseType.In);
        _tween.TweenProperty(target, "position:y", startY - risePx, fadeMs / 1000f)
            .SetTrans(Tween.TransitionType.Quint)
            .SetEase(Tween.EaseType.Out);
        _tween.Chain().TweenCallback(Callable.From(onRecycle));
    }

    public void StopAndReset()
    {
        _enterTween?.Kill();
        _enterTween = null;
        _tween?.Kill();
        _tween = null;
        UiJuice.ResetVisual(this);
        if (_visual != null)
        {
            UiJuice.ResetVisual(_visual);
            if (_capturedBasePosition)
                _visual.Position = _baseVisualPosition;
        }
    }

    private void CaptureBasePosition()
    {
        if (!_capturedBasePosition && _visual != null)
        {
            _baseVisualPosition = _visual.Position;
            _capturedBasePosition = true;
        }
    }
}