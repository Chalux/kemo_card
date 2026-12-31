using KemoCard.Domain.Presentation;
using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Content.Keywords;
using KemoCard.Domain.Gas;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Def;
using KemoCard.Mod.Global.Def;
using KemoCard.Mod.Global.Ui;
using KemoCard.Mod.Global.Ui.Tip;
using KemoCard.Frame.Logging;

namespace KemoCard.Mod.Global.Ui.Comp;

public partial class BaseCardItem : Control
{
    /// <summary>卡面设计尺寸。宿主可分配更大的矩形，内部卡面会等比缩放并居中。</summary>
    public static readonly Vector2 DesignSize = new(160f, 208f);


    /// <summary>为 false 时整张卡不拦截鼠标（纯展示用，如主菜单装饰牌）。</summary>
    [Export] public bool Interactive { get; set; } = true;

    /// <summary>
    /// 临时总开关：暂时移除卡片伪 3D 效果（倾斜 / 光影 / 镭射）。
    /// 仅断开逻辑，卡面着色器、include 与场景材质资源保留；恢复时将本常量改回 true 即可。
    /// </summary>
    private const bool Pseudo3DEnabled = false;

    /// <summary>
    /// 是否启用伪 3D 倾斜与光影（由着色器驱动，随指针移动）。
    /// 关闭时整张卡摘掉光影材质按纯平渲染——战斗中手牌等需要保持静态可读性的宿主用这个开关，
    /// 只有展示类宿主（图鉴 / 详情 / 牌组 / 主菜单）才开启。
    /// </summary>
    [Export]
    public bool EnableTilt
    {
        get => Pseudo3DEnabled && _enableTilt;
        set
        {
            if (_enableTilt == value)
                return;

            _enableTilt = value;
            ApplyTiltState();
        }
    }

    /// <summary>倾斜强度：1 表示指针移到卡面边缘时达到最大倾角。</summary>
    [Export] public float TiltStrength { get; set; } = 1f;

    /// <summary>最大倾角（弧度）。</summary>
    [Export] public float TiltAngle { get; set; } = 0.40f;

    /// <summary>透视相机距离（以卡面高度为单位）；越大越接近正交。</summary>
    [Export] public float TiltDistance { get; set; } = 2.4f;

    [Export] private Label _owner = null!;
    [Export] private Label _effect = null!;
    [Export] private RichTextLabel _stats = null!;

    [Export] private Control? _body;
    [Export] private Control? _cardFacePanel;
    [Export] private TextureRect? _trArt;
    [Export] private TextureRect? _trCardFrame;
    [Export] private Label? _txtCardCost;
    [Export] private Sprite2D _costFirst = null!;
    [Export] private Sprite2D _costSecond = null!;
    [Export] private Label? _txtCardName;
    [Export] private Label? _txtCardType;
    [Export] private Label? _txtCardVal;
    [Export] private ColorRect? _crAttr;
    [Export] private ColorRect? _overlayMask;
    [Export] private Label? _overlayLabel;
    [Export] private Texture2D? _attackEmblem;
    [Export] private Texture2D? _defenseEmblem;
    [Export] private Texture2D? _skillEmblem;
    [Export] private Texture2D? _supportEmblem;
    [Export] public ECardClickAction ClickAction { get; set; } = ECardClickAction.OpenDetails;
    [Export] public bool EnableHoverTip { get; set; }
    [Export] public float TipDelaySec { get; set; } = 0.15f;
    [Export] public TipSide PreferTipSide { get; set; } = TipSide.Right;

    /// <summary>是否启用长按（默认关闭，避免影响既有界面）；长按触发 <see cref="CardLongPressed"/>。</summary>
    [Export] public bool EnableLongPress { get; set; }

    /// <summary>长按判定阈值（秒）。</summary>
    [Export] public float LongPressSec { get; set; } = 0.45f;

    /// <summary>是否启用悬停轻浮、指针微倾与按压回弹（手牌扇形等由宿主接管位移时设为 false）。</summary>
    [Export] public bool EnableHoverJuice { get; set; } = true;

    /// <summary>悬停进入/离开回调（宿主界面用来刷新详情预览；<c>null</c> 时无行为）。</summary>
    public Action<BaseCardItem, CardDto?>? Hovered { get; set; }

    /// <summary>单击回调：仅在 <see cref="ClickAction"/> 为 <see cref="ECardClickAction.Emit"/> 时触发。</summary>
    public Action<BaseCardItem, CardDto>? Clicked { get; set; }

