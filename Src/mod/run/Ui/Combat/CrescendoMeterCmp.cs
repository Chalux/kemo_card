using KemoCard.Domain.Presentation;
using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Global.Ui.Themes;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 渐强（Crescendo）音律刻度仪表：在右栏展示当前渐强等级、上一张卡牌费用线索
/// 与 6 格阶梯能量条（等级升高颜色由琥珀渐热至 HDR 亮金珊瑚）。
/// </summary>
public partial class CrescendoMeterCmp : BaseCmp
{
    public const int GaugeBars = 6;

    [Export] private Label? _lblValue;

    private int _level;
    private int? _lastPlayedCost;

    public int Level => _level;

    public void SetLevel(int level, int? lastPlayedCost)
    {
        var clamped = Math.Max(0, level);
        var changed = clamped != _level || lastPlayedCost != _lastPlayedCost;
        var increased = clamped > _level;
        _level = clamped;
        _lastPlayedCost = lastPlayedCost;

        Visible = clamped > 0;
        if (_lblValue is not null)
        {
            _lblValue.Text = clamped > 0
                ? string.Format(Localization.Tr("UI_COMBAT_CRESCENDO_FORMAT"), clamped)
                : "";
            _lblValue.SelfModulate = ResolveHeatColor(clamped);
        }

        if (changed)
            QueueRedraw();

        if (clamped > 0 && increased && IsInsideTree())
            UiJuice.PlayPop(this, peakScale: 1.18f, duration: 0.22f, flashColor: ResolveHeatColor(clamped));
    }

    public static Color ResolveHeatColor(int level) => level switch
    {
        <= 1 => new Color("f2b84b"),
        2 => new Color("f29a3a"),
        3 => new Color("ff8040"),
        4 => new Color("ff6565"),
        _ => new Color("ff82b8"),
    };

    public override void _Draw()
    {
        if (_level <= 0 || Size.X < 20f || Size.Y < 16f)
            return;

        const float padX = 8f;
        const float gap = 4f;
        const float barBottomPad = 4f;
        var totalWidth = Size.X - padX * 2f;
        var barWidth = (totalWidth - gap * (GaugeBars - 1)) / GaugeBars;
        if (barWidth <= 2f)
            return;

        var baseY = Size.Y - barBottomPad;
        var filled = Math.Min(_level, GaugeBars);
        var highFx = PresentationSettings.HighVisualEffectsEnabled;
        var heat = ResolveHeatColor(_level);
        var litColor = highFx && _level >= 4
            ? new Color(heat.R * 1.25f, heat.G * 1.25f, heat.B * 1.25f, 1f)
            : heat;

        for (var i = 0; i < GaugeBars; i++)
        {
            var barHeight = 4f + i * 1.6f;
            var x = padX + i * (barWidth + gap);
            var rect = new Rect2(x, baseY - barHeight, barWidth, barHeight);
            if (i < filled)
            {
                DrawRect(rect, litColor, true);
                if (highFx && _level >= 5)
                    DrawRect(rect.Grow(1f), new Color(litColor.R, litColor.G, litColor.B, 0.28f), false, 1f);
            }
            else
            {
                DrawRect(rect, new Color(KemoPalette.PanelBorder, 0.28f), true);
            }
        }
    }
}
