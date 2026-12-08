using Godot;
using KemoCard.Frame.Content.Keywords;
using KemoCard.Frame.UI;
using KemoCard.Mod.Global.Ui.Themes;
using KemoCard.Mod.Global.Ui.Tip;
using KemoCard.Mod.Run.Ui.CombatUi.Presentation;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 单个充能球槽位预制体：负责颜色表现、悬停词条提示与入队闪光，避免在 <see cref="OrbQueueCmp"/> 中
/// 静态铺设多个固定 <see cref="ColorRect"/> 节点。
/// </summary>
public partial class OrbSlotCmp : ColorRect
{
    private readonly BindingScope _binder = new();
    private (string Title, string Body) _tip;
    private Tween? _hoverTween;
    private Tween? _popTween;
    private bool _isEternal;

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
        var changed = Color != color || _isEternal != isEternal;
        Color = color;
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
        Color = KemoPalette.SurfaceSunken;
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
        base._Draw();
        if (!_isEternal)
            return;

        var rect = new Rect2(
            new Vector2(1f, 1f),
            new Vector2(MathF.Max(0f, Size.X - 2f), MathF.Max(0f, Size.Y - 2f)));
        DrawRect(rect, KemoPalette.Accent, filled: false, width: 2f);
    }

    public Task FlashAsync(float duration) => UnitTweens.FlashAsync(this, Colors.White, duration);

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