using KemoCard.Domain.Presentation;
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
using KemoCard.Mod.Run.Ui.CombatUi.Presentation;

namespace KemoCard.Mod.Run.Ui.CombatUi;

public partial class CombatWin
{
    #region ICombatStageView

    int ICombatStageView.ControlledSlot => _ui?.ControlledSlot ?? 0;

    int ICombatStageView.PlaybackGeneration => _simulationGeneration;

    bool ICombatStageView.IsPlaybackAlive => GodotObject.IsInstanceValid(this) && IsInsideTree();

    int ICombatStageView.AllyCount => _allyPool.ActiveCount;

    public void SetCrescendo(int level, int? lastPlayedCost)
    {
        _crescendoMeter?.SetLevel(level, lastPlayedCost);
    }

    private void UpdateBackdropParallax(float dt)
    {
        var targetNode = _backgroundRoot ?? _stageBackground;
        if (targetNode is null || _arena is null || !GodotObject.IsInstanceValid(targetNode))
            return;

        if (!PresentationSettings.HighVisualEffectsEnabled || !UiJuice.CanAnimate(this) || !_arena.IsVisibleInTree())
        {
            ResetBackdropParallax();
            return;
        }

        var arenaSize = _arena.Size;
        if (arenaSize.X < 2f || arenaSize.Y < 2f)
            return;

        var localMouse = _arena.GetLocalMousePosition();
        var norm = new Vector2(
            Mathf.Clamp(localMouse.X / arenaSize.X * 2f - 1f, -1f, 1f),
            Mathf.Clamp(localMouse.Y / arenaSize.Y * 2f - 1f, -1f, 1f));
        var target = new Vector2(-norm.X * 7f, -norm.Y * 3.5f);
        _backdropParallax = _backdropParallax.Lerp(target, 1f - MathF.Exp(-dt * 5.5f));

        UiJuice.EnsureVisualOffset(targetNode);
        targetNode.OffsetTransformPivotRatio = new Vector2(0.5f, 0.5f);
        targetNode.OffsetTransformScale = new Vector2(1.035f, 1.035f);
        targetNode.OffsetTransformPosition = _backdropParallax;
    }

    private void ResetBackdropParallax()
    {
        _backdropParallax = Vector2.Zero;
        var targetNode = _backgroundRoot ?? _stageBackground;
        if (targetNode is null || !GodotObject.IsInstanceValid(targetNode))
            return;

        targetNode.OffsetTransformPosition = Vector2.Zero;
        targetNode.OffsetTransformScale = Vector2.One;
    }

    public void PlayMarbleFxEvent(MarbleEvent evt)
    {
        var target = ResolveExpandedMarblePanel() ?? _marble;
        if (target is not null)
            DispatchMarbleFxBatchToPanel(target, [evt]);
    }

