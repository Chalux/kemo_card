using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Combat;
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
    [Export] private CharacterPresenter? _presenter;
    [Export] private Label? _lblName;
    [Export] private Label? _lblState;
    [Export] private Label? _lblShield;
    [Export] private Panel? _highlight;
    [Export] private TextureRect? _crosshair;

    /// <summary>点击回调（选目标态点友方单位），参数为槽位索引。</summary>
    public Action<int>? Clicked { get; set; }

    public int SlotIndex { get; private set; } = -1;

    /// <summary>视觉中心锚点（供弹道/受击动画定位，不依赖外部硬编码子节点名）。</summary>
    public Control VisualAnchor => (Control?)_presenter ?? this;

    private bool _targetable;
    private CharacterBattleInstance? _boundCharacter;
    private CharacterDto? _boundDefinition;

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

    public void Bind(int slotIndex, CharacterBattleInstance character, CharacterDto? definition)
    {
        if (_lblShield != null)
        {
            _lblShield.Text = CombatUnitFormat.ShieldLabel(character.Asc);
            _lblShield.Visible = character.Asc.GetCurrentValue(AttributeIds.Shield) > 0f;
        }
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
    }

    /// <summary>当前操控和可选目标分别使用强调色和警示色描边。</summary>
    public void SetHighlight(bool controlled, bool targetable)
    {
        _targetable = targetable;
        if (_highlight == null)
            return;

        _highlight.Visible = controlled || targetable;
        _highlight.SelfModulate = targetable ? KemoPalette.Danger : KemoPalette.Accent;
        MouseDefaultCursorShape = targetable ? CursorShape.PointingHand : CursorShape.Arrow;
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
}