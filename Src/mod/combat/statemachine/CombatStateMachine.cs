using KemoCard.Mod.Combat.Commands;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Runtime;

namespace KemoCard.Mod.Combat.StateMachine;

public sealed class CombatStateMachine
{
    public ECombatPhase Phase { get; private set; }

    public CombatStateMachine(ECombatPhase initialPhase = ECombatPhase.BattleStart)
    {
        Phase = initialPhase;
    }

    internal void TransitionTo(ECombatPhase phase) => Phase = phase;

    public void Advance(CombatSimulation simulation)
    {
        ArgumentNullException.ThrowIfNull(simulation);

        switch (Phase)
        {
            case ECombatPhase.BattleStart:
                RunBattleStart(simulation);
                break;
            case ECombatPhase.CardExecution:
                ResolveEndPlayerTurn(simulation);
                break;
            case ECombatPhase.Enemy:
                ExecuteEnemyPhase(simulation);
                break;
        }
    }

    /// <summary>
    /// 规格 §6.1 BattleStart 权威顺序：注入技能（禁读写 SharedHp）→ 冻结补满 SharedHp
    /// → 每人开局抽满手牌 → 进入首个玩家阶段管线。
    /// </summary>
    internal void RunBattleStart(CombatSimulation simulation)
    {
        ArgumentNullException.ThrowIfNull(simulation);

        var team = simulation.PlayerTeam;
        simulation.Presentation.Emit(new BattleStartedEvent());
        simulation.Rules.DispatchBattleStart(simulation.CreateContext());
        team.SharedHpLocked = true;
        try
        {
            // 规格 §6.1 / 总规格 §2.2 权威开战顺序：
            // 1. 全部角色已解锁被动（槽位 0→2）→ 2. 队伍共享 Run 修饰（按插入序）→ 3. 遗物开战技能 → 4. 冻结补满 SharedHp。
            foreach (var entry in simulation.InitialBuffs)
                simulation.Buffs.Apply(
                    simulation,
                    new CombatTargetRef(ECombatSide.Player, entry.CharacterIndex),
                    entry.BuffId,
                    entry.Params);

            foreach (var entry in simulation.BattleStartSkills)
                ExecuteBattleStartSkill(simulation, entry);

            foreach (var id in simulation.Items.Relics)
            {
                if (!simulation.Definitions.Store.TryGetItem(id, out var relic) || relic.Kind != EItemKind.Relic)
                    continue;
                foreach (var reference in relic.BattleStartSkillRefs)
                    ExecuteBattleStartSkill(simulation, new BattleStartSkillEntry(reference.SkillId, -1, reference.Params));
            }
        }
        finally
        {
            team.SharedHpLocked = false;
        }

        team.FreezeAndFillSharedHp();

        // 敌人开战 buff：内容在 EnemyDto.buffRefs 声明（木桩的"每回合回血"等）。
        // 必须在 onWaveStart / 首个 onTurnStart 之前挂载，否则第一次钩子会漏。
        // 换波时也通过 ApplyEnemyInitialBuffs 挂载。
        simulation.ApplyEnemyInitialBuffs();
        simulation.CheckEndConditions();
        if (simulation.Phase is ECombatPhase.Victory or ECombatPhase.Defeat)
            return;

        simulation.Mechanisms.WaveEntry();
        if (team.IsDefeated || simulation.Phase is ECombatPhase.Victory or ECombatPhase.Defeat)
            return;

        // 阶层（波次）1 开始：开战被动已挂载，onWaveStart 在此补发一次（不清除 BattleStart / Wave 0 刚挂载的 Wave 期限 Buff）。
        simulation.Buffs.FireWaveStart(simulation, expireWaveBoundary: false);
        simulation.FlushOnDamagedHits();
        simulation.CheckEndConditions();
        if (simulation.Phase is ECombatPhase.Victory or ECombatPhase.Defeat)
            return;

        // 经仿真切相位：相位变化的表现事件（PhaseChanged）由 CombatSimulation.TransitionTo 统一记录。
        // 首回合开局抽牌并入首个玩家阶段（PlayerPhasePipeline 额外抽 FirstTurnExtraDraw 张）。
        simulation.RunTurnStart();
    }

