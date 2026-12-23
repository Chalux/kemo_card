using System.Globalization;
using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Global.Ui.Themes;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 出牌阶段的弹珠盘面面板：标题 + 本轮统计 + 常驻盘面 + 待发队列（顺序与属性）。
/// 缩略实例与大盘预览实例共用同一场景：<see cref="Compact"/> 控制盘面高度与队列行数，
/// <see cref="TitleKey"/> 控制标题；右上按钮通过 <see cref="ToggleRequested"/> 交给战斗界面切换。
/// </summary>
public partial class MarblePanelCmp : BaseCmp
{
    [Export] private MarbleBoardCmp? _board;
    [Export] private Label? _lblTitle;
    [Export] private Label? _lblStats;
    [Export] private Label? _lblQueue;
    [Export] private ScrollContainer? _queueScroll;
    [Export] private Button? _btnToggle;
    [Export] private Button? _btnCollapse;
    [Export] private Panel? _face;
    [Export] private MarginContainer? _margin;
    [Export] private AudioStreamPlayer? _sfx;
    [Export] private MarbleCCountListCmp? _ccountList;

    /// <summary>缩略模式：盘面较矮、队列最多两行；大盘预览取 false。</summary>
    [Export] public bool Compact { get; set; } = true;

    /// <summary>是否显示盘面右上角外侧的 C-Count 列表（只有弹珠阶段主盘面需要）。</summary>
    [Export] public bool ShowCCountList { get; set; }

    /// <summary>标题翻译键；大盘预览实例在场景里覆盖。</summary>
    [Export] public string TitleKey { get; set; } = "UI_MARBLE_PANEL_TITLE";

    /// <summary>右上按钮回调：缩略面板用于打开预览，预览面板用于关闭。</summary>
    public Action? ToggleRequested { get; set; }

    public MarbleBoardCmp? Board => _board;

    public AudioStreamPlayer? SfxPlayer => _sfx;

    /// <summary>右上角 Count（统计行）的全局中心点，供结算飞入动画取起点。</summary>
    public Vector2 StatsGlobalCenter =>
        _lblStats is { Size.X: > 1f, Size.Y: > 1f }
            ? _lblStats.GetGlobalTransform() * (_lblStats.Size * 0.5f)
            : GetGlobalTransform() * new Vector2(Size.X * 0.5f, MathF.Min(Size.Y * 0.25f, 36f));

    /// <summary>结算前摇期间在右上角面板暂留本轮最终 Count / HealCount，等待 1 秒后由此起飞。</summary>
    public void ShowSettlementCount(int count, int healCount = 0, bool isHeal = false)
    {
        if (_lblStats is null)
            return;

        var maxLive = _boundRuntime is not null
            ? Math.Min(_boundRuntime.Config.MaxActiveBalls, MarblePhysicsConfig.MaxActiveBallsLimit)
            : MarblePhysicsConfig.MaxActiveBallsLimit;
        _lblStats.Text = string.Format(
            CultureInfo.InvariantCulture,
            Localization.Tr("UI_MARBLE_STATS"),
            Localization.FormatNumber(Math.Max(0, count)),
            Localization.FormatNumber(Math.Max(0, healCount)),
            0,
            0,
            maxLive);
        if (IsVisibleInTree())
        {
            _statsPopTween?.Kill();
            _statsPopTween = MarbleUiMotion.PlayScorePop(
                _lblStats,
                isHeal ? new Color("ff6ec7") : new Color("ffd166"),
                peakScale: 1.14f);
        }
    }

    private readonly MarbleAudioSynth _audio = new();
    private readonly List<EnergyComet> _energyComets = [];
    private MarbleQueueStripCmp? _queueStrip;
    private Control? _panelVfx;
    private Texture2D? _softGlowTex;
    private MarbleRuntime? _boundRuntime;
    private double _lastCount = -1d;
    private double _lastHealCount = -1d;
    private int _lastQueueCount = -1;
    private bool _interactive;
    private bool _inputLocked;
    private bool _hovered;
    private bool _renderEnabled = true;
    private Tween? _statsPopTween;
    private Tween? _queueNudgeTween;
    private Tween? _hoverLiftTween;
    private float? _expandedAnchorBottom;
    private float? _expandedOffsetBottom;

    /// <summary>当前是否收起了盘面（仅主盘面使用）。</summary>
    public bool IsCollapsed { get; private set; }

    /// <summary>弹珠阶段主盘面打开交互（左键发射 / 右键取消）；预览与缩略面板恒为只读。</summary>
    public void SetInteractive(bool interactive)
    {
        _interactive = interactive;
        ApplyInputState();
    }

