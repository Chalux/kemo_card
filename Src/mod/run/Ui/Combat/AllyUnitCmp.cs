using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Global.Def;
using KemoCard.Mod.Global.Ui.Comp;
using KemoCard.Mod.Global.Ui.Themes;
using KemoCard.Mod.Run.Ui.CombatUi.Presentation;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 战场上的友方角色：<see cref="CharacterPresenter"/> 播放可用的序列帧，或显示立绘、占位图标，
/// + 名字 + 当前操控 / 已确认 / 可选目标高亮。位移动画由 <see cref="CombatAnimator"/> 驱动。
/// </summary>
public partial class AllyUnitCmp : BaseCmp
{
    [Export] private EnergyBarCmp? _energyBar;
    [Export] private CharacterPresenter? _presenter;
    [Export] private Label? _lblName;
    [Export] private Label? _lblState;
    [Export] private Label? _lblShield;
    [Export] private Label? _lblCCount;
    [Export] private Panel? _cSkillGlow;
    [Export] private Panel? _highlight;
    [Export] private TextureRect? _crosshair;

    /// <summary>点击回调（选目标态点友方单位），参数为槽位索引。</summary>
    public Action<int>? Clicked { get; set; }

    public int SlotIndex { get; private set; } = -1;

    public string DefinitionId => _boundCharacter?.DefinitionId ?? _boundDefinition?.Id ?? "";

    /// <summary>视觉中心锚点（供弹道/受击动画定位，不依赖外部硬编码子节点名）。</summary>
    public Control VisualAnchor => (Control?)_presenter ?? this;

    private bool _controlled;
    private bool _targetable;
    private CharacterBattleInstance? _boundCharacter;
    private CharacterDto? _boundDefinition;
    private int _lastCCount;
    private EElement _lastCElement = EElement.None;
    private bool _cSkillHighlighting;

    protected override void OnReady()
    {
        MouseFilter = MouseFilterEnum.Stop;
    }

    protected override void InitEvent()
    {
        OnClicks(this, () =>
        {
            if (_targetable && SlotIndex >= 0)
                Clicked?.Invoke(SlotIndex);
        });
    }

    public void Bind(int slotIndex, CharacterBattleInstance character, CharacterDto? definition, int cCount = 0)
    {
        var shield = character.Asc.GetCurrentValue(AttributeIds.Shield);
        if (_lblShield != null)
        {
            _lblShield.Text = CombatUnitFormat.ShieldLabel(character.Asc);
            _lblShield.Visible = shield > 0f;
            if (shield > 0f)
                _lblShield.SelfModulate = new Color(0.62f, 0.96f, 1.25f, 1f);
        }
        _presenter?.SetShieldVisual(shield > 0f);
        SetCCount(cCount, character.Element);
        _energyBar?.SetEnergy(character.AvailableEnergy, character.MaxEnergy);
        SlotIndex = slotIndex;
        if (_lblName != null)
            _lblName.Text = CombatUnitFormat.DisplayName(definition?.DisplayNameId, character.DefinitionId);

        if (_presenter != null
            && (!ReferenceEquals(character, _boundCharacter) || !ReferenceEquals(definition, _boundDefinition)))
        {
            _boundCharacter = character;
            _boundDefinition = definition;
            if (definition != null)
            {
                _presenter.Visible = true;
                _presenter.Bind(definition);
                _ = _presenter.PlayOnceAsync("enter");
            }
            else
            {
                _presenter.Visible = false;
            }
        }

        if (_lblState != null)
        {
            var key = character.IsSealed ? "UI_COMBAT_SEALED" : "";
            _lblState.Visible = key.Length > 0;
            _lblState.Text = key.Length > 0 ? Localization.Tr(key) : "";
        }

        _presenter?.SetSealedVisual(character.IsSealed);
    }

    public void SetEnergy(int available, int max) => _energyBar?.SetEnergy(available, max);

    public void SetEnergyPreview(int previewCost) => _energyBar?.SetPreviewCost(previewCost);

    /// <summary>脚下 C-Count：按角色独立累计，颜色取角色元素色。</summary>
    public void SetCCount(int cCount, EElement element)
    {
        if (_cSkillHighlighting)
            return;

        SetCCountVisual(cCount, element);
    }

