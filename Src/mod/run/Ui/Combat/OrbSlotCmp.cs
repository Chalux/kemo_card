using Godot;
using KemoCard.Domain.Content.Keywords;
using KemoCard.Frame.UI;
using KemoCard.Mod.Global.Ui.Themes;
using KemoCard.Mod.Global.Ui.Tip;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 单个充能球槽位预制体：负责颜色表现、悬停词条提示与入队闪光，避免在 <see cref="OrbQueueCmp"/> 中
/// 静态铺设多个固定 <see cref="ColorRect"/> 节点。
/// </summary>
public partial class OrbSlotCmp : Control
{
    private readonly BindingScope _binder = new();
    private (string Title, string Body) _tip;
    private Tween? _hoverTween;
    private Tween? _popTween;
    private bool _isEternal;
    private Color? _tint;
    private float _pulse;
    private float _release;
    private readonly Vector2[] _star = new Vector2[8];
    internal bool Occupied => _tint.HasValue;

    public override void _EnterTree()
    {
        base._EnterTree();
        _binder.OnMouseEnterExit(this, OnHoverEntered, OnHoverExited);
    }

    public override void _ExitTree()
    {
        _hoverTween?.Kill();
        _hoverTween = null;
        _popTween?.Kill();
        _popTween = null;
        UiJuice.ResetVisual(this);
        HideTip();
        _binder.UnbindAll();
        base._ExitTree();
    }

    public void Bind(Color color, (string Title, string Body) tip, bool isEternal = false)
    {
        var changed = _tint != color || _isEternal != isEternal;
        _tint = color;
        _pulse = _release = 0f;
        _isEternal = isEternal;
        TooltipText = "";
        _tip = tip;
        QueueRedraw();
        if (changed && IsVisibleInTree())
        {
            _popTween?.Kill();
            _popTween = UiJuice.PlayPop(this, peakScale: 1.18f, duration: 0.24f);
        }
    }

    public void Clear()
    {
        _tint = null;
        _pulse = _release = 0f;
        _isEternal = false;
        TooltipText = "";
        _tip = default;
        _hoverTween?.Kill();
        _popTween?.Kill();
        UiJuice.ResetVisual(this);
        HideTip();
        QueueRedraw();
    }

    public override void _Draw()
    {
        var center = Size * 0.5f;
        var radius = MathF.Min(center.X, center.Y);
        if (_tint is not { } tint)
        {
            DrawCircle(center, radius * 0.75f, KemoPalette.SurfaceSunken);
            DrawArc(center, radius * 0.75f, 0f, Mathf.Tau, 24, new Color(KemoPalette.PanelBorder, 0.42f), 1f, true);
            return;
        }

        var alpha = 1f - _release;
        var core = center + Vector2.Up * radius * _release * _release;
        var glow = radius * (1.1f + _pulse * 0.55f);
        DrawCircle(core, glow, new Color(tint, alpha * (0.12f + 0.2f * _pulse)), true, -1f, true);
        DrawCircle(core, radius * 0.72f, new Color(tint, alpha), true, -1f, true);
        for (var i = 0; i < _star.Length; i++)
        {
            var length = i % 2 == 0 ? 0.6f : 0.18f;
            _star[i] = core + Vector2.FromAngle(i * Mathf.Pi / 4f) * radius * length * (1f + _pulse);
        }
        DrawColoredPolygon(_star, new Color(Colors.White, alpha));
        for (var i = 0; i < 2; i++)
        {
            var angle = i * Mathf.Pi + 0.4f + _pulse + _release;
            DrawArc(center, radius * (0.94f + _release), angle, angle + 2.3f, 18,
                new Color(_isEternal ? KemoPalette.Accent : tint, alpha), 1.5f, true);
        }
    }

    internal void SetFlash(float progress, bool release)
    {
        _pulse = MathF.Sin(progress * Mathf.Pi);
        _release = release ? progress : 0f;
        QueueRedraw();
    }

    private void OnHoverEntered()
    {
        _hoverTween?.Kill();
        _hoverTween = UiJuice.PlayInteractiveState(this, hovered: true, pressed: false, liftY: -2f, hoverScale: 1.14f, hoverBright: 1.12f, animateModulate: false);
        ShowTip();
    }

    private void OnHoverExited()
    {
        _hoverTween?.Kill();
        _hoverTween = UiJuice.PlayInteractiveState(this, hovered: false, pressed: false, animateModulate: false);
        HideTip();
    }

    private void ShowTip()
    {
        var (title, body) = _tip;
        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body))
            return;

        // 球位在右栏：提示一律往左弹，避免顶出屏幕。
        KeywordTipService.Current?.ShowCustomTips(this, [(title, body)], TipSide.Left);
    }

    private void HideTip() => KeywordTipService.Current?.HideTips(this);
}
