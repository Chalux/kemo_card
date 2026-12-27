using KemoCard.Domain.Presentation;
using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.Audio;
using KemoCard.Domain.Audio;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Frame.UI.Def;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Global.Def;
using KemoCard.Mod.Global.Ui;
using KemoCard.Mod.Global.Ui.Comp;
using KemoCard.Mod.Global.Ui.Themes;
using KemoCard.Mod.Run.Ui.CombatUi.Presentation;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>公共手牌中的卡牌展示和交互。</summary>
public partial class HandSlotCmp : BaseCmp
{
    [Export] private BaseCardItem? _card;
    [Export] private Label? _owner;
    [Export] private Panel? _pendingFrame;

    /// <summary>点击回调，参数为槽位索引。</summary>
    public Action<int>? Clicked { get; set; }

    public int SlotIndex { get; private set; } = -1;
    public int CharacterIndex { get; private set; } = -1;
    public BaseCardItem? Card => _card;
    public string? RuntimeInstanceId { get; private set; }
    public bool HasCard { get; private set; }

    private bool _interactable;
    private CombatSimulation? _simulation;
    private CardDto? _boundCard;
    private int? _costOverride;
    private CombatTargetRef? _previewTarget;
    private Vector2 _home;
    private float _angle;
    private float _spreadOffsetX;
    private bool _hasFanPose;
    private bool _dragging;
    private bool _hovered;
    private Tween? _returnTween;
    private Tween? _liftTween;
    private Tween? _poseTween;

    #region 扇形牌面

    public void SetFanPose(Vector2 position, float angle, bool animate = false)
    {
        _home = position;
        _angle = angle;
        PivotOffset = Size * 0.5f;
        if (_dragging || _returnTween?.IsRunning() == true)
            return;

        if (animate && _hasFanPose && IsInsideTree() && Visible
            && (Position.DistanceSquaredTo(position) > 0.25f || MathF.Abs(Mathf.AngleDifference(Rotation, angle)) > 0.005f))
        {
            _poseTween?.Kill();
            _poseTween = CreateTween().SetParallel(true);
            _poseTween.TweenProperty(this, Control.PropertyName.Position.ToString(), position, 0.15f)
                .SetTrans(Tween.TransitionType.Quint).SetEase(Tween.EaseType.Out);
            _poseTween.TweenProperty(this, Control.PropertyName.Rotation.ToString(), angle, 0.15f)
                .SetTrans(Tween.TransitionType.Quint).SetEase(Tween.EaseType.Out);
            UpdateLift(false);
            return;
        }

        _poseTween?.Kill();
        Position = position;
        Rotation = angle;
        _hasFanPose = true;
        UpdateLift(false);
    }

    /// <summary>邻牌悬停时由 <see cref="HandFan"/> 驱动的水平让位偏移（纯视觉，不改布局坐标）。</summary>
    public void SetFanSpreadOffset(float offsetX)
    {
        if (MathF.Abs(_spreadOffsetX - offsetX) <= 0.01f)
            return;

        _spreadOffsetX = offsetX;
        if (!_dragging && _returnTween?.IsRunning() != true)
            UpdateLift(true);
    }

    private void UpdateLift(bool animate)
    {
        var lifted = _hovered || _dragging;
        var offset = lifted
            ? new Vector2(0f, -40f).Rotated(-Rotation)
            : MathF.Abs(_spreadOffsetX) > 0.01f ? new Vector2(_spreadOffsetX, 0f).Rotated(-Rotation) : Vector2.Zero;
        var rotation = lifted ? -Rotation : 0f;
        var scale = Vector2.One * (lifted ? 1.28f : 1f);
        var bright = lifted ? 1.06f : 1f;
        var targetModulate = new Color(bright, bright, bright, Modulate.A);
        ZIndex = lifted ? 20 : 0;
        _liftTween?.Kill();
        if (!animate)
        {
            OffsetTransformPosition = offset;
            OffsetTransformRotation = rotation;
            OffsetTransformScale = scale;
            Modulate = targetModulate;
            return;
        }
        var duration = lifted ? 0.16f : 0.22f;
        var scaleTrans = lifted ? Tween.TransitionType.Back : Tween.TransitionType.Quint;
        _liftTween = CreateTween().SetParallel();
        _liftTween.TweenProperty(this, PropertyName.OffsetTransformPosition.ToString(), offset, duration)
            .SetTrans(Tween.TransitionType.Quint).SetEase(Tween.EaseType.Out);
        _liftTween.TweenProperty(this, PropertyName.OffsetTransformRotation.ToString(), rotation, duration)
            .SetTrans(Tween.TransitionType.Quint).SetEase(Tween.EaseType.Out);
        _liftTween.TweenProperty(this, PropertyName.OffsetTransformScale.ToString(), scale, duration)
            .SetTrans(scaleTrans).SetEase(Tween.EaseType.Out);
        _liftTween.TweenProperty(this, CanvasItem.PropertyName.Modulate.ToString(), targetModulate, duration)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
    }

