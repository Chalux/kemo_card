using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Domain.Content.Keywords;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Def;
using KemoCard.Mod.Global.Glossary;
using KemoCard.Mod.Global.Ui.Tip;

namespace KemoCard.Mod.Global.Ui.Comp;

/// <summary>
/// 图鉴“名词”页签条目卡片：显示名词标题与所属分类，悬停后展示释义、来源与关联内容 Tip。
/// </summary>
public partial class BaseTermItem : PanelContainer
{
    [Export] private Label? _lblTitle;
    [Export] private Label? _lblCategory;
    [Export] public float TipDelaySec { get; set; } = 0.15f;
    [Export] public TipSide PreferTipSide { get; set; } = TipSide.Right;

    private TermCodexEntry? _entry;
    private IReadOnlyDictionary<string, TermCodexEntry>? _lookup;
    private Tween? _tipDelayTween;
    private bool _hoverActive;

    private readonly BindingScope _binder = new();

    public override void _Ready()
    {
        base._Ready();
        MouseFilter = MouseFilterEnum.Stop;
    }

    public override void _EnterTree()
    {
        base._EnterTree();
        _binder.OnMouseEnterExit(this, OnHoverTipEntered, OnHoverTipExited);
    }

    public sealed override void _ExitTree()
    {
        try { OnExitTree(); }
        finally
        {
            _binder.UnbindAll();
            base._ExitTree();
        }
    }

    protected virtual void OnExitTree()
    {
        CancelHoverTipDelay();
        _hoverActive = false;
        KeywordTipService.Current?.HideTips(this);
    }

    public void SetData(TermCodexEntry? entry, IReadOnlyDictionary<string, TermCodexEntry>? lookup = null)
    {
        _entry = entry;
        _lookup = lookup;
        if (entry == null)
        {
            if (_lblTitle != null)
                _lblTitle.Text = "";
            if (_lblCategory != null)
                _lblCategory.Text = "";
            KeywordTipService.Current?.HideTips(this);
            return;
        }

        if (_lblTitle != null)
            _lblTitle.Text = Localization.Tr(entry.TitleKey);
        if (_lblCategory != null)
            _lblCategory.Text = Localization.Tr(TermCodexBuilder.GetCategoryLocaleKey(entry.Category));
    }

    private void OnHoverTipEntered()
    {
        if (_entry == null)
            return;

        _hoverActive = true;
        CancelHoverTipDelay();
        if (TipDelaySec <= 0f)
        {
            ShowHoverTipNow();
            return;
        }

        _tipDelayTween = CreateTween();
        _tipDelayTween.TweenInterval(TipDelaySec);
        _tipDelayTween.TweenCallback(Callable.From(ShowHoverTipNow));
    }

    private void OnHoverTipExited()
    {
        _hoverActive = false;
        CancelHoverTipDelay();
        KeywordTipService.Current?.HideTips(this);
    }

    private void CancelHoverTipDelay()
    {
        _tipDelayTween?.Kill();
        _tipDelayTween = null;
    }

    private void ShowHoverTipNow()
    {
        if (!_hoverActive || _entry == null)
            return;

        var service = KeywordTipService.Current;
        if (service == null)
            return;

        var lookup = _lookup ?? new Dictionary<string, TermCodexEntry>(StringComparer.Ordinal);
        var tips = TermCodexBuilder.BuildHoverTips(_entry, lookup, Localization.Tr);
        service.ShowCustomTips(this, tips, PreferTipSide);
    }
}