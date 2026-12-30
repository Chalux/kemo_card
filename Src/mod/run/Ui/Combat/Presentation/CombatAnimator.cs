using KemoCard.Domain.Presentation;
using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.Audio;
using KemoCard.Domain.Audio;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.UI;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Global.Def;
using KemoCard.Mod.Global.Ui;
using KemoCard.Mod.Global.Ui.Themes;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>
/// 表现事件 → 动画（Run 规格 §14.4）。按事件类型分派到各个小动作；未处理的类型零时长完成。
/// 只依赖 <see cref="ICombatStageView"/>，不读模拟器——数值全部来自事件载荷。
/// 时长常量见 <see cref="CombatAnimationTiming"/>，并统一经 <see cref="PresentationSettings.ScaleDuration"/> 缩放。
/// </summary>
public partial class CombatAnimator : Node, ICombatEventPlayer
{
    private ICombatStageView? _view;
    private int _playbackGeneration;

    private static float T(float baseSeconds) => PresentationSettings.ScaleDuration(baseSeconds);

    /// <summary>所有 await 之后调用：取消/换模拟器/界面失效时以取消异常中止后续写入，避免污染新战斗。</summary>
    private void EnsurePlaybackActive()
    {
        var token = CombatPlaybackContext.Token;
        token.ThrowIfCancellationRequested();
        var view = _view;
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree() || view is null ||
            !view.IsPlaybackAlive || view.PlaybackGeneration != _playbackGeneration)
        {
            throw new OperationCanceledException("战斗表现已失效。");
        }
    }

    public void Bind(ICombatStageView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        _view = view;
    }

    public Task PlayAsync(CombatPresentationEvent presentationEvent)
    {
        if (_view is null || !IsInsideTree() || !_view.IsPlaybackAlive)
            return Task.CompletedTask;

        _playbackGeneration = _view!.PlaybackGeneration;
        return presentationEvent switch
        {
            PhaseChangedEvent evt => PlayPhaseChangedAsync(evt),
            WaveStartedEvent => PlayWaveStartedAsync(),
            EnemySummonedEvent evt => PlayEnemySummonedAsync(evt),
            BattleMechanismDamageEvent evt => PlayMechanismDamageAsync(evt),
            EnemyLifeBarChangedEvent evt => PlayEnemyLifeBarChangedAsync(evt),
            EnemyIntentChangedEvent evt => PlayEnemyIntentChangedAsync(evt),
            CardsDrawnEvent evt => PlayCardsDrawnAsync(evt),
            CardDiscardedEvent evt => PlayCardDiscardedAsync(evt),
            CardSettleStartedEvent evt => PlayCardSettleStartedAsync(evt),
            CardSettleEndedEvent evt => PlayCardSettleEndedAsync(evt),
            EnemyAttackHitEvent evt => PlayEnemyAttackHitAsync(evt),
            DamageDealtEvent evt => PlayDamageDealtAsync(evt),
            HealedEvent evt => PlayHealedAsync(evt),
            BuffAppliedEvent evt => PlayBuffAppliedAsync(evt.Holder, evt.BuffId),
            BuffStacksChangedEvent evt => PlayBuffAppliedAsync(evt.Holder, evt.BuffId),
            BuffRemovedEvent evt => PlayBuffRemovedAsync(evt),
            MarbleHealSettlementRevealEvent evt => _view.PlayMarbleHealSettlementRevealAsync(evt),
            MarbleSettlementRevealEvent evt => _view.PlayMarbleSettlementRevealAsync(evt),
            MarbleCalculationRevealEvent evt => _view.PlayMarbleCalculationRevealAsync(evt),
            NormalAttackStrikeEvent evt => PlayNormalAttackAsync(evt),
            ActiveSkillCastEvent evt => PlayActiveSkillCastAsync(evt),
            DomainChangedEvent evt => _view.ApplyDomainChangedAsync(evt),
            EnemyActionStartedEvent evt => PlayEnemyActionStartedAsync(evt),
            EnemyActionEndedEvent evt => PlayEnemyActionEndedAsync(evt),
            OrbGainedEvent evt => PlayOrbGainedAsync(evt),
            OrbsTriggeredEvent evt => PlayOrbsTriggeredAsync(evt),
            EnergyChangedEvent evt => PlayEnergyChanged(evt),
            CSkillTriggeredEvent evt => PlayCSkillTriggeredAsync(evt),
            CrescendoChangedEvent evt => PlayCrescendoChanged(evt),
            MarbleFxEvent evt => PlayMarbleFx(evt),
            _ => Task.CompletedTask,
        };
    }

    #region 相位 / 波次

    private Task PlayPhaseChangedAsync(PhaseChangedEvent evt)
    {
        _view!.SetAtmosphereMood(evt.To);

        var cue = evt.To switch
        {
            ECombatPhase.Player => SoundCues.TurnPlayer,
            ECombatPhase.Enemy => SoundCues.TurnEnemy,
            ECombatPhase.Victory => SoundCues.Victory,
            ECombatPhase.Defeat => SoundCues.Defeat,
            _ => null,
        };
        if (cue is not null)
            Sound.PlayCue(cue);

        // 只对玩家可感知的相位切换打横幅；执行 / 敌方相位切换由后续动作本身表达。
        var key = evt.To switch
        {
            ECombatPhase.Player => "UI_COMBAT_PHASE_PLAYER",
            ECombatPhase.Enemy => "UI_COMBAT_PHASE_ENEMY",
            ECombatPhase.Victory => "UI_COMBAT_PHASE_VICTORY",
            ECombatPhase.Defeat => "UI_COMBAT_PHASE_DEFEAT",
            _ => null,
        };
        if (key is null)
            return Task.CompletedTask;

        var text = evt.To == ECombatPhase.Player
            ? string.Format(Localization.Tr(key), evt.TurnNumber)
            : Localization.Tr(key);
        var banner = _view.ShowPhaseBannerAsync(text, T(CombatAnimationTiming.PhaseBanner), evt.To);
        return evt.To == ECombatPhase.Defeat
            ? Task.WhenAll(banner, PlayAllyActionAsync(new CombatTargetRef(ECombatSide.Player, -1), "defeat", false))
            : banner;
    }

    private async Task PlayWaveStartedAsync()
    {
        _view!.RebuildEnemies();
        await UnitTweens.WaitAsync(this, T(CombatAnimationTiming.EnemyBeat));
    }

    private Task PlayEnemyLifeBarChangedAsync(EnemyLifeBarChangedEvent evt)
    {
        Sound.PlayCue(SoundCues.LifeBarBreak);
        _view!.ShakeStage(7f, T(0.22f));
        var enemy = _view.GetEnemyUnit(evt.EnemyIndex);
        var brokenColor = HpBarCmp.LifeBarColor(Math.Max(0, evt.LifeBarIndex - 1), evt.LifeBarCount);
        enemy?.SetLifeBarColor(evt.LifeBarIndex, evt.LifeBarCount);
        var flash = enemy?.HpBar?.PlayLifeBarBreakFlashAsync(brokenColor) ?? Task.CompletedTask;
        var bar = enemy?.HpBar?.AnimateToAsync(evt.Hp, evt.MaxHp, CombatAnimationTiming.HpBar) ?? Task.CompletedTask;
        return Task.WhenAll(flash, bar);
    }

    private Task PlayEnemyIntentChangedAsync(EnemyIntentChangedEvent evt)
    {
        _view!.GetEnemyUnit(evt.EnemyIndex)?.SetIntent(evt);
        return Task.CompletedTask;
    }

    private async Task PlayEnemySummonedAsync(EnemySummonedEvent evt)
    {
        _view!.AddSummonedEnemy(evt.EnemyIndex);
        var unit = _view.GetEnemyUnit(evt.EnemyIndex);
        if (unit is not null)
        {
            unit.Visible = true;
            unit.Modulate = unit.Modulate with { A = 1f };
            unit.HpBar?.SetValue(evt.Hp, evt.MaxHp);
        }
        await UnitTweens.WaitAsync(this, T(CombatAnimationTiming.EnemyBeat));
    }

    private Task PlayMechanismDamageAsync(BattleMechanismDamageEvent evt)
    {
        Sound.PlayCue(SoundCues.HitAlly);
        _view!.ShakeStage(4.5f, T(0.16f));
        var shared = _view.SharedHpBar;
        if (shared is not null)
            SpawnNumber(CenterOf(shared), $"-{Mathf.RoundToInt(evt.Amount)}", KemoPalette.Danger, DamageNumberStyle.Normal);
        return shared?.AnimateToAsync(evt.HpAfter, evt.MaxHp, CombatAnimationTiming.HpBar) ?? Task.CompletedTask;
    }

    #endregion

    #region 卡牌

    private async Task PlayCardsDrawnAsync(CardsDrawnEvent evt)
    {
        var deckCenter = _view!.DeckGlobalCenter;
        foreach (var drawn in evt.Cards)
        {
            _view.ShowDrawnCard(evt.CharacterIndex, drawn);
            var slot = _view.GetHandSlot(evt.CharacterIndex, drawn.SlotIndex);
            if (slot is null)
                continue;

            Sound.PlayCue(SoundCues.CardDraw, pitchScale: 0.95f + Math.Clamp(drawn.SlotIndex, 0, 8) * 0.03f);
            await slot.PopInFromAsync(deckCenter, T(CombatAnimationTiming.CardDraw));
            EnsurePlaybackActive();
        }
    }

    private async Task PlayCardDiscardedAsync(CardDiscardedEvent evt)
    {
        var slot = _view!.GetHandSlot(evt.CharacterIndex, evt.SlotIndex);
        if (slot is null || slot.RuntimeInstanceId != evt.RuntimeInstanceId)
            return;

        Sound.PlayCue(SoundCues.CardDiscard);
        await slot.FlyOutAsync(_view.GraveyardGlobalCenter, T(CombatAnimationTiming.CardDiscard));
        EnsurePlaybackActive();
        slot.Clear();
    }

    private async Task PlayCardSettleStartedAsync(CardSettleStartedEvent evt)
    {
        var caster = _view!.GetAllyUnit(evt.CharacterIndex);
        if (caster is null)
            return;

        Sound.PlayCue(SoundCues.CardPlay);
        _view.GetHandSlot(evt.CharacterIndex, evt.SlotIndex)?.SetPending(true);

        // Sprite characters stay at their root anchor even while only idle is
        // available. Portrait-only units retain the approach tween.
        var approach = caster.HasSpritePresentation ? null : ResolveApproachPosition(caster, evt.Targets);
        if (approach.HasValue)
        {
            await caster.MoveToAsync(approach.Value, T(CombatAnimationTiming.UnitMove));
            EnsurePlaybackActive();
        }

        await caster.AttackPulseAsync(T(CombatAnimationTiming.UnitAttack));
        EnsurePlaybackActive();
        await UnitTweens.WaitAsync(this, T(CombatAnimationTiming.StrikeHold));
    }

    private async Task PlayCardSettleEndedAsync(CardSettleEndedEvent evt)
    {
        _view!.GetHandSlot(evt.CharacterIndex, evt.SlotIndex)?.SetPending(false);
        var caster = _view.GetAllyUnit(evt.CharacterIndex);
        if (caster is null)
            return;

        caster.Play("idle");
        await caster.ReturnHomeAsync(T(CombatAnimationTiming.UnitMove));
    }

    /// <summary>目标面前的落点：首个敌方目标左侧一个间距；无敌方目标（自身 / 队伍）则原地不动。</summary>
    private Vector2? ResolveApproachPosition(Control caster, IReadOnlyList<CombatTargetRef> targets)
    {
        foreach (var target in targets)
        {
            if (target.Side != ECombatSide.Enemy)
                continue;

            var enemy = _view!.GetEnemyUnit(target.Index);
            if (enemy is null)
                continue;

            var enemyScale = enemy.GetGlobalTransformWithCanvas().Scale;
            var casterScale = caster.GetGlobalTransformWithCanvas().Scale;
            var casterWidth = caster.Size.X * (MathF.Abs(casterScale.X) > 1e-4f ? casterScale.X : 1f);
            var casterHeight = caster.Size.Y * (MathF.Abs(casterScale.Y) > 1e-4f ? casterScale.Y : 1f);
            var enemyHeight = enemy.Size.Y * (MathF.Abs(enemyScale.Y) > 1e-4f ? enemyScale.Y : 1f);
            var gap = CombatAnimationTiming.ApproachGap * (MathF.Abs(casterScale.X) > 1e-4f ? casterScale.X : 1f);
            var x = enemy.GlobalPosition.X - casterWidth - gap;
            var y = enemy.GlobalPosition.Y + (enemyHeight - casterHeight) / 2f;
            return new Vector2(x, y);
        }

        return null;
    }

    #endregion

    #region 伤害 / 治疗

    private async Task PlayDamageDealtAsync(DamageDealtEvent evt)
    {
        var amount = Localization.FormatNumber(MathF.Round(evt.Amount));
        var heavy = evt.Amount >= MathF.Max(15f, evt.TargetMaxHp * 0.25f) || !evt.TargetAlive;
        var style = heavy ? DamageNumberStyle.Heavy : DamageNumberStyle.Normal;

        if (evt.Target.Side == ECombatSide.Enemy)
        {
            var enemy = _view!.GetEnemyUnit(evt.Target.Index);
            if (enemy is null)
                return;

            var numColor = evt.Element != EElement.None && CardUiDefinitions.TryGetElementColor(evt.Element, out var elemColor)
                ? elemColor
                : KemoPalette.Danger;
            var sfx = heavy
                ? SoundCues.HitHeavy
                : evt.Kind == EDamageKind.Elemental || evt.Element != EElement.None
                    ? SoundCues.HitMagic
                    : SoundCues.HitLight;
            Sound.PlayCue(sfx, pitchScale: heavy ? 0.94f : 1.0f);

            SpawnNumber(CenterOf(enemy), $"-{amount}", numColor, style);
            _view.ShakeStage(heavy ? 7.5f : 3.2f, T(heavy ? 0.22f : 0.14f));
            var impact = enemy.PlayHitImpactAsync(T(CombatAnimationTiming.UnitShake));
            var hp = enemy.HpBar?.AnimateToAsync(evt.TargetHpAfter, evt.TargetMaxHp, CombatAnimationTiming.HpBar)
                ?? Task.CompletedTask;
            if (heavy)
            {
                await UnitTweens.HitStopAsync(this, 0.045f);
                EnsurePlaybackActive();
            }
            await Task.WhenAll(impact, hp);
            EnsurePlaybackActive();
            if (!evt.TargetAlive)
            {
                Sound.PlayCue(SoundCues.EnemyDefeat);
                await enemy.FadeOutAsync(T(CombatAnimationTiming.UnitFadeOut));
                EnsurePlaybackActive();
                _view.RefreshEnemy(evt.Target.Index);
            }

            return;
        }

        // 玩家侧一律扣队伍账本：飘字挂在被点名的友方单位（或队伍血条）上，血条动到账本终值。
        var ally = evt.Target.Index >= 0 ? _view!.GetAllyUnit(evt.Target.Index) : null;
        var shared = _view!.SharedHpBar;
        var anchor = ally is not null ? CenterOf(ally) : shared is not null ? CenterOf(shared) : (Vector2?)null;
        Sound.PlayCue(SoundCues.HitAlly, pitchScale: heavy ? 0.9f : 1.0f);
        if (anchor.HasValue)
            SpawnNumber(anchor.Value, $"-{amount}", KemoPalette.Danger, style);

        _view.ShakeStage(heavy ? 6.5f : 3.5f, T(0.18f));
        var allyImpact = ally?.PlayHitImpactAsync(T(CombatAnimationTiming.UnitShake)) ?? Task.CompletedTask;
        var sharedHp = shared?.AnimateToAsync(evt.TargetHpAfter, evt.TargetMaxHp, CombatAnimationTiming.HpBar)
            ?? Task.CompletedTask;
        await Task.WhenAll(allyImpact, sharedHp);
        EnsurePlaybackActive();
    }

    private async Task PlayHealedAsync(HealedEvent evt)
    {
        var rounded = MathF.Round(evt.Amount);
        if (rounded <= 0)
            return;
        var amount = Localization.FormatNumber(rounded);
        Sound.PlayCue(SoundCues.Heal);

        if (evt.Target.Side == ECombatSide.Enemy)
        {
            var enemy = _view!.GetEnemyUnit(evt.Target.Index);
            if (enemy is null)
                return;

            SpawnNumber(CenterOf(enemy), $"+{amount}", KemoPalette.Heal, DamageNumberStyle.Heal);
            await (enemy.HpBar?.AnimateToAsync(evt.HpAfter, evt.MaxHp, CombatAnimationTiming.HpBar) ?? Task.CompletedTask);
            EnsurePlaybackActive();
            return;
        }

        var shared = _view!.SharedHpBar;
        if (shared is not null)
            SpawnNumber(CenterOf(shared), $"+{amount}", KemoPalette.Heal, DamageNumberStyle.Heal);
        await Task.WhenAll(
            shared?.AnimateToAsync(evt.HpAfter, evt.MaxHp, CombatAnimationTiming.HpBar) ?? Task.CompletedTask,
            PlayAllyActionAsync(evt.Target, "buff"));
        EnsurePlaybackActive();
    }

    private void SpawnNumber(Vector2 globalCenter, string text, Color color, DamageNumberStyle style)
    {
        var number = _view!.SpawnDamageNumber();
        if (number is null)
            return;

        _ = number.PlayAsync(globalCenter, text, color, CombatAnimationTiming.DamageNumber, style);
    }

    private static Vector2 CenterOf(Control control) => control.GetGlobalTransform() * (control.Size / 2f);

    #endregion

    #region Buff

    private async Task PlayBuffAppliedAsync(BuffHolderRef holder, string buffId)
    {
        Sound.PlayCue(SoundCues.BuffGain);
        _view!.RefreshBuffs(holder);
        var icon = _view.GetBuffList(holder)?.FindIcon(buffId);
        await Task.WhenAll(
            icon is not null ? UnitTweens.PulseAsync(icon, 1.3f, T(CombatAnimationTiming.BuffPop)) : Task.CompletedTask,
            PlayAllyActionAsync(holder.Target, "buff"));
    }

    private Task PlayAllyActionAsync(CombatTargetRef target, string animation, bool returnToIdle = true)
    {
        if (target.Side != ECombatSide.Player)
            return Task.CompletedTask;
        if (target.Index >= 0)
            return _view!.GetAllyUnit(target.Index)?.PlayOnceAsync(animation, returnToIdle) ?? Task.CompletedTask;

        var actions = new List<Task>();
        var allyCount = _view!.AllyCount;
        for (var slot = 0; slot < allyCount; slot++)
        {
            var ally = _view.GetAllyUnit(slot);
            if (ally is not null)
                actions.Add(ally.PlayOnceAsync(animation, returnToIdle));
        }
        return Task.WhenAll(actions);
    }

    private async Task PlayBuffRemovedAsync(BuffRemovedEvent evt)
    {
        Sound.PlayCue(SoundCues.BuffLose);
        var icon = _view!.GetBuffList(evt.Holder)?.FindIcon(evt.BuffId);
        if (icon is not null)
        {
            await UnitTweens.FadeAsync(icon, 0f, T(CombatAnimationTiming.BuffPop));
            EnsurePlaybackActive();
            icon.Modulate = icon.Modulate with { A = 1f };
        }

        _view.RefreshBuffs(evt.Holder);
    }

    #endregion

    #region 普攻 / 敌人 / 球 / 能量

    private async Task PlayNormalAttackAsync(NormalAttackStrikeEvent evt)
    {
        var attacker = _view!.GetAllyUnit(evt.CharacterIndex);
        if (attacker is null || evt.Targets.Count == 0)
            return;

        var targetGlobals = ResolveTargetAnchors(evt.Targets);
        var charId = !string.IsNullOrWhiteSpace(evt.CharacterId)
            ? evt.CharacterId
            : _view.GetAllyDefinitionId(evt.CharacterIndex);
        var vfx = _view.PlayCombatVfxAsync(new CombatVfxRequest(
            charId,
            SkillId: null,
            AnimationId: null,
            SfxId: null,
            evt.Element,
            IsActiveSkill: false,
            IsFollowUp: !evt.IsOwnerStrike,
            TierIndex: 0,
            TierCount: 1,
            CenterOf(attacker.VisualAnchor),
            targetGlobals));
        var action = attacker.AttackPulseAsync(T(CombatAnimationTiming.UnitAttack));
        await Task.WhenAll(action, vfx);
        EnsurePlaybackActive();
        attacker.Play("idle");
    }

    private async Task PlayActiveSkillCastAsync(ActiveSkillCastEvent evt)
    {
        var caster = _view!.GetAllyUnit(evt.CharacterIndex);
        if (caster is null)
            return;

        var targetsEnemy = false;
        for (var i = 0; i < evt.Targets.Count; i++)
        {
            if (evt.Targets[i].Side == ECombatSide.Enemy)
            {
                targetsEnemy = true;
                break;
            }
        }

        var charId = !string.IsNullOrWhiteSpace(evt.CharacterId)
            ? evt.CharacterId
            : _view.GetAllyDefinitionId(evt.CharacterIndex);
        var targetGlobals = ResolveTargetAnchors(evt.Targets);
        var vfx = _view.PlayCombatVfxAsync(new CombatVfxRequest(
            charId,
            evt.SkillId,
            evt.AnimationId,
            evt.SfxId,
            evt.Element,
            IsActiveSkill: true,
            IsFollowUp: false,
            evt.TierIndex,
            evt.TierCount,
            CenterOf(caster.VisualAnchor),
            targetGlobals));
        var action = targetsEnemy
            ? caster.AttackPulseAsync(T(CombatAnimationTiming.UnitAttack))
            : caster.PlayOnceAsync("buff");
        await Task.WhenAll(action, vfx);
        EnsurePlaybackActive();
        caster.Play("idle");
    }

    private List<Vector2> ResolveTargetAnchors(IReadOnlyList<CombatTargetRef> targets)
    {
        var result = new List<Vector2>(targets.Count);
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            if (target.Side == ECombatSide.Enemy)
            {
                var enemy = _view!.GetEnemyUnit(target.Index);
                if (enemy is not null && enemy.IsInsideTree())
                    result.Add(CenterOf(enemy.VisualAnchor));
            }
            else if (target.Index >= 0)
            {
                var ally = _view!.GetAllyUnit(target.Index);
                if (ally is not null && ally.IsInsideTree())
                    result.Add(CenterOf(ally.VisualAnchor));
            }
            else
            {
                var count = _view!.AllyCount;
                for (var slot = 0; slot < count; slot++)
                {
                    var ally = _view.GetAllyUnit(slot);
                    if (ally is not null && ally.IsInsideTree())
                        result.Add(CenterOf(ally.VisualAnchor));
                }
            }
        }

        return result;
    }

    private async Task PlayEnemyActionStartedAsync(EnemyActionStartedEvent evt)
    {
        var enemy = _view!.GetEnemyUnit(evt.EnemyIndex);
        if (enemy is null)
            return;

        await enemy.PlayTelegraphAsync(T(0.14f));
        EnsurePlaybackActive();
        await UnitTweens.WaitAsync(this, T(CombatAnimationTiming.EnemyBeat));
        EnsurePlaybackActive();
        await enemy.LungeAsync(T(CombatAnimationTiming.UnitAttack));
    }

    private Task PlayEnemyAttackHitAsync(EnemyAttackHitEvent evt)
    {
        var enemy = _view!.GetEnemyUnit(evt.EnemyIndex);
        var ally = _view.GetAllyUnit(evt.Target.Index);
        if (enemy is null || ally is null || !enemy.IsInsideTree() || !ally.IsInsideTree())
            return Task.CompletedTask;

        var bubble = _view.SpawnWaterBubble();
        if (bubble is null)
            return Task.CompletedTask;

        return bubble.PlayAsync(CenterOf(enemy.VisualAnchor), CenterOf(ally.VisualAnchor));
    }

    private Task PlayEnemyActionEndedAsync(EnemyActionEndedEvent evt) =>
        UnitTweens.WaitAsync(this, T(CombatAnimationTiming.EnemyBeat));

    private async Task PlayOrbGainedAsync(OrbGainedEvent evt)
    {
        var orbs = _view!.OrbQueue;
        if (orbs is null)
            return;

        Sound.PlayCue(SoundCues.OrbGain);
        var slotIndex = evt.QueueCount - 1;
        var producer = evt.ProducerIndex >= 0 ? _view.GetAllyUnit(evt.ProducerIndex) : null;
        if (producer is not null && producer.IsInsideTree() && orbs.IsInsideTree())
        {
            await _view.PlayOrbFlightAsync(
                CenterOf(producer.VisualAnchor),
                orbs.GetSlotGlobalCenter(slotIndex),
                KemoPalette.Accent,
                T(0.22f));
            EnsurePlaybackActive();
        }

        // 按载荷先画这一格再闪：满员自动触发的球在事件到达界面时队列已经清空，
        // 读状态重绘会让刚入队的球不可见（整排闪光的 OrbsTriggeredEvent 随后才清空）。
        _view.PaintOrb(slotIndex, evt.OrbTypeId, evt.QueueCount, evt.ProducerIndex, evt.IsEternal);
        await orbs.FlashSlotAsync(slotIndex, T(CombatAnimationTiming.OrbFlash));
    }

    private async Task PlayOrbsTriggeredAsync(OrbsTriggeredEvent evt)
    {
        var orbs = _view!.OrbQueue;
        if (orbs is null)
            return;

        Sound.PlayCue(SoundCues.OrbTrigger);
        _view.ShakeStage(4.5f, T(0.18f));
        // 触发事件在结算前记录：先整排闪光，再按触发事件语义清空并重绘保留的永恒球，避免读终态提前露出同批后续产球。
        await orbs.FlashAllAsync(T(CombatAnimationTiming.OrbFlash));
        EnsurePlaybackActive();
        _view.ClearOrbs();
        if (evt.RetainedOrbs is { Count: > 0 } retained)
        {
            for (var i = 0; i < retained.Count; i++)
            {
                var orb = retained[i];
                _view.PaintOrb(i, orb.OrbTypeId, retained.Count, orb.ProducerIndex, orb.IsEternal);
            }
        }
    }

    private Task PlayEnergyChanged(EnergyChangedEvent evt)
    {
        _view!.GetAllyUnit(evt.CharacterIndex)?.SetEnergy(evt.Available, evt.Max);
        if (evt.CharacterIndex == _view.ControlledSlot)
            _view.ActorInfo?.SetEnergy(evt.Current, evt.Available, evt.Max);
        return Task.CompletedTask;
    }

    private Task PlayCrescendoChanged(CrescendoChangedEvent evt)
    {
        if (evt.Level > 0)
            Sound.PlayCue(SoundCues.Crescendo, pitchScale: 0.92f + Math.Min(evt.Level, 10) * 0.06f);
        _view?.SetCrescendo(evt.Level, evt.LastPlayedCost);
        return Task.CompletedTask;
    }

    public Task PlayMarbleFxBatchAsync(IReadOnlyList<MarbleFxEvent> batch)
    {
        if (_view is null || !IsInsideTree() || batch.Count == 0)
            return Task.CompletedTask;

        var events = new MarbleEvent[batch.Count];
        for (var i = 0; i < batch.Count; i++)
            events[i] = batch[i].Event;
        return _view.PlayMarbleFxBatchAsync(events);
    }

    private Task PlayMarbleFx(MarbleFxEvent evt) =>
        _view?.PlayMarbleFxBatchAsync([evt.Event]) ?? Task.CompletedTask;

    private async Task PlayCSkillTriggeredAsync(CSkillTriggeredEvent evt)
    {
        var caster = _view!.GetAllyUnit(evt.CharacterIndex);
        if (caster is null)
            return;

        Sound.PlayCue(SoundCues.CSkill);
        _view.ShakeStage(6.5f, T(0.22f));
        // C-Count 已在逻辑层结算后清空：用事件载荷把本次消耗量飘出来，避免脚下数值直接归零。
        SpawnNumber(CenterOf(caster), string.Format(Localization.Tr("UI_COMBAT_C_COUNT_FORMAT"), evt.CCount), KemoPalette.Accent, DamageNumberStyle.Accent);
        var highlight = caster.PlayCSkillHighlightAsync(evt.CCount);
        await Task.WhenAll(caster.AttackPulseAsync(T(CombatAnimationTiming.UnitAttack)), highlight);
        EnsurePlaybackActive();
        caster.Play("idle");
    }

    #endregion
}