    private static void ExecuteBattleStartSkill(CombatSimulation simulation, BattleStartSkillEntry entry)
    {
        // 非法技能 id：无操作（规格 §5.5 软失败）
        if (!simulation.Definitions.Store.TryGetSkill(entry.SkillId, out var skill))
            return;

        var source = entry.SourceCharacterIndex >= 0
            ? new CombatTargetRef(ECombatSide.Player, entry.SourceCharacterIndex)
            : CombatTargetRef.PlayerTeam;
        SkillPayloadExecutor.Execute(simulation, skill, source, ResolveBattleStartTargets(simulation, skill, source), entry.Params);
    }

    /// <summary>
    /// BattleStart 注入技能的目标解析：缺省为 self；玩家侧 <see cref="ETargetScope.All"/> 展开为全部槽位，
    /// <see cref="ETargetScope.Team"/> 解析为队伍账本。开战阶段没有敌人行动上下文，其余组合一律退回 self。
    /// </summary>
    private static IReadOnlyList<CombatTargetRef> ResolveBattleStartTargets(
        CombatSimulation simulation,
        SkillDto skill,
        CombatTargetRef source)
    {
        if (skill.TargetOverride is { Scope: ETargetScope.Team })
            return [CombatTargetRef.PlayerTeam];
        if (skill.TargetOverride is not { Scope: ETargetScope.All })
            return [source];

        return [.. Enumerable
            .Range(0, simulation.PlayerTeam.Characters.Count)
            .Select(index => new CombatTargetRef(ECombatSide.Player, index))];
    }

    public CombatApplyResult TryApply(CombatSimulation simulation, ICombatCommand command)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        ArgumentNullException.ThrowIfNull(command);

