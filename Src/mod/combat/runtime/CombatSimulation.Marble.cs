using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.StateMachine;

namespace KemoCard.Mod.Combat.Runtime;

public sealed partial class CombatSimulation
{
    /// <summary>
    /// 弹珠阶段玩家聚焦（Focus）的敌方索引；-1 表示未聚焦。
    /// 注意与角色施加的 <c>debuff.marked</c>「标记」区分：Focus 是玩家本轮 Count 的分配优先级，Mark 是内容 Buff。
    /// </summary>
    public int MarbleFocusedEnemyIndex { get; private set; } = -1;

    public bool CanUseItemInCurrentPhase(ItemDto item) => Phase == ECombatPhase.Player ||
        Phase == ECombatPhase.Marble && !item.CardPhaseOnly && item.UseSkillRefs.All(reference =>
            Definitions.Store.TryGetSkill(reference.SkillId, out var skill) && !skill.CardPhaseOnly);

    #region 弹珠阶段

    internal void BeginMarblePhase()
    {
        MarbleFocusedEnemyIndex = -1;
        var owner = Marble.OwnerSlotIndex;
        if (owner >= 0)
        {
            var rawBonus = PlayerTeam.Characters[owner].Asc.GetCurrentValue(AttributeIds.NormalAttackCount);
            var teamBonus = 0f;
            foreach (var ch in PlayerTeam.Characters)
                teamBonus += MathF.Max(0f, ch.Asc.GetCurrentValue(AttributeIds.TeamBaseBallsBonus));
            var totalBonus = (float.IsFinite(rawBonus) ? MathF.Max(0f, rawBonus) : 0f) +
                (float.IsFinite(teamBonus) ? teamBonus : 0f);
            var bonus = Math.Clamp((int)totalBonus, 0, MarblePhysicsConfig.MaxActiveBallsLimit);
            for (var i = 0; i < bonus; i++)
                Marble.EnqueueBall(Marble.BaseBallSpec);

            var rawExtraBlue = PlayerTeam.Characters[owner].Asc.GetCurrentValue(AttributeIds.ExtraBlueBalls);
            var extraBlue = Math.Clamp(
                (int)(float.IsFinite(rawExtraBlue) ? MathF.Max(0f, rawExtraBlue) : 0f),
                0,
                MarblePhysicsConfig.MaxActiveBallsLimit);
            for (var i = 0; i < extraBlue; i++)
                Marble.EnqueueBall(Marble.BaseBallSpec.WithColor(MarbleColor.Blue));

            var rawExtraRed = PlayerTeam.Characters[owner].Asc.GetCurrentValue(AttributeIds.ExtraRedBalls);
            var extraRed = Math.Clamp(
                (int)(float.IsFinite(rawExtraRed) ? MathF.Max(0f, rawExtraRed) : 0f),
                0,
                MarblePhysicsConfig.MaxActiveBallsLimit);
            for (var i = 0; i < extraRed; i++)
                Marble.EnqueueBall(Marble.BaseBallSpec.WithColor(MarbleColor.Red));

            var totalExtraYellow = 0f;
            foreach (var ch in PlayerTeam.Characters)
            {
                var rawYellow = ch.Asc.GetCurrentValue(AttributeIds.ExtraYellowBalls);
                if (float.IsFinite(rawYellow) && rawYellow > 0f)
                    totalExtraYellow += rawYellow;
            }
            var extraYellow = Math.Clamp((int)totalExtraYellow, 0, MarblePhysicsConfig.MaxActiveBallsLimit);
            for (var i = 0; i < extraYellow; i++)
                Marble.EnqueueBall(Marble.BaseBallSpec.WithColor(MarbleColor.Yellow));

            var rawExtraColorless = PlayerTeam.Characters[owner].Asc.GetCurrentValue(AttributeIds.ExtraColorlessBalls);
            var extraColorless = Math.Clamp(
                (int)(float.IsFinite(rawExtraColorless) ? MathF.Max(0f, rawExtraColorless) : 0f),
                0,
                MarblePhysicsConfig.MaxActiveBallsLimit);
            for (var i = 0; i < extraColorless; i++)
                Marble.EnqueueBall(Marble.BaseBallSpec.WithColor(MarbleColor.None));
        }
        RefreshMarbleFocus();
        SyncMarbleThresholds();
        SyncRedPegScoreBonus();
        if (MathF.Abs(Marble.BallSizeMultiplier - 1f) > 1e-4f)
            Marble.Queue.ScaleAllRadius(Marble.BallSizeMultiplier, 2f, Marble.Config.MaxBallRadius);
        TransitionTo(ECombatPhase.Marble);
        // 相位切换后再分发阶段开始钩子：钩子内可安全读取 Phase == Marble，且表现事件排在 PhaseChangedEvent 之后。
        Buffs.FireMarblePhaseStart(this);
        FinishIfMarblesEmpty();
    }