    /// <summary>长按回调（<see cref="EnableLongPress"/> 为 true 时生效）；长按后不再触发单击。</summary>
    public Action<BaseCardItem, CardDto>? LongPressed { get; set; }

    /// <summary>宿主可选择提供 Godot 原生拖放数据；拖过阈值即结束本次点击和长按。</summary>
    public Func<CardDto, Variant>? DragRequested { get; set; }

    private Tween? _longPressTween;
    private Tween? _juiceTween;
    private Tween? _sheenTween;
    private bool _hoveredVisual;
    private bool _pressed;
    private bool _longPressFired;

    private ShaderMaterial? _faceMaterial;
    private ShaderMaterial? _shellMaterial;
    private ShaderMaterial? _badgeMaterial;
    private bool _enableTilt = true;
    private Vector2 _tilt;
    private Vector2 _tiltTarget;
    private bool _tiltActive;

    private CardDto? _card;
    private string? _ownerName;
    private Func<SkillDto, string, string, string?>? _valueResolver;
    private int _baseValue;
    private int? _displayOverride;
    private ECostType _costType = ECostType.None;
    private Tween? _tipDelayTween;
    private bool _hoverTipActive;

    /// <summary>订阅登记簿：任何订阅都必须经此登记，离场统一解绑（见 ui-mod-binding 规格 §4.3）。</summary>
    private readonly BindingScope _binder = new();

    #region 点击交互

    public override void _Ready()
    {
        base._Ready();
        MouseFilter = Interactive ? MouseFilterEnum.Stop : MouseFilterEnum.Ignore;
        IgnoreMouseOnDescendants(this);
        _faceMaterial = _body?.Material as ShaderMaterial;
        _shellMaterial = _cardFacePanel?.Material as ShaderMaterial;
        _badgeMaterial = _crAttr?.Material as ShaderMaterial;
        ApplyShellEnableFx();
        ApplyBodyFit();
        ApplyTiltState();
        PushShaderState();
        SetProcess(EnableTilt);
    }