    public async Task PlayMarbleFxBatchAsync(IReadOnlyList<MarbleEvent> events)
    {
        if (events.Count == 0 || !GodotObject.IsInstanceValid(this) || !IsInsideTree())
            return;

        var hasLaser = false;
        for (var i = 0; i < events.Count; i++)
        {
            if (events[i] is MarbleLaserFiredEvent)
            {
                hasLaser = true;
                break;
            }
        }

        if (!hasLaser)
        {
            var target = ResolveExpandedMarblePanel() ?? _marble;
            if (target is not null)
                DispatchMarbleFxBatchToPanel(target, events);
            return;
        }

        var generation = _simulationGeneration;
        var expandedPanel = ResolveExpandedMarblePanel();
        if (expandedPanel is not null)
        {
            DispatchMarbleFxBatchToPanel(expandedPanel, events);
            await WaitForLaserSettleAsync(expandedPanel, generation, CombatAnimationTiming.MarbleLaserSettleDelay);
            return;
        }

        if (_marbleMain is { Visible: true, IsCollapsed: true })
        {
            _marbleMain.SetCollapsed(false);
            try
            {
                await UnitTweens.WaitAsync(this, CombatAnimationTiming.MarbleLaserPreDelay);
                if (!IsPlaybackValid(generation))
                    return;

                DispatchMarbleFxBatchToPanel(_marbleMain, events);
                await UnitTweens.WaitAsync(this, CombatAnimationTiming.MarbleLaserPostDelay);
            }
            finally
            {
                if (IsPlaybackValid(generation) && !(_marbleExitPending && _director.HasPending(IsMarbleSettlementReveal)))
                    _marbleMain.SetCollapsed(true);
            }

            return;
        }

        if (_marblePreview is not null && _marblePreviewPanel is not null)
        {
            SetMarblePreview(true, programmatic: true);
            try
            {
                await UnitTweens.WaitAsync(this, CombatAnimationTiming.MarbleLaserPreDelay);
                if (!IsPlaybackValid(generation))
                    return;

                DispatchMarbleFxBatchToPanel(_marblePreviewPanel, events);
                await UnitTweens.WaitAsync(this, CombatAnimationTiming.MarbleLaserPostDelay);
            }
            finally
            {
                if (IsPlaybackValid(generation))
                    SetMarblePreview(false, programmatic: true);
            }

            return;
        }

        if (_marble is not null)
            DispatchMarbleFxBatchToPanel(_marble, events);
        await WaitForLaserSettleAsync(_marble, generation, CombatAnimationTiming.MarbleLaserSettleDelay);
    }

    private MarblePanelCmp? ResolveExpandedMarblePanel()
    {
        if (_marbleMain is { Visible: true, IsCollapsed: false })
            return _marbleMain;
        if (_marblePreview is { Visible: true } && _marblePreviewPanel is not null)
            return _marblePreviewPanel;
        return null;
    }

    private bool IsPlaybackValid(int generation) =>
        !CombatPlaybackContext.IsCancelled &&
        GodotObject.IsInstanceValid(this) && IsInsideTree() && _simulationGeneration == generation;

    private void DispatchMarbleFxBatchToPanel(MarblePanelCmp panel, IReadOnlyList<MarbleEvent> events)
    {
        panel.OnMarbleStepEvents(events);
        if (Simulation is { } simulation)
        {
            panel.Bind(simulation.Marble);
            RefreshAllyCCounts(simulation);
            if (simulation.Phase == ECombatPhase.Marble)
                RefreshMarbleControls(simulation);
        }
    }

    private async Task WaitForLaserSettleAsync(MarblePanelCmp? panel, int generation, float minWaitSeconds)
    {
        if (minWaitSeconds > 0f)
        {
            await UnitTweens.WaitAsync(this, minWaitSeconds);
            if (!IsPlaybackValid(generation))
                return;
        }

        await WaitForActiveLasersAsync(panel, generation);
    }

    private async Task WaitForActiveLasersAsync(MarblePanelCmp? panel, int generation)
    {
        if (panel?.Board is not { } board)
            return;

        var waited = 0f;
        while (board.Fx.Lasers.Count > 0 && waited < CombatAnimationTiming.MarbleLaserMaxWait)
        {
            await UnitTweens.WaitAsync(this, CombatAnimationTiming.MarbleLaserPollInterval);
            if (!IsPlaybackValid(generation))
                return;
            waited += CombatAnimationTiming.MarbleLaserPollInterval;
        }
    }

    public AllyUnitCmp? GetAllyUnit(int slotIndex) => _allyPool.GetActive(slotIndex);

    public string GetAllyDefinitionId(int slotIndex) =>
        _allyPool.GetActive(slotIndex)?.DefinitionId ?? "";

    public Task PlayCombatVfxAsync(CombatVfxRequest request) =>
        _vfxPlayer.PlayAsync(request, CombatPlaybackContext.Token);

    public Task ApplyDomainChangedAsync(DomainChangedEvent evt) =>
        _domainBackdrop.TransitionToAsync(evt.DisplayDomainId, CombatPlaybackContext.Token);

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

