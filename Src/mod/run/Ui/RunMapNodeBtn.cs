using KemoCard.Domain.Presentation;
using Godot;
using KemoCard.Frame.UI;
using KemoCard.Mod.Global.Ui.Comp;

namespace KemoCard.Mod.Run.Ui;

public enum EMapNodeVisualState
{
    Locked = 0,
    Available = 1,
    Active = 2,
    Completed = 3,
}

/// <summary>
/// 地图站点徽章：上方像素图标、下方类型名。文字由内部 Label 承担，
/// 并通过 <c>MapNodePlate.gdshader</c> 呈现战争迷雾 / 流动 HDR 符文边 / 高亮 / 古铜封印状态。
/// </summary>
public partial class RunMapNodeBtn : BaseKemoButton
{
    private static readonly Color DimmedTint = new(0.74f, 0.70f, 0.84f, 0.92f);
    private static readonly Color DefaultPulseColor = new(0.949f, 0.639f, 0.227f);

    [Export] private TextureRect? _icon;
    [Export] private Label? _caption;

    private bool _pulsing;
    private float _pulsePhase;
    private float _hoverAmount;
    private bool _hovered;
    private Color _accentColor = DefaultPulseColor;
    private EMapNodeVisualState _visualState = EMapNodeVisualState.Locked;
    private ShaderMaterial? _plateMat;
    private Tween? _hoverTween;

    public Color AccentColor => _accentColor;
    public Action<bool>? HoverChanged { get; set; }

    public override void _EnterTree()
    {
        base._EnterTree();
        _plateMat = Material as ShaderMaterial;
        Binder.Bind(
            () => PresentationSettings.HighVisualEffectsChanged += OnHighVisualEffectsChanged,
            () => PresentationSettings.HighVisualEffectsChanged -= OnHighVisualEffectsChanged);
        Binder.OnMouseEnterExit(this, () => OnNodeHover(true), () => OnNodeHover(false));
        ApplyShaderState();
    }

    protected override void OnExitTree()
    {
        _hoverTween?.Kill();
        _hoverTween = null;
        _hovered = false;
        _hoverAmount = 0f;
        HoverChanged = null;
        base.OnExitTree();
    }

    public void BindVisual(
        Texture2D? icon,
        string caption,
        bool dimmed,
        EMapNodeVisualState? state = null,
        Color? accentColor = null)
    {
        var previousState = _visualState;
        _visualState = state ?? (dimmed ? EMapNodeVisualState.Locked : EMapNodeVisualState.Available);
        _accentColor = accentColor ?? DefaultPulseColor;

        if (_icon is not null)
        {
            _icon.Texture = icon;
            _icon.Visible = icon is not null;
            _icon.Modulate = dimmed ? DimmedTint : Colors.White;
        }

        if (_caption is not null)
        {
            _caption.Text = caption;
            _caption.Modulate = dimmed ? DimmedTint : Colors.White;
        }

        _plateMat ??= Material as ShaderMaterial;
        ApplyShaderState();
        SetPulsing(_visualState is EMapNodeVisualState.Available or EMapNodeVisualState.Active);

        if (previousState != EMapNodeVisualState.Completed && _visualState == EMapNodeVisualState.Completed
            && IsVisibleInTree() && UiJuice.CanAnimate(this))
        {
            UiJuice.PlayPop(this, peakScale: 1.24f, duration: 0.28f, flashColor: new Color(1.25f, 1.02f, 0.72f, 1f));
        }

        QueueRedraw();
    }

    private void OnHighVisualEffectsChanged() => ApplyShaderState();

    private void ApplyShaderState()
    {
        if (_plateMat is null || !GodotObject.IsInstanceValid(_plateMat))
            return;

        _plateMat.SetShaderParameter("node_state", (int)_visualState);
        _plateMat.SetShaderParameter("accent_color", _accentColor);
        _plateMat.SetShaderParameter("hover_amount", _hoverAmount);
        _plateMat.SetShaderParameter("enable_fx", PresentationSettings.HighVisualEffectsEnabled ? 1f : 0f);
    }

    private void OnNodeHover(bool hovered)
    {
        if (_hovered == hovered)
            return;

        _hovered = hovered;
        HoverChanged?.Invoke(hovered);

        _hoverTween?.Kill();
        if (!UiJuice.CanAnimate(this))
        {
            _hoverAmount = hovered ? 1f : 0f;
            _plateMat?.SetShaderParameter("hover_amount", _hoverAmount);
            return;
        }

        _hoverTween = CreateTween();
        _hoverTween.TweenMethod(
                Callable.From<float>(v =>
                {
                    _hoverAmount = v;
                    if (_plateMat is not null && GodotObject.IsInstanceValid(_plateMat))
                        _plateMat.SetShaderParameter("hover_amount", v);
                }),
                _hoverAmount,
                hovered ? 1f : 0f,
                hovered ? 0.16f : 0.2f)
            .SetTrans(Tween.TransitionType.Cubic)
            .SetEase(Tween.EaseType.Out);
    }

    /// <summary>只有当前可选或激活站点才呼吸，避免已完成或不可达节点抢注意力。</summary>
    private void SetPulsing(bool on)
    {
        if (_pulsing == on)
            return;

        _pulsing = on;
        SetProcess(on);
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        _pulsePhase += (float)delta * 2.4f;
        QueueRedraw();
    }

    public override void _Draw()
    {
        base._Draw();
        if (_visualState == EMapNodeVisualState.Completed && Size.X >= 20f && Size.Y >= 20f)
        {
            // 右上角像素感完成印章（关闭高阶特效时仍清晰可辨）。
            var sealColor = KemoCard.Mod.Global.Ui.Themes.KemoPalette.AccentDim;
            var bx = Size.X - 16f;
            var by = 4f;
            DrawRect(new Rect2(bx, by, 12f, 12f), new Color(0.11f, 0.08f, 0.16f, 0.85f), true);
            DrawRect(new Rect2(bx, by, 12f, 12f), sealColor, false, 1.5f);
            DrawLine(new Vector2(bx + 2.5f, by + 6.5f), new Vector2(bx + 5f, by + 9f), sealColor, 2f);
            DrawLine(new Vector2(bx + 5f, by + 9f), new Vector2(bx + 9.5f, by + 3.5f), sealColor, 2f);
            return;
        }
        if (!_pulsing)
            return;

        var wave = 0.5f + 0.5f * Mathf.Sin(_pulsePhase);
        var hdr = PresentationSettings.HighVisualEffectsEnabled ? 1.25f : 1.0f;
        var glowColor = new Color(_accentColor.R * hdr, _accentColor.G * hdr, _accentColor.B * hdr, 1f);
        DrawRect(
            new Rect2(-5f, -5f, Size.X + 10f, Size.Y + 10f),
            new Color(glowColor, (0.06f + 0.11f * wave) * (_hovered ? 1.5f : 1f)),
            false,
            3f);
        DrawRect(
            new Rect2(-2f, -2f, Size.X + 4f, Size.Y + 4f),
            new Color(glowColor, (0.24f + 0.34f * wave) * (_hovered ? 1.3f : 1f)),
            false,
            2f);
    }
}
