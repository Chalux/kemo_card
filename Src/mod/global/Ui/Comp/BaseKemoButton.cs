using Godot;
using KemoCard.Frame.Audio;
using KemoCard.Domain.Audio;
using KemoCard.Domain.Content.Keywords;
using KemoCard.Frame.Logging;
using KemoCard.Frame.UI;
using KemoCard.Mod.Global.Ui.Themes;
using KemoCard.Mod.Global.Ui.Tip;

namespace KemoCard.Mod.Global.Ui.Comp;

/// <summary>
/// 项目按钮基类：统一悬停轻浮、物理按压下沉、松手回弹微闪、单次悬停/点击斜向高光与词条提示。
/// 所有界面按钮必须挂载本脚本（原生 Button 一律禁止），主按钮可勾选 <see cref="Primary"/> 启用琥珀金变体。
/// </summary>
public partial class BaseKemoButton : Button
{
    [Export] public bool EnableHoverScale { get; set; } = true;
    [Export] public bool EnablePressScale { get; set; } = true;
    [Export] public bool EnableHoverBrighten { get; set; } = true;
    /// <summary>借鉴 100bcards.com 的立体按压/悬停微浮（纯视觉 OffsetTransform，不改布局与点击区）。默认关闭，避免动效让按钮相对中心发生纵向偏移。</summary>
    [Export] public bool EnableTactileOffset { get; set; } = false;
    /// <summary>悬停进入或点击时触发一次轻快斜向微光划过（非周期常驻扫光）。</summary>
    [Export] public bool EnableInteractionGlint { get; set; } = true;
    [Export] public float HoverScale { get; set; } = 1.05f;
    [Export] public float PressScale { get; set; } = 0.94f;
    [Export] public float HoverLiftPx { get; set; } = 2f;
    [Export] public float PressSinkPx { get; set; } = 2.5f;
    /// <summary>悬停进入时长：Back/Quint 缓动带轻弹起手感。</summary>
    [Export] public float HoverDuration { get; set; } = 0.17f;
    /// <summary>按压时长：脆快干脆的下沉反馈。</summary>
    [Export] public float PressDuration { get; set; } = 0.055f;
    /// <summary>离开时长：参考 100bcards --ease 丝滑减速归位。</summary>
    [Export] public float LeaveDuration { get; set; } = 0.22f;
    /// <summary>悬停提亮强度（modulate RGB 增量）。</summary>
    [Export] public float HoverBrightness { get; set; } = 0.09f;
    /// <summary>禁用态不透明度。</summary>
    [Export] public float DisabledAlpha { get; set; } = 0.55f;
    [Export] public float TipDelaySec { get; set; } = 0.15f;
    [Export] public TipSide PreferTipSide { get; set; } = TipSide.Right;
    /// <summary>主按钮（琥珀金强调样式）：挂载后应用全局主题的 Primary 变体。</summary>
    [Export] public bool Primary { get; set; }

    /// <summary>无参词条 id 列表（编辑器快捷配置）。</summary>
    [Export] public string[] KeywordIds { get; set; } = [];

    private Tween? _scaleTween;
    private Tween? _offsetTween;
    private Tween? _modulateTween;
    private Tween? _glintTween;
    private Tween? _tipDelayTween;
    private bool _hoveredOrFocused;
    private bool _pressedVisual;
    private bool _disabledVisual;
    private bool _disabledSyncScheduled;
    private float _glintProgress = -1f;
    private IReadOnlyList<KeywordTipRequest> _keywordTips = Array.Empty<KeywordTipRequest>();
    /// <summary>订阅登记簿：任何订阅都必须经此登记，离场统一解绑（见 ui-mod-binding 规格 §4.3）。</summary>
    private readonly BindingScope _binder = new();

    /// <summary>供子类复用统一订阅账本，禁止子类裸写 <c>+=</c>。</summary>
    protected BindingScope Binder => _binder;

    /// <summary>
    /// 订阅登记挂在 <c>_EnterTree</c>：Godot 的 <c>_Ready</c> 每个节点只调用一次，
    /// 界面进缓存走 <c>RemoveChild</c>，重开时 <c>AddChild</c> 不会再触发 <c>_Ready</c>，
    /// 挂在 <c>_Ready</c> 上会让悬停/词条在缓存重开后永久失效。
    /// </summary>
    public override void _EnterTree()
    {
        base._EnterTree();

        UiJuice.CenterPivot(this);
        _binder.OnMouseEnterExit(this, OnMouseEntered, OnMouseExited);
        _binder.Bind(() => FocusEntered += OnFocusEntered, () => FocusEntered -= OnFocusEntered);
        _binder.Bind(() => FocusExited += OnFocusExited, () => FocusExited -= OnFocusExited);
        _binder.Bind(() => ButtonDown += OnButtonDown, () => ButtonDown -= OnButtonDown);
        _binder.Bind(() => ButtonUp += OnButtonUp, () => ButtonUp -= OnButtonUp);
    }