    /// <summary>表现播放期间禁掉盘面输入（不改变盘面的尺寸与只读属性）。</summary>
    public void SetInputLocked(bool locked)
    {
        _inputLocked = locked;
        ApplyInputState();
    }

    /// <summary>主盘面不需要「放大 / 关闭」按钮（本身已是大盘）；预览实例保持可见。</summary>
    public void SetToggleVisible(bool visible)
    {
        if (_btnToggle != null)
            _btnToggle.Visible = visible;
    }

    /// <summary>主盘面显示「收起盘面 / 展开盘面」按钮；缩略与预览实例不显示。</summary>
    public void SetCollapseVisible(bool visible)
    {
        if (_btnCollapse != null)
            _btnCollapse.Visible = visible;
    }

    /// <summary>切换盘面收起 / 展开：收起时只保留标题栏，盘面、统计与队列隐藏。</summary>
    public void ToggleCollapsed() => SetCollapsed(!IsCollapsed);

    public void SetCollapsed(bool collapsed)
    {
        if (collapsed == IsCollapsed)
            return;

        IsCollapsed = collapsed;
        if (collapsed)
        {
            _expandedAnchorBottom = AnchorBottom;
            _expandedOffsetBottom = OffsetBottom;
            if (_board != null) _board.Visible = false;
            if (_lblStats != null) _lblStats.Visible = false;
            if (_queueScroll != null) _queueScroll.Visible = false;
            // 面板锚点跨 0.095..0.97，只改 offset 不会真正收缩；收起时把底边锚点贴到顶边。
            AnchorBottom = AnchorTop;
            OffsetBottom = OffsetTop + 44f;
        }
        else
        {
            if (_board != null) _board.Visible = true;
            if (_lblStats != null) _lblStats.Visible = true;
            if (_queueScroll != null) _queueScroll.Visible = true;
            if (_expandedAnchorBottom is { } anchorBottom)
                AnchorBottom = anchorBottom;
            if (_expandedOffsetBottom is { } bottom)
                OffsetBottom = bottom;
        }

        if (_btnCollapse != null)
            _btnCollapse.Text = Localization.Tr(IsCollapsed ? "UI_MARBLE_EXPAND" : "UI_MARBLE_COLLAPSE");

        ApplyCCountListVisibility();
    }

    /// <summary>刷新右上角 C-Count 列表；未开启该列表的面板直接忽略。</summary>
    public void SetCCountEntries(IReadOnlyList<MarbleCCountEntry> entries)
    {
        if (!ShowCCountList || _ccountList is null)
            return;

        _ccountList.SetEntries(entries);
    }

    private void ApplyCCountListVisibility()
    {
        if (_ccountList != null)
            _ccountList.Visible = ShowCCountList && !IsCollapsed;
    }

    private void ApplyInputState()
    {
        if (_board != null)
            _board.Interactive = _interactive && !_inputLocked;
        if (_btnCollapse != null)
            _btnCollapse.Disabled = _inputLocked;
    }

    internal void FocusToggle()
    {
        if (_btnToggle?.IsVisibleInTree() == true)
            _btnToggle.GrabFocus();
    }

    /// <summary>高度跟随内容（同 <see cref="OrbQueueCmp"/>：普通 Control 不聚合子节点最小尺寸）。</summary>
    public override Vector2 _GetMinimumSize() => _margin?.GetCombinedMinimumSize() ?? base._GetMinimumSize();

    protected override void InitEvent()
    {
        if (_btnToggle != null)
            OnClicks(_btnToggle, () => ToggleRequested?.Invoke());
        if (_btnCollapse != null)
            OnClicks(_btnCollapse, ToggleCollapsed);
    }

    protected override void OnExitTree()
    {
        if (_board is not null)
            _board.Fx.EnergyOrbTriggered = null;
        _energyComets.Clear();
        KillUiTweens();
    }

    protected override void OnReady()
    {
        InitializeGraphicQueue();
        InitializeEnergyVfxOverlay();
        ApplyCompact();
        ApplyCCountListVisibility();
        if (_lblTitle != null && !string.IsNullOrWhiteSpace(TitleKey))
            _lblTitle.Text = Localization.Tr(TitleKey);
    }

