using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Content.Keywords;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Global.Ui.Comp;
using KemoCard.Mod.Global.Ui.Themes;
using KemoCard.Mod.Global.Ui.Tip;
using KemoCard.Mod.Run.Ui.CombatUi.Presentation;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 战场上的敌人：立绘或占位图标（<see cref="BindPresentation"/> 支持序列帧）
/// + 常驻血条 + buff 列表；悬停显示属性摘要；选目标态可点击。
/// </summary>
public partial class EnemyUnitCmp : BaseCmp
{
    [Export] private CharacterPresenter? _presenter;
    [Export] private Label? _lblName;
    [Export] private Label? _lblIntent;
    [Export] private HpBarCmp? _hp;
    [Export] private BuffListCmp? _buffs;
    [Export] private Panel? _highlight;
    [Export] private Label? _focusMark;
    [Export] private TextureRect? _crosshair;

    /// <summary>点击回调（选目标态），参数为敌人索引。</summary>
    public Action<int>? Clicked { get; set; }

    /// <summary>悬停状态变更回调（参数：敌人索引、是否进入悬停）。</summary>
    public Action<int, bool>? HoverChanged { get; set; }

    /// <summary>选目标态下提供该敌人实时伤害/效果预览文案（返回 null 表示不附加）。</summary>
    public Func<int, string?>? TargetPreviewProvider { get; set; }

    public int EnemyIndex { get; private set; } = -1;
    public string? BoundRuntimeId => _unit?.RuntimeId;
    public HpBarCmp? HpBar => _hp;
    public BuffListCmp? BuffList => _buffs;

    /// <summary>视觉中心锚点（供弹道/受击动画定位，不依赖外部硬编码子节点名）。</summary>
    public Control VisualAnchor => (Control?)_presenter ?? this;

    private EnemyUnit? _unit;
    private EnemyDto? _definition;
    private bool _targetable;
    private bool _marbleFocused;
    private Tween? _marbleFocusTween;

    protected override void OnReady()
    {
        MouseFilter = MouseFilterEnum.Stop;
        if (_focusMark != null)
        {
            _focusMark.Text = "◎";
            _focusMark.TooltipText = Localization.Tr("UI_COMBAT_MARBLE_FOCUS");
            _focusMark.SelfModulate = KemoPalette.Accent;
        }
    }

    protected override void InitEvent()
    {
        OnClicks(this, () =>
        {
            if (_targetable && EnemyIndex >= 0)
                Clicked?.Invoke(EnemyIndex);
        });
        Binder.OnMouseEnterExit(this, OnHoverEntered, OnHoverExited);
    }

    protected override void OnExitTree()
    {
        _marbleFocusTween?.Kill();
        _marbleFocusTween = null;
        KeywordTipService.Current?.HideTips(this);
    }

    public void Bind(int enemyIndex, EnemyUnit unit, EnemyDto? definition)
    {
        EnemyIndex = enemyIndex;
        _unit = unit;
        _definition = definition;
        if (_lblName != null)
            _lblName.Text = CombatUnitFormat.DisplayName(definition?.DisplayNameId, unit.DefinitionId);

        BindPresentation(null);
        Refresh();
    }

    /// <summary>与模拟器对账：血条终值、buff 列表、阵亡态。</summary>
    /// <remarks>
    /// 阵亡即退场（2026-09-26）：不留在场上当幽灵——<see cref="Visible"/> 置 false 后
    /// 所在 HBox 会让存活敌人重新排布；<see cref="FadeOutAsync"/> 先把当前实例淡出，随后这里收尾隐藏。
    /// </remarks>
    public void Refresh()
    {
        if (_unit is null)
            return;

        _hp?.SetValue(_unit.CurrentHp, _unit.MaxHp);
        SetLifeBarColor(_unit.LifeBarIndex, _unit.LifeBarCount);
        SetIntent(_unit.Intent);
        _buffs?.Bind(_unit.Buffs.Visible);
        Visible = _unit.IsAlive;
        if (_unit.IsAlive)
            Modulate = Modulate with { A = 1f };
    }

    /// <summary>
    /// 序列帧接口预留：传入 <see cref="CharacterPresentationDto"/> 即可播放（复用角色的 <see cref="CharacterPresenter"/>）。
    /// 没有序列帧时沿用敌人定义的立绘，缺失立绘时由呈现组件处理占位图。
    /// </summary>
    public void BindPresentation(CharacterPresentationDto? presentation)
    {
        if (_presenter == null)
            return;

        if (_unit is null)
        {
            _presenter.Visible = false;
            return;
        }

        _presenter.Visible = true;
        _presenter.Bind(_unit.DefinitionId, _definition?.ArtPath ?? string.Empty, presentation, EContentCategory.Enemy);
    }

