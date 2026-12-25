using Godot;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Global.Ui.Themes;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>友方角色头顶能量条：支持实时能量显示及手牌拖拽/选目标时的预计扣除预览。</summary>
public partial class EnergyBarCmp : BaseCmp
{
    [Export] private EnergyBarFillCmp? _bar;
    [Export] private Label? _lblValue;
    [Export] private TextureRect? _icon;

    private int _available;
    private int _max = 1;
    private int _previewCost;

    public EnergyBarState CurrentState => EnergyBarPreviewMath.Compute(_available, _max, _previewCost);

    public void SetEnergy(int available, int max)
    {
        _available = Math.Max(0, available);
        _max = Math.Max(1, max);
        Refresh();
    }

    public void SetPreviewCost(int previewCost)
    {
        var next = Math.Max(0, previewCost);
        if (_previewCost == next)
            return;

        _previewCost = next;
        Refresh();
    }

    public void ClearPreview() => SetPreviewCost(0);

    private void Refresh()
    {
        var state = EnergyBarPreviewMath.Compute(_available, _max, _previewCost);
        _bar?.SetState(state);

        if (_lblValue is not null)
        {
            _lblValue.Text = EnergyBarPreviewMath.FormatLabel(state);
            _lblValue.SelfModulate = state.Insufficient
                ? KemoPalette.Danger
                : state.PreviewCost > 0
                    ? KemoPalette.Accent
                    : Colors.White;
        }

        if (_icon is not null)
        {
            _icon.SelfModulate = state.Insufficient
                ? KemoPalette.Danger
                : new Color(1f, 0.85f, 0.35f, 1f);
        }
    }
}
