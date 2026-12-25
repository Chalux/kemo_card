using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Global.Def;
using KemoCard.Mod.Global.Ui;
using KemoCard.Mod.Global.Ui.Comp;
using KemoCard.Mod.Global.Ui.Themes;

namespace KemoCard.Mod.Run.Ui.Comp;

/// <summary>
/// <c>RunMainWin</c> 迷你出战小队槽位：展示轻呼吸立绘、角色名、星级与定位，点击快捷打开队伍编辑。
/// </summary>
public partial class RunPartySlotCmp : BaseCmp
{
    [Export] private Panel? _bg;
    [Export] private ColorRect? _elementBar;
    [Export] private CharacterPresenter? _presenter;
    [Export] private Label? _lblName;
    [Export] private Label? _lblMeta;

    private int _slotIndex = -1;
    private Tween? _juiceTween;
    private ShaderMaterial? _surfaceMat;
    private bool _fxSubscribed;

    public Action<int>? Clicked { get; set; }

    protected override void OnReady()
    {
        MouseFilter = MouseFilterEnum.Stop;
    }

    protected override void InitEvent()
    {
        _surfaceMat = _bg?.Material as ShaderMaterial;
        if (!_fxSubscribed)
        {
            PresentationSettings.HighVisualEffectsChanged += OnHighVisualEffectsChanged;
            _fxSubscribed = true;
        }
        ApplyHighVisualEffects();

        OnClicks(this, () =>
        {
            if (_slotIndex >= 0)
                Clicked?.Invoke(_slotIndex);
        });
        Binder.OnMouseEnterExit(this, OnHoverEntered, OnHoverExited);
    }

    protected override void OnExitTree()
    {
        if (_fxSubscribed)
        {
            PresentationSettings.HighVisualEffectsChanged -= OnHighVisualEffectsChanged;
            _fxSubscribed = false;
        }
        _juiceTween?.Kill();
        _juiceTween = null;
        Clicked = null;
        UiJuice.ResetVisual(this);
    }

    private void OnHighVisualEffectsChanged() => ApplyHighVisualEffects();

    private void ApplyHighVisualEffects()
    {
        _surfaceMat?.SetShaderParameter("enable_fx", PresentationSettings.HighVisualEffectsEnabled ? 1f : 0f);
    }

    public void Bind(int slotIndex, CharacterInstance? instance, CharacterDto? definition)
    {
        _slotIndex = slotIndex;
        if (instance is null)
        {
            if (_presenter is not null)
                _presenter.Visible = false;
            if (_elementBar is not null)
                _elementBar.Color = KemoPalette.PanelBorder;
            if (_lblName is not null)
                _lblName.Text = Localization.Tr("UI_RUN_PARTY_EMPTY");
            if (_lblMeta is not null)
                _lblMeta.Text = $"#{slotIndex + 1}";
            Modulate = new Color(1f, 1f, 1f, 0.58f);
            return;
        }

        Modulate = Colors.White;
        var def = definition ?? instance.Definition;
        if (_presenter is not null)
        {
            _presenter.Visible = true;
            if (def is not null)
                _presenter.Bind(def);
        }

        if (_elementBar is not null)
        {
            var element = def?.Element ?? EElement.None;
            _elementBar.Color = CardUiDefinitions.TryGetElementColor(element, out var elemColor)
                ? elemColor
                : KemoPalette.PanelBorder;
        }

        if (_lblName is not null)
        {
            var name = !string.IsNullOrWhiteSpace(def?.DisplayNameId)
                ? Localization.Tr(def.DisplayNameId)
                : instance.DefinitionId;
            _lblName.Text = name;
        }

        if (_lblMeta is not null)
        {
            var role = CharacterIdentityLabels.Role(instance.Role, Localization.Tr);
            var stars = instance.Stars > 0 ? $"★{instance.Stars} · " : "";
            _lblMeta.Text = $"{stars}{role}";
        }
    }

    private void OnHoverEntered()
    {
        _juiceTween?.Kill();
        _juiceTween = UiJuice.PlayInteractiveState(this, hovered: true, pressed: false, liftY: -2f, hoverScale: 1.02f, hoverBright: 1.08f);
        _surfaceMat?.SetShaderParameter("mouse_active", PresentationSettings.HighVisualEffectsEnabled ? 0.7f : 0f);
    }

    private void OnHoverExited()
    {
        _juiceTween?.Kill();
        _juiceTween = UiJuice.PlayInteractiveState(this, hovered: false, pressed: false);
        _surfaceMat?.SetShaderParameter("mouse_active", 0f);
    }
}