    private void InitializeGraphicQueue()
    {
        if (_queueStrip is not null || _queueScroll is null)
            return;

        // 保留 _lblQueue 节点与 Text/MaxLinesVisible 同步以兼容既有 UI 集成测试，
        // 视觉显示由同级图形化弹珠条接管。
        if (_lblQueue is not null)
            _lblQueue.Visible = false;

        _queueStrip = new MarbleQueueStripCmp
        {
            Name = "QueueStrip",
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _queueScroll.AddChild(_queueStrip);
    }

    private void InitializeEnergyVfxOverlay()
    {
        if (_panelVfx is not null)
            return;

        const string glowPath = "res://Resource/Asset/Theme/light_radial_soft.tres";
        _softGlowTex = ResourceLoader.Exists(glowPath) ? GD.Load<Texture2D>(glowPath) : null;

        _panelVfx = new Control
        {
            Name = "EnergyCometOverlay",
            MouseFilter = MouseFilterEnum.Ignore,
            ZIndex = 10,
            Material = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add },
        };
        _panelVfx.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _panelVfx.Draw += DrawEnergyComets;
        AddChild(_panelVfx);

        if (_board is not null)
            _board.Fx.EnergyOrbTriggered = OnEnergyOrbTriggered;
    }

    private void OnEnergyOrbTriggered(MarbleBoardFx.MarbleEnergyOrbTrigger trigger)
    {
        if (Compact || !_renderEnabled || !IsVisibleInTree() || _board is null || _panelVfx is null)
            return;

        if (_energyComets.Count >= 16)
            _energyComets.RemoveAt(0);

        var startGlobal = _board.GetGlobalTransform() * _board.MapLogicToLocal(trigger.Origin);
        Vector2 targetGlobal;
        if (trigger.ToCCount && _ccountList is { Visible: true } && _ccountList.Size.X > 1f)
            targetGlobal = _ccountList.GetGlobalTransform() * new Vector2(_ccountList.Size.X * 0.5f, 40f);
        else
            targetGlobal = StatsGlobalCenter;

        var inv = _panelVfx.GetGlobalTransform().AffineInverse();
        var start = inv * startGlobal;
        var end = inv * targetGlobal;
        var mid = (start + end) * 0.5f;
        var control = mid + new Vector2(trigger.ToCCount ? 42f : -36f, -38f);

        _energyComets.Add(new EnergyComet
        {
            Start = start,
            Control = control,
            End = end,
            Color = MarbleBoardCmp.ResolveMarbleColor(trigger.Color),
            Age = 0f,
            Duration = 0.36f,
        });
        _panelVfx.QueueRedraw();
    }

    private void DrawEnergyComets()
    {
        if (_panelVfx is null || _energyComets.Count == 0)
            return;

        for (var i = 0; i < _energyComets.Count; i++)
        {
            var comet = _energyComets[i];
            var t = Math.Clamp(comet.Age / comet.Duration, 0f, 1f);
            var fade = 1f - t * t;

            // 渐变尾迹
            const int tailSteps = 6;
            for (var s = 0; s < tailSteps; s++)
            {
                var st = MathF.Max(0f, t - s * 0.045f);
                var pt = EvalBezier(comet.Start, comet.Control, comet.End, EaseOutCubic(st));
                var ratio = 1f - s / (float)tailSteps;
                var r = (2.2f + ratio * 4.4f) * (0.7f + 0.3f * fade);
                var col = new Color(comet.Color.R * 1.4f, comet.Color.G * 1.4f, comet.Color.B * 1.4f, fade * ratio * 0.72f);
                _panelVfx.DrawCircle(pt, r, col, true);
            }

            var head = EvalBezier(comet.Start, comet.Control, comet.End, EaseOutCubic(t));
            if (_softGlowTex is not null)
            {
                var rect = new Rect2(head - new Vector2(18f, 18f), new Vector2(36f, 36f));
                _panelVfx.DrawTextureRect(_softGlowTex, rect, false,
                    new Color(comet.Color.R * 1.6f, comet.Color.G * 1.6f, comet.Color.B * 1.6f, fade * 0.85f));
            }
            _panelVfx.DrawCircle(head, 4.2f, new Color(1.7f, 1.7f, 1.8f, fade), true);

            // 抵达终点瞬间的轻量耀斑
            if (t >= 0.85f)
            {
                var bt = (t - 0.85f) / 0.15f;
                var ringR = 6f + bt * 18f;
                _panelVfx.DrawArc(comet.End, ringR, 0f, Mathf.Tau, 20,
                    new Color(comet.Color.R * 1.5f, comet.Color.G * 1.5f, comet.Color.B * 1.5f, 1f - bt), 2.2f * (1f - bt), true);
            }
        }
    }

    private static Vector2 EvalBezier(Vector2 a, Vector2 b, Vector2 c, float t)
    {
        var inv = 1f - t;
        return inv * inv * a + 2f * inv * t * b + t * t * c;
    }

