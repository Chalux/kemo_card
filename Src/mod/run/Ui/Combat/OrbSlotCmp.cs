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

    public override void _EnterTree()
    {
        base._EnterTree();
        _binder.OnMouseEnterExit(this, ShowTip, HideTip);
    }

    public override void _ExitTree()
    {
        HideTip();
        _binder.UnbindAll();
        base._ExitTree();
    }

    public void Bind(Color color, (string Title, string Body) tip)
    {
        Color = color;
        TooltipText = "";
        _tip = tip;
    }

    public void Clear()
    {
        Color = KemoPalette.SurfaceSunken;
        TooltipText = "";
        _tip = default;
        HideTip();
    }

    public Task FlashAsync(float duration) => UnitTweens.FlashAsync(this, Colors.White, duration);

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