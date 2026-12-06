using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Content.Keywords;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Def;
using KemoCard.Mod.Global.Def;
using KemoCard.Mod.Global.Ui;
using KemoCard.Mod.Global.Ui.Tip;
using KemoCard.Frame.Logging;

namespace KemoCard.Mod.Global.Ui.Comp;

public partial class BaseCardItem : Control
{
    [Export] private TextureRect? _trArt;
    [Export] private TextureRect? _trCardFrame;
    [Export] private Label? _txtCardCost;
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
    private Tween? _tiltTween;
    private bool _hoveredVisual;
    private bool _pressed;
    private bool _longPressFired;

    private CardDto? _card;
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
        MouseFilter = MouseFilterEnum.Stop;
        IgnoreMouseOnDescendants(this);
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
        _pressed = false;
        _longPressFired = false;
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

        if (@event is InputEventMouseMotion motion && EnableHoverJuice && _hoveredVisual && !_pressed && Size.X > 1f)
        {
            UpdatePointerTilt(motion.Position.X);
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

    public void SetData(CardDto? card)
    {
        ResetHoverJuice();
        _card = card;
        _baseValue = card?.BaseValue ?? 0;
        _displayOverride = null;
        _costType = card?.CostType ?? ECostType.None;

        // 遮罩属于"宿主给的临时状态"（如"已在卡组内"），数据一换就必须复位：
        // 列表项是对象池复用的，不清会让上一张牌的遮罩留到下一张牌上。
        SetOverlay(null);

        if (card is null)
        {
            ClearVisuals();
            return;
        }

        if (_txtCardName != null)
            _txtCardName.Text = Localization.Tr(card.DisplayNameId);
        ApplyCost(card.CostType, card.Cost);
        SetCardType(card.CardType);
        RefreshValueLabel();
        SetElement(card.Element);
        var art = string.IsNullOrWhiteSpace(card.ArtPath) ? null : CardArtLoader.TryLoadTexture(card.ArtPath, card.Id);
        var emblem = card.CardType switch
        {
            ECardType.Physics or ECardType.Counter => _attackEmblem,
            ECardType.Guard or ECardType.Resist => _defenseEmblem,
            ECardType.Support or ECardType.Healing => _supportEmblem,
            _ => _skillEmblem,
        };
        ApplyArt(art ?? emblem, art is null ? TextureFilterEnum.Nearest : TextureFilterEnum.Linear);
        SetCardFrameFromRarity(card.Rarity);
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
        RefreshHoverJuice();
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
        RefreshHoverJuice();
        ResetPointerTilt(animate: true);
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

    private void UpdatePointerTilt(float localX)
    {
        if (!UiJuice.CanAnimate(this))
            return;

        UiJuice.EnsureVisualOffset(this);
        UiJuice.CenterPivot(this);
        var norm = Math.Clamp((localX / Size.X) * 2f - 1f, -1f, 1f);
        var targetRad = norm * 0.036f; // 约 ±2.1° 细腻倾斜
        _tiltTween?.Kill();
        _tiltTween = CreateTween();
        _tiltTween.TweenProperty(this, PropertyName.OffsetTransformRotation.ToString(), targetRad, 0.08f)
            .SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.Out);
    }

    private void ResetPointerTilt(bool animate)
    {
        _tiltTween?.Kill();
        _tiltTween = null;
        if (!animate || !UiJuice.CanAnimate(this))
        {
            OffsetTransformRotation = 0f;
            return;
        }

        _tiltTween = CreateTween();
        _tiltTween.TweenProperty(this, PropertyName.OffsetTransformRotation.ToString(), 0f, 0.28f)
            .SetTrans(Tween.TransitionType.Quint).SetEase(Tween.EaseType.Out);
    }

    private void ResetHoverJuice()
    {
        _juiceTween?.Kill();
        _juiceTween = null;
        _tiltTween?.Kill();
        _tiltTween = null;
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

        var tip = CardSummaryBuilder.Build(
            _card,
            id => store.TryGetSkill(id, out var skill) ? skill : null,
            Localization.Tr,
            cardId => CardSummaryBuilder.ResolveExclusiveCharacterName(store, cardId, Localization.Tr));

        if (string.IsNullOrWhiteSpace(tip.Title) && string.IsNullOrWhiteSpace(tip.Body))
        {
            return;
        }

        service.ShowCustomTips(this, [(tip.Title, tip.Body)], PreferTipSide);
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

    public void SetArt(Texture2D? texture) => ApplyArt(texture, TextureFilterEnum.Linear);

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

        if (_txtCardCost != null)
        {
            _txtCardCost.Text = "";
            _txtCardCost.Visible = false;
        }

        if (_txtCardType != null)
        {
            _txtCardType.Text = "";
        }

        if (_txtCardVal != null)
        {
            _txtCardVal.Text = "";
        }

        ApplyElementShader([ColorDefinitions.NoneElement]);
        SetArt(null);
        SetCardFrame(null);
        SetOverlay(null);
    }

    public void SetCostOverride(ECostType costType, int cost) => ApplyCost(costType, cost);

    private void ApplyCost(ECostType costType, int cost)
    {
        _costType = costType;
        if (_txtCardCost == null)
        {
            return;
        }

        if (costType == ECostType.None)
        {
            _txtCardCost.Text = "";
            _txtCardCost.Visible = false;
            return;
        }

        _txtCardCost.Text = CardUiDefinitions.FormatCost(costType, cost);
        _txtCardCost.Visible = true;
    }

    private void RefreshValueLabel()
    {
        if (_txtCardVal == null)
        {
            return;
        }

        var value = _displayOverride ?? _baseValue;
        _txtCardVal.Text = value.ToString();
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