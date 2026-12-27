using Godot;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;

namespace KemoCard.Mod.Run.Ui.Items;

public partial class RunOptionCmp : BaseCmp
{
    [Export] private Button? _button;
    [Export] private Label? _details;
    private Action? _action;

    protected override void InitEvent()
    {
        if (_button is not null)
            Binder.OnPressed(_button, () => _action?.Invoke());
    }

    private Tween? _enterTween;

    protected override void OnExitTree()
    {
        _enterTween?.Kill();
        _enterTween = null;
        _action = null;
    }

    public void Bind(string text, string details, bool enabled, Action action, string? buttonVariation = null)
    {
        _action = action;
        if (_button is not null)
        {
            _button.Text = text;
            _button.Disabled = !enabled;
            _button.ThemeTypeVariation = buttonVariation ?? "";
        }
        if (_details is not null)
        {
            _details.Text = details;
            _details.Visible = details.Length > 0;
        }
    }

    public void PlayEnterStagger(float delay)
    {
        if (!IsInsideTree() || !UiJuice.CanAnimate(this))
            return;

        _enterTween?.Kill();
        UiJuice.EnsureVisualOffset(this);
        OffsetTransformPosition = new Vector2(0f, 10f);
        Modulate = Modulate with { A = 0f };
        _enterTween = CreateTween().SetParallel(true);
        _enterTween.TweenProperty(this, Control.PropertyName.OffsetTransformPosition.ToString(), Vector2.Zero, 0.22f)
            .SetDelay(delay).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        _enterTween.TweenProperty(this, CanvasItem.PropertyName.Modulate.ToString(), Colors.White, 0.20f)
            .SetDelay(delay).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
    }

    public void Reset()
    {
        _enterTween?.Kill();
        _enterTween = null;
        OffsetTransformPosition = Vector2.Zero;
        Modulate = Colors.White;
        if (_button is not null)
            _button.ThemeTypeVariation = "";
        _action = null;
    }
}