    /// <summary>
    /// C 技释放时的高光：临时保留本次消耗的 C-Count，给脚下数字做弹跳，并点亮角色外圈。
    /// 结算后逻辑层会立即清零，这里用临时展示避免数字在动画开始前就消失。
    /// </summary>
    public async Task PlayCSkillHighlightAsync(int cCount)
    {
        _cSkillHighlighting = true;
        try
        {
            var element = _boundCharacter?.Element ?? EElement.None;
            SetCCountVisual(cCount, element);

            if (_cSkillGlow is not null)
            {
                var color = CardUiDefinitions.TryGetElementColor(element, out var elementColor)
                    ? elementColor
                    : KemoPalette.Accent;
                var hdrColor = new Color(color.R * 1.35f, color.G * 1.35f, color.B * 1.35f, 0.95f);
                _presenter?.SetOutline(hdrColor, 2.2f);
                _cSkillGlow.SelfModulate = new Color(color.R, color.G, color.B, 0.42f);
                _cSkillGlow.Visible = true;
                _ = UnitTweens.PulseAsync(_cSkillGlow, 1.04f, 0.45f, throwOnCancellation: false);
            }
            else
            {
                var color = CardUiDefinitions.TryGetElementColor(element, out var elementColor)
                    ? elementColor
                    : KemoPalette.Accent;
                _presenter?.SetOutline(new Color(color.R * 1.35f, color.G * 1.35f, color.B * 1.35f, 0.95f), 2.2f);
            }

            if (_lblCCount is not null)
                _ = UnitTweens.PulseAsync(_lblCCount, 1.5f, 0.45f, throwOnCancellation: false);

            await UnitTweens.WaitAsync(this, 0.5f);
        }
        finally
        {
            if (GodotObject.IsInstanceValid(this))
            {
                _cSkillHighlighting = false;
                if (_cSkillGlow is not null)
                    _cSkillGlow.Visible = false;
                RefreshOutline();
            }
        }
    }

    private void SetCCountVisual(int cCount, EElement element)
    {
        if (_lblCCount is null)
            return;

        var changed = cCount != _lastCCount || element != _lastCElement;
        if (!changed)
            return;

        var increased = cCount > _lastCCount;
        _lastCCount = cCount;
        _lastCElement = element;
        _lblCCount.Visible = cCount > 0;
        _lblCCount.Text = cCount > 0
            ? string.Format(Localization.Tr("UI_COMBAT_C_COUNT_FORMAT"), cCount)
            : "";
        _lblCCount.SelfModulate = CardUiDefinitions.TryGetElementColor(element, out var color)
            ? color
            : KemoPalette.Accent;

        if (increased && _lblCCount.Visible)
            _ = UnitTweens.PulseAsync(_lblCCount, 1.28f, 0.16f, throwOnCancellation: false);
    }

    /// <summary>当前操控和可选目标分别使用强调色和警示色脚底光条与剪影描边。</summary>
    public void SetHighlight(bool controlled, bool targetable)
    {
        _controlled = controlled;
        _targetable = targetable;
        if (_highlight != null)
        {
            _highlight.Visible = controlled || targetable;
            _highlight.SelfModulate = targetable ? KemoPalette.Danger : KemoPalette.Accent;
        }

        if (!_cSkillHighlighting)
            RefreshOutline();
        MouseDefaultCursorShape = targetable ? CursorShape.PointingHand : CursorShape.Arrow;
    }

    private void RefreshOutline()
    {
        if (_presenter is null)
            return;

        if (_targetable)
        {
            var c = KemoPalette.Danger;
            _presenter.SetOutline(new Color(c.R * 1.35f, c.G * 1.35f, c.B * 1.35f, 0.95f), 1.8f);
        }
        else if (_controlled)
        {
            var c = KemoPalette.Accent;
            _presenter.SetOutline(new Color(c.R * 1.25f, c.G * 1.25f, c.B * 1.25f, 0.82f), 1.6f);
        }
        else
        {
            _presenter.SetOutline(Colors.Transparent);
        }
    }

    /// <summary>嘲讽标识：是否显示 Crosshair（判定见 <see cref="CombatTauntMarks"/>）。</summary>
    public void SetTauntMark(bool marked)
    {
        if (_crosshair != null)
            _crosshair.Visible = marked;
    }

    public void Play(string animName) => _presenter?.Play(animName);

    public bool HasAnimation(string animName) => _presenter?.HasAnimation(animName) == true;

    public bool HasSpritePresentation => _presenter?.HasPresentation == true;

    public Task PlayOnceAsync(string animName, bool returnToIdle = true) =>
        _presenter?.PlayOnceAsync(animName, returnToIdle) ?? Task.CompletedTask;

    /// <summary>
    /// 移动到指定的全局坐标：由 <see cref="UnitTweens.MoveToAsync"/> 走 Godot 4.7 offset transform，
    /// 位移不写 <c>Position</c>，容器重排（排序 / 尺寸变化）不会冲掉动画。
    /// </summary>
    public Task MoveToAsync(Vector2 globalPosition, float duration)
    {
        ZIndex = 1;
        return UnitTweens.MoveToAsync(this, globalPosition, duration);
    }

    public async Task ReturnHomeAsync(float duration)
    {
        await UnitTweens.ReturnHomeAsync(this, duration);
        ZIndex = 0;
    }

    public Task AttackPulseAsync(float duration)
    {
        if (HasSpritePresentation)
            return PlayOnceAsync("attack", returnToIdle: false);

        Play("attack");
        return UnitTweens.PulseAsync(this, 1.08f, duration);
    }

    public Task ShakeAsync(float duration) => UnitTweens.ShakeAsync(this, 8f, duration);

    public Task PlayHitImpactAsync(float duration)
    {
        var shake = UnitTweens.HitSquashAndShakeAsync(this, 8f, duration);
        var flash = _presenter?.PlayHitFlashAsync(duration) ?? Task.CompletedTask;
        return Task.WhenAll(shake, flash);
    }

    public Task PlayTelegraphAsync(Color tint, float duration) =>
        _presenter?.PlayTelegraphAsync(tint, duration) ?? Task.CompletedTask;
}