    private static float EaseOutCubic(float t)
    {
        var inv = 1f - t;
        return 1f - inv * inv * inv;
    }

    private struct EnergyComet
    {
        public Vector2 Start;
        public Vector2 Control;
        public Vector2 End;
        public Color Color;
        public float Age;
        public float Duration;
    }

    public void SetCompact(bool compact)
    {
        Compact = compact;
        ApplyCompact();
    }

    /// <summary>清空盘面与面板上的瞬态动效状态（进入新弹珠阶段或关闭战斗界面时调用）。</summary>
    public void ResetFx()
    {
        _board?.ResetFx();
        _energyComets.Clear();
        _panelVfx?.QueueRedraw();
        _lastCount = -1d;
        _lastHealCount = -1d;
        _lastQueueCount = -1;
        KillUiTweens();
        MarbleUiMotion.ResetVisual(_lblStats);
        MarbleUiMotion.ResetVisual(_queueScroll);
    }

    /// <summary>
    /// 缩略盘被主盘覆盖时关闭自身与盘面的逐帧表现（保持节点可见以维持 FitScale 占位）。
    /// </summary>
    public void SetRenderingEnabled(bool enabled)
    {
        _renderEnabled = enabled;
        if (_board != null)
            _board.RenderEnabled = enabled;
        if (!enabled)
        {
            _hovered = false;
            _energyComets.Clear();
            _panelVfx?.QueueRedraw();
            KillUiTweens();
            // 中断悬停位移后必须归位，否则重新启用时会保留半程偏移。
            OffsetTransformPosition = Vector2.Zero;
            OffsetTransformScale = Vector2.One;
            MarbleUiMotion.ResetVisual(_lblStats);
            MarbleUiMotion.ResetVisual(_queueScroll);
        }
    }

    /// <summary>玩家发射一颗弹珠后的瞬时视听反馈。</summary>
    public void OnMarbleLaunched(float angleRadians)
    {
        _board?.TriggerLaunchFx(angleRadians);
        _audio.PlayLaunch(_sfx);
    }

    /// <summary>消费物理步产出的弹珠表现事件，同步盘面特效与五声音阶音效。</summary>
    public void OnMarbleStepEvents(IReadOnlyList<MarbleEvent> events)
    {
        if (events.Count == 0)
            return;

        _board?.ConsumeStepEvents(events);
        var combo = _board?.Fx.ComboCount ?? 1;
        for (var i = 0; i < events.Count; i++)
        {
            switch (events[i])
            {
                case MarblePegHitEvent hit:
                    _audio.PlayPegHit(_sfx, combo, hit.Gained);
                    break;
                case MarblePegScoredEvent scored when scored.TriggerKind != MarblePegScoreTriggerKind.Hit:
                    _audio.PlayPegHit(_sfx, combo, scored.Gained);
                    break;
                case MarbleWallHitEvent wall:
                    _audio.PlayWallHit(_sfx, wall.ImpactSpeed);
                    break;
                case MarblePegMergedEvent:
                    _audio.PlayPegMerge(_sfx);
                    break;
                case MarbleBallLeftEvent:
                    _audio.PlayBallExit(_sfx);
                    break;
                case MarbleBallStuckEvent:
                    _audio.PlayBallStuck(_sfx);
                    break;
                case MarbleBombExplodedEvent:
                    _audio.PlayBomb(_sfx);
                    break;
                case MarbleLaserFiredEvent:
                    _audio.PlayLaser(_sfx);
                    break;
                case MarbleChainTriggeredEvent:
                    _audio.PlayChain(_sfx);
                    break;
                case MarbleChargePegTriggeredEvent:
                    _audio.PlayCharge(_sfx);
                    break;
                case MarbleCpGainedEvent:
                    _audio.PlayCCount(_sfx);
                    break;
            }
        }
    }

