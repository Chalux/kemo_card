using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Global;
using KemoCard.Mod.Global.Ui;
using KemoCard.Mod.Global.Ui.Themes;
using KemoCard.Mod.Global.Ui.Toast;
using KemoCard.Mod.Run.Tutorial;
using KemoCard.Mod.Run.Ui.CombatUi.Presentation;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 战斗界面（Run 规格 §14）：顶部队伍总血、道具与暂停，左侧非操控角色，
/// 中间友方与敌方舞台，右侧充能球与弹珠预览，底部当前角色、牌堆、手牌与出牌操作。
/// 所有玩法指令只走 <see cref="CombatSimulation.TryApply"/>；表现事件经 <see cref="CombatPresentationDirector"/>
/// 播放，播完 <see cref="SyncFromState"/> 对账（战斗规格 §16）。
/// </summary>
public partial class CombatWin : BaseWin, ICombatStageView
{
    [Export] private Items.RunItemBannerCmp? _itemSlots;
    [Export] private HpBarCmp? _sharedHp;
    [Export] private Container? _bench;
    [Export] private PackedScene? _memberScene;
    [Export] private Container? _allyStage;
    [Export] private PackedScene? _allyScene;
    [Export] private Container? _enemyStage;
    [Export] private PackedScene? _enemyScene;
    [Export] private Button? _btnPause;
    [Export] private Button? _btnLog;
    [Export] private Button? _btnCombatDebug;
    [Export] private OrbQueueCmp? _orbs;
    [Export] private CrescendoMeterCmp? _crescendoMeter;
    [Export] private ActorInfoCmp? _actor;
    [Export] private CardPileCmp? _deck;
    [Export] private Container? _hand;
    [Export] private Control? _handSpacer;
    [Export] private PackedScene? _handSlotScene;
    [Export] private Control? _arena;
    [Export] private KemoCard.Mod.Global.Ui.Comp.UiAtmosphereRig? _atmosphere;
    [Export] private Control? _battlefield;
    [Export] private Control? _dropSurface;
    [Export] private CardPileCmp? _grave;
    [Export] private Button? _btnPlayConfirm;
    [Export] private Button? _btnConfirm;
    [Export] private Label? _lblHint;
    [Export] private Control? _fxLayer;
    [Export] private PackedScene? _damageNumberScene;
    [Export] private PackedScene? _waterBubbleScene;
    [Export] private PackedScene? _marbleSettlementFxScene;
    [Export] private PackedScene? _orbFlightFxScene;
    [Export] private ColorRect? _phaseBannerRibbon;
    [Export] private Label? _phaseBanner;
    [Export] private CombatAnimator? _animator;
    [Export] private MarblePanelCmp? _marble;
    [Export] private MarblePanelCmp? _marbleMain;
    [Export] private Control? _combatLayout;
    [Export] private Control? _marblePreview;
    [Export] private MarblePanelCmp? _marblePreviewPanel;
    [Export] private Control? _backgroundRoot;
    [Export] private TextureRect? _stageBackground;
    [Export] private TextureRect? _domainBackdropA;
    [Export] private TextureRect? _domainBackdropB;
    [Export] private Control? _backVfxLayer;
    [Export] private Control? _frontVfxLayer;
    [Export] private RunBackdropSet? _backdrops;
    [Export] private CombatTutorialOverlayCmp? _tutorialOverlay;

    private readonly CombatPresentationDirector _director = new();
    private readonly DomainBackdropController _domainBackdrop = new();
    private readonly CombatVfxPlayer _vfxPlayer = new();
    private readonly UiNodePool<PartyMemberCmp> _memberPool = new();
    private readonly UiNodePool<AllyUnitCmp> _allyPool = new();
    private readonly UiNodePool<HandSlotCmp> _handPool = new();
    private readonly UiNodePool<EnemyUnitCmp> _enemyPool = new();

    private CombatUiState? _ui;
    private CombatTutorialGuide? _tutorialGuide;
    private bool _endHandled;
    private int _simulationGeneration;
    private Vector2 _backdropParallax;

    private readonly Dictionary<int, float> _marbleForecastByEnemy = new();
    private readonly List<int> _benchSlots = [];
    private readonly List<HandRenderEntry> _handEntries = [];
    private readonly List<MarbleCCountEntry> _ccountEntries = [];
    private Vector2[] _formationOldPositions = [];
    private bool _formationShiftPending;

    private readonly record struct HandRenderEntry(
        int OwnerIndex,
        int SlotIndex,
        string? RuntimeId,
        CardDto? Card,
        bool Pending,
        bool Interactable,
        string OwnerName,
        int? EffectiveCost,
        Color? SynergyColor);

    public override string UIId => RunUiIds.Combat;
    public override string UIDir => "Src/mod/run/Ui/Combat";

    private DiscardPlan? _discardPlan;
    private IReadOnlyList<CombatTargetRef> _discardTargets = [];

    /// <summary>弹珠阶段固定步长累加器：每渲染帧把真实时间换算成 1/60s 物理步，暂停 / 播放表现时停表。</summary>
    private const int MarbleMaxStepsPerFrame = 8;
    private static readonly double MarbleStepSeconds = 1.0 / MarblePhysicsConfig.StepsPerSecond;
    private readonly List<MarbleEvent> _marbleStepEvents = new(16);
    private int _marbleSpeed = 1;
    private double _marbleAccumulator;
    private bool _marbleLayoutActive;
    private bool _marbleExitPending;
    private bool _marbleRevealPreDelayPlayed;
    private bool _marblePreviewShowcaseActive;

    /// <summary>弹珠结算过场的绘制层级：高于 MarbleMainLayer（z_index = 4），保证保留盘面时过场仍在其上。</summary>
    private const int MarbleSettlementFxZIndex = 6;
    private Tween? _marbleEnterTween;
    private Tween? _marblePreviewTween;
    private Tween? _marbleActionTween;
    private MarbleSettlementFxCmp? _marbleSettlementFx;
    private int _lastFormationFrontSlot = -1;

    private static CombatSimulation? Simulation => RunRuntime.Current?.Simulation;

    #region 生命周期

    protected override void OnReady()
    {
        ConfigurePools();
        _domainBackdrop.Bind(_backgroundRoot, _stageBackground, _domainBackdropA, _domainBackdropB, _backdrops);
        _vfxPlayer.Bind(this, _backVfxLayer, _frontVfxLayer, _domainBackdrop);
        if (_phaseBannerRibbon != null)
            _phaseBannerRibbon.Visible = false;
        if (_phaseBanner != null)
            _phaseBanner.Visible = false;
        if (_marbleMain != null)
        {
            _marbleMain.Visible = false;
            _marbleMain.SetCompact(false);
            _marbleMain.SetToggleVisible(false);
            _marbleMain.SetInteractive(false);
        }
    }

    private void ConfigurePools()
    {
        _memberPool.Configure(
            _bench,
            _memberScene,
            onCreated: WireMemberCallbacks,
            onReset: member => member.SetTauntMark(false));
        _allyPool.Configure(
            _allyStage,
            _allyScene,
            onCreated: ally => ally.Clicked = OnAllyTargetClicked,
            onReset: ally =>
            {
                ally.SetHighlight(controlled: false, targetable: false);
                ally.SetTauntMark(false);
            });
        _handPool.Configure(
            _hand,
            _handSlotScene,
            onCreated: WireHandCallbacks,
            onReset: hand => hand.Clear());
        _enemyPool.Configure(
            _enemyStage,
            _enemyScene,
            onCreated: WireEnemyCallbacks,
            onReset: enemy =>
            {
                enemy.SetTargetable(false);
                enemy.SetMarbleFocused(false);
                enemy.SetTauntMark(false);
                enemy.HpBar?.ClearMarbleForecast();
            });
    }

    private void WireEnemyCallbacks(EnemyUnitCmp enemy)
    {
        enemy.Clicked = OnEnemyTargetClicked;
        enemy.HoverChanged = OnEnemyHoverChanged;
        enemy.TargetPreviewProvider = BuildEnemyTargetPreview;
    }

    private void WireMemberCallbacks(PartyMemberCmp member)
    {
        member.Clicked = OnMemberClicked;
        member.ReleaseRequested = OnReleaseSkillRequested;
    }

    private void WireHandCallbacks(HandSlotCmp hand)
    {
        hand.Clicked = slot => OnHandClicked(hand.CharacterIndex, slot);
        if (hand.Card is { } face)
            face.DragRequested = card => BeginCardDrag(hand, hand.CharacterIndex, card);
    }

    protected override void InitEvent()
    {
        ConfigurePools();
        if (_btnPause != null)
            OnClicks(_btnPause, () => _ = RunUiController.TogglePauseMenuAsync());
        if (_btnLog != null)
            OnClicks(_btnLog, () => _ = RunUiController.OpenCombatLogAsync());
        if (_btnCombatDebug != null)
        {
            _btnCombatDebug.Visible = OS.IsDebugBuild();
            if (_btnCombatDebug.Visible)
                OnClicks(_btnCombatDebug, () => _ = RunUiController.OpenRunDebugAsync());
        }
        if (_btnPlayConfirm != null)
            OnClicks(_btnPlayConfirm, OnPlayConfirm);
        if (_btnConfirm != null)
            OnClicks(_btnConfirm, OnEndTurn);

        // 组件回调是属性赋值：全部在 InitEvent 登记、OnExitTree 配对清空（遵循 AGENT.md §3 生命周期约定）。
        if (_itemSlots is not null)
            _itemSlots.ConsumableRequested = OnConsumableRequested;
        if (_orbs != null)
            _orbs.TriggerRequested = OnTriggerOrbs;
        if (_marble != null)
            _marble.ToggleRequested = () => SetMarblePreview(true);
        if (_marblePreviewPanel != null)
            _marblePreviewPanel.ToggleRequested = () => SetMarblePreview(false);
        if (_marbleMain?.Board is { } marbleBoard)
        {
            marbleBoard.LaunchRequested = OnMarbleLaunchRequested;
            marbleBoard.AimCancelled = OnMarbleAimCancelled;
        }
        _marbleMain?.SetCollapseVisible(true);
        _memberPool.ForEach(WireMemberCallbacks);
        if (_actor != null)
            _actor.ReleaseRequested = () => OnReleaseSkillRequested(_ui?.ControlledSlot ?? -1);
        _allyPool.ForEach(ally => ally.Clicked = OnAllyTargetClicked);
        _handPool.ForEach(WireHandCallbacks);
        _enemyPool.ForEach(WireEnemyCallbacks);
        if (_dropSurface is { } surface)
        {
            surface.SetDragForwarding(default, Callable.From<Vector2, Variant, bool>(PreviewDrop),
                Callable.From<Vector2, Variant>(DropCard));
            Bind(
                () => surface.Draw += DrawCardAim,
                () =>
                {
                    if (GodotObject.IsInstanceValid(surface))
                        surface.Draw -= DrawCardAim;
                });
        }

        var run = RunRuntime.Current;
        if (run is not null)
        {
            var listener = run.State.OnRunPhaseChanged((_, _) => OnRunPhaseChanged(), this);
            Binder.Add(listener.Off);
        }

        if (_tutorialOverlay != null)
        {
            _tutorialOverlay.RetryRequested = OnTutorialRetryRequested;
            _tutorialOverlay.ExitRequested = () => EndBattle(false);
        }
    }