    Vector2 ICombatStageView.DeckGlobalCenter =>
        _deck is null ? GlobalPosition + Size / 2f : _deck.GlobalPosition + _deck.Size / 2f;

    Vector2 ICombatStageView.GraveyardGlobalCenter =>
        _grave is null ? GlobalPosition + Size / 2f : _grave.GlobalPosition + _grave.Size / 2f;

    public void ShakeStage(float amplitude, float duration)
    {
        _ = UnitTweens.StageShakeAsync(_arena ?? _battlefield, amplitude, duration);
    }

    public void SetAtmosphereMood(ECombatPhase phase)
    {
        if (_atmosphere is null)
            return;

        switch (phase)
        {
            case ECombatPhase.Player:
                _atmosphere.TransitionMood(
                    new Color(1f, 0.76f, 0.4f, 1f), 1.15f,
                    new Color(0.78f, 0.36f, 0.95f, 1f), 1.05f,
                    0.32f);
                break;
            case ECombatPhase.Marble:
                _atmosphere.TransitionMood(
                    new Color(1f, 0.85f, 0.45f, 1f), 1.2f,
                    new Color(0.35f, 0.72f, 1f, 1f), 1.15f,
                    0.28f);
                break;
            case ECombatPhase.Enemy:
                _atmosphere.TransitionMood(
                    new Color(1f, 0.38f, 0.45f, 1f), 1.25f,
                    new Color(0.48f, 0.25f, 0.85f, 1f), 1.1f,
                    0.42f);
                break;
            case ECombatPhase.Victory:
                _atmosphere.TransitionMood(
                    new Color(1.15f, 0.92f, 0.45f, 1f), 1.35f,
                    new Color(1f, 0.72f, 0.45f, 1f), 1.1f,
                    0.22f);
                break;
            case ECombatPhase.Defeat:
                _atmosphere.TransitionMood(
                    new Color(0.45f, 0.38f, 0.65f, 1f), 0.75f,
                    new Color(0.30f, 0.25f, 0.48f, 1f), 0.75f,
                    0.52f);
                break;
        }
    }

    public Task PlayOrbFlightAsync(Vector2 fromGlobal, Vector2 toGlobal, Color color, float duration)
    {
        if (!IsInsideTree() || duration <= 0f)
            return Task.CompletedTask;

        if (_orbFlightFxScene?.Instantiate() is not OrbFlightFx fx)
            return Task.CompletedTask;

        var layer = _fxLayer ?? this;
        layer.AddChild(fx);
        return fx.PlayAsync(fromGlobal, toGlobal, color, duration);
    }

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

    public Task ShowPhaseBannerAsync(string text, float duration) =>
        ShowPhaseBannerAsync(text, duration, ECombatPhase.Player);