    internal CombatApplyResult LaunchMarble(float angle)
    {
        if (!Marble.TryLaunch(angle))
            return new(false, "UI_COMBAT_MARBLE_ACTION_INVALID");
        Buffs.FireMarbleLaunched(this);
        return new(true);
    }

    public void StepMarble() => StepMarble(events: null);

    /// <summary>
    /// 推进一个固定物理步；传入 <paramref name="events"/> 时同步收集本步弹珠表现事件（撞钉 / 撞墙 / 离盘 / 合并），
    /// 与无参重载保持完全一致的物理推进与确定性。
    /// </summary>
    public void StepMarble(List<MarbleEvent>? events)
    {
        if (Phase != ECombatPhase.Marble)
            return;
        var prevTurn = TurnNumber;
        var prevPhase = Phase;
        var stepped = false;
        if (Marble.HasActiveSimulationBodies)
        {
            stepped = true;
            if (events is not null)
                Marble.StepInto(events);
            else
                Marble.StepPhysics();
        }
        CheckEndConditions();
        if (Phase == ECombatPhase.Marble)
            FinishIfMarblesEmpty();
        // 瞄准期（无活动球）的空步不进入重放日志：否则玩家停留多久就会累积多少步，
        // 回合重置时还要把这一大段无副作用的步进重放一遍。
        if (stepped || Phase != prevPhase)
            RecordMarbleStep(prevTurn);
    }

    private void FinishIfMarblesEmpty()
    {
        if (Marble.Queue.Count != 0 || Marble.HasActiveSimulationBodies)
            return;

        // 延迟镭射在全部弹珠 / 特殊碰撞物结束之后、进入结算之前发射，命中记分并入本轮结算。
        FlushDeferredFireLasers();
        // 镭射命中 Spawn 钉会生成新的特殊碰撞物：不能立刻切相位把它们清掉，留在弹珠阶段继续模拟。
        if (Marble.Queue.Count != 0 || Marble.HasActiveSimulationBodies)
            return;
        TransitionTo(ECombatPhase.CardExecution);
    }

    internal CombatApplyResult EndMarblesEarly()
    {
        // 弹珠阶段随时可以提前结束（首次发射前的提示由界面负责，不进逻辑判定）。
        if (Phase != ECombatPhase.Marble)
            return new(false, "UI_COMBAT_MARBLE_ACTION_INVALID");
        // 提前结束不再补发会生成新碰撞物的 Spawn 效果，避免生成即被清空并消耗次数。
        FlushDeferredFireLasers(allowSpawn: false);
        TransitionTo(ECombatPhase.CardExecution);
        return new(true);
    }

    internal CombatApplyResult FocusMarbleTarget(int index)
    {
        if (index < 0 || !LegalMarbleFocusTargets().Contains(index))
            return new(false, "UI_COMBAT_ILLEGAL_TARGET");
        MarbleFocusedEnemyIndex = index;
        return new(true);
    }

    internal void RefreshMarbleFocus()
    {
        var legal = LegalMarbleFocusTargets();
        if (!legal.Contains(MarbleFocusedEnemyIndex))
            MarbleFocusedEnemyIndex = legal.FirstOrDefault(-1);
    }

    public IReadOnlyList<int> LegalMarbleFocusTargets() => NormalAttack.NormalAttackRuntime.LegalFocusTargets(this);

    #endregion
}