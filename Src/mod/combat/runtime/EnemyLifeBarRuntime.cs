using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.StateMachine;

namespace KemoCard.Mod.Combat.Runtime;

/// <summary>独立生命条的切换边界；待换条者仍是合法目标，不被清波与阵亡表现提前移除。</summary>
internal sealed class EnemyLifeBarRuntime(CombatSimulation simulation)
{
    private static readonly BuffDto TransitionImmunity = new()
    {
        Id = "combat.life_bar_immunity",
        DisplayNameId = "buff.life_bar_immunity.name",
        DescId = "buff.life_bar_immunity.desc",
        DurationType = EBuffDurationType.Permanent,
        Tags = [BuiltinBuffTags.TraitImmuneDamage, BuiltinBuffTags.Undispellable],
    };

    /// <summary>
    /// 破条前置写入：仅标记等待换条并返回「是否应立即换条」（相位 / 行动顺序不允许立即换条时，
    /// 由 <see cref="CompleteDepletion"/> 稍后补挂换条免疫）。不含任何表现事件或意图刷新，
    /// 这些副作用由伤害落盘后的 <see cref="CompleteDepletion"/> 完成，保证事件顺序。
    /// </summary>
    public bool BeginDepletion(int enemyIndex, out bool addTransitionImmunity)
    {
        addTransitionImmunity = false;
        var enemy = simulation.EnemyTeam.Enemies[enemyIndex];
        if (!enemy.HasNextLifeBar || enemy.IsAwaitingLifeBar || enemy.CurrentHpExact > 0f)
            return false;

        enemy.IsAwaitingLifeBar = true;
        addTransitionImmunity = simulation.CurrentCardType is not null ||
            simulation.Phase is ECombatPhase.CardExecution or ECombatPhase.Marble ||
            (simulation.Phase == ECombatPhase.Enemy && simulation.EnemyActionIndex < enemyIndex);
        return !addTransitionImmunity;
    }

    /// <summary>破条后置副作用：需要等待时挂换条免疫 Buff 并刷新意图（幂等）。</summary>
    public void CompleteDepletion(int enemyIndex, bool addTransitionImmunity)
    {
        if (!addTransitionImmunity ||
            enemyIndex < 0 ||
            enemyIndex >= simulation.EnemyTeam.Enemies.Count)
        {
            return;
        }

        var enemy = simulation.EnemyTeam.Enemies[enemyIndex];
        if (!enemy.IsAwaitingLifeBar)
            return;

        enemy.Buffs.Add(TransitionImmunity, null);
        simulation.Presentation.Emit(new BuffAppliedEvent(new(new(ECombatSide.Enemy, enemyIndex)), TransitionImmunity.Id, 1));
        simulation.EnemyIntents.Refresh(enemyIndex);
    }

    public void PrepareAction(int enemyIndex)
    {
        if (simulation.EnemyTeam.Enemies[enemyIndex].IsAwaitingLifeBar)
            Advance(enemyIndex);
    }

    private void Advance(int enemyIndex)
    {
        var enemy = simulation.EnemyTeam.Enemies[enemyIndex];
        simulation.Buffs.ResetEnemyLifeBar(simulation, enemyIndex);
        enemy.AdvanceLifeBar();
        enemy.LifeBarEnteredTurn = simulation.TurnNumber;
        simulation.DomainManager.RefreshDomainBuffs();
        simulation.Buffs.RefreshEnemyPresenceConditions(simulation);
        simulation.Presentation.Emit(new EnemyLifeBarChangedEvent(enemyIndex, enemy.LifeBarIndex, enemy.LifeBarCount, enemy.CurrentHp, enemy.MaxHp));
        simulation.ExecuteEnemyEntrySkills(enemyIndex, enemy.LifeBars[enemy.LifeBarIndex].EntrySkillRefs);
        simulation.Mechanisms.LifeBarTurnStart(enemyIndex);
        simulation.EnemyIntents.Refresh(enemyIndex);
    }
}