    public void BeginDrag()
    {
        _poseTween?.Kill();
        _returnTween?.Kill();
        _dragging = true;
        _spreadOffsetX = 0f;
        (GetParent() as HandFan)?.SetHoveredSlot(null);
        _card?.SetExternalHoverFx(false);
        Position = _home;
        Rotation = _angle;
        Sound.PlayCue(SoundCues.CardDragStart);
        UpdateLift(false);
    }

    public void FollowPointer(Vector2 canvasPoint)
    {
        Rotation = 0f;
        OffsetTransformRotation = 0f;
        OffsetTransformPosition = Vector2.Zero;
        Position = GetParent<Control>().GetGlobalTransformWithCanvas().AffineInverse() * canvasPoint - PivotOffset;
    }

    public void EndDrag()
    {
        _dragging = false;
        _hovered = false;
        UpdateLift(true);
        // 每帧读取当前扇形落点，回弹期间抽牌或改变窗口尺寸也能归位。
        var from = Position;
        var angle = Rotation;
        _returnTween = CreateTween().SetTrans(Tween.TransitionType.Quint).SetEase(Tween.EaseType.Out);
        _returnTween.TweenMethod(Callable.From<float>(t =>
        {
            Position = from.Lerp(_home, t);
            Rotation = Mathf.LerpAngle(angle, _angle, t);
        }), 0f, 1f, 0.20f);
    }

    #endregion

    protected override void OnReady()
    {
        if (_card == null)
            return;

        _card.ClickAction = ECardClickAction.Emit;
        _card.EnableHoverTip = true;
        _card.EnableLongPress = true;
        _card.EnableHoverJuice = false;
        _card.PreferTipSide = Domain.Content.Keywords.TipSide.Right;
    }

    protected override void InitEvent()
    {
        if (_card == null)
            return;

        // 回调是属性赋值而不是信号订阅：离场时框架不会自动清，这里成对写在 InitEvent / OnExitTree。
        _card.Clicked = OnCardClicked;
        _card.LongPressed = OnCardLongPressed;
        _card.Hovered = (_, card) =>
        {
            var wasHovered = _hovered;
            _hovered = card is not null;
            if (_hovered && !wasHovered && !_dragging && HasCard)
                Sound.PlayCue(SoundCues.CardHover, pitchScale: 0.94f + Math.Clamp(SlotIndex, 0, 8) * 0.025f);
            if (!_dragging)
            {
                (GetParent() as HandFan)?.SetHoveredSlot(_hovered && HasCard ? this : null);
                _card?.SetExternalHoverFx(_hovered && HasCard);
                UpdateLift(true);
            }
        };
    }

    protected override void OnExitTree()
    {
        if (_card == null)
            return;

        (GetParent() as HandFan)?.SetHoveredSlot(null);
        _card.Clicked = null;
        _card.LongPressed = null;
        _card.Hovered = null;
        _hovered = _dragging = false;
        _spreadOffsetX = 0f;
        _hasFanPose = false;
        _liftTween?.Kill();
        _returnTween?.Kill();
        _poseTween?.Kill();
    }

    public void Clear()
    {
        _hasFanPose = false;
        _spreadOffsetX = 0f;
        _poseTween?.Kill();
        Bind(-1, -1, null, null, false, false);
    }

    public void Bind(int characterIndex, int slotIndex, string? runtimeInstanceId, CardDto? card, bool pending, bool interactable, string ownerName = "", int? costOverride = null, CombatSimulation? simulation = null, Color? synergyColor = null)
    {
        if (RuntimeInstanceId != runtimeInstanceId)
        {
            _dragging = _hovered = false;
            _spreadOffsetX = 0f;
            _returnTween?.Kill();
            SetFanPose(_home, _angle);
        }
        CharacterIndex = characterIndex;
        SlotIndex = slotIndex;
        _interactable = interactable;
        _simulation = simulation;
        _boundCard = card;
        _costOverride = costOverride;
        _previewTarget = null;
        RuntimeInstanceId = runtimeInstanceId;
        HasCard = card is not null && runtimeInstanceId is not null;
        Visible = HasCard;
        if (_owner is not null)
            _owner.Text = ownerName;

        if (_card != null)
        {
            _card.Visible = HasCard;
            var resolver = HasCard && card is not null && simulation is not null
                ? CombatSkillValuePreview.CreateCardResolver(simulation, characterIndex, card, costOverride)
                : null;
            _card.SetData(HasCard ? card : null, resolver);
            if (HasCard && card is not null && costOverride.HasValue && card.CostType == ECostType.Energy)
                _card.SetCostOverride(card.CostType, costOverride.Value);
            if (HasCard && interactable && synergyColor is { } col)
                _card.SetSynergyHighlight(col, 1f);
            else
                _card.SetSynergyHighlight(Colors.Transparent, 0f);
            _card.Modulate = _card.Modulate with { A = interactable || !HasCard ? 1f : 0.7f };
        }

        SetPending(pending);
    }