    protected override void OnExitTree()
    {
        if (_itemSlots is not null)
            _itemSlots.ConsumableRequested = null;
        if (_orbs != null)
            _orbs.TriggerRequested = null;
        if (_marble != null)
            _marble.ToggleRequested = null;
        if (_marblePreviewPanel != null)
            _marblePreviewPanel.ToggleRequested = null;
        if (_marbleMain?.Board is { } marbleBoard)
        {
            marbleBoard.LaunchRequested = null;
            marbleBoard.AimCancelled = null;
        }
        _memberPool.ForEach(member =>
        {
            member.Clicked = null;
            member.ReleaseRequested = null;
        });
        if (_actor != null)
            _actor.ReleaseRequested = null;
        _allyPool.ForEach(ally => ally.Clicked = null);
        _handPool.ForEach(hand =>
        {
            hand.Clicked = null;
            if (hand.Card is { } face)
                face.DragRequested = null;
        });
        _enemyPool.ForEach(enemy =>
        {
            enemy.Clicked = null;
            enemy.HoverChanged = null;
            enemy.TargetPreviewProvider = null;
        });
        if (_tutorialOverlay != null)
        {
            _tutorialOverlay.RetryRequested = null;
            _tutorialOverlay.ExitRequested = null;
        }
        KillMarbleUiTweens();
        ResetBackdropParallax();
        _atmosphere?.SetHeatBoost(0f);
        _director.Cancel();
        _lastFormationFrontSlot = -1;
        _formationShiftPending = false;
    }

    protected override void OnOpen()
    {
        var run = RunRuntime.Current;
        var simulation = run?.Simulation;
        if (run is null || simulation is null)
        {
            Close();
            return;
        }

        _endHandled = false;
        _lastFormationFrontSlot = -1;
        _formationShiftPending = false;
        ScreenTransitionService.PlayReveal(KemoCard.Mod.Global.Ui.Comp.EScreenTransitionStyle.CombatSlash, 0.34f);
        _tutorialGuide = CombatTutorialGuide.CreateForStory(run.State.StoryId);
        if (_stageBackground is not null)
            _stageBackground.Texture = _backdrops?.GetBattle(simulation.Battle?.Id);
        _domainBackdrop.SyncImmediate(simulation.DomainManager.ResolveDisplayDomainId());
        _vfxPlayer.ClearAll();
        _ui = CombatUiState.CreateLocal(simulation.PlayerTeam.Characters.Count);
        _animator?.Bind(this);
        _marbleAccumulator = 0;
        _marbleLayoutActive = false;
        SetMarblePreview(false);
        ApplyMarbleLayout(false);
        SyncMarbleLayout(simulation);

        // 开战管线（BattleStart）在界面打开前已跑完：跳过常规初始化事件，但保留首波机制扣血 / 终局相位事件，
        // 并在对账后立即检查终局，根除 Wave 0 入场机制致胜/致败时的软锁。
        var initialEvents = simulation.Presentation.Drain()
            .Where(evt => evt is BattleMechanismDamageEvent ||
                evt is PhaseChangedEvent { To: ECombatPhase.Victory or ECombatPhase.Defeat })
            .ToArray();
        BindAllies(simulation);
        RebuildEnemies();
        SyncFromState();
        if (initialEvents.Length > 0 && _animator is not null)
        {
            _director.Enqueue(initialEvents);
            _ = PlayPendingAsync();
        }
        else
        {
            CheckBattleEnd();
        }
    }

    protected override void UpdateView() => SyncFromState();

    protected override void OnClose()
    {
        CancelCardDrag();
        SetMarblePreview(false);
        _marbleLayoutActive = false;
        // 关窗时不再等待结算过场：强制收起主盘并回收临时 FX，避免缓存界面后残留叠层 / 卡住布局。
        _marblePreviewShowcaseActive = false;
        _marblePreviewPanel?.SetToggleVisible(true);
        _marbleExitPending = false;
        ApplyMarbleLayout(false);
        _director.Cancel();
        _vfxPlayer.ClearAll();
        _domainBackdrop.Reset();
        KillMarbleUiTweens();
    }

    private void OnRunPhaseChanged()
    {
        var run = RunRuntime.Current;
        if (run is null || !run.State.Phase.IsCombatPhase())
        {
            // 战斗日志是当前模拟器的快照：离开战斗时一并收起，避免旧日志悬在主界面之上。
            RunUiController.CloseCombatLog();
            Close();
            return;
        }

        SyncFromState();
    }

    /// <summary>
    /// 右键取消：弹珠阶段取消瞄准，否则取消「待选目标 / 待弃牌」。
    /// 由 <c>CombatWin.Hand</c> 的 <c>_Input</c> 调用（鼠标事件到不了 <c>_UnhandledInput</c>）。
    /// </summary>
    private void CancelPendingByRightClick()
    {
        if (RunRuntime.Current is null || RunUiController.IsCombatCovered())
            return;

        if (Simulation?.Phase == ECombatPhase.Marble &&
            _marbleMain?.Board is { Interactive: true } marbleBoard && marbleBoard.HasAim)
        {
            GetViewport().SetInputAsHandled();
            marbleBoard.CancelAim();
            return;
        }

        if (_ui is not { HasPending: true })
            return;

        GetViewport().SetInputAsHandled();
        ClearPendingState();
        SyncFromState();
    }

    /// <summary>
    /// ESC：弹珠阶段先取消瞄准；有待出牌先取消；否则开 / 关系统菜单。两者都吃掉事件，不穿透到下层 RunMainWin。
    /// </summary>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (RunRuntime.Current is null)
            return;

        // 模态（含战斗调试面板）覆盖时，ESC / 右键交给模态自己处理，避免在顶层调试面板下偷偷打开暂停菜单。
        if (RunUiController.IsCombatCovered())
            return;

        var simulation = Simulation;
        if (simulation?.Phase == ECombatPhase.Marble &&
            _marbleMain?.Board is { Interactive: true } marbleBoard &&
            @event.IsActionPressed("ui_cancel") && marbleBoard.HasAim)
        {
            GetViewport().SetInputAsHandled();
            marbleBoard.CancelAim();
            return;
        }

        if (@event is InputEventKey { Pressed: true, Echo: false } key &&
            !key.CtrlPressed && !key.AltPressed && !key.MetaPressed &&
            TryHandleShortcut(key.Keycode))
        {
            GetViewport().SetInputAsHandled();
            return;
        }

        if (!@event.IsActionPressed("ui_cancel"))
            return;

        GetViewport().SetInputAsHandled();
        if (_marblePreview?.Visible == true)
        {
            if (!_marblePreviewShowcaseActive)
                SetMarblePreview(false);
            return;
        }
        if (_ui is { HasPending: true })
        {
            ClearPendingState();
            SyncFromState();
            return;
        }