    public void SetTargetable(bool targetable)
    {
        _targetable = targetable && (_unit?.IsAlive ?? false);
        if (_highlight != null)
        {
            _highlight.Visible = _targetable;
            _highlight.SelfModulate = KemoPalette.Danger;
        }

        MouseDefaultCursorShape = _targetable ? CursorShape.PointingHand : CursorShape.Arrow;
    }

    /// <summary>弹珠阶段的敌方聚焦（Focus，点击切换 Count 分配优先级）；切换选中时播放 100bcards 风格弹入与呼吸脉冲。</summary>
    public void SetMarbleFocused(bool focused)
    {
        var changed = _marbleFocused != focused;
        _marbleFocused = focused;
        if (_focusMark == null)
            return;

        _focusMark.Visible = focused;
        if (!focused)
        {
            _marbleFocusTween?.Kill();
            _marbleFocusTween = null;
            _focusMark.Scale = Vector2.One;
            return;
        }

        if (changed && IsInsideTree())
        {
            _marbleFocusTween?.Kill();
            _marbleFocusTween = MarbleUiMotion.PlayFocusPop(_focusMark, () =>
            {
                if (_marbleFocused && _focusMark is not null && _focusMark.Visible)
                {
                    _marbleFocusTween?.Kill();
                    _marbleFocusTween = MarbleUiMotion.PlayFocusBreath(_focusMark);
                }
            });
        }
    }

    /// <summary>敌方嘲讽标识：是否显示 Crosshair（判定见 <see cref="CombatTauntMarks.ResolveEnemies"/>）。</summary>
    public void SetTauntMark(bool marked)
    {
        if (_crosshair != null)
            _crosshair.Visible = marked;
    }

    public Task ShakeAsync(float duration) => UnitTweens.ShakeAsync(this, 8f, duration);

    public void SetLifeBarColor(int index, int count)
    {
        _hp?.SetLifeBarColors(index, count);
    }

    public void SetIntent(EnemyIntentChangedEvent? intent)
    {
        if (_lblIntent is null)
            return;
        _lblIntent.Text = intent is { AwaitingLifeBar: true }
            ? Localization.Tr("UI_COMBAT_INTENT_LIFE_BAR")
            : intent is null || string.IsNullOrWhiteSpace(intent.SkillNameId)
                ? Localization.Tr("UI_COMBAT_INTENT_NONE")
                : string.Format(Localization.Tr("UI_COMBAT_INTENT_SKILL"), Localization.Tr(intent.SkillNameId), intent.ActionCount);
        _lblIntent.TooltipText = intent is not null && !string.IsNullOrWhiteSpace(intent.SkillDescriptionId)
            ? Localization.Tr(intent.SkillDescriptionId) : _lblIntent.Text;
    }

    public Task LungeAsync(float duration) => UnitTweens.PulseAsync(this, 1.08f, duration);

    /// <summary>阵亡退场：淡出到完全透明（随后的 <see cref="Refresh"/> 隐藏并释放占位）。</summary>
    public Task FadeOutAsync(float duration) => UnitTweens.FadeAsync(this, 0f, duration);

    #region 悬停属性摘要

    private void OnHoverEntered()
    {
        if (_unit is null)
            return;

        var title = CombatUnitFormat.DisplayName(_definition?.DisplayNameId, _unit.DefinitionId);
        var lines = new List<string>();
        var preview = TargetPreviewProvider?.Invoke(EnemyIndex);
        if (!string.IsNullOrWhiteSpace(preview))
            lines.Add(preview);
        var identity = CombatUnitFormat.RaceAndRole(_unit.Race, _definition?.Role ?? ERole.None);
        if (identity.Length > 0)
            lines.Add(identity);
        lines.Add(string.Format(Localization.Tr("UI_COMBAT_TIP_HP"), _unit.CurrentHp, _unit.MaxHp));
        if (_unit.Intent is { } intent)
        {
            lines.Add(_lblIntent?.Text ?? "");
            if (!string.IsNullOrWhiteSpace(intent.SkillDescriptionId))
                lines.Add(Localization.Tr(intent.SkillDescriptionId));
        }
        lines.Add(string.Format(
            Localization.Tr("UI_COMBAT_TIP_ATTACK"),
            CombatUnitFormat.Attack(_unit.Asc)));
        lines.Add(string.Format(
            Localization.Tr("UI_COMBAT_TIP_DEFENSE"),
            CombatUnitFormat.Defense(_unit.Asc)));

        KeywordTipService.Current?.ShowCustomTips(this, [(title, string.Join("\n", lines))], TipSide.Left);
        if (EnemyIndex >= 0)
            HoverChanged?.Invoke(EnemyIndex, true);
    }

    private void OnHoverExited()
    {
        if (EnemyIndex >= 0)
            HoverChanged?.Invoke(EnemyIndex, false);
        KeywordTipService.Current?.HideTips(this);
    }

    #endregion
}