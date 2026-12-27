using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Content.Keywords;
using KemoCard.Frame.Logging;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Def;
using KemoCard.Mod.Global.Def;
using KemoCard.Mod.Global.Ui.Tip;

namespace KemoCard.Mod.Global.Ui.Comp;

public partial class BaseCharacterItem : Control
{
    [Export] private CharacterPresenter? _presenter;
    [Export] private Label? _txtName;
    [Export] private ColorRect? _crAttr;
    [Export] private PanelContainer? _slotBadge;
    [Export] private Label? _txtBadge;
    [Export] public ECharacterClickAction ClickAction { get; set; } = ECharacterClickAction.OpenDetails;
    [Export] public bool EnableHoverTip { get; set; }
    [Export] public float TipDelaySec { get; set; } = 0.15f;
    [Export] public TipSide PreferTipSide { get; set; } = TipSide.Right;
    /// <summary>是否启用悬停轻浮、指针微倾与按压回弹。</summary>
    [Export] public bool EnableHoverJuice { get; set; } = true;

    private CharacterDto? _character;
    private Tween? _tipDelayTween;
    private Tween? _juiceTween;
    private Tween? _tiltTween;
    private bool _hoveredVisual;
    private bool _hoverTipActive;
    private string? _badge;

    /// <summary>
    /// 悬停进入/离开回调（宿主界面用来刷新自己的详情预览区；<c>null</c> 时无行为）。
    /// 与 <see cref="EnableHoverTip"/> 的浮动摘要互不影响。
    /// </summary>
    public Action<BaseCharacterItem, CharacterDto?>? Hovered { get; set; }

    /// <summary>
    /// 单击回调：仅在 <see cref="ClickAction"/> 为 <see cref="ECharacterClickAction.Emit"/> 时触发
    /// （默认的 OpenDetails 行为保持不变）。
    /// </summary>
    public Action<BaseCharacterItem, CharacterDto>? Clicked { get; set; }

    /// <summary>订阅登记簿：任何订阅都必须经此登记，离场统一解绑（见 ui-mod-binding 规格 §4.3）。</summary>
    private readonly BindingScope _binder = new();
    private bool _pressed;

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
        ResetHoverJuice();
        _pressed = false;
        _hoverTipActive = false;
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
        if (_character == null)
        {
            return;
        }