    public async Task ShowPhaseBannerAsync(string text, float duration, ECombatPhase phase)
    {
        var banner = _phaseBanner;
        if (banner is null || !GodotObject.IsInstanceValid(banner) || !IsInsideTree())
            return;

        var generation = _simulationGeneration;
        var accentColor = phase switch
        {
            ECombatPhase.Enemy => new Color(1.3f, 0.45f, 0.55f, 1f),
            ECombatPhase.Victory => new Color(1.35f, 1.15f, 0.45f, 1f),
            ECombatPhase.Defeat => new Color(0.68f, 0.60f, 0.92f, 1f),
            _ => new Color(1.22f, 0.95f, 0.48f, 1f),
        };
        banner.Text = text;
        banner.Visible = true;
        banner.SelfModulate = phase switch
        {
            ECombatPhase.Enemy => new Color(1.3f, 0.55f, 0.62f, 1f),
            ECombatPhase.Victory => new Color(1.35f, 1.15f, 0.52f, 1f),
            ECombatPhase.Defeat => new Color(0.78f, 0.72f, 0.96f, 1f),
            _ => new Color(1.22f, 1.12f, 0.95f, 1f),
        };

        var ribbon = _phaseBannerRibbon;
        var ribbonMat = ribbon?.Material as ShaderMaterial;
        if (ribbon is not null && GodotObject.IsInstanceValid(ribbon))
        {
            ribbon.Visible = true;
            UiJuice.EnsureVisualOffset(ribbon);
            ribbon.OffsetTransformPivotRatio = new Vector2(0.5f, 0.5f);
            ribbon.OffsetTransformScale = new Vector2(1f, 0.15f);
            ribbon.Modulate = Colors.White with { A = 0f };
            if (ribbonMat is not null)
            {
                ribbonMat.SetShaderParameter("accent_color", accentColor);
                ribbonMat.SetShaderParameter("sweep_progress", 0f);
                ribbonMat.SetShaderParameter("enable_fx", PresentationSettings.HighVisualEffectsEnabled ? 1f : 0f);
            }
        }

        UiJuice.EnsureVisualOffset(banner);
        UiJuice.CenterPivot(banner);
        banner.OffsetTransformPosition = new Vector2(-90f, 0f);
        banner.OffsetTransformScale = new Vector2(1.22f, 1.22f);
        banner.Modulate = banner.Modulate with { A = 0f };

        var enter = banner.CreateTween().SetParallel(true);
        enter.TweenProperty(banner, Control.PropertyName.OffsetTransformPosition.ToString(), Vector2.Zero, duration * 0.28f)
            .SetTrans(Tween.TransitionType.Quint).SetEase(Tween.EaseType.Out);
        enter.TweenProperty(banner, Control.PropertyName.OffsetTransformScale.ToString(), Vector2.One, duration * 0.28f)
            .SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
        enter.TweenProperty(banner, CanvasItem.PropertyName.Modulate.ToString(), Colors.White, duration * 0.22f)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        if (ribbon is not null && GodotObject.IsInstanceValid(ribbon))
        {
            enter.TweenProperty(ribbon, Control.PropertyName.OffsetTransformScale.ToString(), Vector2.One, duration * 0.24f)
                .SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
            enter.TweenProperty(ribbon, CanvasItem.PropertyName.Modulate.ToString(), Colors.White, duration * 0.18f)
                .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            if (ribbonMat is not null)
            {
                enter.TweenMethod(Callable.From<float>(v =>
                {
                    if (GodotObject.IsInstanceValid(ribbonMat))
                        ribbonMat.SetShaderParameter("sweep_progress", v);
                }), 0f, 1f, duration * 0.55f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            }
        }
        await UnitTweens.AwaitTweenAsync(banner, enter);
        if (!IsPlaybackValid(generation) || !GodotObject.IsInstanceValid(banner))
            return;

        await UnitTweens.WaitAsync(this, duration * 0.44f);
        if (!IsPlaybackValid(generation) || !GodotObject.IsInstanceValid(banner))
            return;

        var exit = banner.CreateTween().SetParallel(true);
        exit.TweenProperty(banner, Control.PropertyName.OffsetTransformPosition.ToString(), new Vector2(90f, 0f), duration * 0.28f)
            .SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.In);
        exit.TweenProperty(banner, CanvasItem.PropertyName.Modulate.ToString(), Colors.White with { A = 0f }, duration * 0.26f);
        if (ribbon is not null && GodotObject.IsInstanceValid(ribbon))
        {
            exit.TweenProperty(ribbon, Control.PropertyName.OffsetTransformScale.ToString(), new Vector2(1f, 0f), duration * 0.26f)
                .SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.In);
            exit.TweenProperty(ribbon, CanvasItem.PropertyName.Modulate.ToString(), Colors.White with { A = 0f }, duration * 0.24f);
        }
        await UnitTweens.AwaitTweenAsync(banner, exit);