    /// <summary>
    /// 订阅登记挂在 <c>_EnterTree</c>：Godot 的 <c>_Ready</c> 每个节点只调用一次，
    /// 界面进缓存走 <c>RemoveChild</c>，重开时 <c>AddChild</c> 不会再触发 <c>_Ready</c>，
    /// 挂在 <c>_Ready</c> 上会让悬停词条在缓存重开后永久失效。
    /// </summary>
    public override void _EnterTree()
    {
        base._EnterTree();
        _binder.OnMouseEnterExit(this, OnHoverTipEntered, OnHoverTipExited);
        _binder.Bind(
            () => PresentationSettings.HighVisualEffectsChanged += OnHighVisualEffectsChanged,
            () => PresentationSettings.HighVisualEffectsChanged -= OnHighVisualEffectsChanged);
        ApplyShellEnableFx();
        SetProcess(EnableTilt);
        if (_owner is not null && _owner.Visible && _ownerName is not null)
            ApplyOwnerBadge();
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what == NotificationResized)
            ApplyBodyFit();
        else if (what == NotificationThemeChanged && _owner is not null && _owner.Visible && _ownerName is not null)
            ApplyOwnerBadge();
    }

    /// <summary>布局至少保留一张原始大小的卡面。</summary>
    public override Vector2 _GetMinimumSize() => DesignSize;

    public override void _Process(double delta)
    {
        if (!EnableTilt)
            return;

        if (_tiltActive)
        {
            // 指数平滑：指针抖动不会直接传给卡面，离开时也自然回正。
            var t = 1f - MathF.Exp(-Mathf.Clamp((float)delta, 0f, 0.1f) * 16f);
            _tilt = _tilt.Lerp(_tiltTarget, t);
            if (_tiltTarget == Vector2.Zero && _tilt.LengthSquared() < 0.000004f)
            {
                _tilt = Vector2.Zero;
                _tiltActive = false;
            }
        }

        PushShaderState();
    }

    /// <summary>框架唯一离场入口。sealed：子类不得 override —— 请改 override OnExitTree。</summary>
    public sealed override void _ExitTree()
    {
        try { OnExitTree(); }
        finally
        {
            _binder.UnbindAll();
            base._ExitTree();
        }
    }

    /// <summary>框架级离场生命周期：只做非订阅类清理。</summary>
    protected virtual void OnExitTree()
    {
        CancelHoverTipDelay();
        CancelLongPressDelay();
        ResetHoverJuice();
        ResetTilt();
        _pressed = false;
        _longPressFired = false;
        _hoverTipActive = false;
        SetProcess(false);
        KeywordTipService.Current?.HideTips(this);
    }

    private static void IgnoreMouseOnDescendants(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is Control control)
            {
                control.MouseFilter = MouseFilterEnum.Ignore;
            }

            IgnoreMouseOnDescendants(child);
        }
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (_card == null)
        {
            return;
        }

        if (@event is InputEventMouseMotion motion)
        {
            if (EnableTilt && _hoveredVisual && !_pressed)
                UpdateTiltTarget(motion.Position);
            return;
        }

        if (@event is not InputEventMouseButton { ButtonIndex: MouseButton.Left } mb || mb.IsEcho())
        {
            return;
        }

        if (mb.Pressed)
        {
            _pressed = true;
            _longPressFired = false;
            RefreshHoverJuice();
            if (EnableLongPress)
                ScheduleLongPress();
            AcceptEvent();
            return;
        }

        CancelLongPressDelay();
        var wasPressed = _pressed;
        var longPressFired = _longPressFired;
        _pressed = false;
        _longPressFired = false;
        RefreshHoverJuice();
        if (!wasPressed || longPressFired)
        {
            // 长按已经处理过本次手势（鼠标移出后抬起等）：不再触发单击。
            return;
        }

        if (!new Rect2(Vector2.Zero, Size).HasPoint(mb.Position))
        {
            // 按下后拖出卡面再松手：视为取消本次点击。
            return;
        }

        switch (ClickAction)
        {
            case ECardClickAction.OpenDetails:
                TryOpenDetails();
                AcceptEvent();
                break;
            case ECardClickAction.Emit:
                Clicked?.Invoke(this, _card);
                AcceptEvent();
                break;
        }
    }

    public override Variant _GetDragData(Vector2 atPosition)
    {
        if (DragRequested is null || _card is null || !_pressed || _longPressFired)
            return default;

        // 先问宿主是否接受这次拖拽：被拒绝（未到出牌阶段 / 正在选弃牌 / 输入锁定）时
        // 保留 _pressed，鼠标抬起仍按普通点击处理；否则拖拽阈值一过，点击就被吞掉。
        var data = DragRequested(_card);
        if (data.VariantType == Variant.Type.Nil)
            return default;

        _pressed = false;
        CancelLongPressDelay();
        CancelHoverTipDelay();
        HideTips();
        ResetTilt();
        return data;
    }

    private void ScheduleLongPress()
    {
        CancelLongPressDelay();
        if (LongPressSec <= 0f)
        {
            FireLongPress();
            return;
        }

        _longPressTween = CreateTween();
        _longPressTween.TweenInterval(LongPressSec);
        _longPressTween.TweenCallback(Callable.From(FireLongPress));
    }

    private void FireLongPress()
    {
        _longPressTween = null;
        if (!_pressed || _card == null)
        {
            return;
        }

        _longPressFired = true;
        LongPressed?.Invoke(this, _card);
    }

    private void CancelLongPressDelay()
    {
        _longPressTween?.Kill();
        _longPressTween = null;
    }

    private void TryOpenDetails()
    {
        if (_card == null)
        {
            return;
        }

        var ui = UIManager.Instance;
        if (ui == null)
        {
            AppLog.Warning("BaseCardItem: UIManager.Instance 为空，无法打开卡牌详情。", "BaseCardItem");
            return;
        }

        _ = ui.OpenAsync(
            new UiId<CardDetailsDlgPayload>(GlobalUiIds.CardDetails),
            new CardDetailsDlgPayload
            {
                CardId = _card.Id,
                DisplayValue = _displayOverride,
            });
    }

    #endregion

    #region 整体绑定

    public void SetData(CardDto? card) => SetData(card, valueResolver: null);

    public void SetData(CardDto? card, Func<SkillDto, string, string, string?>? valueResolver)
    {
        ResetHoverJuice();
        _card = card;
        _valueResolver = valueResolver;
        _baseValue = card?.BaseValue ?? 0;
        _displayOverride = null;
        _costType = card?.CostType ?? ECostType.None;

        // 遮罩属于"宿主给的临时状态"（如"已在卡组内"），数据一换就必须复位：
        // 列表项是对象池复用的，不清会让上一张牌的遮罩留到下一张牌上。
        SetOverlay(null);
        SetSynergyHighlight(Colors.Transparent, 0f);
        _effect.Text = "";
        AttributeIcons.BindContributions(_stats,
            card?.Stats is { } stats ? AttributeContributionMapper.MapCardStats(stats) : null, compact: true);
        _ownerName = null;
        _owner.Visible = false;

        if (card is null)
        {
            ClearVisuals();
            return;
        }

        if (_txtCardName != null)
            _txtCardName.Text = Localization.Tr(card.DisplayNameId);
        if (AppRoot.IsInitialized)
        {
            var store = AppRoot.Services.ContentModPipeline.Registry.Store;
            _effect.Text = CardSummaryBuilder.StripRichText(CardDescBuilder.Build(
                card, id => store.TryGetSkill(id, out var skill) ? skill : null, Localization.Tr, store, _valueResolver));
            if (card.IsExclusive && CardSummaryBuilder.ResolveExclusiveCharacterName(
                    store, card.Id, Localization.Tr) is { } ownerName)
            {
                _ownerName = ownerName;
                ApplyOwnerBadge();
                _owner.Visible = true;
            }
        }

        ApplyCost(card.CostType, card.Cost);
        SetCardType(card.CardType);
        RefreshValueLabel();
        SetElement(card.Element);
        var art = string.IsNullOrWhiteSpace(card.ArtPath) ? null : CardArtLoader.TryLoadTexture(card.ArtPath, card.Id);
        var emblem = card.CardType switch
        {
            ECardType.Physics or ECardType.Magical or ECardType.Counter => _attackEmblem,
            ECardType.Guard or ECardType.Resist => _defenseEmblem,
            ECardType.Support or ECardType.Healing => _supportEmblem,
            _ => _skillEmblem,
        };
        ApplyArt(art ?? emblem, art is null ? TextureFilterEnum.Nearest : TextureFilterEnum.Linear);
        SetCardFrameFromRarity(card.Rarity);
    }

    private void ApplyOwnerBadge()
    {
        if (_owner is null || _ownerName is null)
            return;

        const float maxWidth = 148f;
        var format = Localization.Tr("UI_RUN_DECK_OWNER");
        // 列表复用卡片，每次先恢复自然宽度，再测量本次译文。
        _owner.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
        _owner.Text = string.Format(format, _ownerName);
        var separator = _ownerName.LastIndexOf('—');
        if (separator >= 0 && _owner.GetMinimumSize().X > maxWidth)
            _owner.Text = string.Format(format, _ownerName[(separator + 1)..].Trim());

        var minWidth = _owner.GetMinimumSize().X;
        var needsTrim = minWidth > maxWidth;
        var width = needsTrim ? maxWidth : MathF.Ceiling(minWidth) + 1f;
        _owner.TextOverrunBehavior = needsTrim
            ? TextServer.OverrunBehavior.TrimEllipsis
            : TextServer.OverrunBehavior.NoTrimming;
        _owner.OffsetLeft = _owner.OffsetRight - width;
    }

    /// <summary>仅更新动态数值解析器并刷新卡面效果文本（供拖拽/选目标瞄准敌人时实时刷新）。</summary>
    public void SetValueResolver(Func<SkillDto, string, string, string?>? valueResolver)
    {
        _valueResolver = valueResolver;
        if (_card is null || !AppRoot.IsInitialized)
            return;

        var store = AppRoot.Services.ContentModPipeline.Registry.Store;
        _effect.Text = CardSummaryBuilder.StripRichText(CardDescBuilder.Build(
            _card, id => store.TryGetSkill(id, out var skill) ? skill : null, Localization.Tr, store, _valueResolver));
    }

    public void SetDisplayValue(int? value)
    {
        _displayOverride = value;
        RefreshValueLabel();
    }

    /// <summary>
    /// 整卡遮罩 + 提示文案（如"已在卡组内"）：<paramref name="text"/> 为 null/空白时清除遮罩。
    /// </summary>
    /// <remarks>
    /// 遮罩只负责"看起来不可选"，不改变点击语义——是否还响应单击由宿主决定
    /// （卡组编辑里"已在卡组内"的牌不再挂 <see cref="Clicked"/>）。
    /// 数据变更（<see cref="SetData"/>）会自动清除遮罩。
    /// </remarks>
    public void SetOverlay(string? text)
    {
        var visible = !string.IsNullOrWhiteSpace(text);
        if (_overlayLabel != null)
        {
            _overlayLabel.Text = visible ? text : "";
        }

        if (_overlayMask != null)
        {
            _overlayMask.Visible = visible;
        }
    }

    /// <summary>当前是否显示遮罩（宿主与探针用来核对状态）。</summary>
    public bool HasOverlay => _overlayMask?.Visible ?? false;

    public void ShowTips(IReadOnlyList<KeywordTipRequest> tips, TipSide preferSide = TipSide.Right)
    {
        var service = KeywordTipService.Current;
        if (service == null)
        {
            AppLog.Warning("BaseCardItem: KeywordTipService.Current 为空，无法显示词条提示。", "BaseCardItem");
            return;
        }

        service.ShowTips(this, tips, preferSide);
    }

    public void HideTips()
    {
        KeywordTipService.Current?.HideTips(this);
    }

    #endregion

    #region 悬停摘要 Tip

    private void OnHoverTipEntered()
    {
        _hoveredVisual = true;
        if (EnableTilt)
            _tiltActive = true;
        RefreshHoverJuice();
        PlayShellHoverFx(true);
        Hovered?.Invoke(this, _card);

        if (!EnableHoverTip || _card == null)
        {
            return;
        }

        _hoverTipActive = true;
        ScheduleHoverTip();
    }

    private void OnHoverTipExited()
    {
        _hoveredVisual = false;
        _pressed = false;
        CancelLongPressDelay();
        RefreshHoverJuice();
        PlayShellHoverFx(false);
        _tiltTarget = Vector2.Zero;
        Hovered?.Invoke(this, null);

        _hoverTipActive = false;
        CancelHoverTipDelay();
        KeywordTipService.Current?.HideTips(this);
    }

    private void RefreshHoverJuice()
    {
        if (!EnableHoverJuice || _card is null)
            return;

        _juiceTween?.Kill();
        _juiceTween = UiJuice.PlayInteractiveState(
            this,
            hovered: _hoveredVisual,
            pressed: _pressed,
            liftY: -4f,
            hoverScale: 1.045f,
            pressScale: 0.95f,
            hoverBright: 1.07f);
    }

    #region 卡面缩放与伪 3D 光影

    /// <summary>把设计尺寸的卡面等比缩放并居中到宿主给出的矩形里：宿主改尺寸只会改缩放，不会改比例。</summary>
    private void ApplyBodyFit()
    {
        if (_body is null)
            return;

        _body.PivotOffset = Vector2.Zero;
        var available = Size;
        if (available.X < 1f || available.Y < 1f)
            return;

        var scale = MathF.Min(available.X / DesignSize.X, available.Y / DesignSize.Y);
        _body.Scale = new Vector2(scale, scale);
        _body.Position = (available - DesignSize * scale) * 0.5f;
    }

    private void UpdateTiltTarget(Vector2 localPosition)
    {
        if (_body is null)
            return;

        var inBody = _body.GetTransform().AffineInverse() * localPosition;
        var normalized = inBody / DesignSize;
        _tiltTarget = new Vector2(
            Mathf.Clamp(normalized.X * 2f - 1f, -1f, 1f),
            Mathf.Clamp(normalized.Y * 2f - 1f, -1f, 1f)) * TiltStrength;
        _tiltActive = true;
    }

    private void ResetTilt()
    {
        _tiltTarget = Vector2.Zero;
        _tilt = Vector2.Zero;
        _tiltActive = false;
        PushShaderState();
    }

    /// <summary>
    /// 按 <see cref="EnableTilt"/> 挂 / 摘卡面光影材质。关闭时整张卡按纯平渲染，
    /// 只保留元素徽标自己的着色器（其顶点变换在 tilt 为 0 时恒等）。
    /// </summary>
    private void ApplyTiltState()
    {
        SetProcess(EnableTilt);
        if (_body is null)
            return;

        if (EnableTilt)
        {
            if (_body.Material is null && _faceMaterial is not null)
                _body.Material = _faceMaterial;
            return;
        }

        if (_body.Material is not null)
        {
            _faceMaterial ??= _body.Material as ShaderMaterial;
            _body.Material = null;
        }

        _tilt = Vector2.Zero;
        _tiltTarget = Vector2.Zero;
        _tiltActive = false;
        PushIdentityTilt();
    }

    /// <summary>把徽标材质复位到恒等顶点变换，避免关闭倾斜后徽标还停在最后一次的倾角上。</summary>
    private void PushIdentityTilt()
    {
        SetTiltParameter("tilt", Vector2.Zero);
        SetTiltParameter("card_ax", Vector2.Right);
        SetTiltParameter("card_ay", Vector2.Down);
        SetTiltParameter("card_origin", Vector2.Zero);
    }

    /// <summary>把倾斜量与 CardBody 的视觉全局变换写进着色器；倾斜为 0 时顶点变换严格恒等。</summary>
    private void PushShaderState()
    {
        if (!EnableTilt || _body is null || !_body.IsInsideTree())
            return;

        var transform = GetVisualGlobalTransform(_body);
        SetTiltParameter("tilt", _tilt);
        SetTiltParameter("card_ax", transform.X);
        SetTiltParameter("card_ay", transform.Y);
        SetTiltParameter("card_origin", transform.Origin);
        SetTiltParameter("card_size", DesignSize);
        SetTiltParameter("tilt_angle", TiltAngle);
        SetTiltParameter("tilt_distance", TiltDistance);
    }

    /// <summary>
    /// 含 offset transform 的全局变换：<c>GetGlobalTransform()</c> 不含纯视觉的 offset transform，
    /// 而着色器里的 MODEL_MATRIX 含，宿主（手牌扇形抬升等）用了 offset transform 时必须补上，
    /// 否则卡面会按旧位置倾斜而错位。
    /// </summary>
    private static Transform2D GetVisualGlobalTransform(Control item)
    {
        var offsets = new List<Transform2D>();
        for (Node? node = item; node is Control control; node = node.GetParent())
            offsets.Add(OffsetTransformOf(control));

        var result = item.GetGlobalTransform();
        for (var i = offsets.Count - 1; i >= 0; i--)
            result *= offsets[i];
        return result;
    }

    private static Transform2D OffsetTransformOf(Control control)
    {
        if (!control.OffsetTransformEnabled)
            return Transform2D.Identity;

        var pivot = control.OffsetTransformPivot + control.OffsetTransformPivotRatio * control.Size;
        var offset = new Transform2D(control.OffsetTransformRotation, control.OffsetTransformScale, 0f, control.OffsetTransformPosition);
        return new Transform2D(0f, pivot) * offset * new Transform2D(0f, -pivot);
    }

    private void SetTiltParameter(StringName name, Variant value)
    {
        _faceMaterial?.SetShaderParameter(name, value);
        _badgeMaterial?.SetShaderParameter(name, value);
    }

    /// <summary>镭射强度（0 关闭）：由稀有度决定，同时驱动伪 3D 材质与平铺卡壳表面材质。</summary>
    public void SetFoil(float strength)
    {
        _faceMaterial?.SetShaderParameter("foil_strength", strength);
        _shellMaterial?.SetShaderParameter("foil_strength", strength);
    }

    /// <summary>设置联动/减费等可交互状态呼吸边框色；strength=0 关闭。</summary>
    public void SetSynergyHighlight(Color color, float strength)
    {
        if (_shellMaterial is null || !GodotObject.IsInstanceValid(_shellMaterial))
            return;

        _shellMaterial.SetShaderParameter("synergy_color", color);
        _shellMaterial.SetShaderParameter("synergy_glow", strength);
    }

    /// <summary>供宿主（如手牌扇形槽）显式触发平铺卡壳的悬停扫光与边缘高亮。</summary>
    public void SetExternalHoverFx(bool hovered) => PlayShellHoverFx(hovered);

    private void OnHighVisualEffectsChanged() => ApplyShellEnableFx();

    private void ApplyShellEnableFx()
    {
        if (_shellMaterial is null || !GodotObject.IsInstanceValid(_shellMaterial))
            return;

        _shellMaterial.SetShaderParameter("enable_fx", PresentationSettings.HighVisualEffectsEnabled ? 1f : 0f);
    }

    private void PlayShellHoverFx(bool hovered)
    {
        if (_shellMaterial is null || !GodotObject.IsInstanceValid(_shellMaterial))
            return;

        _sheenTween?.Kill();
        _sheenTween = null;

        if (!IsInsideTree() || !PresentationSettings.HighVisualEffectsEnabled || !UiJuice.CanAnimate(this))
        {
            _shellMaterial.SetShaderParameter("hover_amount", hovered ? 1f : 0f);
            _shellMaterial.SetShaderParameter("sheen_phase", -1.5f);
            return;
        }

        var sm = _shellMaterial;
        var currentHover = sm.GetShaderParameter("hover_amount").AsSingle();
        _sheenTween = CreateTween().SetParallel(true);
        _sheenTween.TweenMethod(
                Callable.From<float>(v =>
                {
                    if (GodotObject.IsInstanceValid(sm))
                        sm.SetShaderParameter("hover_amount", v);
                }),
                currentHover,
                hovered ? 1f : 0f,
                hovered ? 0.14f : 0.18f)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);

        if (hovered)
        {
            sm.SetShaderParameter("sheen_phase", -1.2f);
            _sheenTween.TweenMethod(
                    Callable.From<float>(v =>
                    {
                        if (GodotObject.IsInstanceValid(sm))
                            sm.SetShaderParameter("sheen_phase", v);
                    }),
                    -1.2f,
                    2.2f,
                    0.42f)
                .SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
        }
        else
        {
            sm.SetShaderParameter("sheen_phase", -1.5f);
        }
    }

    #endregion

    private void ResetHoverJuice()
    {
        _juiceTween?.Kill();
        _juiceTween = null;
        _sheenTween?.Kill();
        _sheenTween = null;
        if (_shellMaterial is not null && GodotObject.IsInstanceValid(_shellMaterial))
        {
            _shellMaterial.SetShaderParameter("hover_amount", 0f);
            _shellMaterial.SetShaderParameter("sheen_phase", -1.5f);
        }
        _hoveredVisual = false;
        if (EnableHoverJuice)
        {
            OffsetTransformPosition = Vector2.Zero;
            OffsetTransformRotation = 0f;
            OffsetTransformScale = Vector2.One;
            Modulate = Modulate with { R = 1f, G = 1f, B = 1f };
        }
    }

    private void ScheduleHoverTip()
    {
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

    private void CancelHoverTipDelay()
    {
        _tipDelayTween?.Kill();
        _tipDelayTween = null;
    }

    private void ShowHoverTipNow()
    {
        if (!_hoverTipActive || !EnableHoverTip || _card == null)
        {
            return;
        }

        var service = KeywordTipService.Current;
        if (service == null)
        {
            AppLog.Warning("BaseCardItem: KeywordTipService.Current 为空，无法显示卡牌摘要提示。", "BaseCardItem");
            return;
        }

        GameDefinitionStore store;
        try
        {
            store = AppRoot.Services.ContentModPipeline.Registry.Store;
        }
        catch (InvalidOperationException)
        {
            AppLog.Warning("BaseCardItem: AppRoot 未初始化，无法构建卡牌摘要。", "BaseCardItem");
            return;
        }

        var resolveSkill = (string id) => store.TryGetSkill(id, out var skill) ? skill : null;
        var tip = CardSummaryBuilder.BuildWithRaw(
            _card,
            resolveSkill,
            Localization.Tr,
            cardId => CardSummaryBuilder.ResolveExclusiveCharacterName(store, cardId, Localization.Tr),
            out var rawDesc,
            store,
            _valueResolver);

        if (string.IsNullOrWhiteSpace(tip.Title) && string.IsNullOrWhiteSpace(tip.Body))
        {
            return;
        }

        var tips = new List<(string Title, string Desc)> { (tip.Title, tip.Body) };
        tips.AddRange(KeywordTipService.BuildKeywordEffectTips(rawDesc, KeywordCatalog.Shared, Localization.Tr));
        service.ShowCustomTips(this, tips, PreferTipSide);
    }

    #endregion

    #region 分项接口

    public void SetCost(int cost)
    {
        ApplyCost(_costType, cost);
    }

    public void SetCostVisible(bool visible)
    {
        if (_txtCardCost != null)
        {
            _txtCardCost.Visible = visible;
        }
    }

    public void SetCardType(ECardType type)
    {
        if (_txtCardType == null)
        {
            return;
        }

        if (CardUiDefinitions.TryGetCardTypeLocaleKey(type, out var key))
        {
            _txtCardType.Text = Localization.Tr(key);
        }
        else
        {
            _txtCardType.Text = type.ToString();
        }

        _txtCardType.Visible = true;
    }

    public void SetBaseValue(int value)
    {
        _baseValue = value;
        if (_displayOverride is null)
        {
            RefreshValueLabel();
        }
    }

    public void SetElement(int elementFlags)
    {
        if (_crAttr == null)
        {
            return;
        }

        var colors = CardUiDefinitions.CollectElementColors(elementFlags);
        if (elementFlags != 0)
        {
            var bitCount = 0;
            foreach (EElement e in Enum.GetValues<EElement>())
            {
                if (e == EElement.None)
                {
                    continue;
                }

                if ((elementFlags & (int)e) != 0)
                {
                    bitCount++;
                }
            }

            if (bitCount > 3)
            {
                AppLog.Warning($"BaseCardItem: element flags truncated to 3 colors (flags={elementFlags}).", "BaseCardItem");
            }
        }

        ApplyElementShader(colors);
        _crAttr.Visible = true;
    }

    public void SetArt(Texture2D? texture, TextureFilterEnum filter = TextureFilterEnum.Linear) => ApplyArt(texture, filter);

    private void ApplyArt(Texture2D? texture, TextureFilterEnum filter)
    {
        if (_trArt == null)
        {
            return;
        }

        _trArt.Texture = texture;
        _trArt.Visible = texture != null;
        _trArt.TextureFilter = filter;
    }

    public void SetArtFromPath(string artPath, string? cardId = null)
    {
        if (string.IsNullOrWhiteSpace(artPath))
        {
            SetArt(null);
            return;
        }

        var texture = CardArtLoader.TryLoadTexture(artPath, cardId ?? _card?.Id);
        SetArt(texture);
    }

    public void SetCardFrame(Texture2D? texture)
    {
        if (_trCardFrame == null)
        {
            return;
        }

        _trCardFrame.Texture = texture;
        _trCardFrame.Visible = texture != null;
    }

    public void SetCardFrameFromRarity(ERarity rarity)
    {
        SetFoil(rarity switch
        {
            ERarity.Rare => 0.45f,
            ERarity.Exclusive => 0.7f,
            ERarity.Legendary => 1f,
            _ => 0f,
        });

        if (!CardUiDefinitions.TryGetCardFramePath(rarity, out var path))
        {
            SetCardFrame(null);
            return;
        }

        if (!ResourceLoader.Exists(path))
        {
            SetCardFrame(null);
            return;
        }

        var texture = ResourceLoader.Load<Texture2D>(path);
        SetCardFrame(texture);
    }

    #endregion

    #region 内部刷新

    private void ClearVisuals()
    {
        if (_txtCardName != null)
            _txtCardName.Text = "";

        ApplyCost(ECostType.None, 0);

        if (_txtCardType != null)
        {
            _txtCardType.Text = "";
        }

        if (_txtCardVal != null)
        {
            _txtCardVal.Text = "";
            _txtCardVal.Visible = false;
        }

        ApplyElementShader([ColorDefinitions.NoneElement]);
        if (_crAttr != null)
            _crAttr.Visible = false;
        SetFoil(0f);
        SetSynergyHighlight(Colors.Transparent, 0f);
        SetArt(null);
        SetCardFrame(null);
    }

    public void SetCostOverride(ECostType costType, int cost) => ApplyCost(costType, cost);

    private void ApplyCost(ECostType costType, int cost)
    {
        _costType = costType;
        if (_txtCardCost == null)
        {
            return;
        }

        // 图集第 4、7 排均从 x=4 开始，每个数字占 13 像素的步长。
        var text = CardUiDefinitions.FormatCost(costType, cost);
        var digits = text.Length is 1 or 2 && char.IsAsciiDigit(text[0])
            && (text.Length == 1 || char.IsAsciiDigit(text[1]));
        _txtCardCost.Visible = text.Length > 0;
        _txtCardCost.Text = digits ? "" : text;
        _costFirst.Visible = digits;
        _costSecond.Visible = digits && text.Length == 2;
        if (!digits)
            return;

        // 费用球中心在 TCost 局部坐标 (11, 13)，两种字形均按原像素绘制。
        if (text.Length == 1)
        {
            _costFirst.Position = new Vector2(5, 4);
            _costFirst.RegionRect = new Rect2(4 + 13 * cost, 92, 12, 19);
        }
        else
        {
            _costFirst.Position = new Vector2(1, 6);
            _costFirst.RegionRect = new Rect2(4 + 13 * (cost / 10), 158, 10, 14);
            _costSecond.RegionRect = new Rect2(4 + 13 * (cost % 10), 158, 10, 14);
        }
    }

    private void RefreshValueLabel()
    {
        if (_txtCardVal == null)
        {
            return;
        }

        var value = _displayOverride ?? _baseValue;
        _txtCardVal.Text = value.ToString();
        _txtCardVal.Visible = _displayOverride.HasValue;
    }

    private void ApplyElementShader(Color[] colors)
    {
        if (_crAttr?.Material is not ShaderMaterial mat)
        {
            return;
        }

        var packed = new Vector4[3];
        for (var i = 0; i < 3; i++)
        {
            if (i < colors.Length)
            {
                var c = colors[i];
                packed[i] = new Vector4(c.R, c.G, c.B, c.A);
            }
            else
            {
                packed[i] = Vector4.Zero;
            }
        }

        mat.SetShaderParameter("colors", packed);
        mat.SetShaderParameter("color_count", colors.Length);
    }

    #endregion
}