        if (@event is InputEventMouseMotion motion && EnableHoverJuice && _hoveredVisual && !_pressed && Size.X > 1f)
        {
            UpdatePointerTilt(motion.Position.X);
            return;
        }

        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left } mb && !mb.IsEcho())
        {
            if (mb.Pressed)
            {
                _pressed = true;
                RefreshHoverJuice();
                AcceptEvent();
                return;
            }

            if (_pressed)
            {
                _pressed = false;
                RefreshHoverJuice();
                if (!new Rect2(Vector2.Zero, Size).HasPoint(mb.Position))
                {
                    // 按下后拖出条目再松手：视为取消本次点击。
                    return;
                }

                switch (ClickAction)
                {
                    case ECharacterClickAction.OpenDetails:
                        TryOpenDetails();
                        AcceptEvent();
                        break;
                    case ECharacterClickAction.Emit:
                        Clicked?.Invoke(this, _character);
                        AcceptEvent();
                        break;
                }
            }
        }
    }

    private void TryOpenDetails()
    {
        if (_character == null)
        {
            return;
        }

        var ui = UIManager.Instance;
        if (ui == null)
        {
            AppLog.Warning("BaseCharacterItem: UIManager.Instance 为空，无法打开角色详情。", "BaseCharacterItem");
            return;
        }

        _ = ui.OpenAsync(
            new UiId<CharacterDetailsDlgPayload>(GlobalUiIds.CharacterDetails),
            new CharacterDetailsDlgPayload
            {
                CharacterId = _character.Id,
            });
    }

    #endregion

    #region 整体绑定

    public void SetData(CharacterDto? character)
    {
        ResetHoverJuice();
        _character = character;

        if (character is null)
        {
            ClearVisuals();
            return;
        }

        if (_presenter != null)
        {
            _presenter.Visible = true;
            _presenter.Bind(character);
        }

        RefreshNameLabel();
        RefreshBadge();

        SetElement((int)character.Element);
    }

    /// <summary>
    /// 右上角角标文本（如"已在槽位 2"）：<c>null</c>/空白时隐藏角标，不再拼到名字后面。
    /// 列表项复用同一节点时会重新 <see cref="SetData"/>，因此角标需要独立设置。
    /// </summary>
    public void SetBadge(string? badge)
    {
        _badge = badge;
        RefreshBadge();
    }

    private void RefreshBadge()
    {
        if (_txtBadge != null)
        {
            _txtBadge.Text = _badge ?? "";
        }

        if (_slotBadge != null)
        {
            _slotBadge.Visible = _character is not null && !string.IsNullOrWhiteSpace(_badge);
        }
    }

    private void RefreshNameLabel()
    {
        if (_txtName == null)
        {
            return;
        }

        if (_character is null)
        {
            _txtName.Text = "";
            _txtName.Visible = false;
            return;
        }

        _txtName.Text = string.IsNullOrWhiteSpace(_character.DisplayNameId)
            ? ""
            : Localization.Tr(_character.DisplayNameId);
        _txtName.Visible = true;
    }

    #endregion

    #region 悬停摘要 Tip

    private void OnHoverTipEntered()
    {
        _hoveredVisual = true;
        RefreshHoverJuice();
        Hovered?.Invoke(this, _character);

        if (!EnableHoverTip || _character == null)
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
        RefreshHoverJuice();
        ResetPointerTilt(animate: true);
        Hovered?.Invoke(this, null);

        _hoverTipActive = false;
        CancelHoverTipDelay();
        KeywordTipService.Current?.HideTips(this);
    }

    private void RefreshHoverJuice()
    {
        if (!EnableHoverJuice || _character is null)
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
        var targetRad = norm * 0.032f;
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
        if (!_hoverTipActive || !EnableHoverTip || _character == null)
        {
            return;
        }

        var service = KeywordTipService.Current;
        if (service == null)
        {
            AppLog.Warning("BaseCharacterItem: KeywordTipService.Current 为空，无法显示角色摘要提示。", "BaseCharacterItem");
            return;
        }

        GameDefinitionStore store;
        try
        {
            store = AppRoot.Services.ContentModPipeline.Registry.Store;
        }
        catch (InvalidOperationException)
        {
            AppLog.Warning("BaseCharacterItem: AppRoot 未初始化，无法构建角色摘要。", "BaseCharacterItem");
            return;
        }

        var tip = CharacterSummaryBuilder.Build(
            _character,
            id => store.TryGetSkill(id, out var skill) ? skill : null,
            Localization.Tr,
            store);

        if (string.IsNullOrWhiteSpace(tip.Title) && string.IsNullOrWhiteSpace(tip.Body))
        {
            return;
        }

        service.ShowCustomTips(this, [(tip.Title, tip.Body)], PreferTipSide);
    }

    #endregion

    #region 内部刷新

    private void ClearVisuals()
    {
        if (_txtName != null)
        {
            _txtName.Text = "";
            _txtName.Visible = false;
        }

        if (_slotBadge != null)
        {
            _slotBadge.Visible = false;
        }

        if (_txtBadge != null)
        {
            _txtBadge.Text = "";
        }

        ApplyElementShader([ColorDefinitions.NoneElement]);
        if (_crAttr != null)
        {
            _crAttr.Visible = false;
        }

        if (_presenter != null)
        {
            _presenter.Visible = false;
        }
    }

    private void SetElement(int elementFlags)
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
                AppLog.Warning($"BaseCharacterItem: element flags truncated to 3 colors (flags={elementFlags}).", "BaseCharacterItem");
            }
        }

        ApplyElementShader(colors);
        _crAttr.Visible = true;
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