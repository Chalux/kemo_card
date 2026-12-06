using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Global;
using KemoCard.Mod.Global.Ui;
using KemoCard.Mod.Global.Ui.Themes;
using KemoCard.Mod.Global.Ui.Toast;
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
    [Export] private OrbQueueCmp? _orbs;
    [Export] private ActorInfoCmp? _actor;
    [Export] private CardPileCmp? _deck;
    [Export] private Container? _hand;
    [Export] private Control? _handSpacer;
    [Export] private PackedScene? _handSlotScene;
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
    [Export] private Label? _phaseBanner;
    [Export] private CombatAnimator? _animator;
    [Export] private MarblePanelCmp? _marble;
    [Export] private MarblePanelCmp? _marbleMain;
    [Export] private Control? _combatLayout;
    [Export] private Control? _marblePreview;
    [Export] private MarblePanelCmp? _marblePreviewPanel;
    [Export] private TextureRect? _stageBackground;
    [Export] private RunBackdropSet? _backdrops;

    private readonly CombatPresentationDirector _director = new();
    private readonly UiNodePool<PartyMemberCmp> _memberPool = new();
    private readonly UiNodePool<AllyUnitCmp> _allyPool = new();
    private readonly UiNodePool<HandSlotCmp> _handPool = new();
    private readonly UiNodePool<EnemyUnitCmp> _enemyPool = new();

    private CombatUiState? _ui;
    private bool _endHandled;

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
            onCreated: enemy => enemy.Clicked = OnEnemyTargetClicked,
            onReset: enemy =>
            {
                enemy.SetTargetable(false);
                enemy.SetMarbleMarked(false);
                enemy.SetTauntMark(false);
                enemy.HpBar?.ClearMarbleForecast();
            });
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
        _memberPool.ForEach(WireMemberCallbacks);
        if (_actor != null)
            _actor.ReleaseRequested = () => OnReleaseSkillRequested(_ui?.ControlledSlot ?? -1);
        _allyPool.ForEach(ally => ally.Clicked = OnAllyTargetClicked);
        _handPool.ForEach(WireHandCallbacks);
        _enemyPool.ForEach(enemy => enemy.Clicked = OnEnemyTargetClicked);
        if (_dropSurface is { } surface)
        {
            surface.SetDragForwarding(default, Callable.From<Vector2, Variant, bool>(PreviewDrop),
                Callable.From<Vector2, Variant>(DropCard));
            Bind(() => surface.Draw += DrawCardAim, () => surface.Draw -= DrawCardAim);
        }

        var run = RunRuntime.Current;
        if (run is not null)
        {
            var listener = run.State.OnRunPhaseChanged((_, _) => OnRunPhaseChanged(), this);
            Binder.Add(listener.Off);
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
        _enemyPool.ForEach(enemy => enemy.Clicked = null);
        KillMarbleUiTweens();
        _director.Clear();
        _lastFormationFrontSlot = -1;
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
        if (_stageBackground is not null)
            _stageBackground.Texture = _backdrops?.GetBattle(simulation.Battle?.Id);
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
        _marbleExitPending = false;
        ApplyMarbleLayout(false);
        _director.Clear();
        KillMarbleUiTweens();
    }

    private void OnRunPhaseChanged()
    {
        var run = RunRuntime.Current;
        if (run is null || !run.State.Phase.IsCombatPhase())
        {
            Close();
            return;
        }

        SyncFromState();
    }

    /// <summary>ESC：弹珠阶段先取消瞄准；有待出牌先取消；否则开 / 关系统菜单。两者都吃掉事件，不穿透到下层 RunMainWin。</summary>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (RunRuntime.Current is null)
            return;

        var simulation = Simulation;
        if (simulation?.Phase == ECombatPhase.Marble &&
            !RunUiController.IsCombatCovered() &&
            _marbleMain?.Board is { Interactive: true } marbleBoard)
        {
            // 右键在盘面外也要能取消瞄准；盘面内的右键由 MarbleBoardCmp 自己吃掉。
            if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true } && marbleBoard.HasAim)
            {
                GetViewport().SetInputAsHandled();
                marbleBoard.CancelAim();
                return;
            }

            if (@event.IsActionPressed("ui_cancel") && marbleBoard.HasAim)
            {
                GetViewport().SetInputAsHandled();
                marbleBoard.CancelAim();
                return;
            }
        }

        if (!@event.IsActionPressed("ui_cancel"))
            return;

        GetViewport().SetInputAsHandled();
        if (_marblePreview?.Visible == true)
        {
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

    #endregion

    #region 弹珠阶段（固定步长 / 布局 / 输入）

    /// <summary>
    /// 固定步长累加器：只在弹珠阶段推进 <see cref="CombatSimulation.StepMarble"/>（1/60s 物理步）。
    /// 暂停菜单打开、界面不可见或表现播放锁输入时停表。相位切走后自动推进自动相位并播放表现事件。
    /// </summary>
    public override void _Process(double delta)
    {
        var simulation = Simulation;
        if (simulation is null || _ui is null)
            return;

        SyncMarbleLayout(simulation);
        // 待选目标 / 弃牌与战斗内模态（消耗品、确认框、调试面板等）打开期间停表：
        // 否则最后一颗球会在弹窗背后跑完普攻、敌方回合，相位推进后玩家仍在操作旧回合的弹窗。
        if (simulation.Phase != ECombatPhase.Marble || _ui.InputLocked || _ui.HasPending ||
            RunUiController.IsCombatCovered())
            return;
        if (!IsVisibleInTree() || RunUiController.IsPauseMenuOpen())
            return;

        var before = (simulation.Marble.Count, simulation.Marble.HealCount, simulation.Marble.ActiveBalls.Count);
        // 2× 倍速仅加速场上球飞行物理，无球瞄准期按 1× 推进提前结束倒计时。
        var speed = simulation.Marble.ActiveBalls.Count > 0 ? _marbleSpeed : 1;
        // 顿帧：大额命中 / 合并时盘面表现层短暂放慢物理推进速率（只改变实时节奏，不改变任何物理结果）。
        var hitStopScale = _marbleMain?.Board?.Fx.TimeScale ?? 1f;
        _marbleAccumulator += Math.Clamp(delta, 0d, 0.25d) * speed * hitStopScale;
        var steps = 0;
        _marbleStepEvents.Clear();
        while (_marbleAccumulator >= MarbleStepSeconds && steps < MarbleMaxStepsPerFrame)
        {
            _marbleAccumulator -= MarbleStepSeconds;
            steps++;
            simulation.StepMarble(_marbleStepEvents);
            if (simulation.Phase != ECombatPhase.Marble)
                break;
        }

        if (_marbleStepEvents.Count > 0)
            _marbleMain?.OnMarbleStepEvents(_marbleStepEvents);

        if (steps >= MarbleMaxStepsPerFrame && _marbleAccumulator >= MarbleStepSeconds)
            _marbleAccumulator = 0;

        if (simulation.Phase != ECombatPhase.Marble)
        {
            // 队列与场上球清空（或提前结束）后由模拟器切到 CardExecution：
            // 先把普攻 / 敌方等自动相位一次推完，让结算事件进入表现日志，再决定盘面布局
            // （有结算过场时要保留主盘面作为背景），最后统一播放期间记录的表现事件。
            _marbleAccumulator = 0;
            simulation.AdvanceAutomaticPhases();
            SyncMarbleLayout(simulation);
            _ = PlayPendingAsync();
            return;
        }

        if (before != (simulation.Marble.Count, simulation.Marble.HealCount, simulation.Marble.ActiveBalls.Count))
        {
            // 球位移由盘面自行重绘；计数、回收或时限改变时更新伤害预览与操作。
            _marbleMain?.Bind(simulation.Marble);
            RefreshMarbleControls(simulation);
        }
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

    /// <summary>表现日志里是否还有未播放的弹珠结算揭示事件（决定是否延迟收起主盘面）。</summary>
    private static bool HasPendingSettlementReveal(CombatSimulation simulation) =>
        simulation.Presentation.Pending.Any(IsMarbleSettlementReveal);

    private static bool IsMarbleSettlementReveal(CombatPresentationEvent presentationEvent) =>
        presentationEvent is MarbleSettlementRevealEvent or MarbleHealSettlementRevealEvent;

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
            // 离开弹珠阶段时立刻清掉敌人 ◎ 标记与双方血条 → 预测。
            _sharedHp?.ClearMarbleForecast();
            for (var i = 0; i < _enemyPool.ActiveCount; i++)
            {
                var enemy = _enemyPool.Items[i];
                enemy.SetMarbleMarked(false);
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
        var forecast = simulation.NormalAttacks.PreviewMarbles(simulation, simulation.Marble.Count, simulation.MarbleMarkedEnemyIndex);
        var forecastByEnemy = new Dictionary<int, float>(forecast.Allocations.Count);
        foreach (var allocation in forecast.Allocations)
            forecastByEnemy[allocation.EnemyIndex] = allocation.RemainingHealth;
        for (var i = 0; i < _enemyPool.ActiveCount; i++)
        {
            var hpBar = _enemyPool.Items[i].HpBar;
            if (hpBar is null)
                continue;

            if (forecastByEnemy.TryGetValue(i, out var remainingHealth))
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

        var result = simulation.TryApply(command);
        if (!result.Success)
        {
            ToastService.Show("UI_COMBAT_COMMAND_FAILED", result.Error is null ? "" : Localization.Tr(result.Error));
        }
        else
        {
            // 自动推进普攻和敌方行动，再统一播放表现事件。
            simulation.AdvanceAutomaticPhases();
            // 相位可能刚切到 / 切出弹珠阶段：布局立即跟随，不等待动画播完。
            SyncMarbleLayout(simulation);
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
        SetInputLocked(true);
        RefreshInteractivity();
        await _director.PlayAsync(_animator);
        // 播放期间界面可能已被关闭销毁（战斗结束 / 调试面板结束战斗）：对已释放节点对账会抛异常。
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree())
            return;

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
        if (sim is null || _ui is null || _ui.InputLocked ||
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
        if (!_ui.CanSelectHandCard(character.IsSealed, _discardPlan?.Owners.Contains(characterIndex) == true))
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

        var command = new CastActiveSkillCommand(_ui.ControlledSlot, _discardTargets, DiscardCards: _ui.DiscardCards);
        ClearPendingState();
        ApplyCommand(command);
    }

    private void OnAllyTargetClicked(int slotIndex) =>
        OnTargetPicked(new CombatTargetRef(ECombatSide.Player, slotIndex));

    private bool CanConfirmDiscard() => _ui is { CanConfirmDiscard: true } &&
        _discardPlan?.TryAssign(_ui.DiscardCards, out _) == true;

    private void OnEnemyTargetClicked(int enemyIndex)
    {
        // 弹珠阶段点敌人 = 切换本轮 Count 分配标记；正在选主动技目标时仍走选目标。
        if (Simulation?.Phase == ECombatPhase.Marble && _ui?.PendingMode != ECombatPendingMode.PickActiveTarget)
        {
            ApplyCommand(new MarkMarbleTargetCommand(enemyIndex));
            return;
        }

        OnTargetPicked(new CombatTargetRef(ECombatSide.Enemy, enemyIndex));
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
    private void SetMarblePreview(bool open)
    {
        if (_marblePreview is null || _marblePreview.Visible == open)
            return;

        if (open && (_ui?.InputLocked != false || Simulation?.Phase != ECombatPhase.Player))
            return;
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
            _marblePreviewPanel?.Bind(Simulation?.Marble);
            if (_marblePreviewPanel is not null && IsInsideTree())
                _marblePreviewTween = MarbleUiMotion.PlaySheetEnter(_marblePreviewPanel, previewScrim, offsetY: 30f, duration: 0.34f);
        }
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
            ally.Bind(i, character, ResolveCharacter(store, character.DefinitionId)));
        SyncAllyFormation(simulation, animate: false);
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

        var shouldAnimate = animate && _lastFormationFrontSlot >= 0 && _lastFormationFrontSlot != frontSlot;
        Vector2[]? oldPositions = null;
        if (shouldAnimate)
        {
            oldPositions = new Vector2[count];
            for (var i = 0; i < count; i++)
                oldPositions[i] = _allyPool.Items[i].GlobalPosition;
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

        if (shouldAnimate && oldPositions is not null)
        {
            _allyStage.QueueSort();
            Callable.From(() => AnimateFormationShift(oldPositions)).CallDeferred();
        }
    }

    private void AnimateFormationShift(Vector2[] oldPositions)
    {
        var count = Math.Min(oldPositions.Length, _allyPool.ActiveCount);
        for (var i = 0; i < count; i++)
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
        _itemSlots?.Bind(run.State.Items, store, inActionPhase && !_ui.InputLocked);
        var controlled = _ui.ControlledSlot;
        var pickingTarget = _ui.PendingMode == ECombatPendingMode.PickTarget;
        CardDto? pendingCard = pickingTarget && TryGetPendingCard(simulation, out var pc, out _) ? pc : null;

        _sharedHp?.SetValue(simulation.PlayerTeam.SharedHp, simulation.PlayerTeam.MaxHp);

        // 嘲讽标识（Run 规格 §14.2）：全队当前嘲讽值里最高的一组打 Crosshair（判定见 CombatTauntMarks）。
        var tauntMarks = CombatTauntMarks.Resolve(simulation);

        // 左栏：非当前操控的角色（按实际队伍规模动态池化，不写死 2 个替补位）。
        var benchSlots = new List<int>(Math.Max(0, characters.Count - 1));
        for (var i = 0; i < characters.Count; i++)
        {
            if (i != controlled)
                benchSlots.Add(i);
        }

        _memberPool.Sync(benchSlots, (member, slotIndex, _) =>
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
            ally.Bind(i, character, ResolveCharacter(store, character.DefinitionId));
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
        IReadOnlyList<int> legalMarks = inMarblePhase ? simulation.LegalMarbleMarks() : [];
        var pickingActiveTarget = _ui.PendingMode == ECombatPendingMode.PickActiveTarget;
        for (var i = 0; i < _enemyPool.ActiveCount; i++)
        {
            var enemy = _enemyPool.Items[i];
            enemy.Refresh();
            var targetable = pendingCard is not null &&
                CombatTargeting.IsLegalTarget(simulation, pendingCard, controlled, new CombatTargetRef(ECombatSide.Enemy, i));
            targetable |= PendingActiveTargetIsLegal(simulation, new CombatTargetRef(ECombatSide.Enemy, i));
            // 弹珠阶段：未在选主动技目标时，仅符合嘲讽 / 免疫约束的敌人才可点击切换标记；选主动技目标期间不高亮非法敌人。
            if (inMarblePhase && !pickingActiveTarget)
                targetable = legalMarks.Contains(i);
            enemy.SetTargetable(targetable && !_ui.InputLocked);
            enemy.SetMarbleMarked(inMarblePhase && i == simulation.MarbleMarkedEnemyIndex);
            enemy.SetTauntMark(i < enemyTauntMarks.Length && enemyTauntMarks[i]);
        }

        // 右栏：充能球。
        _orbs?.SetInputLocked(_ui.InputLocked || !inPlayerPhase);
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

        // 队伍手牌：按实际非空手牌总数动态池化，兼容任意手牌上限扩展。
        var handEntries = new List<(int OwnerIndex, int SlotIndex, string? RuntimeId, CardDto? Card, bool Pending, bool Interactable, string OwnerName, int? EffectiveCost)>();
        var discarding = _ui.PendingMode == ECombatPendingMode.PickDiscard;
        for (var i = 0; i < characters.Count; i++)
        {
            var owner = characters[i];
            var ownerName = ResolveCharacterName(simulation, store, i);
            var interactable = inPlayerPhase && _ui.CanSelectHandCard(owner.IsSealed, _discardPlan?.Owners.Contains(i) == true);
            for (var j = 0; j < owner.HandSlots.Count; j++)
            {
                var slot = owner.HandSlots[j];
                if (slot.IsEmpty)
                    continue;

                var card = slot.CardId is not null && store.TryGetCard(slot.CardId, out var definition) ? definition : null;
                var choice = new HandCardChoice(i, slot.RuntimeInstanceId ?? "");
                var pending = discarding ? _ui.DiscardCards.Contains(choice) : _ui.PendingCard == choice;
                var effectiveCost = card is not null ? CardCostCalculator.Compute(simulation, i, slot, card) : (int?)null;
                handEntries.Add((i, j, slot.RuntimeInstanceId, card, pending, interactable, ownerName, effectiveCost));
            }
        }

        _handPool.Sync(handEntries, (hand, entry, _) =>
            hand.Bind(entry.OwnerIndex, entry.SlotIndex, entry.RuntimeId, entry.Card, entry.Pending, entry.Interactable, entry.OwnerName, entry.EffectiveCost));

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
                _btnPlayConfirm.Text = Localization.Tr("UI_COMBAT_DISCARD_CONFIRM");
                _btnPlayConfirm.Disabled = !canAct || !CanConfirmDiscard();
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
                ECombatPendingMode.PickDiscard => "UI_COMBAT_HINT_PICK_DISCARD",
                ECombatPendingMode.PickTarget => "UI_COMBAT_HINT_PICK_TARGET",
                ECombatPendingMode.PickActiveTarget => "UI_COMBAT_HINT_PICK_ACTIVE_TARGET",
                _ => "",
            };
            _lblHint.Visible = hintKey.Length > 0;
            _lblHint.Text = _ui.PendingMode == ECombatPendingMode.PickDiscard && !_ui.InputLocked
                ? string.Format(Localization.Tr(hintKey), _ui.DiscardMinimum, _ui.DiscardMaximum, _ui.DiscardCards.Count)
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

    /// <summary>把已标记卡 id 列表翻译成卡定义（缺定义的 id 跳过——内容被剔除时不留空洞）。</summary>
    #endregion

    #region ICombatStageView

    int ICombatStageView.ControlledSlot => _ui?.ControlledSlot ?? 0;

    int ICombatStageView.AllyCount => _allyPool.ActiveCount;

    public AllyUnitCmp? GetAllyUnit(int slotIndex) => _allyPool.GetActive(slotIndex);

    public EnemyUnitCmp? GetEnemyUnit(int enemyIndex) => _enemyPool.GetActive(enemyIndex);

    HpBarCmp? ICombatStageView.SharedHpBar => _sharedHp;

    public HandSlotCmp? GetHandSlot(int characterIndex, int slotIndex) =>
        _handPool.FindActive(hand => hand.HasCard && hand.CharacterIndex == characterIndex && hand.SlotIndex == slotIndex);

    ActorInfoCmp? ICombatStageView.ActorInfo => _actor;

    OrbQueueCmp? ICombatStageView.OrbQueue => _orbs;

    public BuffListCmp? GetBuffList(BuffHolderRef holder)
    {
        if (holder.Target.Side == ECombatSide.Enemy)
            return GetEnemyUnit(holder.Target.Index)?.BuffList;

        if (_ui is null || holder.Target.Index != _ui.ControlledSlot)
            return null;

        return _actor?.BuffList;
    }

    Control ICombatStageView.FxLayer => _fxLayer ?? this;

    Vector2 ICombatStageView.GraveyardGlobalCenter =>
        _grave is null ? GlobalPosition + Size / 2f : _grave.GlobalPosition + _grave.Size / 2f;

    public DamageNumberCmp? SpawnDamageNumber()
    {
        if (_damageNumberScene?.Instantiate() is not DamageNumberCmp number)
            return null;

        (_fxLayer ?? this).AddChild(number);
        return number;
    }

    public WaterBubbleCmp? SpawnWaterBubble()
    {
        if (_waterBubbleScene?.Instantiate() is not WaterBubbleCmp bubble)
            return null;

        (_fxLayer ?? this).AddChild(bubble);
        return bubble;
    }

    public async Task ShowPhaseBannerAsync(string text, float duration)
    {
        if (_phaseBanner is null)
            return;

        _phaseBanner.Text = text;
        _phaseBanner.Visible = true;
        _phaseBanner.Modulate = _phaseBanner.Modulate with { A = 0f };
        await UnitTweens.FadeAsync(_phaseBanner, 1f, duration * 0.25f);
        await UnitTweens.WaitAsync(this, duration * 0.5f);
        await UnitTweens.FadeAsync(_phaseBanner, 0f, duration * 0.25f);
        if (GodotObject.IsInstanceValid(_phaseBanner))
            _phaseBanner.Visible = false;
    }

    public Task PlayMarbleHealSettlementRevealAsync(MarbleHealSettlementRevealEvent evt) =>
        PlayMarbleSettlementRevealCoreAsync(
            // 此时 Marble.Count/HealCount 可能已被下一回合的 BeginTurn 清零：显示用本轮结算快照。
            Simulation?.NormalAttacks.LastMarbleSettlement?.TotalCount ?? 0,
            evt.TotalHealCount,
            isHeal: true,
            (fx, fromGlobal, sfx) => fx.PlayHealAsync(fromGlobal, evt, sfx));

    public Task PlayMarbleSettlementRevealAsync(MarbleSettlementRevealEvent evt) =>
        PlayMarbleSettlementRevealCoreAsync(
            evt.TotalCount,
            Simulation?.NormalAttacks.LastMarbleHealSettlement?.TotalHealCount ?? 0,
            isHeal: false,
            (fx, fromGlobal, sfx) => fx.PlayAsync(fromGlobal, evt, sfx));

    private async Task PlayMarbleSettlementRevealCoreAsync(
        int count,
        int healCount,
        bool isHeal,
        Func<MarbleSettlementFxCmp, Vector2, AudioStreamPlayer?, Task> playFx)
    {
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree())
            return;

        // 结算过场期间主盘面会保留作背景：优先在可见的主盘面上暂留本轮最终 Count / HealCount。
        // 同回合连播治疗 + 普攻两段过场时，只在第一段前等待 MarbleSettlementPreDelay，第二段紧接开播。
        var sourcePanel = _marbleMain is { Visible: true } && _marbleMain.Modulate.A > 0.5f
            ? _marbleMain
            : _marble is { Visible: true } && _marble.Modulate.A > 0.5f
                ? _marble
                : null;
        sourcePanel?.ShowSettlementCount(count, healCount, isHeal);
        if (!_marbleRevealPreDelayPlayed)
        {
            _marbleRevealPreDelayPlayed = true;
            await UnitTweens.WaitAsync(this, CombatAnimationTiming.MarbleSettlementPreDelay);
            if (!GodotObject.IsInstanceValid(this) || !IsInsideTree())
                return;
        }

        var layer = _fxLayer ?? this;
        var fromGlobal = sourcePanel is { Size.X: > 1f, Size.Y: > 1f }
            ? sourcePanel.StatsGlobalCenter
            : layer.GetGlobalTransform() * new Vector2(layer.Size.X * 0.88f, layer.Size.Y * 0.24f);

        // 主盘面保留时它的层（MarbleMainLayer）z_index 高于 FxLayer，过场必须抬到盘面之上。
        if (_marbleSettlementFxScene?.Instantiate() is not MarbleSettlementFxCmp fx)
        {
            // 兜底：过场资源缺失且队列里没有后续揭示事件时收起主盘面。
            if (_marbleExitPending && !_director.HasPending(IsMarbleSettlementReveal))
                ApplyMarbleLayout(false);

            return;
        }

        fx.ZIndex = MarbleSettlementFxZIndex;
        _marbleSettlementFx = fx;
        layer.AddChild(fx);
        await playFx(fx, fromGlobal, sourcePanel?.SfxPlayer ?? _marbleMain?.SfxPlayer ?? _marble?.SfxPlayer);
        if (ReferenceEquals(_marbleSettlementFx, fx))
            _marbleSettlementFx = null;
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree())
            return;

        // 全部结算揭示过场都播完后，才收起主盘面并切回出牌布局。
        if (_marbleExitPending && !_director.HasPending(IsMarbleSettlementReveal))
            ApplyMarbleLayout(false);
    }

    public void RebuildEnemies()
    {
        var simulation = Simulation;
        if (simulation is null)
            return;

        var store = simulation.Definitions.Store;
        var units = simulation.EnemyTeam.Enemies;
        _enemyPool.Sync(units, (cmp, unit, i) =>
            cmp.Bind(i, unit, store.TryGetEnemy(unit.DefinitionId, out var def) ? def : null));
    }

    public void RefreshEnemy(int enemyIndex) => GetEnemyUnit(enemyIndex)?.Refresh();

    public void AddSummonedEnemy(int enemyIndex)
    {
        var simulation = Simulation;
        if (simulation is null)
            return;

        var units = simulation.EnemyTeam.Enemies;
        var targetCount = Math.Min(enemyIndex + 1, units.Count);
        if (targetCount <= _enemyPool.ActiveCount)
            return;

        var startIndex = _enemyPool.ActiveCount;
        var store = simulation.Definitions.Store;
        var wasVisible = new bool[startIndex];
        for (var i = 0; i < startIndex; i++)
            wasVisible[i] = _enemyPool.Items[i].Visible;

        _enemyPool.SyncCount(targetCount, (cmp, index) =>
        {
            if (index >= startIndex)
            {
                var unit = units[index];
                cmp.Bind(index, unit, store.TryGetEnemy(unit.DefinitionId, out var def) ? def : null);
            }
            else if (!wasVisible[index])
            {
                // SyncCount 会把活跃项统一置为可见；这里只恢复阵亡敌人原有的隐藏态。
                // 不能调用 Refresh：召唤事件之后可能还有针对既有敌人的展示事件，
                // 提前把数值刷成终态会吞掉那些事件的动画。
                cmp.Visible = false;
            }
        });
    }

    public void RefreshOrbs()
    {
        var simulation = Simulation;
        if (simulation is null || _orbs is null)
            return;

        var store = simulation.Definitions.Store;
        _orbs.Bind(
            simulation.Orbs.Queue,
            id => store.TryGetOrbType(id, out var orb) ? orb : null,
            characterIndex => ResolveCharacterName(simulation, store, characterIndex));
    }

    public void ClearOrbs() => _orbs?.Clear();

    /// <summary>按事件载荷单独上色一格（<see cref="OrbGainedEvent"/> 驱动）：不读队列终态。</summary>
    public void PaintOrb(int index, string orbTypeId, int queueCount, int producerIndex)
    {
        var simulation = Simulation;
        var store = simulation?.Definitions.Store;
        _orbs?.PaintOrb(
            index,
            orbTypeId,
            producerIndex,
            queueCount,
            id => store is not null && store.TryGetOrbType(id, out var orb) ? orb : null,
            producer => simulation is null || store is null
                ? ""
                : ResolveCharacterName(simulation, store, producer));
    }

    /// <summary>
    /// 角色显示名（槽位 → 显示名，缺显示名回落定义 id）：球位悬停的产球者与主动技确认弹窗共用。
    /// 无效槽位（&lt; 0 / 越界）返回空串，由调用方决定回落文案。
    /// </summary>
    private static string ResolveCharacterName(CombatSimulation simulation, GameDefinitionStore store, int characterIndex)
    {
        var characters = simulation.PlayerTeam.Characters;
        if (characterIndex < 0 || characterIndex >= characters.Count)
            return "";

        var character = characters[characterIndex];
        var definition = ResolveCharacter(store, character.DefinitionId);
        return definition is null || string.IsNullOrWhiteSpace(definition.DisplayNameId)
            ? character.DefinitionId
            : Localization.Tr(definition.DisplayNameId);
    }

    /// <summary>
    /// 「释放主动技」按钮（队友卡 / 操控角色面板）：二次确认后发 <see cref="CastActiveSkillCommand"/>。
    /// 确认文案带上角色名、将释放的档位技能名与技能效果（效果先剥掉关键词标记再进 Label）；
    /// 无主动链 / 无可释放档直接忽略。
    /// </summary>
    private static bool CanReleaseSkill(CombatSimulation simulation, CharacterBattleInstance character)
    {
        if (!CombatActiveSkillTips.CanRelease(character))
            return false;
        var skillId = character.ActiveSkillChain[character.ResolveCastableTier()].SkillId;
        return simulation.Definitions.Store.TryGetSkill(skillId, out var skill) &&
            (simulation.Phase == ECombatPhase.Player || simulation.Phase == ECombatPhase.Marble && !skill.CardPhaseOnly);
    }

    private void OnReleaseSkillRequested(int characterIndex)
    {
        var simulation = Simulation;
        if (simulation is null)
            return;

        var characters = simulation.PlayerTeam.Characters;
        if (characterIndex < 0 || characterIndex >= characters.Count)
            return;

        var character = characters[characterIndex];
        if (!CanReleaseSkill(simulation, character))
            return;

        var store = simulation.Definitions.Store;
        var tierIndex = character.ResolveCastableTier();
        var skillId = character.ActiveSkillChain[tierIndex].SkillId;
        var skillName = skillId;
        var skillEffect = "";
        if (store.TryGetSkill(skillId, out var skill))
        {
            if (!string.IsNullOrWhiteSpace(skill.DisplayNameId))
            {
                skillName = Localization.Tr(skill.DisplayNameId);
            }

            // 确认框是 Label（非 RichTextLabel）：关键词标记先剥掉，否则会露出 [url=kw:...] 原文。
            if (!string.IsNullOrWhiteSpace(skill.DescId))
            {
                skillEffect = CardSummaryBuilder.StripRichText(Localization.Tr(skill.DescId));
            }
        }

        _ = GlobalModController.OpenAlertAsync(new AlertDlgPayload
        {
            TitleKey = "UI_COMBAT_ACTIVE_SKILL_CONFIRM_TITLE",
            DescKey = "UI_COMBAT_ACTIVE_SKILL_CONFIRM_DESC",
            // {2} = 技能效果（前置空行；效果为空时不留空行）。
            DescArgs =
            [
                ResolveCharacterName(simulation, store, characterIndex),
                skillName,
                string.IsNullOrWhiteSpace(skillEffect) ? "" : $"\n\n{skillEffect}",
            ],
            OkTextKey = "UI_ALERT_OK",
            CancelTextKey = "UI_ALERT_CANCEL",
            Time = 0,
            OkCallback = () => CastActiveSkill(characterIndex),
        });
    }

    /// <summary>
    /// 确认后按技能目标规格进入选牌/选目标，或直接释放可自动解析的技能。
    /// </summary>
    private void CastActiveSkill(int characterIndex)
    {
        // 确认框生命周期可能长于本界面（战斗结束 / 窗口销毁 / 相位推进 / 封印）：必须全量复查前置条件。
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree())
            return;

        var simulation = Simulation;
        if (simulation is null || _ui is null || _ui.InputLocked ||
            simulation.Phase is not (ECombatPhase.Player or ECombatPhase.Marble) ||
            !_ui.CanControl(characterIndex) ||
            characterIndex < 0 || characterIndex >= simulation.PlayerTeam.Characters.Count)
        {
            return;
        }

        var character = simulation.PlayerTeam.Characters[characterIndex];
        if (character.IsSealed)
            return;
        var tier = character.ResolveCastableTier();
        if (tier < 0 || !simulation.Definitions.Store.TryGetSkill(character.ActiveSkillChain[tier].SkillId, out var skill))
            return;
        if (simulation.Phase == ECombatPhase.Marble && skill.CardPhaseOnly)
            return;
        if (skill.TargetOverride is { Scope: ETargetScope.Single, Side: not ETargetSide.Self })
        {
            _ui.TrySelectSlot(characterIndex);
            _ui.BeginActiveTarget();
            SyncFromState();
            return;
        }
        CommitActiveSkillTargets(simulation, characterIndex, []);
    }

    private void CommitActiveSkillTargets(CombatSimulation simulation, int characterIndex, IReadOnlyList<CombatTargetRef> targets)
    {
        if (_ui is null)
            return;

        var character = simulation.PlayerTeam.Characters[characterIndex];
        var tier = character.ResolveCastableTier();
        if (tier < 0 || !simulation.Definitions.Store.TryGetSkill(character.ActiveSkillChain[tier].SkillId, out var skill))
            return;

        var resolvedTargets = CombatTargeting.ResolveActiveSkillTargets(simulation, skill, characterIndex, targets, out _);
        if (resolvedTargets is null)
        {
            ToastService.Show("UI_COMBAT_ILLEGAL_TARGET");
            return;
        }

        var plan = DiscardSelection.BuildPlan(simulation, skill, characterIndex, resolvedTargets);
        if (plan is { Limits.Maximum: > 0 })
        {
            _ui.TrySelectSlot(characterIndex);
            _discardPlan = plan;
            _discardTargets = resolvedTargets;
            _ui.BeginDiscard(plan.Limits.Minimum, plan.Limits.Maximum);
            SyncFromState();
            return;
        }

        ClearPendingState();
        ApplyCommand(new CastActiveSkillCommand(characterIndex, resolvedTargets));
    }

    private bool PendingActiveTargetIsLegal(CombatSimulation simulation, CombatTargetRef target)
    {
        if (_ui is null || _ui.PendingMode != ECombatPendingMode.PickActiveTarget)
            return false;
        var character = simulation.PlayerTeam.Characters[_ui.ControlledSlot];
        var tier = character.ResolveCastableTier();
        return tier >= 0 && simulation.Definitions.Store.TryGetSkill(character.ActiveSkillChain[tier].SkillId, out var skill) &&
            skill.TargetOverride is { } spec && CombatTargeting.CollectLegalTargetsForScope(simulation,
                spec.Side, spec.Scope, _ui.ControlledSlot).Contains(target);
    }

    public void RefreshBuffs(BuffHolderRef holder)
    {
        var simulation = Simulation;
        var list = GetBuffList(holder);
        if (simulation is null || list is null)
            return;

        if (holder.Target.Side == ECombatSide.Enemy)
        {
            var enemies = simulation.EnemyTeam.Enemies;
            if (holder.Target.Index >= 0 && holder.Target.Index < enemies.Count)
                list.Bind(enemies[holder.Target.Index].Buffs.Visible);
            return;
        }

        var characters = simulation.PlayerTeam.Characters;
        if (holder.Target.Index < 0 || holder.Target.Index >= characters.Count)
            return;

        var character = characters[holder.Target.Index];
        list.Bind(character.Buffs.Visible);
    }

    public void ShowDrawnCard(int characterIndex, DrawnCard drawn)
    {
        var simulation = Simulation;
        if (simulation is null)
            return;

        var characters = simulation.PlayerTeam.Characters;
        if (characterIndex < 0 || characterIndex >= characters.Count)
            return;

        var hand = GetHandSlot(characterIndex, drawn.SlotIndex) ?? _handPool.Acquire(candidate => !candidate.HasCard);
        if (hand is null)
            return;

        simulation.Definitions.Store.TryGetCard(drawn.CardId, out var card);
        int? effectiveCost = card is not null && drawn.SlotIndex >= 0 && drawn.SlotIndex < characters[characterIndex].HandSlots.Count
            ? CardCostCalculator.Compute(simulation, characterIndex, characters[characterIndex].HandSlots[drawn.SlotIndex], card)
            : null;
        hand.Bind(characterIndex, drawn.SlotIndex, drawn.RuntimeInstanceId, card, pending: false, interactable: false,
            ResolveCharacterName(simulation, simulation.Definitions.Store, characterIndex), effectiveCost);
    }

    #endregion
}