    /// <summary>
    /// 按模拟器状态刷新盘面 / 统计 / 队列。传 null 时清空数据（无战斗时占位）。
    /// 队列文案按 FIFO 顺序逐行展示点数与半径；缩略模式最多两行，完整列表在大盘预览查看。
    /// </summary>
    public void Bind(MarbleRuntime? runtime)
    {
        var sameRuntime = ReferenceEquals(_boundRuntime, runtime);
        _boundRuntime = runtime;
        _board?.Bind(runtime);
        if (runtime is null)
        {
            _lastCount = -1d;
            _lastHealCount = -1d;
            _lastQueueCount = -1;
            if (_lblStats != null)
                _lblStats.Text = "";
            if (_lblQueue != null)
                _lblQueue.Text = "";
            _queueStrip?.Bind(null, Compact);
            return;
        }

        if (_lblStats != null)
        {
            _lblStats.Text = string.Format(
                CultureInfo.InvariantCulture,
                Localization.Tr("UI_MARBLE_STATS"),
                Localization.FormatNumber(runtime.Count),
                Localization.FormatNumber(runtime.HealCount),
                runtime.Queue.Count,
                runtime.ActiveBalls.Count,
                Math.Min(runtime.Config.MaxActiveBalls, MarblePhysicsConfig.MaxActiveBallsLimit));

            if (sameRuntime && IsVisibleInTree())
            {
                var atkDelta = _lastCount >= 0d ? runtime.Count - _lastCount : 0d;
                var healDelta = _lastHealCount >= 0d ? runtime.HealCount - _lastHealCount : 0d;
                if (atkDelta > 0d || healDelta > 0d)
                {
                    var flashCol = healDelta > 0d && healDelta >= atkDelta
                        ? new Color("ff6ec7")
                        : atkDelta >= 6d ? new Color("ffd166") : KemoPalette.Accent;
                    var peak = Math.Max(atkDelta, healDelta) >= 6d ? 1.15f : 1.09f;
                    _statsPopTween?.Kill();
                    _statsPopTween = MarbleUiMotion.PlayScorePop(_lblStats, flashCol, peakScale: peak);
                }
            }
        }

        if (_lblQueue != null)
        {
            _lblQueue.Text = MarbleQueueText.Format(runtime.Queue, Localization.Tr);
            if (sameRuntime && _lastQueueCount >= 0 && runtime.Queue.Count != _lastQueueCount &&
                _queueScroll is not null && IsVisibleInTree())
            {
                var deltaY = runtime.Queue.Count > _lastQueueCount ? 5f : -5f;
                _queueNudgeTween?.Kill();
                _queueNudgeTween = MarbleUiMotion.PlayQueueNudge(_queueScroll, deltaY);
            }
        }
        _queueStrip?.Bind(runtime.Queue, Compact);

        _lastCount = runtime.Count;
        _lastHealCount = runtime.HealCount;
        _lastQueueCount = runtime.Queue.Count;
    }

    public override void _Process(double delta)
    {
        if (!_renderEnabled || !IsVisibleInTree())
            return;

        if (_energyComets.Count > 0)
        {
            var dt = (float)Math.Clamp(delta, 0d, 0.05d);
            for (var i = _energyComets.Count - 1; i >= 0; i--)
            {
                var comet = _energyComets[i];
                comet.Age += dt;
                if (comet.Age >= comet.Duration)
                    _energyComets.RemoveAt(i);
                else
                    _energyComets[i] = comet;
            }
            _panelVfx?.QueueRedraw();
        }

        if (!Compact)
            return;

        var local = GetLocalMousePosition();
        var isHoveredNow = Size.X > 1f && Size.Y > 1f && new Rect2(Vector2.Zero, Size).HasPoint(local);
        if (isHoveredNow == _hovered)
            return;

        _hovered = isHoveredNow;
        _hoverLiftTween?.Kill();
        _hoverLiftTween = MarbleUiMotion.PlayHoverLift(this, hovered: _hovered);
    }

    private void KillUiTweens()
    {
        _statsPopTween?.Kill();
        _statsPopTween = null;
        _queueNudgeTween?.Kill();
        _queueNudgeTween = null;
        _hoverLiftTween?.Kill();
        _hoverLiftTween = null;
    }

    private void ApplyCompact()
    {
        if (_face != null)
            _face.MouseFilter = Compact ? MouseFilterEnum.Ignore : MouseFilterEnum.Stop;
        if (_board != null)
        {
            _board.Compact = Compact;
            _board.CustomMinimumSize = new Vector2(0f, Compact ? 176f : 320f);
            _board.MouseFilter = Compact ? MouseFilterEnum.Ignore : MouseFilterEnum.Stop;
        }
        if (_lblQueue != null)
            _lblQueue.MaxLinesVisible = Compact ? 2 : -1;
        _queueStrip?.Bind(_boundRuntime?.Queue, Compact);
        if (_queueScroll != null)
        {
            _queueScroll.CustomMinimumSize = new Vector2(0, Compact ? 36 : 76);
            _queueScroll.VerticalScrollMode = Compact ? ScrollContainer.ScrollMode.Disabled : ScrollContainer.ScrollMode.Auto;
        }

        if (_btnToggle != null)
            _btnToggle.Text = Localization.Tr(Compact ? "UI_MARBLE_PREVIEW_OPEN" : "UI_MARBLE_PREVIEW_CLOSE");
    }
}