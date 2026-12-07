using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Runtime;

namespace KemoCard.Mod.Combat.NormalAttack;

/// <summary>
/// 一次弹珠阶段治疗结算记录：轮值角色、累计治疗点数、单点有效回复量、理论总治疗与实际写入血量。
/// </summary>
public sealed record MarbleHealSettlement(
    int SlotIndex,
    string CharacterDefinitionId,
    int TotalHealCount,
    float EffectiveHealPower,
    float RawTotalHeal,
    float ActualHealed,
    int HpAfter,
    int MaxHp);

public sealed partial class NormalAttackRuntime
{
    /// <summary>上一次弹珠治疗的实际结算记录（预览不写这里）。</summary>
    public MarbleHealSettlement? LastMarbleHealSettlement { get; private set; }

    /// <summary>
    /// 无副作用预演当前 <paramref name="healCount"/> 将为队伍共享生命恢复多少血量。
    /// 吃轮值角色的 <c>HealPower</c> 与 <c>HealingDealtScale</c>，不吃卡牌连携与充能球加成。
    /// </summary>
    public MarbleHealSettlement PreviewMarbleHeal(CombatSimulation simulation, int healCount)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        var plan = BuildHealPlan(simulation, healCount);
        var beforeExact = simulation.PlayerTeam.SharedHpExact;
        var maxExact = simulation.PlayerTeam.Asc.GetCurrentValue(AttributeIds.MaxHealth);
        var predictedExact = plan.RawTotalHeal > 0f && !simulation.PlayerTeam.IsDefeated && !simulation.PlayerTeam.SharedHpLocked
            ? MathF.Min(maxExact, beforeExact + plan.RawTotalHeal)
            : beforeExact;
        var actualHealed = MathF.Max(0f, predictedExact - beforeExact);
        return new MarbleHealSettlement(
            plan.SlotIndex,
            plan.CharacterDefinitionId,
            plan.TotalHealCount,
            plan.EffectiveHealPower,
            plan.RawTotalHeal,
            actualHealed,
            (int)MathF.Round(predictedExact),
            simulation.PlayerTeam.MaxHp);
    }

    /// <inheritdoc cref="PreviewMarbleHeal(CombatSimulation, int)"/>
    public MarbleHealSettlement PreviewMarbleHeal(CombatSimulation simulation, double healCount) =>
        PreviewMarbleHeal(simulation, MarbleBoard.FloorCount(healCount));

    /// <summary>
    /// 弹珠阶段结束后的联合结算：
    /// 1. 纯表现：同时展示本轮普攻 Count 与治疗 Count（1 秒后收起盘面，不绑定伤害）
    /// 2. 各角色 C 技（先 Buff/护盾/治疗/资源，再统一伤害）
    /// 3. 弹珠治疗结算（写入共享 HP）
    /// 4. 弹珠普攻前钩子（onBeforeMarbleAttackSettle，Count 转化等）
    /// 5. 轮值普攻与追打
    /// 6. 弹珠结算后钩子（onMarbleSettled，Count 转护盾等）
    /// 7. 最后才冲刷受击/反击钩子，避免敌方反击插入 C 技→治疗→普攻之间
    /// </summary>
    public void SettleMarblePhase(CombatSimulation simulation)
    {
        ArgumentNullException.ThrowIfNull(simulation);

        using (simulation.BeginCounterattackDeferral())
        {
            // 计算展示只是表现：Count 与 HealCount 同时交给 UI，不触发任何伤害。
            simulation.Presentation.Emit(new MarbleCalculationRevealEvent(
                simulation.Marble.SettledCount,
                simulation.Marble.SettledHealCount));

            SettleCSkill(simulation);

            var deferredHeal = SettleMarbleHealCore(
                simulation,
                simulation.Marble.SettledHealCount,
                emitReveal: false,
                deferHealEvent: true);

            if (deferredHeal is not null)
                simulation.Presentation.Emit(deferredHeal);

            var ownerSlot = ResolveSlotIndex(simulation);
            if (ownerSlot >= 0)
                simulation.Buffs.FireBeforeMarbleAttackSettle(simulation, ownerSlot);

            SettleMarbles(
                simulation,
                simulation.Marble.SettledCount,
                simulation.MarbleFocusedEnemyIndex,
                deferredHealEvent: null,
                emitReveal: false);

            if (ownerSlot >= 0)
                simulation.Buffs.FireMarbleSettled(simulation, ownerSlot);

            // 反击/受击钩子统一推迟到普攻结算结束之后。
            simulation.FlushOnDamagedHits();
        }
    }

    /// <summary>
    /// 单独结算本轮弹珠治疗（含主动技清场中断时的静默结算）。每轮幂等至多执行一次。
    /// </summary>
    public void SettleMarbleHeal(CombatSimulation simulation, int healCount, bool emitReveal = true)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        var healEvent = SettleMarbleHealCore(simulation, healCount, emitReveal, deferHealEvent: false);
        if (healEvent is not null)
            simulation.Presentation.Emit(healEvent);
    }

    /// <inheritdoc cref="SettleMarbleHeal(CombatSimulation, int, bool)"/>
    public void SettleMarbleHeal(CombatSimulation simulation, double healCount, bool emitReveal = true) =>
        SettleMarbleHeal(simulation, MarbleBoard.FloorCount(healCount), emitReveal);

    private HealedEvent? SettleMarbleHealCore(
        CombatSimulation simulation,
        int healCount,
        bool emitReveal,
        bool deferHealEvent)
    {
        if (!simulation.Marble.TryMarkHealSettled())
            return null;

        var plan = BuildHealPlan(simulation, healCount);
        if (plan.SlotIndex < 0 || plan.TotalHealCount <= 0 || plan.EffectiveHealPower <= 0f || plan.RawTotalHeal <= 0f)
        {
            LastMarbleHealSettlement = new MarbleHealSettlement(
                plan.SlotIndex,
                plan.CharacterDefinitionId,
                plan.TotalHealCount,
                plan.EffectiveHealPower,
                0f,
                0f,
                simulation.PlayerTeam.SharedHp,
                simulation.PlayerTeam.MaxHp);
            return null;
        }

        // 只要 HealCount > 0 且有效回复量 > 0，无论队伍当前是否满血均播放治疗结算过场。
        if (emitReveal)
        {
            simulation.Presentation.Emit(new MarbleHealSettlementRevealEvent(
                plan.SlotIndex,
                plan.TotalHealCount,
                plan.EffectiveHealPower,
                plan.RawTotalHeal));
        }

        var before = simulation.PlayerTeam.SharedHpExact;
        simulation.PlayerTeam.HealShared(plan.RawTotalHeal);
        var actualHealed = MathF.Max(0f, simulation.PlayerTeam.SharedHpExact - before);

        LastMarbleHealSettlement = new MarbleHealSettlement(
            plan.SlotIndex,
            plan.CharacterDefinitionId,
            plan.TotalHealCount,
            plan.EffectiveHealPower,
            plan.RawTotalHeal,
            actualHealed,
            simulation.PlayerTeam.SharedHp,
            simulation.PlayerTeam.MaxHp);

        if (actualHealed <= 0f)
            return null;

        var healEvent = new HealedEvent(
            new CombatTargetRef(ECombatSide.Player, plan.SlotIndex),
            CombatTargetRef.PlayerTeam,
            actualHealed,
            simulation.PlayerTeam.SharedHp,
            simulation.PlayerTeam.MaxHp);
        if (!deferHealEvent)
        {
            simulation.Presentation.Emit(healEvent);
            return null;
        }

        return healEvent;
    }

    private static MarbleHealPlan BuildHealPlan(CombatSimulation simulation, int healCount)
    {
        var totalHealCount = Math.Max(0, healCount);
        var slotIndex = ResolveSlotIndex(
            simulation.TurnNumber,
            simulation.PlayerTeam.Characters.Count);
        if (slotIndex < 0)
            return new MarbleHealPlan(-1, "", totalHealCount, 0f, 0f);

        var owner = simulation.PlayerTeam.Characters[slotIndex];
        var asc = owner.Asc;
        var baseHealPower = asc.GetCurrentValue(AttributeIds.HealPower);
        var healingDealtScale = asc.GetCurrentValue(AttributeIds.HealingDealtScale);
        var unitHeal = MathF.Max(0f, baseHealPower * CombatConstants.MarbleHealScale) *
            MathF.Max(0f, 1f + healingDealtScale);
        if (!float.IsFinite(unitHeal))
            unitHeal = unitHeal > 0f ? float.MaxValue : 0f;

        var rawTotalHeal = totalHealCount > 0 && unitHeal > 0f
            ? totalHealCount * unitHeal
            : 0f;
        if (!float.IsFinite(rawTotalHeal))
            rawTotalHeal = rawTotalHeal > 0f ? float.MaxValue : 0f;

        return new MarbleHealPlan(slotIndex, owner.DefinitionId, totalHealCount, unitHeal, rawTotalHeal);
    }

    private readonly record struct MarbleHealPlan(
        int SlotIndex,
        string CharacterDefinitionId,
        int TotalHealCount,
        float EffectiveHealPower,
        float RawTotalHeal);
}