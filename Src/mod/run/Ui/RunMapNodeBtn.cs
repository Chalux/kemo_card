using Godot;
using KemoCard.Mod.Global.Ui.Comp;

namespace KemoCard.Mod.Run.Ui;

/// <summary>
/// 地图站点徽章：上方像素图标、下方类型名。文字由内部 Label 承担，
/// 因此按钮自身不显示 Text，禁用态由标签与图标一起降亮。
/// </summary>
public partial class RunMapNodeBtn : BaseKemoButton
{
    private static readonly Color DimmedTint = new(0.74f, 0.70f, 0.84f, 0.92f);
    private static readonly Color PulseColor = new(0.949f, 0.639f, 0.227f);

    [Export] private TextureRect? _icon;
    [Export] private Label? _caption;

    private bool _pulsing;
    private float _pulsePhase;

    public void BindVisual(Texture2D? icon, string caption, bool dimmed)
    {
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

        SetPulsing(!dimmed);
    }

    /// <summary>只有当前可选站点才呼吸，避免已完成或不可达节点抢注意力。</summary>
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
        if (!_pulsing)
            return;

        var wave = 0.5f + 0.5f * Mathf.Sin(_pulsePhase);
        DrawRect(
            new Rect2(-5f, -5f, Size.X + 10f, Size.Y + 10f),
            new Color(PulseColor, 0.05f + 0.09f * wave),
            false,
            3f);
        DrawRect(
            new Rect2(-2f, -2f, Size.X + 4f, Size.Y + 4f),
            new Color(PulseColor, 0.22f + 0.32f * wave),
            false,
            2f);
    }
}
