using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>牌堆（卡组 / 墓地）：标题 + 张数。张数变化时触发轻脆过冲弹跳。</summary>
public partial class CardPileCmp : BaseCmp
{
    [Export] private Label? _lblTitle;
    [Export] private Label? _lblCount;
    [Export] public string TitleKey { get; set; } = "";

    /// <summary>紧凑药丸：标题与张数挤成一小块，供底栏并排堆叠使用。</summary>
    [Export] public bool Compact { get; set; }

    private int _lastCount = -1;
    private Tween? _popTween;

    protected override void OnReady()
    {
        if (Compact)
        {
            CustomMinimumSize = new Vector2(96f, 50f);
            if (_lblTitle != null)
            {
                _lblTitle.AddThemeFontSizeOverride("font_size", 12);
                _lblTitle.CustomMinimumSize = new Vector2(0f, 0f);
            }

            if (_lblCount != null)
                _lblCount.AddThemeFontSizeOverride("font_size", 20);
            if (GetNodeOrNull<VBoxContainer>("VBox") is { } box)
                box.AddThemeConstantOverride("separation", 0);
        }

        if (_lblTitle != null && !string.IsNullOrWhiteSpace(TitleKey))
            _lblTitle.Text = Localization.Tr(TitleKey);
    }

    protected override void OnExitTree()
    {
        _popTween?.Kill();
        _popTween = null;
        _lastCount = -1;
        if (_lblCount is not null)
            _lblCount.Scale = Vector2.One;
    }

    public void SetCount(int count)
    {
        if (_lblCount != null)
        {
            _lblCount.Text = count.ToString();
            if (_lastCount >= 0 && _lastCount != count && IsVisibleInTree())
            {
                _popTween?.Kill();
                _popTween = UiJuice.PlayPop(_lblCount, peakScale: 1.2f, duration: 0.22f);
            }
        }

        _lastCount = count;
    }
}