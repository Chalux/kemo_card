using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Content.Keywords;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Global.Def;
using KemoCard.Mod.Global.Ui.Themes;
using KemoCard.Mod.Global.Ui.Tip;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 左栏的非操控角色卡片：名字、属性网格、常驻技能按钮与多档充能；点击切换操控。
/// 悬停显示该角色的主动技（每一档 + 当前可释放档高亮，见 <see cref="CombatActiveSkillTips"/>）。
/// </summary>
public partial class PartyMemberCmp : BaseCmp
{
    [Export] private ColorRect? _elementBar;
    [Export] private Label? _lblName;
    [Export] private CombatStatGridCmp? _statGrid;
    [Export] private SkillChargeBarCmp? _skillBar;
    [Export] private Label? _lblState;
    [Export] private Label? _lblMark;
    [Export] private TextureRect? _crosshair;
    [Export] private ActiveSkillReleaseCmp? _release;

    /// <summary>点击回调，参数为该卡片绑定的槽位索引。</summary>
    public Action<int>? Clicked { get; set; }

    /// <summary>「释放主动技」回调，参数为该卡片绑定的槽位索引。</summary>
    public Action<int>? ReleaseRequested { get; set; }

    public int SlotIndex { get; private set; } = -1;

    public string? GetStatValue(string labelKey) => _statGrid?.GetStatValue(labelKey);

    private bool _interactable;
    private CharacterBattleInstance? _character;
    private Tween? _juiceTween;

    protected override void OnReady()
    {
        MouseFilter = MouseFilterEnum.Stop;
    }

    protected override void InitEvent()
    {
        OnClicks(this, () =>
        {
            if (_interactable && SlotIndex >= 0)
                Clicked?.Invoke(SlotIndex);
        });
        if (_release != null)
        {
            // 按钮自身消费点击（BaseButton），不会冒泡到卡片的切换操控。
            _release.ReleaseRequested = () =>
            {
                if (SlotIndex >= 0)
                    ReleaseRequested?.Invoke(SlotIndex);
            };
            Binder.Add(() => _release.ReleaseRequested = null);
        }

        Binder.OnMouseEnterExit(this, OnHoverEntered, OnHoverExited);
    }

    protected override void OnExitTree()
    {
        _juiceTween?.Kill();
        _juiceTween = null;
        UiJuice.ResetVisual(this);
        KeywordTipService.Current?.HideTips(this);
    }

    public void Bind(
        int slotIndex,
        CharacterBattleInstance character,
        CharacterDto? definition,
        bool canControl,
        bool interactable,
        ECombatActionMark mark)
    {
        SlotIndex = slotIndex;
        _interactable = interactable && canControl;
        _character = character;

        if (_lblName != null)
            _lblName.Text = CombatUnitFormat.DisplayName(definition?.DisplayNameId, character.DefinitionId);
        _statGrid?.Bind(character.Asc);
        _release?.BindCharges(character);
        _skillBar?.Bind(character);
        if (_elementBar is not null)
        {
            _elementBar.Color = CardUiDefinitions.TryGetElementColor(character.Element, out var elemColor)
                ? elemColor
                : KemoPalette.PanelBorder;
        }

        if (_lblState != null)
        {
            var stateKey = !canControl ? "UI_COMBAT_NO_CONTROL" : character.IsSealed ? "UI_COMBAT_SEALED" : "";
            _lblState.Visible = stateKey.Length > 0;
            _lblState.Text = stateKey.Length > 0 ? Localization.Tr(stateKey) : "";
        }

        CombatActionMarks.Apply(_lblMark, mark);

        Modulate = Modulate with { A = _interactable ? 1f : 0.6f };
        MouseDefaultCursorShape = _interactable ? CursorShape.PointingHand : CursorShape.Arrow;
    }

    /// <summary>嘲讽标识：是否显示 Crosshair（判定见 <see cref="CombatTauntMarks"/>）。</summary>
    public void SetTauntMark(bool marked)
    {
        if (_crosshair != null)
            _crosshair.Visible = marked;
    }

    /// <summary>按钮常驻；未准备好、无权控制或结算中灰显。</summary>
    public void SetSkillRelease(bool enabled) => _release?.SetEnabled(enabled);

    private void OnHoverEntered()
    {
        if (_interactable)
        {
            _juiceTween?.Kill();
            _juiceTween = UiJuice.PlayInteractiveState(this, hovered: true, pressed: false, liftY: -3f, hoverScale: 1.03f, hoverBright: 1.07f);
        }

        if (_character is not null)
            CombatActiveSkillTips.TryShow(this, _character, TipSide.Right);
    }

    private void OnHoverExited()
    {
        _juiceTween?.Kill();
        _juiceTween = UiJuice.PlayInteractiveState(this, hovered: false, pressed: false);
        KeywordTipService.Current?.HideTips(this);
    }
}