        if (IsPlaybackValid(generation) && GodotObject.IsInstanceValid(banner))
        {
            banner.Visible = false;
            banner.OffsetTransformPosition = Vector2.Zero;
            banner.OffsetTransformScale = Vector2.One;
            if (ribbon is not null && GodotObject.IsInstanceValid(ribbon))
            {
                ribbon.Visible = false;
                ribbon.OffsetTransformScale = Vector2.One;
            }
        }
    }

    public Task PlayMarbleHealSettlementRevealAsync(MarbleHealSettlementRevealEvent evt) =>
        PlayMarbleSettlementRevealCoreAsync(
            // 此时 Marble.Count/HealCount 可能已被下一回合的 BeginTurn 清零：显示用本轮结算快照。
            Simulation?.NormalAttacks.LastMarbleSettlement?.TotalCount ?? 0,
            evt.TotalHealCount,
            isHeal: true,
            (fx, fromGlobal, sfx) => fx.PlayHealAsync(fromGlobal, evt, sfx));

    /// <summary>
    /// 纯计算展示：同时显示普攻 Count 与治疗 Count，停留 1 秒后收起弹珠主盘；
    /// 不创建伤害乘法过场，也不触发任何伤害结算。
    /// </summary>
    public async Task PlayMarbleCalculationRevealAsync(MarbleCalculationRevealEvent evt)
    {
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree())
            return;

        var generation = _simulationGeneration;
        var sourcePanel = _marbleMain is { Visible: true } && _marbleMain.Modulate.A > 0.5f
            ? _marbleMain
            : _marble is { Visible: true } && _marble.Modulate.A > 0.5f
                ? _marble
                : null;
        await WaitForActiveLasersAsync(sourcePanel, generation);
        if (!IsPlaybackValid(generation))
            return;

        // 收起盘面时统计行也被隐藏；结算计算展示必须让 Count / HealCount 可见。
        if (sourcePanel == _marbleMain && _marbleMain is { IsCollapsed: true })
            _marbleMain.SetCollapsed(false);
        sourcePanel?.ShowSettlementCount(evt.TotalCount, evt.TotalHealCount);

        await UnitTweens.WaitAsync(this, 1f);
        if (!IsPlaybackValid(generation))
            return;

        // 计算结果停留 1 秒后收起/回收弹珠主盘，后续 C 技等表现不再需要盘面。
        _marbleExitPending = false;
        ApplyMarbleLayout(false);
    }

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

        var generation = _simulationGeneration;
        // 结算过场期间主盘面会保留作背景：优先在可见的主盘面上暂留本轮最终 Count / HealCount。
        // 同回合连播治疗 + 普攻两段过场时，只在第一段前等待 MarbleSettlementPreDelay，第二段紧接开播。
        var sourcePanel = _marbleMain is { Visible: true } && _marbleMain.Modulate.A > 0.5f
            ? _marbleMain
            : _marble is { Visible: true } && _marble.Modulate.A > 0.5f
                ? _marble
                : null;
        await WaitForActiveLasersAsync(sourcePanel, generation);
        if (!IsPlaybackValid(generation))
            return;

        sourcePanel?.ShowSettlementCount(count, healCount, isHeal);
        if (!_marbleRevealPreDelayPlayed)
        {
            _marbleRevealPreDelayPlayed = true;
            await UnitTweens.WaitAsync(this, CombatAnimationTiming.MarbleSettlementPreDelay);
            if (!IsPlaybackValid(generation))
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
        if (!IsPlaybackValid(generation))
            return;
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
    public void PaintOrb(int index, string orbTypeId, int queueCount, int producerIndex) =>
        PaintOrb(index, orbTypeId, queueCount, producerIndex, isEternal: false);

    public void PaintOrb(int index, string orbTypeId, int queueCount, int producerIndex, bool isEternal)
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
                : ResolveCharacterName(simulation, store, producer),
            isEternal);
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
        if (simulation.PendingTurnStartDiscard is not null || !CombatActiveSkillTips.CanRelease(character))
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
                var resolver = CombatSkillValuePreview.CreateActiveSkillResolver(simulation, characterIndex);
                skillEffect = CardSummaryBuilder.StripRichText(SkillDescFormatter.Format(
                    skill, Localization.Tr(skill.DescId), Localization.Tr, store, resolver));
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
            simulation.PendingTurnStartDiscard is not null || !_ui.CanControl(characterIndex) ||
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