    /// <summary>拖拽/选目标瞄准敌人时实时刷新卡面动态伤害数值；传入 null 复位为无目标基准值。</summary>
    public void SetPreviewTarget(CombatTargetRef? target)
    {
        if (_previewTarget == target)
            return;

        _previewTarget = target;
        if (_card is null || !HasCard || _boundCard is null || _simulation is null)
            return;

        _card.SetValueResolver(CombatSkillValuePreview.CreateCardResolver(
            _simulation, CharacterIndex, _boundCard, _costOverride, target));
    }

    public void SetPending(bool pending)
    {
        if (_pendingFrame != null)
        {
            _pendingFrame.Visible = pending;
            _pendingFrame.SelfModulate = KemoPalette.Accent;
        }
    }

    public Task PopInAsync(float duration) =>
        _card is null ? Task.CompletedTask : PopInFromAsync(GlobalPosition + Size * 0.5f + new Vector2(0f, 36f), duration);

    /// <summary>抽牌入扇：从牌堆位置弧线飞入当前手牌槽并缩放展开。</summary>
    public async Task PopInFromAsync(Vector2 deckGlobalCenter, float duration)
    {
        if (_card is null || !IsInsideTree() || duration <= 0f)
            return;

        var originPos = _card.Position;
        var originScale = _card.Scale;
        var originModulate = _card.Modulate;
        var targetGlobal = _card.GlobalPosition;
        var startGlobal = deckGlobalCenter - _card.Size * 0.5f;

        _card.PivotOffset = _card.Size * 0.5f;
        _card.GlobalPosition = startGlobal;
        _card.Scale = new Vector2(0.38f, 0.38f);
        _card.Modulate = originModulate with { A = 0f };

        var tween = CreateTween().SetParallel(true);
        tween.TweenProperty(_card, Control.PropertyName.GlobalPosition.ToString(), targetGlobal, duration)
            .SetTrans(Tween.TransitionType.Quint).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(_card, Control.PropertyName.Scale.ToString(), originScale, duration)
            .SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(_card, CanvasItem.PropertyName.Modulate.ToString(), originModulate, duration * 0.55f)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        try
        {
            await UnitTweens.AwaitTweenAsync(this, tween);
        }
        finally
        {
            if (GodotObject.IsInstanceValid(_card))
            {
                _card.Position = originPos;
                _card.Scale = originScale;
                _card.Modulate = originModulate;
            }
        }
    }

    /// <summary>弃牌：卡牌缩小微倾飞向 <paramref name="globalTarget"/> 并淡出，随后由对账重绘。</summary>
    public async Task FlyOutAsync(Vector2 globalTarget, float duration)
    {
        if (_card is null || !_card.Visible || !IsInsideTree())
            return;

        var origin = _card.Position;
        var originScale = _card.Scale;
        var originRotation = _card.Rotation;
        var originModulate = _card.Modulate;
        _card.PivotOffset = _card.Size * 0.5f;
        var tween = CreateTween().SetParallel();
        tween.TweenProperty(_card, Control.PropertyName.GlobalPosition.ToString(), globalTarget, duration)
            .SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.In);
        tween.TweenProperty(_card, Control.PropertyName.Scale.ToString(), new Vector2(0.32f, 0.32f), duration)
            .SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.In);
        tween.TweenProperty(_card, Control.PropertyName.Rotation.ToString(), originRotation + 0.22f, duration)
            .SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.In);
        var flashColor = PresentationSettings.HighVisualEffectsEnabled
            ? new Color(1.45f, 1.35f, 1.15f, originModulate.A)
            : originModulate;
        tween.TweenProperty(_card, CanvasItem.PropertyName.Modulate.ToString(), flashColor, duration * 0.22f)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(_card, CanvasItem.PropertyName.Modulate.ToString(), originModulate with { A = 0f }, duration * 0.78f)
            .SetDelay(duration * 0.22f);
        try
        {
            await UnitTweens.AwaitTweenAsync(this, tween);
        }
        finally
        {
            if (GodotObject.IsInstanceValid(_card))
            {
                _card.Position = origin;
                _card.Scale = originScale;
                _card.Rotation = originRotation;
                _card.Modulate = originModulate;
            }
        }
    }

    private void OnCardClicked(BaseCardItem item, CardDto card)
    {
        if (_interactable && SlotIndex >= 0)
            Clicked?.Invoke(SlotIndex);
    }

    private static void OnCardLongPressed(BaseCardItem item, CardDto card)
    {
        _ = Global.GlobalModController.OpenCardDetailsAsync(card.Id);
    }
}