        _ = RunUiController.TogglePauseMenuAsync();
    }

    /// <summary>
    /// 键盘快捷键：<c>Tab</c> 轮换可控角色，<c>1</c>–<c>9</c>/<c>0</c> 打出对应手牌，
    /// <c>Q</c> 触发充能球，<c>E</c> 结束出牌 / 提前结束弹珠。返回是否吃掉了本次按键。
    /// </summary>
    private bool TryHandleShortcut(Key keycode)
    {
        var simulation = Simulation;
        if (simulation is null || _ui is null || _ui.InputLocked || _marblePreview?.Visible == true)
            return false;

        if (simulation.PendingTurnStartDiscard is not null && keycode is Key.E or Key.Q)
            return true;

        switch (keycode)
        {
            case Key.Tab:
                return CycleControlledSlot(simulation);
            case Key.E:
                OnEndTurn();
                return true;
            case Key.Q:
                if (simulation.Phase != ECombatPhase.Player)
                    return false;
                OnTriggerOrbs();
                return true;
        }

        if (simulation.Phase != ECombatPhase.Player)
            return false;

        var index = keycode switch
        {
            >= Key.Key1 and <= Key.Key9 => (int)(keycode - Key.Key1),
            Key.Key0 => 9,
            _ => -1,
        };
        if (index < 0 || index >= _handPool.ActiveCount)
            return false;

        var hand = _handPool.Items[index];
        OnHandClicked(hand.CharacterIndex, hand.SlotIndex);
        return true;
    }

    /// <summary>轮换到下一个可控角色；全都不可控时返回 false。</summary>
    private bool CycleControlledSlot(CombatSimulation simulation)
    {
        if (_ui is null)
            return false;

        var count = simulation.PlayerTeam.Characters.Count;
        for (var step = 1; step < count; step++)
        {
            var candidate = (_ui.ControlledSlot + step) % count;
            if (_ui.CanControl(candidate))
            {
                OnMemberClicked(candidate);
                return true;
            }
        }

        return false;
    }

    #endregion

    #region 弹珠阶段（固定步长 / 布局 / 输入）

    /// <summary>
    /// 固定步长累加器：只在弹珠阶段推进 <see cref="CombatSimulation.StepMarble"/>（1/60s 物理步）。
    /// 暂停菜单打开、界面不可见或表现播放锁输入时停表。相位切走后自动推进自动相位并播放表现事件。
    /// </summary>
    public override void _Process(double delta)
    {
        UpdateBackdropParallax((float)Math.Clamp(delta, 0d, 0.05d));
        if (_drag is not null && _dropSurface is { Visible: true })
        {
            _aimFlowTime += (float)delta;
            _dropSurface.QueueRedraw();
        }

        var simulation = Simulation;
        if (simulation is null || _ui is null)
            return;

        SyncMarbleLayout(simulation);
        if (simulation.Phase == ECombatPhase.Marble)
            _atmosphere?.SetHeatBoost(_marbleMain?.Board?.Fx.HeatLevel ?? 0f);
        // 待选目标 / 弃牌与战斗内模态（消耗品、确认框、调试面板等）打开期间停表：
        // 否则最后一颗球会在弹窗背后跑完普攻、敌方回合，相位推进后玩家仍在操作旧回合的弹窗。
        if (simulation.Phase != ECombatPhase.Marble || _ui.InputLocked || _ui.HasPending ||
            RunUiController.IsCombatCovered())
            return;
        if (!IsVisibleInTree() || RunUiController.IsPauseMenuOpen())
            return;

        var before = (
            simulation.Marble.Count,
            simulation.Marble.HealCount,
            simulation.Marble.ActiveBalls.Count,
            simulation.Marble.SpecialObjects.Count);
        // 2× 倍速仅加速场上弹珠 / 特殊碰撞物飞行物理，无活动体时按 1× 推进提前结束倒计时。
        var speed = simulation.Marble.HasActiveSimulationBodies ? _marbleSpeed : 1;
        // 顿帧：大额命中 / 合并时盘面表现层短暂放慢物理推进速率（只改变实时节奏，不改变任何物理结果）。
        var hitStopScale = _marbleMain?.Board?.Fx.TimeScale ?? 1f;
        _marbleAccumulator += Math.Clamp(delta, 0d, 0.25d) * speed * hitStopScale;
        var steps = 0;
        _marbleStepEvents.Clear();
        while (_marbleAccumulator >= MarbleStepSeconds && steps < MarbleMaxStepsPerFrame)
        {
            _marbleAccumulator -= MarbleStepSeconds;
            steps++;
            _marbleMain?.Board?.CapturePreStepPositions(simulation.Marble);
            simulation.StepMarble(_marbleStepEvents);
            if (simulation.Phase != ECombatPhase.Marble || simulation.Presentation.Pending.Count > 0)
                break;
        }

        if (_marbleStepEvents.Count > 0)
        {
            _marbleMain?.OnMarbleStepEvents(_marbleStepEvents);
            // CP 触发会改变各角色独立的 C-Count：弹珠步进期间即时刷新脚下数值。
            RefreshAllyCCounts(simulation);
        }

        if (steps >= MarbleMaxStepsPerFrame && _marbleAccumulator >= MarbleStepSeconds)
            _marbleAccumulator = 0;

        if (simulation.Phase != ECombatPhase.Marble)
        {
            // 队列与场上球清空（或提前结束）后由模拟器切到 CardExecution：
            // 先把普攻 / 敌方等自动相位一次推完，让结算事件进入表现日志，再决定盘面布局
            // （有结算过场时要保留主盘面作为背景），最后统一播放期间记录的表现事件。
            _marbleAccumulator = 0;
            _marbleMain?.Board?.SetInterpolationAlpha(1f);
            simulation.AdvanceAutomaticPhases();
            SyncMarbleLayout(simulation);
            _ = PlayPendingAsync();
            return;
        }

        if (before != (
            simulation.Marble.Count,
            simulation.Marble.HealCount,
            simulation.Marble.ActiveBalls.Count,
            simulation.Marble.SpecialObjects.Count))
        {
            // 球位移由盘面自行重绘；计数、回收或时限改变时更新伤害预览与操作。
            _marbleMain?.Bind(simulation.Marble);
            RefreshMarbleControls(simulation);
        }

        if (simulation.Presentation.Pending.Count > 0)
        {
            _marbleAccumulator = 0;
            _marbleMain?.Board?.SetInterpolationAlpha(1f);
            _ = PlayPendingAsync();
            return;
        }

        if (simulation.Marble.HasActiveSimulationBodies)
            _marbleMain?.Board?.SetInterpolationAlpha((float)Math.Clamp(_marbleAccumulator / MarbleStepSeconds, 0d, 1d));
        else
            _marbleMain?.Board?.SetInterpolationAlpha(1f);
    }

    /// <summary>按当前相位切换「出牌布局」与「弹珠主盘布局」；幂等，相位未变时零操作。</summary>
    private void SyncMarbleLayout(CombatSimulation simulation)
    {
        var marble = simulation.Phase == ECombatPhase.Marble;
        if (marble == _marbleLayoutActive)
            return;

        _marbleLayoutActive = marble;
        if (!marble)
        {
            ClearPendingState();
            // 本轮存在弹珠结算过场时，先保留主盘面作为背景，等「Count × 攻击力」播完再收起
            // （否则盘面会赶在结算动画开始前就消失）。过场结束时由
            // <see cref="PlayMarbleSettlementRevealAsync"/> 补做实际布局切换。
            if (_marbleMain is not null && HasPendingSettlementReveal(simulation))
            {
                _marbleExitPending = true;
                _marbleMain.SetInteractive(false);
                _marbleMain.SetInputLocked(true);
                return;
            }
        }
        ApplyMarbleLayout(marble);
    }

    /// <summary>表现日志 / 播放队列里是否还有未播放的弹珠结算揭示事件（决定是否延迟收起主盘面）。</summary>
    private bool HasPendingSettlementReveal(CombatSimulation simulation) =>
        simulation.Presentation.Pending.Any(IsMarbleSettlementReveal) ||
        _director.HasPending(IsMarbleSettlementReveal);

    private static bool IsMarbleSettlementReveal(CombatPresentationEvent presentationEvent) =>
        presentationEvent is MarbleSettlementRevealEvent or MarbleHealSettlementRevealEvent or MarbleCalculationRevealEvent;

    /// <summary>统一清理所有待选目标 / 待选弃牌上下文，防止残留过时的选牌计划。</summary>
    private void ClearPendingState()
    {
        _discardPlan = null;
        _discardTargets = [];
        _ui?.ClearPending();
    }

    private void ApplyMarbleLayout(bool marble)
    {
        // 布局一旦真正切换，延迟收起状态即失效（正常流程下由结算过场结束后主动清掉）。
        _marbleExitPending = false;
        _marbleRevealPreDelayPlayed = false;
        if (marble)
        {
            _marbleSpeed = 1;
            SetMarblePreview(false);
            // 新阶段从"未瞄准"开始：沿用上一阶段的指针位置会让轨迹凭空出现。
            _marbleMain?.ResetFx();
            _marbleMain?.Board?.CancelAim();
        }
        else
        {
            _atmosphere?.SetHeatBoost(0f);
            // 离开弹珠阶段时立刻清掉敌人 ◎ 聚焦标识与双方血条 → 预测。
            _sharedHp?.ClearMarbleForecast();
            for (var i = 0; i < _enemyPool.ActiveCount; i++)
            {
                var enemy = _enemyPool.Items[i];
                enemy.SetMarbleFocused(false);
                enemy.HpBar?.ClearMarbleForecast();
            }
            if (_btnConfirm != null)
                _btnConfirm.TooltipText = "";
            _marbleMain?.ResetFx();
        }

        // 弹珠阶段：主盘在全局浮层展开、手牌收起（由占位节点保持底栏不变形）；友方/敌方舞台与其余部件布局不动。
        if (_marbleMain != null)
        {
            _marbleEnterTween?.Kill();
            _marbleEnterTween = null;
            MarbleUiMotion.ResetVisual(_marbleMain);
            if (!marble)
                _marbleMain.SetCollapsed(false);
            _marbleMain.Visible = marble;
            _marbleMain.SetInputLocked(_ui?.InputLocked ?? false);
            _marbleMain.SetInteractive(marble);
            if (marble && IsInsideTree())
                _marbleEnterTween = MarbleUiMotion.PlaySheetEnter(_marbleMain, offsetY: 22f, duration: 0.32f);
        }
        if (_hand != null)
            _hand.Visible = !marble;
        if (_handSpacer != null)
            _handSpacer.Visible = marble;
        if (_marble != null)
        {
            // 保持右栏缩略盘面占位不变，避免隐藏它导致 FitScaleBox 重算整屏缩放与偏移。
            _marble.Modulate = marble ? new Color(1f, 1f, 1f, 0f) : Colors.White;
            _marble.SetToggleVisible(!marble);
            // 主盘展开时缩略盘被完全遮住：停止其逐帧重绘与悬停动画，避免隐形盘面空转。
            _marble.SetRenderingEnabled(!marble);
        }
        _marbleAccumulator = 0;
    }

    /// <summary>弹珠阶段的操作提示与提前结束按钮（按钮常驻可用，仅输入锁定期间禁用）。</summary>
    private void RefreshMarbleControls(CombatSimulation simulation)
    {
        if (_ui is null)
            return;

        var locked = _ui.InputLocked;
        // 只对本次没有分到 Count 的敌人清除预计伤害：先 Clear 再 Set 会把同一预测值的弹跳动画
        // 反复打断（每帧刷新时血条数字抖动），因此按目标差值更新。
        var forecast = simulation.NormalAttacks.PreviewMarbles(simulation, simulation.Marble.Count, simulation.MarbleFocusedEnemyIndex);
        _marbleForecastByEnemy.Clear();
        foreach (var allocation in forecast.Allocations)
            _marbleForecastByEnemy[allocation.EnemyIndex] = allocation.RemainingHealth;
        for (var i = 0; i < _enemyPool.ActiveCount; i++)
        {
            var hpBar = _enemyPool.Items[i].HpBar;
            if (hpBar is null)
                continue;

            if (_marbleForecastByEnemy.TryGetValue(i, out var remainingHealth))
                hpBar.SetMarbleForecast(remainingHealth);
            else
                hpBar.ClearMarbleForecast();
        }

        if (_sharedHp is not null)
        {
            var healForecast = simulation.NormalAttacks.PreviewMarbleHeal(simulation, simulation.Marble.HealCount);
            if (healForecast.TotalHealCount > 0 && healForecast.RawTotalHeal > 0f)
                _sharedHp.SetMarbleHealForecast(healForecast.HpAfter);
            else
                _sharedHp.ClearMarbleForecast();
        }
        // 选主动技目标期间不能继续发射弹珠：否则弹珠会与待提交的技能目标状态互相干扰。
        _marbleMain?.SetInteractive(!_ui.HasPending);
        _marbleMain?.SetInputLocked(locked);
        if (_btnConfirm != null)
        {
            _btnConfirm.Text = Localization.Tr("UI_COMBAT_MARBLE_END");
            // 提前结束按钮不再受清场 / 时长条件限制；只有表现播放、模态等输入锁定期临时禁用。
            _btnConfirm.Disabled = locked;
            _btnConfirm.TooltipText = "";
        }
        if (_btnPlayConfirm != null)
        {
            _btnPlayConfirm.Visible = true;
            _btnPlayConfirm.Disabled = locked;
            _btnPlayConfirm.Text = string.Format(Localization.Tr("UI_COMBAT_MARBLE_SPEED"), _marbleSpeed);
        }
        if (_lblHint != null)
        {
            var key = locked ? "UI_COMBAT_HINT_PLAYING"
                : _ui.PendingMode == ECombatPendingMode.PickActiveTarget ? "UI_COMBAT_HINT_PICK_ACTIVE_TARGET"
                : simulation.Marble.CanLaunch
                    ? "UI_COMBAT_MARBLE_HINT_AIM"
                    : "UI_COMBAT_MARBLE_HINT_FLYING";
            _lblHint.Visible = true;
            _lblHint.Text = Localization.Tr(key);
        }
    }

    private void OnMarbleLaunchRequested(float angleRadians)
    {
        // 盘面在待选目标期间已禁用交互；这里再兜一层，防止队列中的输入绕过 UI 态。
        if (Simulation?.Phase != ECombatPhase.Marble || _ui is { HasPending: true })
            return;

        if (ApplyCommand(new LaunchMarbleCommand(angleRadians)))
            _marbleMain?.OnMarbleLaunched(angleRadians);
    }

    private void OnMarbleAimCancelled()
    {
        var simulation = Simulation;
        if (simulation is not null)
            RefreshMarbleControls(simulation);
    }

    private void KillMarbleUiTweens()
    {
        _marbleEnterTween?.Kill();
        _marbleEnterTween = null;
        _marblePreviewTween?.Kill();
        _marblePreviewTween = null;
        _marbleActionTween?.Kill();
        _marbleActionTween = null;
        MarbleUiMotion.ResetPulseVisual(_btnConfirm);
        MarbleUiMotion.ResetPulseVisual(_btnPlayConfirm);
        // 结算过场是异步临时节点：关闭 / 缓存战斗界面时必须一并回收，避免下次开战残留叠层。
        if (_marbleSettlementFx is not null && GodotObject.IsInstanceValid(_marbleSettlementFx))
            _marbleSettlementFx.QueueFree();
        _marbleSettlementFx = null;
    }

    #endregion

    #region 指令与播放

    private bool ApplyCommand(ICombatCommand command)
    {
        var simulation = Simulation;
        if (simulation is null || _ui is null || _ui.InputLocked)
            return false;

        if (command is EndTurnCommand && _tutorialGuide is { IsActive: true } guide &&
            !guide.CanEndTurn(
                CanAnyOtherSlotPlay(simulation, guide.Step1SlotIndex),
                out var blockKey,
                hasSwitchableSlot: simulation.PlayerTeam.Characters.Count > 1))
        {
            if (!string.IsNullOrWhiteSpace(blockKey))
                ToastService.Show(blockKey);
            SyncTutorialOverlay();
            return false;
        }

        var result = simulation.TryApply(command);
        if (!result.Success)
        {
            ToastService.Show("UI_COMBAT_COMMAND_FAILED", result.Error is null ? "" : Localization.Tr(result.Error));
        }
        else
        {
            if (command is PlayCardCommand playCmd)
                _tutorialGuide?.OnCardPlayed(playCmd.CharacterIndex);
            else if (command is LaunchMarbleCommand)
                _tutorialGuide?.OnMarbleLaunched();

            // 自动推进普攻和敌方行动，再统一播放表现事件。
            simulation.AdvanceAutomaticPhases();
            // 相位可能刚切到 / 切出弹珠阶段：布局立即跟随，不等待动画播完。
            SyncMarbleLayout(simulation);
            _tutorialGuide?.OnPhaseChanged(simulation.Phase);
            SyncTutorialOverlay();
        }

        _ = PlayPendingAsync();
        return result.Success;
    }

    private async Task PlayPendingAsync()
    {
        var simulation = Simulation;
        if (simulation is null)
            return;

        if (_animator is null || _ui is null)
        {
            // 没有表现播放器时也必须完成延迟收起，避免主盘面永久留在屏幕上。
            if (_marbleExitPending)
                ApplyMarbleLayout(false);
            return;
        }

        _director.Enqueue(simulation.Presentation.Drain());
        if (_director.IsPlaying)
            return;

        // 只锁交互、不对账：血条 / 手牌等要等动画逐条推进到终值，提前对账会让动画没有落差可播。
        var generation = _simulationGeneration;
        var playbackGeneration = _director.Generation;
        SetInputLocked(true);
        RefreshInteractivity();
        await _director.PlayAsync(_animator);
        // 播放期间界面可能已被关闭销毁或被重置替换：对已释放节点或旧世代对账会抛异常 / 错乱状态。
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree() ||
            _simulationGeneration != generation || _director.Generation != playbackGeneration)
        {
            return;
        }

        // 兜底：结算揭示事件缺失（异常 / 被丢弃）时不能让主盘面永远留在屏幕上。
        if (_marbleExitPending)
            ApplyMarbleLayout(false);

        SetInputLocked(false);
        SyncFromState();
        CheckBattleEnd();
    }

    private void SetInputLocked(bool locked)
    {
        if (locked)
            CancelCardDrag();
        if (_ui != null)
            _ui.InputLocked = locked;
    }

    private void OnConsumableRequested(int slot)
    {
        var sim = Simulation;
        if (sim is null || _ui is null || _ui.InputLocked || sim.PendingTurnStartDiscard is not null ||
            sim.Phase is not (ECombatPhase.Player or ECombatPhase.Marble))
            return;
        var character = _ui.ControlledSlot;
        var id = sim.Items.Consumables[slot];
        if (id is null) return;
        ClearPendingState();
        // 清理待选态后立即对账，确保弹珠期选友方主动技目标时点消耗品后即使取消弹窗也能恢复主盘面。
        SyncFromState();
        _ = RunUiController.OpenConsumableAsync(new Items.RunConsumableDlgPayload
        {
            Slot = slot, CharacterIndex = character, CanUse = true, Changed = SyncFromState,
            UseRequested = targets =>
            {
                if (GodotObject.IsInstanceValid(this) && IsInsideTree())
                    ApplyCommand(new UseConsumableCommand(slot, id, character, targets));
            },
        });
    }

    private void CheckBattleEnd()
    {
        var run = RunRuntime.Current;
        var simulation = run?.Simulation;
        if (run is null || simulation is null || _endHandled)
            return;

        if (simulation.Phase is not (ECombatPhase.Victory or ECombatPhase.Defeat))
            return;

        _endHandled = true;
        var won = simulation.Phase == ECombatPhase.Victory;
        _tutorialGuide?.OnPhaseChanged(simulation.Phase);
        SyncTutorialOverlay();
        if (!won && _tutorialGuide is { IsActive: true })
            return;
        _ = GlobalModController.OpenAlertAsync(new AlertDlgPayload
        {
            TitleKey = won ? "UI_COMBAT_RESULT_VICTORY_TITLE" : "UI_COMBAT_RESULT_DEFEAT_TITLE",
            DescKey = won ? "UI_COMBAT_RESULT_VICTORY_DESC" : "UI_COMBAT_RESULT_DEFEAT_DESC",
            OkTextKey = "UI_ALERT_OK",
            Time = 0,
            OkCallback = () => EndBattle(won),
            // 结算弹窗必须收尾：_endHandled 已置位，不会再弹第二次，而取消（或任何其它关闭路径）不调
            // EndBattle 就会把战斗永久停在 Victory/Defeat——界面全部禁用、只能退出到桌面。
            CancelCallback = () => EndBattle(won),
            CallbackWhenClose = AlertClosePolicy.Ok,
        });
    }

    /// <summary>静态且不触碰节点：确认框生命周期可能长于本界面（同 <c>RunPauseDlg.QuitToDesktop</c> 的口径）。</summary>
    private static void EndBattle(bool won)
    {
        var run = RunRuntime.Current;
        if (run is null || !run.State.Phase.IsCombatPhase())
            return;

        try
        {
            run.EndBattle(won);
        }
        catch (InvalidOperationException)
        {
            // 阶段已被别处（调试面板）推进：忽略。
        }
    }

    #endregion

    #region 交互回调

    private void OnMemberClicked(int slotIndex)
    {
        if (_ui is null)
            return;

        if (!_ui.TrySelectSlot(slotIndex))
            return;
        if (!_ui.HasPending)
        {
            _discardPlan = null;
            _discardTargets = [];
        }

        if (Simulation is { } sim)
            _tutorialGuide?.OnSlotSwitched(slotIndex, CanSlotPlayAnyCard(sim, slotIndex));
        SyncFromState();
    }

    private void OnHandClicked(int characterIndex, int handSlotIndex)
    {
        var simulation = Simulation;
        if (simulation is null || _ui is null || _ui.InputLocked || simulation.Phase != ECombatPhase.Player)
            return;

        if (!CombatCommandValidator.TryGetCharacter(simulation, characterIndex, out var character, out _))
            return;
        if (handSlotIndex < 0 || handSlotIndex >= character.HandSlots.Count)
            return;

        var slot = character.HandSlots[handSlotIndex];
        if (slot.IsEmpty || slot.CardId is null || slot.RuntimeInstanceId is null)
            return;
        var choice = new HandCardChoice(characterIndex, slot.RuntimeInstanceId);
        if (!_ui.CanSelectHandCard(character.IsSealed, _ui.IsTurnStartDiscard || _discardPlan?.Owners.Contains(characterIndex) == true))
            return;

        if (_ui.PendingMode == ECombatPendingMode.PickDiscard)
        {
            _ui.ToggleDiscard(choice);
            SyncFromState();
            return;
        }

        if (!simulation.Definitions.Store.TryGetCard(slot.CardId, out var card))
            return;

        if (_ui.ControlledSlot != characterIndex)
            _ui.TrySelectSlot(characterIndex);
        if (CombatTargeting.RequiresExplicitTarget(card))
        {
            _ui.TogglePending(choice, ECombatPendingMode.PickTarget);
            SyncFromState();
            return;
        }

        ClearPendingState();
        ApplyCommand(new PlayCardCommand(characterIndex, handSlotIndex, [], slot.RuntimeInstanceId));
    }

    private void OnPlayConfirm()
    {
        var simulation = Simulation;
        if (simulation?.Phase == ECombatPhase.Marble && _ui is { InputLocked: false })
        {
            _marbleSpeed = _marbleSpeed == 1 ? 2 : 1;
            RefreshMarbleControls(simulation);
            if (_btnPlayConfirm is not null)
            {
                _marbleActionTween?.Kill();
                var pulseCol = _marbleSpeed > 1 ? new Color("ffd166") : KemoPalette.Accent;
                _marbleActionTween = MarbleUiMotion.PlayReadyPulse(_btnPlayConfirm, pulseCol, peakScale: 1.11f);
            }
            return;
        }
        if (simulation is null || _ui is null || !CanConfirmDiscard())
            return;

        if (_ui.IsTurnStartDiscard)
        {
            var discardCmd = new ResolveTurnStartDiscardCommand(_ui.DiscardCards);
            ClearPendingState();
            ApplyCommand(discardCmd);
            return;
        }

        var command = new CastActiveSkillCommand(_ui.ControlledSlot, _discardTargets, DiscardCards: _ui.DiscardCards);
        ClearPendingState();
        ApplyCommand(command);
    }

    private void OnAllyTargetClicked(int slotIndex) =>
        OnTargetPicked(new CombatTargetRef(ECombatSide.Player, slotIndex));

    private bool CanConfirmDiscard() => _ui is { CanConfirmDiscard: true } &&
        (_ui.IsTurnStartDiscard || _discardPlan?.TryAssign(_ui.DiscardCards, out _) == true);

    private void OnEnemyTargetClicked(int enemyIndex)
    {
        // 弹珠阶段点敌人 = 切换本轮 Count 分配聚焦；正在选主动技目标时仍走选目标。
        if (Simulation?.Phase == ECombatPhase.Marble && _ui?.PendingMode != ECombatPendingMode.PickActiveTarget)
        {
            ApplyCommand(new FocusMarbleTargetCommand(enemyIndex));
            return;
        }

        OnTargetPicked(new CombatTargetRef(ECombatSide.Enemy, enemyIndex));
    }

    private void OnEnemyHoverChanged(int enemyIndex, bool hovered)
    {
        var simulation = Simulation;
        if (simulation is null || _ui?.PendingMode != ECombatPendingMode.PickTarget || _ui.PendingCard is not { } choice)
            return;

        HandSlotCmp? pendingHand = null;
        for (var i = 0; i < _handPool.ActiveCount; i++)
        {
            var item = _handPool.Items[i];
            if (item.CharacterIndex == choice.CharacterIndex && item.RuntimeInstanceId == choice.RuntimeInstanceId)
            {
                pendingHand = item;
                break;
            }
        }
        if (pendingHand is null)
            return;

        if (hovered && TryGetPendingCard(simulation, out var card, out _))
        {
            var target = new CombatTargetRef(ECombatSide.Enemy, enemyIndex);
            if (CombatTargeting.IsLegalTarget(simulation, card, choice.CharacterIndex, target))
            {
                pendingHand.SetPreviewTarget(target);
                return;
            }
        }

        pendingHand.SetPreviewTarget(null);
    }

    private string? BuildEnemyTargetPreview(int enemyIndex)
    {
        var simulation = Simulation;
        if (simulation is null || _ui is null)
            return null;

        var target = new CombatTargetRef(ECombatSide.Enemy, enemyIndex);
        var store = simulation.Definitions.Store;
        if (_ui.PendingMode == ECombatPendingMode.PickTarget &&
            _ui.PendingCard is { } choice &&
            TryGetPendingCard(simulation, out var card, out var handSlot) &&
            CombatTargeting.IsLegalTarget(simulation, card, choice.CharacterIndex, target))
        {
            var character = simulation.PlayerTeam.Characters[choice.CharacterIndex];
            var cost = CardCostCalculator.Compute(simulation, choice.CharacterIndex, character.HandSlots[handSlot], card);
            var resolver = CombatSkillValuePreview.CreateCardResolver(simulation, choice.CharacterIndex, card, cost, target);
            var text = CardSummaryBuilder.StripRichText(CardDescBuilder.Build(
                card, id => store.TryGetSkill(id, out var s) ? s : null, Localization.Tr, store, resolver));
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        if (_ui.PendingMode == ECombatPendingMode.PickActiveTarget &&
            PendingActiveTargetIsLegal(simulation, target) &&
            TryGetControlledCharacter(simulation, out var caster))
        {
            var tierIndex = caster.ResolveCastableTier();
            if (tierIndex >= 0 && tierIndex < caster.ActiveSkillChain.Count &&
                store.TryGetSkill(caster.ActiveSkillChain[tierIndex].SkillId, out var skill) &&
                !string.IsNullOrWhiteSpace(skill.DescId))
            {
                var resolver = CombatSkillValuePreview.CreateActiveSkillResolver(simulation, _ui.ControlledSlot, target);
                var text = CardSummaryBuilder.StripRichText(SkillDescFormatter.Format(
                    skill, Localization.Tr(skill.DescId), Localization.Tr, store, resolver));
                return string.IsNullOrWhiteSpace(text) ? null : text;
            }
        }

        return null;
    }

    private void OnTargetPicked(CombatTargetRef target)
    {
        var simulation = Simulation;
        if (simulation is null || _ui is null)
            return;

        if (_ui.PendingMode == ECombatPendingMode.PickActiveTarget)
        {
            if (!PendingActiveTargetIsLegal(simulation, target))
            {
                ToastService.Show("UI_COMBAT_ILLEGAL_TARGET");
                return;
            }
            CommitActiveSkillTargets(simulation, _ui.ControlledSlot, [target]);
            return;
        }
        if (_ui.PendingMode != ECombatPendingMode.PickTarget)
            return;

        if (!TryGetPendingCard(simulation, out var card, out var handSlot))
        {
            ClearPendingState();
            SyncFromState();
            return;
        }

        var characterIndex = _ui.ControlledSlot;
        if (!CombatTargeting.IsLegalTarget(simulation, card, characterIndex, target))
        {
            ToastService.Show("UI_COMBAT_ILLEGAL_TARGET");
            return;
        }

        var runtimeId = _ui.PendingCard!.Value.RuntimeInstanceId;
        ClearPendingState();
        ApplyCommand(new PlayCardCommand(characterIndex, handSlot, [target], runtimeId));
    }

    private void OnEndTurn()
    {
        var simulation = Simulation;
        if (simulation?.Phase == ECombatPhase.Marble)
        {
            // 提前结束按钮常驻可用；首次发射前按设置 / 本局豁免决定是否弹提示。
            _ = EndMarbleEarlyAsync(simulation);
            return;
        }

        ClearPendingState();
        ApplyCommand(new EndTurnCommand());
    }

    /// <summary>
    /// 弹珠阶段提前结束：尚未发射第一颗弹珠时，除非本局已勾选“不再提醒”或设置里关闭了提示，
    /// 否则先弹确认框；确认后立即结束（零 Count 按空过结算）。
    /// </summary>
    private async Task EndMarbleEarlyAsync(CombatSimulation simulation)
    {
        if (_tutorialGuide is { IsActive: true } guide &&
            !guide.CanEndMarbleEarly(simulation.Marble.HasLaunched, out var blockKey))
        {
            if (!string.IsNullOrWhiteSpace(blockKey))
                ToastService.Show(blockKey);
            SyncTutorialOverlay();
            return;
        }

        if (simulation.Marble.HasLaunched ||
            RunRuntime.Current?.MarbleEndPromptSuppressed == true ||
            RunRuntime.SuppressMarbleEndPromptBySetting)
        {
            CommitMarbleEnd(simulation);
            return;
        }

        await GlobalModController.OpenAlertAsync(new AlertDlgPayload
        {
            TitleKey = "UI_MARBLE_END_PROMPT_TITLE",
            DescKey = "UI_MARBLE_END_PROMPT_DESC",
            OkTextKey = "UI_MARBLE_END_PROMPT_OK",
            CancelTextKey = "UI_ALERT_CANCEL",
            Time = 0,
            CheckboxTextKey = "UI_MARBLE_END_PROMPT_DONT_REMIND",
            OkCallbackWithCheckbox = dontRemindAgain =>
            {
                if (dontRemindAgain)
                    RunRuntime.SuppressMarbleEndPrompt();
                CommitMarbleEnd(simulation);
            },
        });
    }

    private void CommitMarbleEnd(CombatSimulation simulation)
    {
        // 提示期间战斗可能已结束 / 换阶段；只对同一模拟器的弹珠阶段提交。
        if (!GodotObject.IsInstanceValid(this) || Simulation != simulation ||
            simulation.Phase != ECombatPhase.Marble)
        {
            return;
        }

        ClearPendingState();
        ApplyCommand(new EndMarbleCommand());
    }

    private void OnTriggerOrbs()
    {
        ClearPendingState();
        ApplyCommand(new TriggerOrbsCommand());
    }

    /// <summary>
    /// 缩略盘面 / 大屏预览切换。预览只读状态；打开时先取消进行中的拖拽，
    /// 避免拖放层与待选目标压在预览下方。
    /// </summary>
    private void SetMarblePreview(bool open) => SetMarblePreview(open, programmatic: false);

    private void SetMarblePreview(bool open, bool programmatic)
    {
        if (_marblePreview is null)
            return;

        if (_marblePreview.Visible == open)
        {
            if (programmatic && !open)
            {
                _marblePreviewShowcaseActive = false;
                _marblePreviewPanel?.SetToggleVisible(true);
            }
            return;
        }

        if (!programmatic && open && (_ui?.InputLocked != false || Simulation?.Phase != ECombatPhase.Player))
            return;
        _marblePreviewShowcaseActive = programmatic && open;
        if (open)
            CancelCardDrag();
        if (_combatLayout != null)
            _combatLayout.FocusBehaviorRecursive = open ? FocusBehaviorRecursiveEnum.Disabled : FocusBehaviorRecursiveEnum.Inherited;
        _marblePreviewTween?.Kill();
        _marblePreviewTween = null;
        var previewScrim = _marblePreview.GetNodeOrNull<Control>("Dim");
        MarbleUiMotion.ResetVisual(_marblePreviewPanel);
        if (previewScrim is not null)
            previewScrim.Modulate = Colors.White;

        _marblePreview.Visible = open;
        if (open)
        {
            _marblePreviewPanel?.SetToggleVisible(!programmatic);
            if (programmatic)
                _marblePreviewPanel?.ResetFx();
            _marblePreviewPanel?.Bind(Simulation?.Marble);
            if (_marblePreviewPanel is not null && IsInsideTree())
                _marblePreviewTween = MarbleUiMotion.PlaySheetEnter(_marblePreviewPanel, previewScrim, offsetY: 30f, duration: 0.34f);
        }
        else
        {
            _marblePreviewPanel?.SetToggleVisible(true);
            if (programmatic)
                _marblePreviewPanel?.ResetFx();
        }
        if (!programmatic && _ui?.InputLocked != true)
            (open ? _marblePreviewPanel : _marble)?.FocusToggle();
    }

    private bool TryGetControlledCharacter(CombatSimulation simulation, out CharacterBattleInstance character)
    {
        var characters = simulation.PlayerTeam.Characters;
        var index = _ui?.ControlledSlot ?? -1;
        if (index < 0 || index >= characters.Count)
        {
            character = null!;
            return false;
        }

        character = characters[index];
        return true;
    }

    private bool TryGetPendingCard(CombatSimulation simulation, out CardDto card, out int handSlot)
    {
        card = null!;
        handSlot = -1;
        if (_ui?.PendingCard is not { } choice ||
            !CombatCommandValidator.TryGetCharacter(simulation, choice.CharacterIndex, out var character, out _))
            return false;

        var slot = character.HandSlots.FirstOrDefault(candidate => candidate.RuntimeInstanceId == choice.RuntimeInstanceId);
        if (slot?.CardId is null)
            return false;

        handSlot = slot.SlotIndex;
        return simulation.Definitions.Store.TryGetCard(slot.CardId, out card!);
    }

    #endregion

    #region 对账（SyncFromState）

    private void BindAllies(CombatSimulation simulation)
    {
        var store = simulation.Definitions.Store;
        var characters = simulation.PlayerTeam.Characters;
        _allyPool.Sync(characters, (ally, character, i) =>
            ally.Bind(i, character, ResolveCharacter(store, character.DefinitionId), simulation.Marble.GetCCount(i)));
        SyncAllyFormation(simulation, animate: false);
    }

    /// <summary>
    /// 回合重置 / 战斗重置替换了底层 <see cref="CombatSimulation"/> 后，清理表现与交互状态并重新绑定新实例。
    /// </summary>
    public void OnSimulationReplaced(bool isBattleRestart)
    {
        _simulationGeneration++;
        _director.Cancel();
        _vfxPlayer.ClearAll();
        var run = RunRuntime.Current;
        var simulation = run?.Simulation;
        if (run is null || simulation is null)
            return;

        _domainBackdrop.SyncImmediate(simulation.DomainManager.ResolveDisplayDomainId());

        CancelCardDrag();
        ClearPendingState();
        if (_marbleMain?.Board is { HasAim: true } board)
            board.CancelAim();
        _marblePreviewShowcaseActive = false;
        _marblePreviewPanel?.SetToggleVisible(true);
        SetMarblePreview(false);
        _marbleAccumulator = 0;
        _marbleLayoutActive = false;
        _marbleExitPending = false;
        _marbleRevealPreDelayPlayed = false;
        KillMarbleUiTweens();
        ApplyMarbleLayout(false);
        if (_phaseBannerRibbon != null)
            _phaseBannerRibbon.Visible = false;
        if (_phaseBanner != null)
            _phaseBanner.Visible = false;

        _endHandled = false;
        _lastFormationFrontSlot = -1;
        _formationShiftPending = false;
        // 回合回滚（包括第 2 回合后战败重试）同样会替换模拟器：每次都按回合数重绑引导，
        // 避免状态机停在 Failed 而覆盖层继续盖在已恢复的战斗上。
        _tutorialGuide ??= CombatTutorialGuide.CreateForStory(run.State.StoryId);
        _tutorialGuide.RebindForTurn(simulation.TurnNumber);
        _ui = CombatUiState.CreateLocal(simulation.PlayerTeam.Characters.Count);
        _animator?.Bind(this);
        SyncMarbleLayout(simulation);
        BindAllies(simulation);
        RebuildEnemies();

        if (isBattleRestart)
        {
            var initialEvents = simulation.Presentation.Drain()
                .Where(evt => evt is BattleMechanismDamageEvent ||
                    evt is PhaseChangedEvent { To: ECombatPhase.Victory or ECombatPhase.Defeat })
                .ToArray();
            SyncFromState();
            if (initialEvents.Length > 0 && _animator is not null)
            {
                _director.Enqueue(initialEvents);
                _ = PlayPendingAsync();
            }
            else
            {
                CheckBattleEnd();
            }
        }
        else
        {
            simulation.Presentation.Drain();
            SyncFromState();
            CheckBattleEnd();
        }
    }

    /// <summary>
    /// 调试面板直接改状态后的主动对账：刷新 C-Count / 渐强，并排空其直接写入的表现队列。
    /// 生产流程仍完全由战斗事件驱动，不在每帧轮询。
    /// </summary>
    public void SyncDebugState()
    {
        var simulation = Simulation;
        if (simulation is null)
            return;

        RefreshAllyCCounts(simulation);
        SetCrescendo(simulation.CrescendoLevel, simulation.LastPlayedCardCost);
        var events = simulation.Presentation.Drain();
        if (events.Count > 0)
            _director.Enqueue(events);
        if (_director.IsPlaying || RunUiController.IsPauseMenuOpen())
            return;

        _ = PlayPendingAsync();
    }

    /// <summary>按各角色独立的 C-Count 即时刷新脚下数值（弹珠 CP 触发期间调用）。</summary>
    private void RefreshAllyCCounts(CombatSimulation simulation)
    {
        var characters = simulation.PlayerTeam.Characters;
        var count = Math.Min(_allyPool.ActiveCount, characters.Count);
        for (var i = 0; i < count; i++)
        {
            // 逻辑层在 C 技结算后立即清零；表现队列里的 C 技尚未播放时保留旧值，
            // 否则脚下数字会在计算展示/高光开始前先消失。
            if (simulation.Marble.GetCCount(i) == 0 && HasPendingCSkill(i))
                continue;
            _allyPool.GetActive(i)?.SetCCount(simulation.Marble.GetCCount(i), characters[i].Element);
        }

        SyncMarbleCCountList(simulation);
    }

    /// <summary>保留所有队伍槽位，由列表隐藏零值，避免行号变化时将扫光移到别的角色。</summary>
    private void SyncMarbleCCountList(CombatSimulation simulation)
    {
        if (_marbleMain is null || !_marbleMain.ShowCCountList)
            return;

        var store = simulation.Definitions.Store;
        var characters = simulation.PlayerTeam.Characters;
        _ccountEntries.Clear();
        for (var i = 0; i < characters.Count; i++)
        {
            var cCount = simulation.Marble.GetCCount(i);
            var character = characters[i];
            _ccountEntries.Add(new MarbleCCountEntry(
                ResolveCharacter(store, character.DefinitionId),
                character.DefinitionId,
                character.Element,
                cCount));
        }

        _marbleMain.SetCCountEntries(_ccountEntries);
    }

    private bool HasPendingCSkill(int slotIndex)
    {
        static bool Matches(CombatPresentationEvent presentationEvent, int slot) =>
            presentationEvent is CSkillTriggeredEvent evt && evt.CharacterIndex == slot;

        if (_director.HasPending(evt => Matches(evt, slotIndex)))
            return true;
        return Simulation?.Presentation.Pending.Any(evt => Matches(evt, slotIndex)) == true;
    }

    /// <summary>
    /// 按回合轮值顺序重排 <see cref="_allyStage"/> 子节点位置：当回合轮值角色始终站在最前方（最右侧），
    /// 回合切换时原最前方角色自动换回最后方（最左侧），其余角色顺次前移。仅改视觉顺序，不改逻辑槽位。
    /// </summary>
    private void SyncAllyFormation(CombatSimulation simulation, bool animate)
    {
        if (_allyStage is null || _allyPool.ActiveCount <= 0)
            return;

        var count = _allyPool.ActiveCount;
        var frontSlot = simulation.NormalAttacks.ResolveSlotIndex(simulation);
        if (frontSlot < 0 || frontSlot >= count)
            return;

        var generation = _simulationGeneration;
        var shouldAnimate = animate && !_formationShiftPending &&
            _lastFormationFrontSlot >= 0 && _lastFormationFrontSlot != frontSlot;
        if (shouldAnimate)
        {
            _formationShiftPending = true;
            if (_formationOldPositions.Length < count)
                _formationOldPositions = new Vector2[count];
            for (var i = 0; i < count; i++)
                _formationOldPositions[i] = _allyPool.Items[i].GlobalPosition;
        }

        var order = CombatStageFormation.BuildVisualOrder(count, frontSlot);
        for (var pos = 0; pos < order.Length; pos++)
        {
            var slotIndex = order[pos];
            var ally = _allyPool.Items[slotIndex];
            if (ally.GetParent() == _allyStage)
                _allyStage.MoveChild(ally, pos);
        }

        _lastFormationFrontSlot = frontSlot;
        if (shouldAnimate)
        {
            _allyStage.QueueSort();
            Callable.From(() => AnimateFormationShift(_formationOldPositions, count, generation)).CallDeferred();
        }
    }

    private void AnimateFormationShift(Vector2[] oldPositions, int count, int generation)
    {
        if (generation != _simulationGeneration)
            return;
        _formationShiftPending = false;
        var total = Math.Min(Math.Min(count, oldPositions.Length), _allyPool.ActiveCount);
        for (var i = 0; i < total; i++)
        {
            var ally = _allyPool.Items[i];
            if (!GodotObject.IsInstanceValid(ally) || !UiJuice.CanAnimate(ally))
                continue;

            var delta = oldPositions[i] - ally.GlobalPosition;
            if (delta.LengthSquared() < 1f)
                continue;

            // OffsetTransformPosition 处于节点局部坐标系；FitScaleBox 缩放下需把全局位移折算回局部尺度，
            // 否则起手位置会偏离旧槽位（与 UnitTweens.MoveToAsync 的处理一致）。
            var canvasScale = ally.GetGlobalTransformWithCanvas().Scale;
            var scaleX = MathF.Abs(canvasScale.X) > 1e-4f ? canvasScale.X : 1f;
            var scaleY = MathF.Abs(canvasScale.Y) > 1e-4f ? canvasScale.Y : 1f;
            var localDelta = new Vector2(delta.X / scaleX, delta.Y / scaleY);

            UiJuice.EnsureVisualOffset(ally);
            ally.OffsetTransformPosition = localDelta;
            var tween = ally.CreateTween();
            tween.TweenProperty(
                ally,
                Control.PropertyName.OffsetTransformPosition.ToString(),
                Vector2.Zero,
                0.28f)
                .SetTrans(Tween.TransitionType.Cubic)
                .SetEase(Tween.EaseType.Out);
        }
    }

    /// <summary>全量按模拟器状态重绘；播放期间也会调用一次（锁输入后的禁用态）。</summary>
    private void SyncFromState()
    {
        var run = RunRuntime.Current;
        var simulation = run?.Simulation;
        if (run is null || simulation is null || _ui is null)
            return;

        var store = simulation.Definitions.Store;
        var characters = simulation.PlayerTeam.Characters;
        var inPlayerPhase = simulation.Phase == ECombatPhase.Player;
        var inMarblePhase = simulation.Phase == ECombatPhase.Marble;
        var inActionPhase = inPlayerPhase || inMarblePhase;
        SyncMarbleLayout(simulation);
        var turnStartPending = simulation.PendingTurnStartDiscard is not null;
        _itemSlots?.Bind(run.State.Items, store, inActionPhase && !_ui.InputLocked && !turnStartPending);
        var controlled = _ui.ControlledSlot;
        var pickingTarget = _ui.PendingMode == ECombatPendingMode.PickTarget;
        CardDto? pendingCard = pickingTarget && TryGetPendingCard(simulation, out var pc, out _) ? pc : null;

        _sharedHp?.SetValue(simulation.PlayerTeam.SharedHp, simulation.PlayerTeam.MaxHp);
        SetCrescendo(simulation.CrescendoLevel, simulation.LastPlayedCardCost);
        _tutorialGuide?.OnPhaseChanged(simulation.Phase);
        SyncTutorialOverlay();

        // 嘲讽标识（Run 规格 §14.2）：全队当前嘲讽值里最高的一组打 Crosshair（判定见 CombatTauntMarks）。
        var tauntMarks = CombatTauntMarks.Resolve(simulation);

        // 左栏：非当前操控的角色（按实际队伍规模动态池化，不写死 2 个替补位）。
        _benchSlots.Clear();
        for (var i = 0; i < characters.Count; i++)
        {
            if (i != controlled)
                _benchSlots.Add(i);
        }

        _memberPool.Sync(_benchSlots, (member, slotIndex, _) =>
        {
            var character = characters[slotIndex];
            // 释放按钮常驻：出牌 / 弹珠阶段、未锁输入、有权控制、未封印且有可释放档才可用。
            var canRelease = inActionPhase
                && !_ui.InputLocked
                && _ui.CanControl(slotIndex)
                && !character.IsSealed
                && CanReleaseSkill(simulation, character);

            member.Bind(
                slotIndex,
                character,
                ResolveCharacter(store, character.DefinitionId),
                _ui.CanControl(slotIndex),
                !_ui.InputLocked,
                CombatActionMarks.Resolve(simulation, slotIndex));
            member.SetTauntMark(slotIndex < tauntMarks.Length && tauntMarks[slotIndex]);
            member.SetSkillRelease(canRelease);
        });

        // 友方舞台：按实际队伍人数动态池化 + 高亮 + 嘲讽标识 + 回合站位轮换。
        _allyPool.Sync(characters, (ally, character, i) =>
        {
            ally.Bind(i, character, ResolveCharacter(store, character.DefinitionId), simulation.Marble.GetCCount(i));
            var targetable = pendingCard is not null &&
                CombatTargeting.IsLegalTarget(simulation, pendingCard, controlled, new CombatTargetRef(ECombatSide.Player, i));
            targetable |= PendingActiveTargetIsLegal(simulation, new CombatTargetRef(ECombatSide.Player, i));
            ally.SetHighlight(i == controlled, targetable);
            ally.SetTauntMark(i < tauntMarks.Length && tauntMarks[i]);
        });
        SyncAllyFormation(simulation, animate: true);

        // 敌方舞台：除数量外同时核对每个槽位绑定的 RuntimeId，确保 1→1 换波也能立即重绑节点。
        var enemies = simulation.EnemyTeam.Enemies;
        var enemiesMismatch = _enemyPool.ActiveCount != enemies.Count;
        if (!enemiesMismatch)
        {
            for (var i = 0; i < _enemyPool.ActiveCount; i++)
            {
                if (!string.Equals(_enemyPool.Items[i].BoundRuntimeId, enemies[i].RuntimeId, StringComparison.Ordinal))
                {
                    enemiesMismatch = true;
                    break;
                }
            }
        }
        if (enemiesMismatch)
            RebuildEnemies();

        var enemyTauntMarks = CombatTauntMarks.ResolveEnemies(simulation);
        IReadOnlyList<int> legalFocusTargets = inMarblePhase ? simulation.LegalMarbleFocusTargets() : [];
        var pickingActiveTarget = _ui.PendingMode == ECombatPendingMode.PickActiveTarget;
        for (var i = 0; i < _enemyPool.ActiveCount; i++)
        {
            var enemy = _enemyPool.Items[i];
            enemy.Refresh();
            var targetable = pendingCard is not null &&
                CombatTargeting.IsLegalTarget(simulation, pendingCard, controlled, new CombatTargetRef(ECombatSide.Enemy, i));
            targetable |= PendingActiveTargetIsLegal(simulation, new CombatTargetRef(ECombatSide.Enemy, i));
            // 弹珠阶段：未在选主动技目标时，仅符合嘲讽 / 免疫约束的敌人才可点击切换聚焦；选主动技目标期间不高亮非法敌人。
            if (inMarblePhase && !pickingActiveTarget)
                targetable = legalFocusTargets.Contains(i);
            enemy.SetTargetable(targetable && !_ui.InputLocked);
            enemy.SetMarbleFocused(inMarblePhase && i == simulation.MarbleFocusedEnemyIndex);
            enemy.SetTauntMark(i < enemyTauntMarks.Length && enemyTauntMarks[i]);
        }

        // 右栏：充能球。
        _orbs?.SetInputLocked(_ui.InputLocked || !inPlayerPhase || turnStartPending);
        _orbs?.Bind(
            simulation.Orbs.Queue,
            id => store.TryGetOrbType(id, out var orb) ? orb : null,
            characterIndex => ResolveCharacterName(simulation, store, characterIndex));

        // 弹珠盘面只刷新当前可见面板，避免对隐藏面板做冗余格式化与重绘。
        if (_marble?.Visible == true && !inMarblePhase)
            _marble.Bind(simulation.Marble);
        if (_marblePreview?.Visible == true)
            _marblePreviewPanel?.Bind(simulation.Marble);
        if (_marbleMain?.Visible == true)
            _marbleMain.Bind(simulation.Marble);
        SyncMarbleCCountList(simulation);

        // 队伍手牌：按实际非空手牌总数动态池化，兼容任意手牌上限扩展。
        if (inPlayerPhase && simulation.PendingTurnStartDiscard is { } turnStartDiscard && !_ui.IsTurnStartDiscard)
        {
            var totalHandCards = simulation.PlayerTeam.CardPiles.HandCount;
            _discardPlan = null;
            _discardTargets = [];
            _ui.BeginDiscard(
                Math.Min(turnStartDiscard.MinCount, totalHandCards),
                Math.Min(turnStartDiscard.MaxCount, totalHandCards), turnStart: true);
        }
        _handEntries.Clear();
        var discarding = _ui.PendingMode == ECombatPendingMode.PickDiscard;
        for (var i = 0; i < characters.Count; i++)
        {
            var owner = characters[i];
            var ownerName = ResolveCharacterName(simulation, store, i);
            var interactable = inPlayerPhase && _ui.CanSelectHandCard(owner.IsSealed, _ui.IsTurnStartDiscard || _discardPlan?.Owners.Contains(i) == true);
            for (var j = 0; j < owner.HandSlots.Count; j++)
            {
                var slot = owner.HandSlots[j];
                if (slot.IsEmpty)
                    continue;

                var card = slot.CardId is not null && store.TryGetCard(slot.CardId, out var definition) ? definition : null;
                var choice = new HandCardChoice(i, slot.RuntimeInstanceId ?? "");
                var pending = discarding ? _ui.DiscardCards.Contains(choice) : _ui.PendingCard == choice;
                int? effectiveCost = null;
                Color? synergyColor = null;
                if (card is not null)
                {
                    var costInfo = CardCostCalculator.EvaluateHandCard(
                        simulation, i, slot, card, interactable && !discarding);
                    effectiveCost = costInfo.EffectiveCost;
                    synergyColor = costInfo.Synergy switch
                    {
                        EHandCardSynergy.CrescendoContinuation => KemoPalette.Accent,
                        EHandCardSynergy.CostReduced => KemoPalette.Heal,
                        _ => null,
                    };
                }
                _handEntries.Add(new HandRenderEntry(i, j, slot.RuntimeInstanceId, card, pending, interactable, ownerName, effectiveCost, synergyColor));
            }
        }

        _handPool.Sync(_handEntries, (hand, entry, _) =>
            hand.Bind(entry.OwnerIndex, entry.SlotIndex, entry.RuntimeId, entry.Card, entry.Pending, entry.Interactable, entry.OwnerName, entry.EffectiveCost, simulation, entry.SynergyColor));
        UpdateAllyEnergyPreviews(simulation);

        // 底栏。
        _deck?.SetCount(simulation.PlayerTeam.CardPiles.DrawPile.Count);
        _grave?.SetCount(simulation.PlayerTeam.CardPiles.Graveyard.Count);
        if (TryGetControlledCharacter(simulation, out var actor))
        {
            var canAct = inActionPhase && !_ui.InputLocked && _ui.CanControl(controlled) && !actor.IsSealed;
            _actor?.Bind(actor, ResolveCharacter(store, actor.DefinitionId), CombatActionMarks.Resolve(simulation, controlled));
            _actor?.SetSkillRelease(canAct && CanReleaseSkill(simulation, actor));

            if (_btnPlayConfirm != null)
            {
                _btnPlayConfirm.Visible = discarding && !inMarblePhase;
                var confirmKey = !_ui.IsTurnStartDiscard ? "UI_COMBAT_DISCARD_CONFIRM"
                    : _ui.DiscardMinimum == 0 && _ui.DiscardCards.Count == 0
                        ? "UI_COMBAT_TURN_DISCARD_SKIP" : "UI_COMBAT_TURN_DISCARD_CONFIRM";
                _btnPlayConfirm.Text = Localization.Tr(confirmKey);
                _btnPlayConfirm.Disabled = _ui.InputLocked || (!_ui.IsTurnStartDiscard && !canAct) || !CanConfirmDiscard();
            }
        }

        if (_btnConfirm != null && !inMarblePhase)
        {
            _btnConfirm.Text = Localization.Tr("UI_COMBAT_END_TURN");
            _btnConfirm.Disabled = !inPlayerPhase || _ui.InputLocked || _ui.HasPending;
        }

        if (_lblHint != null && !inMarblePhase)
        {
            var hintKey = _ui.InputLocked ? "UI_COMBAT_HINT_PLAYING" : _ui.PendingMode switch
            {
                ECombatPendingMode.PickDiscard when _ui.IsTurnStartDiscard => "UI_COMBAT_HINT_TURN_DISCARD",
                ECombatPendingMode.PickDiscard => "UI_COMBAT_HINT_PICK_DISCARD",
                ECombatPendingMode.PickTarget => "UI_COMBAT_HINT_PICK_TARGET",
                ECombatPendingMode.PickActiveTarget => "UI_COMBAT_HINT_PICK_ACTIVE_TARGET",
                _ => "",
            };
            _lblHint.Visible = hintKey.Length > 0;
            _lblHint.Text = _ui.PendingMode == ECombatPendingMode.PickDiscard && !_ui.InputLocked
                ? string.Format(Localization.Tr(hintKey), _ui.DiscardMinimum, _ui.DiscardMaximum,
                    _ui.DiscardCards.Count, simulation.PendingTurnStartDiscard?.DrawMultiplier)
                : hintKey.Length > 0 ? Localization.Tr(hintKey) : "";
        }

        if (inMarblePhase)
        {
            var pickingAlly = _ui.PendingMode == ECombatPendingMode.PickActiveTarget && Enumerable.Range(0, characters.Count).Any(i => PendingActiveTargetIsLegal(simulation, new CombatTargetRef(ECombatSide.Player, i)));
            if (_marbleMain != null) _marbleMain.Visible = !pickingAlly;
            RefreshMarbleControls(simulation);
        }

        if (_btnPause != null)
            _btnPause.Disabled = false;
    }

    /// <summary>
    /// 只刷「能不能点」：锁输入时禁掉手牌 / 目标 / 确定 / 触发球并显示结算中提示，不重绑任何数据
    /// （数据由动画逐条推进，播完再 <see cref="SyncFromState"/>）。
    /// </summary>
    private void RefreshInteractivity()
    {
        var simulation = Simulation;
        if (simulation is null || _ui is null)
            return;

        var locked = _ui.InputLocked;
        _itemSlots?.SetEnabled(!locked && simulation.Phase is ECombatPhase.Player or ECombatPhase.Marble);
        _marbleMain?.SetInputLocked(locked);
        for (var i = 0; i < _handPool.ActiveCount; i++)
            _handPool.Items[i].SetPending(false);
        for (var i = 0; i < _enemyPool.ActiveCount; i++)
            _enemyPool.Items[i].SetTargetable(false);
        for (var i = 0; i < _allyPool.ActiveCount; i++)
            _allyPool.Items[i].SetHighlight(i == _ui.ControlledSlot, targetable: false);
        for (var i = 0; i < _memberPool.ActiveCount; i++)
        {
            var member = _memberPool.Items[i];
            member.Modulate = member.Modulate with { A = locked ? 0.6f : 1f };
            if (locked)
                member.SetSkillRelease(false);
        }

        if (locked)
            _actor?.SetSkillRelease(false);
        _orbs?.SetInputLocked(locked);

        if (_btnConfirm != null)
            _btnConfirm.Disabled = locked;
        if (_btnPlayConfirm != null)
        {
            if (simulation.Phase == ECombatPhase.Marble)
            {
                _btnPlayConfirm.Visible = true;
                _btnPlayConfirm.Disabled = locked;
            }
            else
            {
                _btnPlayConfirm.Visible = false;
            }
        }

        if (_lblHint != null)
        {
            _lblHint.Visible = locked;
            _lblHint.Text = locked ? Localization.Tr("UI_COMBAT_HINT_PLAYING") : "";
        }
    }

    private static CharacterDto? ResolveCharacter(GameDefinitionStore store, string definitionId) =>
        store.TryGetCharacter(definitionId, out var definition) ? definition : null;

    private void SyncTutorialOverlay()
    {
        if (_tutorialOverlay == null)
            return;

        if (_tutorialGuide is not { IsActive: true })
        {
            _tutorialOverlay.Visible = false;
            return;
        }

        _tutorialOverlay.ApplyState(_tutorialGuide.BuildViewState());
    }

    private static void OnTutorialRetryRequested() => RunRuntime.RetryTutorialBattle();

    private static bool CanAnyOtherSlotPlay(CombatSimulation simulation, int excludedSlot)
    {
        for (var i = 0; i < simulation.PlayerTeam.Characters.Count; i++)
        {
            if (i != excludedSlot && CanSlotPlayAnyCard(simulation, i))
                return true;
        }

        return false;
    }

    private static bool CanSlotPlayAnyCard(CombatSimulation simulation, int slotIndex)
    {
        if (slotIndex < 0 || slotIndex >= simulation.PlayerTeam.Characters.Count)
            return false;

        var character = simulation.PlayerTeam.Characters[slotIndex];
        if (character.IsSealed)
            return false;

        var store = simulation.Definitions.Store;
        foreach (var handSlot in character.HandSlots)
        {
            if (handSlot.IsEmpty || handSlot.CardId is null || handSlot.RuntimeInstanceId is null ||
                !store.TryGetCard(handSlot.CardId, out var card))
                continue;

            // 与出牌状态机同一校验口径；随机目标会消耗战斗随机流，UI 只读检查时按费用判定处理。
            if (card.TargetScope == ETargetScope.RandomN)
            {
                if (card.CostType is (ECostType.None or ECostType.Energy) &&
                    CardCostCalculator.Compute(simulation, slotIndex, handSlot, card) <= character.AvailableEnergy)
                    return true;
                continue;
            }

            IReadOnlyList<CombatTargetRef> targets = [];
            if (CombatTargeting.RequiresExplicitTarget(card))
            {
                var legal = CombatTargeting.CollectLegalTargetsForScope(simulation, card.TargetSide, card.TargetScope, slotIndex);
                if (legal.Count > 0)
                    targets = [legal[0]];
            }

            var command = new PlayCardCommand(slotIndex, handSlot.SlotIndex, targets, handSlot.RuntimeInstanceId);
            var validation = CombatCommandValidator.ValidateCardPlay(
                simulation, command, out _, out _, out _, out _, out _);
            if (validation.Success)
                return true;
        }

        return false;
    }

    /// <summary>把已标记卡 id 列表翻译成卡定义（缺定义的 id 跳过——内容被剔除时不留空洞）。</summary>
    #endregion
}