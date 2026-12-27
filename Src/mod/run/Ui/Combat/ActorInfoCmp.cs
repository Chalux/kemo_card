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
/// 底栏最左：当前操控角色的信息——名字、元素·定位、能量（可用 / 当前 / 上限）、技能计数 S / Cap
/// （+ 主动技状态行：可用 / 最大）、常驻技能按钮与多档充能、属性网格、buff 列表。
/// 悬停面板显示该角色的主动技（每一档 + 当前可释放档高亮，见 <see cref="CombatActiveSkillTips"/>）。
/// </summary>
public partial class ActorInfoCmp : BaseCmp
{
    [Export] private ColorRect? _elementBar;
    [Export] private Label? _lblName;
    [Export] private Label? _lblMeta;
    [Export] private Label? _lblEnergy;
    [Export] private Label? _lblSkill;
    [Export] private SkillChargeBarCmp? _skillBar;
    [Export] private Label? _lblSkillHint;
    [Export] private ActiveSkillReleaseCmp? _release;
    [Export] private CombatStatGridCmp? _statGrid;
    [Export] private Label? _lblState;
    [Export] private Label? _lblMark;
    [Export] private BuffListCmp? _buffs;

    public BuffListCmp? BuffList => _buffs;

    public string? GetStatValue(string labelKey) => _statGrid?.GetStatValue(labelKey);

    /// <summary>「释放主动技」回调（按钮常驻，未准备好时禁用）。</summary>
    public Action? ReleaseRequested { get; set; }

    private CharacterBattleInstance? _character;

    protected override void InitEvent()
    {
        if (_release != null)
        {
            _release.ReleaseRequested = () => ReleaseRequested?.Invoke();
            Binder.Add(() => _release.ReleaseRequested = null);
        }

        Binder.OnMouseEnterExit(this, OnHoverEntered, OnHoverExited);
    }

    protected override void OnExitTree() => KeywordTipService.Current?.HideTips(this);

    public void Bind(CharacterBattleInstance character, CharacterDto? definition, ECombatActionMark mark)
    {
        _character = character;

        if (_lblName != null)
            _lblName.Text = CombatUnitFormat.DisplayName(definition?.DisplayNameId, character.DefinitionId);

        if (_lblMeta != null)
        {
            // 始终保持占位，避免角色信息行隐藏/显示导致底栏高度变化进而触发 FitScale 整屏错位。
            // 空文案用单个空格而不是 ""：Label 的 "" 最小高度可能归零，占位失效。
            var meta = CombatUnitFormat.ElementAndRole(character.Element, definition?.Role ?? ERole.None);
            _lblMeta.Text = meta.Length > 0 ? meta : " ";
        }

        SetEnergy(character.CurrentEnergy, character.AvailableEnergy, character.MaxEnergy);
        _release?.BindCharges(character);
        _skillBar?.Bind(character);
        if (_elementBar is not null)
        {
            _elementBar.Color = CardUiDefinitions.TryGetElementColor(character.Element, out var elemColor)
                ? elemColor
                : KemoPalette.PanelBorder;
        }

        if (_lblSkill != null)
        {
            // 无主动技时留空但保持占位，避免底栏高度变化触发 FitScale 整屏缩放错位。
            _lblSkill.Text = character.SkillCounterCap > 0
                ? string.Format(
                    Localization.Tr("UI_COMBAT_SKILL_COUNTER"),
                    character.SkillCounter,
                    character.SkillCounterCap)
                : " ";
        }

        if (_lblSkillHint != null)
        {
            // 「主动技能可用 / 最大」（2026-09-27）：满档优先于可用；无主动链时留空但保持占位，
            // 避免卡片高度随状态变化 → FitScale 整屏缩放抖动。
            _lblSkillHint.Text = CombatActiveSkillTips.ResolveProgressSuffix(character, Localization.Tr) ?? "";
        }

        _statGrid?.Bind(character.Asc);

        if (_lblState != null)
        {
            var key = character.IsSealed ? "UI_COMBAT_SEALED" : "";
            _lblState.Visible = key.Length > 0;
            _lblState.Text = key.Length > 0 ? Localization.Tr(key) : "";
        }

        CombatActionMarks.Apply(_lblMark, mark);

        _buffs?.Bind(character.Buffs.Visible);
    }

    /// <summary>能量单独可刷（<c>EnergyChangedEvent</c> 驱动）。</summary>
    public void SetEnergy(int current, int available, int max)
    {
        if (_lblEnergy != null)
            _lblEnergy.Text = string.Format(Localization.Tr("UI_COMBAT_ENERGY"), available, current, max);
    }

    private void OnHoverEntered()
    {
        if (_character is not null)
            CombatActiveSkillTips.TryShow(this, _character, TipSide.Right);
    }

    private void OnHoverExited() => KeywordTipService.Current?.HideTips(this);

    /// <summary>按钮常驻；未准备好、无权控制或结算中灰显。</summary>
    public void SetSkillRelease(bool enabled) => _release?.SetEnabled(enabled);
}