        return Phase switch
        {
            ECombatPhase.Player => TryApplyPlayerPhase(simulation, command),
            ECombatPhase.Marble => TryApplyMarblePhase(simulation, command),
            _ => new CombatApplyResult(false, $"阶段 {Phase} 不支持该指令。"),
        };
    }

    private static CombatApplyResult TryApplyMarblePhase(CombatSimulation simulation, ICombatCommand command)
    {
        if (command is LaunchMarbleCommand launch)
        {
            // 发射会触发 onMarbleLaunched 等钩子：成功后必须与其它弹珠指令一样冲刷受击、判终局并刷新瞄准。
            var launchResult = simulation.LaunchMarble(launch.AngleRadians);
            if (launchResult.Success)
                AfterMarbleCommand(simulation);
            return launchResult;
        }
        if (command is FocusMarbleTargetCommand mark)
            return simulation.FocusMarbleTarget(mark.EnemyIndex);
        if (command is EndMarbleCommand)
            return simulation.EndMarblesEarly();

        var result = command switch
        {
            CastActiveSkillCommand cast => ApplyCastActiveSkill(simulation, cast),
            UseConsumableCommand item => ApplyUseConsumable(simulation, item),
            _ => new CombatApplyResult(false, "UI_COMBAT_MARBLE_ACTION_INVALID"),
        };
        if (result.Success)
            AfterMarbleCommand(simulation);
        return result;
    }

    private static void AfterMarbleCommand(CombatSimulation simulation)
    {
        simulation.FlushOnDamagedHits();
        simulation.CheckEndConditions();
        if (simulation.Phase == ECombatPhase.Marble)
        {
            simulation.RefreshMarbleFocus();
            simulation.EnemyIntents.RefreshAll();
        }
    }

    private static CombatApplyResult TryApplyPlayerPhase(CombatSimulation simulation, ICombatCommand command)
    {
        if (simulation.PendingTurnStartDiscard is not null && command is not ResolveTurnStartDiscardCommand)
            return new CombatApplyResult(false, "UI_COMBAT_DISCARD_REQUIRED");

        var result = command switch
        {
            ResolveTurnStartDiscardCommand discard => ApplyResolveTurnStartDiscard(simulation, discard),
            PlayCardCommand playCard => ApplyPlayCard(simulation, playCard),
            CastActiveSkillCommand castSkill => ApplyCastActiveSkill(simulation, castSkill),
            UseConsumableCommand consumable => ApplyUseConsumable(simulation, consumable),
            EndTurnCommand => ApplyEndTurn(simulation),
            TriggerOrbsCommand => ApplyTriggerOrbs(simulation),
            _ => new CombatApplyResult(false, "玩家阶段尚未实现该指令。"),
        };

        if (result.Success)
        {
            // 主动技 / 消耗品 / 充能球触发的敌人反伤可能留下受击钩子，必须在本指令收尾冲刷后再判终局。
            simulation.FlushOnDamagedHits();
            if (simulation.Phase == ECombatPhase.Player)
                simulation.CheckEndConditions();
        }

        return result;
    }

    private static CombatApplyResult ApplyResolveTurnStartDiscard(CombatSimulation simulation, ResolveTurnStartDiscardCommand command)
    {
        var pending = simulation.PendingTurnStartDiscard;
        if (pending is null)
            return new CombatApplyResult(false, "UI_COMBAT_MARBLE_ACTION_INVALID");

        var distinct = command.DiscardCards.Distinct().ToList();
        var teamHandCount = simulation.PlayerTeam.CardPiles.HandCount;
        var maxAllowed = Math.Min(pending.MaxCount, teamHandCount);
        var minAllowed = Math.Min(pending.MinCount, teamHandCount);
        if (distinct.Count != command.DiscardCards.Count || distinct.Count < minAllowed || distinct.Count > maxAllowed)
            return new CombatApplyResult(false, "UI_COMBAT_ILLEGAL_TARGET");

        foreach (var choice in distinct)
        {
            if (choice.CharacterIndex < 0 || choice.CharacterIndex >= simulation.PlayerTeam.Characters.Count ||
                !simulation.PlayerTeam.Characters[choice.CharacterIndex].HandSlots.Any(s =>
                    !s.IsEmpty && string.Equals(s.RuntimeInstanceId, choice.RuntimeInstanceId, StringComparison.Ordinal)))
            {
                return new CombatApplyResult(false, "UI_COMBAT_ILLEGAL_TARGET");
            }
        }

        var previousChannel = simulation.CurrentDiscardChannel;
        simulation.SetDiscardChannel(EDiscardChannel.ActiveSkill);
        var discarded = 0;
        try
        {
            foreach (var choice in distinct)
            {
                if (SkillActionExecutor.DiscardHandCard(simulation, choice))
                    discarded++;
            }
        }
        finally
        {
            simulation.SetDiscardChannel(previousChannel);
        }

        simulation.SetLastDiscardCount(discarded);
        simulation.RecordDiscardedCards(pending.CharacterIndex, discarded);
        if (discarded > 0)
        {
            simulation.FlushLeapPlays();
            var drawTotal = (int)Math.Min((long)discarded * pending.DrawMultiplier, CombatConstants.TeamHandLimit);
            PresentationEmitter.DrawTeamAndEmit(simulation, drawTotal);
        }

        simulation.ActivateNextTurnStartDiscard();
        return new CombatApplyResult(true);
    }

    private static CombatApplyResult ApplyUseConsumable(CombatSimulation simulation, UseConsumableCommand command)
    {
        if (command.ConsumableSlot < 0 || command.ConsumableSlot >= CombatItemInventory.ConsumableCapacity ||
            simulation.Items.Consumables[command.ConsumableSlot] != command.ItemId ||
            !simulation.Definitions.Store.TryGetItem(command.ItemId, out var item) || item.Kind != EItemKind.Consumable ||
            !CombatCommandValidator.TryGetCharacter(simulation, command.CharacterIndex, out _, out _))
            return new CombatApplyResult(false, "UI_ITEM_INVALID");
        if (item.UseSkillRefs.Count == 0 || item.UseSkillRefs.Any(reference =>
            !simulation.Definitions.Store.TryGetSkill(reference.SkillId, out _)))
            return new CombatApplyResult(false, "UI_ITEM_INVALID");
        if (!simulation.CanUseItemInCurrentPhase(item))
            return new CombatApplyResult(false, "UI_COMBAT_MARBLE_ACTION_INVALID");

        var spec = item.TargetSpec ?? new TargetSpecDto { Side = ETargetSide.Self, Scope = ETargetScope.Self };
        var targets = CombatTargeting.ResolvePlayerTargets(simulation, spec.Side, spec.Scope, spec.TargetCount,
            command.CharacterIndex, command.Targets, out _);
        if (targets is null)
            return new CombatApplyResult(false, "UI_ITEM_INVALID_TARGET");

        simulation.Items.RemoveConsumable(command.ConsumableSlot, command.ItemId);
        // 队伍范围消耗品（如治疗药水）以队伍为源，避免选中角色的 HealingDealtScale 污染固定道具效果。
        var source = spec.Scope == ETargetScope.Team
            ? CombatTargetRef.PlayerTeam
            : new CombatTargetRef(ECombatSide.Player, command.CharacterIndex);
        foreach (var reference in item.UseSkillRefs)
        {
            simulation.Definitions.Store.TryGetSkill(reference.SkillId, out var skill);
            SkillPayloadExecutor.Execute(simulation, skill, source, targets, reference.Params);
        }
        return new CombatApplyResult(true);
    }

    /// <summary>
    /// 主动触发充能球：不占"已行动"、不消耗能量，因此不会推动阶段推进（出牌阶段内可重复触发）。
    /// </summary>
    private static CombatApplyResult ApplyTriggerOrbs(CombatSimulation simulation)
    {
        var result = simulation.Orbs.TriggerManual(simulation);
        return result.Triggered
            ? new CombatApplyResult(true)
            : new CombatApplyResult(false, result.Error ?? "充能球触发失败。");
    }

    private static CombatApplyResult ApplyPlayCard(CombatSimulation simulation, PlayCardCommand command)
    {
        var validation = CombatCommandValidator.ValidateCardPlay(simulation, command,
            out var character, out var slot, out var card, out var targets, out var paid);
        if (!validation.Success)
            return validation;

        if (paid < 0)
            character.GainAvailableEnergy(-paid);
        else if (!character.TryConsumeAvailableEnergy(paid))
            return new CombatApplyResult(false, "可用能量不足。");

        var previousChannel = simulation.CurrentDiscardChannel;
        simulation.SetDiscardChannel(EDiscardChannel.CardExecution);
        simulation.RecordPlayedCard(card.Id, command.CharacterIndex);
        simulation.Presentation.Emit(new CardSettleStartedEvent(
            command.CharacterIndex, slot.SlotIndex, card.Id, targets));
        var runtimeId = slot.RuntimeInstanceId!;
        var hadMirror = simulation.TakeMirror(runtimeId);
        character.ConsumePendingCostDelta(card);
        var tempMod = simulation.TakeTempCardModifier(runtimeId);
        if (tempMod is not null && (tempMod.OnPlayCpDelta != 0 || tempMod.OnPlayTeamSkillDamageBonus != 0f))
            simulation.AddTurnOnPlayBonuses(tempMod.OnPlayCpDelta, tempMod.OnPlayTeamSkillDamageBonus);
        simulation.RecordCrescendoCardPlayed(paid);
        simulation.SetCurrentCardPaidCost(paid);
        simulation.SetCurrentCardHasMirror(hadMirror);
        character.BeginResolvingCard(slot);
        PresentationEmitter.EmitEnergy(simulation, command.CharacterIndex);
        simulation.Presentation.Emit(new CardDiscardedEvent(
            command.CharacterIndex, slot.SlotIndex, card.Id, EDiscardChannel.CardExecution, runtimeId));
        try
        {
            using (simulation.EnterCardContext(card.CardType, command.CharacterIndex, card.Element, 0f))
            {
                var source = new CombatTargetRef(ECombatSide.Player, command.CharacterIndex);
                foreach (var reference in card.SkillRefs)
                {
                    if (simulation.Definitions.Store.TryGetSkill(reference.SkillId, out var skill))
                        SkillPayloadExecutor.Execute(simulation, skill, source, targets, reference.Params);
                }
            }

            // 卡牌专属增伤 / 物理卡段数加成仅作用于卡牌自身载荷，不泄漏到结算后钩子与反击。
            simulation.SetLastSettledCard(card, command.CharacterIndex, targets);
            simulation.Buffs.FireCardSettled(simulation, command.CharacterIndex);
            simulation.Buffs.FireAnyAllyCardSettled(simulation, command.CharacterIndex);
            simulation.SyncMarbleThresholds();
            simulation.FlushOnDamagedHits();
        }
        finally
        {
            simulation.SetLastSettledCard(null, -1);
            simulation.RecordCardPaidCostAfterPlay(paid);
            simulation.SetCurrentCardPaidCost(0);
            simulation.SetCurrentCardHasMirror(false);
            character.FinishResolvingCard();
            simulation.SetDiscardChannel(previousChannel);
        }

        simulation.Presentation.Emit(new CardSettleEndedEvent(command.CharacterIndex, slot.SlotIndex, card.Id));
        return new CombatApplyResult(true);
    }

    /// <summary>
    /// [跃迁]（<c>kw.leap</c>）：手牌被弃置后立即免费自动打出该卡的 <see cref="CardDto.SkillRefs"/>。
    /// 不扣能量、<c>paidCost = 0</c>；目标与玩家选目标共用合法池与嘲讽口径
    /// （Self → 自己，Team → 队伍账本，Enemy All → 全部存活敌人，Enemy Single/Random → 首个存活敌人 / 随机存活敌人，
    /// Ally → 其他队友，无其他队友时回退自身）。
    /// 保留并恢复外层 <c>CurrentDiscardChannel / CurrentCardPaidCost / LastSettledCard / CurrentCardType / CurrentCardSourceIndex</c>，
    /// 递归由 <see cref="EffectExecutionBudget"/> 守护。
    /// </summary>
    internal static void ResolveFreePlayedCard(
        CombatSimulation simulation,
        int characterIndex,
        CardDto card,
        int slotIndex,
        string? runtimeInstanceId)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        ArgumentNullException.ThrowIfNull(card);
        if (characterIndex < 0 || characterIndex >= simulation.PlayerTeam.Characters.Count)
            return;
        if (simulation.Phase is ECombatPhase.Victory or ECombatPhase.Defeat)
            return;

        using var scope = simulation.EffectBudget.TryEnter();
        if (scope is null)
            return;

        var source = new CombatTargetRef(ECombatSide.Player, characterIndex);
        var targets = ResolveFreePlayedCardTargets(simulation, characterIndex, card);
        var previousChannel = simulation.CurrentDiscardChannel;
        var previousPaidCost = simulation.CurrentCardPaidCost;
        var previousHadMirror = simulation.CurrentCardHasMirror;
        var previousLastCard = simulation.LastSettledCard;
        var previousLastCardOwner = simulation.LastSettledCardOwnerIndex;
        var previousLastCardTargets = simulation.LastSettledCardTargets;
        var hadMirror = runtimeInstanceId is not null && simulation.TakeMirror(runtimeInstanceId);
        simulation.RecordPlayedCard(card.Id, characterIndex);
        simulation.Presentation.Emit(new CardSettleStartedEvent(characterIndex, slotIndex, card.Id, targets));
        simulation.SetDiscardChannel(EDiscardChannel.CardExecution);
        try
        {
            simulation.SetCurrentCardPaidCost(0);
            simulation.SetCurrentCardHasMirror(hadMirror);
            using (simulation.EnterCardContext(card.CardType, characterIndex, card.Element, 0f))
            {
                foreach (var reference in card.SkillRefs)
                {
                    if (simulation.Definitions.Store.TryGetSkill(reference.SkillId, out var skill))
                        SkillPayloadExecutor.Execute(simulation, skill, source, targets, reference.Params);
                }
            }

            simulation.SetLastSettledCard(card, characterIndex, targets);
            simulation.Buffs.FireCardSettled(simulation, characterIndex);
            simulation.Buffs.FireAnyAllyCardSettled(simulation, characterIndex);
            simulation.SyncMarbleThresholds();
            simulation.FlushOnDamagedHits();
        }
        finally
        {
            simulation.SetLastSettledCard(previousLastCard, previousLastCardOwner, previousLastCardTargets);
            simulation.SetCurrentCardPaidCost(previousPaidCost);
            simulation.SetCurrentCardHasMirror(previousHadMirror);
            simulation.SetDiscardChannel(previousChannel);
        }

        simulation.Presentation.Emit(new CardSettleEndedEvent(characterIndex, slotIndex, card.Id));
    }

    /// <summary>
    /// 免费重复结算刚刚结算完成的上一张卡牌一次（帕格尼尼 2★ 被动「蓝色颤音」等）：
    /// 不扣能量、不变更渐强/渐弱、不会重入触发自身。
    /// </summary>
    internal static void ResolveRepeatedCard(CombatSimulation simulation)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        if (simulation.IsRepeatingCard)
            return;
        var card = simulation.LastSettledCard;
        var ownerIndex = simulation.LastSettledCardOwnerIndex;
        if (card is null || ownerIndex < 0 || ownerIndex >= simulation.PlayerTeam.Characters.Count)
            return;
        if (simulation.Phase is ECombatPhase.Victory or ECombatPhase.Defeat)
            return;

        using var scope = simulation.EffectBudget.TryEnter();
        if (scope is null)
            return;

        var originalTargets = simulation.LastSettledCardTargets;
        var stillValid = originalTargets.Count > 0 && originalTargets.All(t =>
            t.Side != ECombatSide.Enemy || (t.Index >= 0 && t.Index < simulation.EnemyTeam.Enemies.Count && simulation.EnemyTeam.Enemies[t.Index].IsAlive));
        var targets = stillValid ? originalTargets : ResolveFreePlayedCardTargets(simulation, ownerIndex, card);
        var source = new CombatTargetRef(ECombatSide.Player, ownerIndex);

        var previousChannel = simulation.CurrentDiscardChannel;
        simulation.IsRepeatingCard = true;
        simulation.Presentation.Emit(new CardSettleStartedEvent(ownerIndex, -1, card.Id, targets));
        simulation.SetDiscardChannel(EDiscardChannel.CardExecution);
        try
        {
            // 「免费」只表示不再次扣除能量 / 不触碰渐强渐弱；重放仍应沿用原牌的实际付费费用，
            // 否则费用阈值、高费增伤等卡牌自身效果会在重放时被错误降档。当前上下文正处原牌结算钩子中。
            using (simulation.EnterCardContext(card.CardType, ownerIndex, card.Element, 0f))
            {
                foreach (var reference in card.SkillRefs)
                {
                    if (simulation.Definitions.Store.TryGetSkill(reference.SkillId, out var skill))
                        SkillPayloadExecutor.Execute(simulation, skill, source, targets, reference.Params);
                }
            }

            simulation.SyncMarbleThresholds();
            simulation.FlushOnDamagedHits();
        }
        finally
        {
            simulation.SetDiscardChannel(previousChannel);
            simulation.IsRepeatingCard = false;
        }

        simulation.Presentation.Emit(new CardSettleEndedEvent(ownerIndex, -1, card.Id));
    }

    /// <summary>[跃迁] 自动打出的默认合法目标解析（不要求玩家点选；单体敌人取首个存活敌人）。</summary>
    internal static IReadOnlyList<CombatTargetRef> ResolveFreePlayedCardTargets(
        CombatSimulation simulation,
        int characterIndex,
        CardDto card)
    {
        var source = new CombatTargetRef(ECombatSide.Player, characterIndex);
        if (card.TargetScope == ETargetScope.Team)
            return [CombatTargetRef.PlayerTeam];
        if (card.TargetScope == ETargetScope.Self || card.TargetSide == ETargetSide.Self)
            return [source];

        // 与玩家选目标 / 敌方 AI 共用同一合法池与嘲讽口径（单点/随机受最高嘲讽限制）。
        var legal = CombatTargeting.CollectLegalTargetsForScope(
            simulation, card.TargetSide, card.TargetScope, characterIndex);

        if (card.TargetSide == ETargetSide.Enemy)
        {
            if (card.TargetScope == ETargetScope.All)
                return legal;
            if (legal.Count == 0)
                return [];
            if (card.TargetScope == ETargetScope.RandomN)
            {
                var count = Math.Clamp(card.TargetCount, 1, legal.Count);
                return CombatTargetResolver.PickRandomTargets(legal, count, simulation.RetargetRng);
            }

            return [legal[0]];
        }

        if (card.TargetSide == ETargetSide.Ally)
        {
            if (card.TargetScope == ETargetScope.All)
                return legal.Count > 0 ? legal : [source];
            if (legal.Count == 0)
                return [source];
            if (card.TargetScope == ETargetScope.RandomN)
            {
                var count = Math.Clamp(card.TargetCount, 1, legal.Count);
                return CombatTargetResolver.PickRandomTargets(legal, count, simulation.RetargetRng);
            }

            return [legal[0]];
        }

        if (card.TargetScope == ETargetScope.All)
            return legal;
        if (card.TargetScope == ETargetScope.RandomN)
        {
            if (legal.Count == 0)
                return [source];
            var count = Math.Clamp(card.TargetCount, 1, legal.Count);
            return CombatTargetResolver.PickRandomTargets(legal, count, simulation.RetargetRng);
        }

        // Any 单体沿用「优先敌方」旧口径。
        var enemyLegal = CombatTargeting.CollectLegalTargetsForScope(
            simulation, ETargetSide.Enemy, ETargetScope.Single, characterIndex);
        return enemyLegal.Count > 0 ? [enemyLegal[0]] : [source];
    }

    #region 主动技蓄力链（规格 §5）

    /// <summary>
    /// 规格 §5.3 / §5.4：按当前 <c>S</c> 解析出最高可用档 → 按该档目标规格校验 targets
    /// → 扣累计阈值 <c>T_k</c> → 执行技能载荷 → 处理目标丢失。不扣可用能量、不占已行动。
    /// </summary>
    private static CombatApplyResult ApplyCastActiveSkill(CombatSimulation simulation, CastActiveSkillCommand command)
    {
        if (!CombatCommandValidator.TryGetCharacter(simulation, command.CharacterIndex, out var character, out var error))
            return new CombatApplyResult(false, error);
        if (character.IsSealed)
            return new CombatApplyResult(false, "角色处于封印，无法释放主动技。");
        if (character.ActiveSkillChain.Count == 0)
            return new CombatApplyResult(false, "该角色没有配置主动技。");

        var tierIndex = character.ResolveCastableTier();
        if (tierIndex < 0)
            return new CombatApplyResult(false, "技能计数不足，无法释放主动技。");

        var skillId = character.ActiveSkillChain[tierIndex].SkillId;
        if (!simulation.Definitions.Store.TryGetSkill(skillId, out var skill))
            return new CombatApplyResult(false, "主动技档位的技能定义不存在。");
        if (simulation.Phase == ECombatPhase.Marble && skill.CardPhaseOnly)
            return new CombatApplyResult(false, "UI_COMBAT_MARBLE_ACTION_INVALID");

        var resolvedTargets = CombatTargeting.ResolveActiveSkillTargets(
            simulation,
            skill,
            command.CharacterIndex,
            command.Targets,
            out var targetError);
        if (resolvedTargets is null)
            return new CombatApplyResult(false, targetError);

        if (command.DiscardSlots is { Count: > 0 } slots && (command.DiscardCards is { Count: > 0 } ||
            slots.Any(index => index < 0 || index >= character.HandSlots.Count || character.HandSlots[index].IsEmpty)))
            return new CombatApplyResult(false, "请选择合法数量的手牌进行弃置。");

        var chosen = command.DiscardCards ?? command.DiscardSlots?.Select(index =>
            new HandCardChoice(command.CharacterIndex, character.HandSlots[index].RuntimeInstanceId!)).ToArray() ?? [];
        var plan = DiscardSelection.BuildPlan(simulation, skill, command.CharacterIndex, resolvedTargets);
        List<AssignedDiscard>? plannedDiscards = null;
        if (plan is not null && !plan.TryAssign(chosen, out plannedDiscards) ||
            plan is null && chosen.Count > 0)
            return new CombatApplyResult(false, "请选择合法数量的手牌进行弃置。");

        // 先扣阈值再跑载荷：载荷里可显式 +S 做连发（规格 §5.3）。
        character.PaySkillCounter(character.GetTierThreshold(tierIndex));
        if (skill.TargetOverride?.Scope == ETargetScope.RandomN)
            simulation.RecordRandomTargetSkillCast();

        simulation.Presentation.Emit(new ActiveSkillCastEvent(
            command.CharacterIndex,
            character.DefinitionId,
            skill.Id,
            tierIndex,
            character.ActiveSkillChain.Count,
            resolvedTargets,
            skill.AnimationId,
            skill.SfxId,
            character.Element));

        var source = new CombatTargetRef(ECombatSide.Player, command.CharacterIndex);
        var previousChannel = simulation.CurrentDiscardChannel;
        var previousSelection = simulation.SelectedDiscardCards;
        var previousPlan = simulation.PlannedDiscards;
        simulation.SelectedDiscardCards = null;
        simulation.PlannedDiscards = plannedDiscards;
        simulation.SetDiscardChannel(EDiscardChannel.ActiveSkill);
        try
        {
            SkillPayloadExecutor.Execute(simulation, skill, source, resolvedTargets);
        }
        finally
        {
            simulation.SetDiscardChannel(previousChannel);
            simulation.SelectedDiscardCards = previousSelection;
            simulation.PlannedDiscards = previousPlan;
        }

        // 被动钩子：持有者释放主动技后触发（如 chalux 被动6），以及全队监听主动技释放。
        simulation.RecordActiveSkillCastThisTurn(command.CharacterIndex);
        simulation.Buffs.FireActiveSkillCast(simulation, command.CharacterIndex);
        simulation.Buffs.FireAnyAllyActiveSkillCast(simulation, command.CharacterIndex);
        simulation.SyncMarbleThresholds();

        return new CombatApplyResult(true);
    }

    #endregion

    private static CombatApplyResult ApplyEndTurn(CombatSimulation simulation)
    {
        simulation.BeginMarblePhase();
        return new CombatApplyResult(true);
    }

    private static void ResolveEndPlayerTurn(CombatSimulation simulation)
    {
        simulation.NormalAttacks.SettleMarblePhase(simulation);
        simulation.FlushOnDamagedHits();
        simulation.CheckEndConditions();
        if (simulation.Phase == ECombatPhase.CardExecution)
            simulation.TransitionTo(ECombatPhase.Enemy);
    }

    private static void ExecuteEnemyPhase(CombatSimulation simulation)
    {
        simulation.EnemyPhaseNumber++;
        var enemyCount = simulation.EnemyTeam.Enemies.Count;
        simulation.SetDiscardChannel(EDiscardChannel.Other);
        simulation.IsInEnemyActionLoop = true;
        try
        {
            for (var enemyIndex = 0; enemyIndex < enemyCount; enemyIndex++)
            {
                if (simulation.PlayerTeam.IsDefeated)
                    break;

                var enemy = simulation.EnemyTeam.Enemies[enemyIndex];
                if (!enemy.IsAlive || enemy.FirstEnemyPhase > simulation.EnemyPhaseNumber)
                    continue;

                simulation.EnemyActionIndex = enemyIndex;
                simulation.EnemyLifeBars.PrepareAction(enemyIndex);
                if (simulation.PlayerTeam.IsDefeated)
                    break;
                if (!enemy.IsAlive)
                    continue;

                enemy.RefreshPriorityAction(simulation);

                // 行动计数（2026-09-23）：> 1 时本回合只递减、不行动——把它设为 2 即"推迟到下个回合"。
                if (enemy.ActionCount > 1)
                {
                    enemy.DecrementActionCount();
                    enemy.IntentSkillId = null;
                    continue;
                }

                var skillId = enemy.NextAction?.SkillId ?? enemy.PlannedSkillId ?? simulation.EnemyAi.ChooseSkill(enemy, simulation.EnemyAiRng);
                enemy.PlannedSkillId = null;
                enemy.IntentSkillId = skillId;
                if (skillId is null)
                    continue;

                simulation.Presentation.Emit(new EnemyActionStartedEvent(enemyIndex, skillId));
                var lifeBarBefore = enemy.LifeBarIndex;
                var sequenceBefore = enemy.ActionSequenceIndex;
                ExecuteEnemySkill(simulation, enemyIndex, skillId);
                simulation.Presentation.Emit(new EnemyActionEndedEvent(enemyIndex, skillId));
                enemy.CompleteSequenceAction(lifeBarBefore, sequenceBefore);
                if (simulation.PlayerTeam.IsDefeated)
                    break;
            }
        }
        finally
        {
            simulation.IsInEnemyActionLoop = false;
            simulation.EnemyActionIndex = int.MaxValue;
        }

        if (simulation.PlayerTeam.IsDefeated)
        {
            simulation.CheckEndConditions();
            return;
        }

        // 循环内的反击 / 受击钩子可能已在最终波击杀全部敌人或触发规则终局：
        // 必须先在回合末管线（含 DOT / 产球）之前结算终局，避免本应 Victory 被回合末伤害改判 Defeat。
        simulation.CheckEndConditions();
        if (simulation.Phase is ECombatPhase.Victory or ECombatPhase.Defeat or ECombatPhase.Player)
            return;

        // 回合结束管线（规则 / 领域 / buff 时长 / 充能球产出）与玩家阶段清波共用 ResolveTurnEnd，
        // 每回合只结算一次（幂等）。
        simulation.ResolveTurnEnd();

        simulation.CheckEndConditions();
        if (simulation.Phase is ECombatPhase.Victory or ECombatPhase.Defeat or ECombatPhase.Player)
            return;

        simulation.BeginNextTurn(incrementTurnsIntoWave: true);
    }

    private static void ExecuteEnemySkill(CombatSimulation simulation, int enemyIndex, string skillId)
    {
        if (!simulation.Definitions.Store.TryGetSkill(skillId, out var skill))
            return;

        SkillRefDto? skillRef = null;
        var enemy = simulation.EnemyTeam.Enemies[enemyIndex];
        if (simulation.Definitions.Store.TryGetEnemy(enemy.DefinitionId, out var enemyDef))
        {
            skillRef = enemyDef.SkillRefs.FirstOrDefault(
                entry => string.Equals(entry.SkillId, skillId, StringComparison.Ordinal));
        }

        var source = new CombatTargetRef(ECombatSide.Enemy, enemyIndex);
        var targets = CombatTargetResolver.ResolveEnemySkillTargets(simulation, skill, enemyIndex);
        SkillPayloadExecutor.Execute(simulation, skill, source, targets, skillRef?.Params);
        // 受击钩子（onDamaged）：一次敌方技能的全部伤害先结算完，再按受击次数补触发。
        simulation.FlushOnDamagedHits();
    }

    internal static List<CombatTargetRef> PickRandomTargets(List<CombatTargetRef> legal, int count, HostRng rng) =>
        CombatTargetResolver.PickRandomTargets(legal, count, rng);
}