    public override void _Ready()
    {
        base._Ready();
        UiJuice.CenterPivot(this);
        SyncKeywordTipsFromIds();
        if (Primary)
        {
            ThemeTypeVariation = KemoTheme.PrimaryVariation;
        }

        // 场景里初始即禁用的按钮（如故事选择的确认键）没有状态变化信号，只能在此初始化视觉。
        _disabledVisual = Disabled;
        if (Disabled)
        {
            Modulate = new Color(1f, 1f, 1f, DisabledAlpha);
        }

        // Disabled 变更会触发 Godot 重绘（NotificationDraw），无需每帧 _Process 轮询。
        SetProcess(false);
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what != NotificationDraw || Disabled == _disabledVisual || _disabledSyncScheduled)
            return;

        // 不在绘制通知内直接建 Tween / 改视觉属性，延迟到本帧空闲执行。
        _disabledVisual = Disabled;
        _disabledSyncScheduled = true;
        CallDeferred(MethodName.SyncDisabledVisual);
    }

    public override void _Draw()
    {
        base._Draw();
        if (_glintProgress is < 0f or > 1f || Disabled || Size.X <= 1f || Size.Y <= 1f)
            return;

        // 单次斜向高光划过（借鉴 100bcards 按钮质感，只在交互瞬间触发一次）。
        var bandWidth = MathF.Max(14f, Size.X * 0.22f);
        var slant = Size.Y * 0.35f;
        var centerX = Mathf.Lerp(-bandWidth - slant, Size.X + bandWidth + slant, _glintProgress);
        var alpha = MathF.Sin(_glintProgress * MathF.PI) * 0.22f;
        var p0 = new Vector2(Math.Clamp(centerX - bandWidth * 0.5f + slant, 0f, Size.X), 0f);
        var p1 = new Vector2(Math.Clamp(centerX + bandWidth * 0.5f + slant, 0f, Size.X), 0f);
        var p2 = new Vector2(Math.Clamp(centerX + bandWidth * 0.5f - slant, 0f, Size.X), Size.Y);
        var p3 = new Vector2(Math.Clamp(centerX - bandWidth * 0.5f - slant, 0f, Size.X), Size.Y);
        if (p1.X - p0.X > 0.5f || p2.X - p3.X > 0.5f)
            DrawColoredPolygon([p0, p1, p2, p3], new Color(1f, 1f, 1f, alpha));
    }

    private void SyncDisabledVisual()
    {
        _disabledSyncScheduled = false;
        if (!GodotObject.IsInstanceValid(this))
            return;

        _disabledVisual = Disabled;
        if (Disabled)
        {
            KillVisualTweens();
            Scale = Vector2.One;
            OffsetTransformScale = Vector2.One;
            OffsetTransformPosition = Vector2.Zero;
            SelfModulate = Colors.White;
            _glintProgress = -1f;
            Modulate = new Color(1f, 1f, 1f, DisabledAlpha);
        }
        else
        {
            Modulate = Colors.White;
            RefreshVisuals(playReleasePop: false);
        }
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
        KillVisualTweens();
        _hoveredOrFocused = false;
        _pressedVisual = false;
        _glintProgress = -1f;
        Scale = Vector2.One;
        OffsetTransformScale = Vector2.One;
        OffsetTransformPosition = Vector2.Zero;
        SelfModulate = Colors.White;
        Modulate = Disabled ? new Color(1f, 1f, 1f, DisabledAlpha) : Colors.White;
        CancelTipDelay();
        KeywordTipService.Current?.HideTips(this);
    }

    /// <summary>以完整请求列表设置词条（含命名参数）。</summary>
    public void SetKeywordTips(IReadOnlyList<KeywordTipRequest>? tips)
    {
        _keywordTips = tips ?? Array.Empty<KeywordTipRequest>();
    }

    #region 交互

    private void OnMouseEntered() => EnterHighlight();

    private void OnMouseExited()
    {
        if (HasFocus())
        {
            return;
        }

        LeaveHighlight();
    }

    private void OnFocusEntered() => EnterHighlight();

    private void OnFocusExited()
    {
        if (IsHovered())
        {
            return;
        }

        LeaveHighlight();
    }

    private void OnButtonDown()
    {
        _pressedVisual = true;
        if (!Disabled)
            Sound.PlayCue(SoundCues.UiClick);
        RefreshVisuals(playReleasePop: false);
    }

    private void OnButtonUp()
    {
        var wasPressed = _pressedVisual;
        _pressedVisual = false;
        RefreshVisuals(playReleasePop: wasPressed && _hoveredOrFocused);
        if (wasPressed && !Disabled)
            PlayInteractionGlint(duration: 0.28f);
    }

    private void EnterHighlight()
    {
        var wasHighlighted = _hoveredOrFocused;
        _hoveredOrFocused = true;
        RefreshVisuals(playReleasePop: false);
        if (!wasHighlighted && !Disabled)
        {
            Sound.PlayCue(SoundCues.UiHover);
            PlayInteractionGlint(duration: 0.34f);
        }
        ScheduleShowTips();
    }

    private void LeaveHighlight()
    {
        _hoveredOrFocused = false;
        _pressedVisual = false;
        RefreshVisuals(playReleasePop: false);
        CancelTipDelay();
        KeywordTipService.Current?.HideTips(this);
    }

    #endregion

    #region 动画

    private void RefreshVisuals(bool playReleasePop)
    {
        if (Disabled || !IsInsideTree())
        {
            return;
        }

        UiJuice.CenterPivot(this);
        float targetScale;
        float targetOffsetY;
        float duration;
        Tween.TransitionType trans;
        Tween.EaseType ease;

        if (_pressedVisual && EnablePressScale)
        {
            targetScale = PressScale;
            targetOffsetY = EnableTactileOffset ? PressSinkPx : 0f;
            duration = PressDuration;
            trans = Tween.TransitionType.Quad;
            ease = Tween.EaseType.In;
        }
        else if (_hoveredOrFocused)
        {
            targetScale = EnableHoverScale ? HoverScale : 1f;
            targetOffsetY = EnableTactileOffset ? -HoverLiftPx : 0f;
            duration = HoverDuration;
            trans = Tween.TransitionType.Back;
            ease = Tween.EaseType.Out;
        }
        else
        {
            targetScale = 1f;
            targetOffsetY = 0f;
            duration = LeaveDuration;
            trans = Tween.TransitionType.Quint;
            ease = Tween.EaseType.Out;
        }

        if (playReleasePop && EnableHoverScale)
        {
            AnimateReleasePop(targetScale, duration);
        }
        else
        {
            AnimateScale(targetScale, duration, trans, ease);
        }

        if (EnableTactileOffset)
        {
            AnimateOffset(new Vector2(0f, targetOffsetY), duration);
        }
        else if (OffsetTransformPosition != Vector2.Zero)
        {
            _offsetTween?.Kill();
            OffsetTransformPosition = Vector2.Zero;
        }

        var bright = _pressedVisual
            ? 0.94f
            : _hoveredOrFocused && EnableHoverBrighten
                ? 1f + HoverBrightness
                : 1f;
        if (playReleasePop && EnableHoverBrighten)
        {
            AnimateModulateFlash(1f + HoverBrightness * 2.1f, bright, duration);
        }
        else
        {
            AnimateModulate(new Color(bright, bright, bright), duration);
        }
    }

    private void AnimateScale(float target, float duration, Tween.TransitionType trans, Tween.EaseType ease)
    {
        UiJuice.EnsureVisualOffset(this);
        _scaleTween?.Kill();
        if (duration <= 0f)
        {
            OffsetTransformScale = new Vector2(target, target);
            return;
        }

        _scaleTween = CreateTween();
        _scaleTween.TweenProperty(this, PropertyName.OffsetTransformScale.ToString(), new Vector2(target, target), duration)
            .SetTrans(trans)
            .SetEase(ease);
    }

    private void AnimateReleasePop(float settleScale, float duration)
    {
        UiJuice.EnsureVisualOffset(this);
        _scaleTween?.Kill();
        var overshoot = settleScale * 1.045f;
        _scaleTween = CreateTween();
        _scaleTween.TweenProperty(this, PropertyName.OffsetTransformScale.ToString(), new Vector2(overshoot, overshoot), duration * 0.45f)
            .SetTrans(Tween.TransitionType.Back)
            .SetEase(Tween.EaseType.Out);
        _scaleTween.TweenProperty(this, PropertyName.OffsetTransformScale.ToString(), new Vector2(settleScale, settleScale), duration * 0.55f)
            .SetTrans(Tween.TransitionType.Quint)
            .SetEase(Tween.EaseType.Out);
    }

    private void AnimateOffset(Vector2 target, float duration)
    {
        UiJuice.EnsureVisualOffset(this);
        _offsetTween?.Kill();
        if (duration <= 0f)
        {
            OffsetTransformPosition = target;
            return;
        }

        _offsetTween = CreateTween();
        _offsetTween.TweenProperty(this, PropertyName.OffsetTransformPosition.ToString(), target, duration)
            .SetTrans(Tween.TransitionType.Quint)
            .SetEase(Tween.EaseType.Out);
    }

    private void AnimateModulate(Color target, float duration)
    {
        _modulateTween?.Kill();
        if (duration <= 0f)
        {
            Modulate = target;
            return;
        }

        _modulateTween = CreateTween();
        _modulateTween.TweenProperty(this, CanvasItem.PropertyName.Modulate.ToString(), target, duration)
            .SetTrans(Tween.TransitionType.Cubic)
            .SetEase(Tween.EaseType.Out);
    }

    private void AnimateModulateFlash(float peakBright, float settleBright, float duration)
    {
        _modulateTween?.Kill();
        _modulateTween = CreateTween();
        _modulateTween.TweenProperty(this, CanvasItem.PropertyName.Modulate.ToString(), new Color(peakBright, peakBright, peakBright), duration * 0.35f)
            .SetTrans(Tween.TransitionType.Quad)
            .SetEase(Tween.EaseType.Out);
        _modulateTween.TweenProperty(this, CanvasItem.PropertyName.Modulate.ToString(), new Color(settleBright, settleBright, settleBright), duration * 0.65f)
            .SetTrans(Tween.TransitionType.Cubic)
            .SetEase(Tween.EaseType.Out);
    }

    private void PlayInteractionGlint(float duration)
    {
        if (!EnableInteractionGlint || !IsInsideTree())
            return;

        _glintTween?.Kill();
        _glintProgress = 0f;
        QueueRedraw();
        _glintTween = CreateTween();
        _glintTween.TweenMethod(Callable.From<float>(v =>
        {
            _glintProgress = v;
            QueueRedraw();
        }), 0f, 1f, duration).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        _glintTween.TweenCallback(Callable.From(() =>
        {
            _glintProgress = -1f;
            QueueRedraw();
        }));
    }

    private void KillVisualTweens()
    {
        _scaleTween?.Kill();
        _scaleTween = null;
        _offsetTween?.Kill();
        _offsetTween = null;
        _modulateTween?.Kill();
        _modulateTween = null;
        _glintTween?.Kill();
        _glintTween = null;
    }

    #endregion

    #region 提示

    private void SyncKeywordTipsFromIds()
    {
        if (_keywordTips.Count > 0 || KeywordIds == null || KeywordIds.Length == 0)
        {
            return;
        }

        var list = new List<KeywordTipRequest>(KeywordIds.Length);
        foreach (var id in KeywordIds)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            list.Add(new KeywordTipRequest(id));
        }

        _keywordTips = list;
    }

    private void ScheduleShowTips()
    {
        CancelTipDelay();
        SyncKeywordTipsFromIds();
        if (_keywordTips.Count == 0)
        {
            return;
        }

        if (TipDelaySec <= 0f)
        {
            ShowTipsNow();
            return;
        }

        _tipDelayTween = CreateTween();
        _tipDelayTween.TweenInterval(TipDelaySec);
        _tipDelayTween.TweenCallback(Callable.From(ShowTipsNow));
    }

    private void CancelTipDelay()
    {
        _tipDelayTween?.Kill();
        _tipDelayTween = null;
    }

    private void ShowTipsNow()
    {
        if (!_hoveredOrFocused || _keywordTips.Count == 0)
        {
            return;
        }

        var service = KeywordTipService.Current;
        if (service == null)
        {
            AppLog.Warning("BaseKemoButton: KeywordTipService.Current 为空，无法显示词条提示。", "BaseKemoButton");
            return;
        }

        service.ShowTips(this, _keywordTips, PreferTipSide);
    }

    #endregion
}