using KemoCard.Mod.Combat.StateMachine;

namespace KemoCard.Mod.Combat.Runtime;

/// <summary>首回合、后续回合及清波补结算共用的边界；不允许重复收尾或覆盖终局。</summary>
internal sealed class CombatTurnCoordinator(CombatSimulation simulation)
{
    private bool _endResolved;

    public void End()
    {
        if (_endResolved)
            return;
        _endResolved = true;
        simulation.Marble.TickTurnEndPegEffects();
        simulation.Rules.DispatchTurnEnd(simulation.CreateContext());
        simulation.DomainManager.FireTurnEndHooks();
        var orbBonuses = simulation.Orbs.CaptureTurnEndBonuses(simulation);
        simulation.Buffs.FireTurnEnd(simulation);
        simulation.FlushOnDamagedHits();
        simulation.Orbs.GrantTurnEndOrbs(simulation, simulation.TakePlayedThisTurn(), orbBonuses);
    }

    public void BeginNext(bool incrementTurnsIntoWave, bool expireTurnStartBoundary = true)
    {
        _endResolved = false;
        simulation.MarkFirstPlayerPhaseDone();
        simulation.IncrementTurnNumber();
        if (incrementTurnsIntoWave)
            simulation.IncrementTurnsIntoWave();
        simulation.ResetOrbsTriggeredThisTurn();
        simulation.RollTurnLedgers();
        // 受击账与回合边界对齐：本回合账滚动为"上一回合"账（TookDamageLastTurn 条件读它）。
        // 必须在 Start() 之前——回合开始钩子（onTurnStart）读到的就是上一回合的账。
        simulation.RollDamageTurnLedger();
        Start(expireTurnStartBoundary);
    }

    public void Start(bool expireTurnStartBoundary = true)
    {
        simulation.ClearPendingTurnStartDiscard();
        var wave = simulation.CurrentWaveIndex;
        // 回合边界先重置本轮弹珠点数 / 队列，再到期上一回合的 UntilNextTurnStart Buff，随后执行机制与钩子：
        // 1. 钩子（onTurnStart / 被动）追加的弹珠留在队列里，不被 BeginTurn 清掉；
        // 2. 上回合的 UntilNextTurnStart 免疫在机制伤害前解除，而本回合初机制触发新授予的同类免疫可保留到下回合。
        simulation.Marble.BeginTurn(simulation.TurnNumber, simulation.PlayerTeam.Characters.Count);
        if (expireTurnStartBoundary)
            simulation.Buffs.ExpireTurnStartBuffs(simulation);
        simulation.Mechanisms.TurnStart();
        if (simulation.PlayerTeam.IsDefeated)
            return;
        simulation.Rules.DispatchTurnStart(simulation.CreateContext());
        simulation.DomainManager.FireTurnStartHooks();
        simulation.Buffs.FireTurnStart(simulation, expireBoundary: false);
        simulation.ApplyAndClearNextTurnFirstBallBonus();
        simulation.SyncMarbleThresholds();
        simulation.FlushOnDamagedHits();
        simulation.CheckEndConditions();
        if (simulation.Phase is ECombatPhase.Victory or ECombatPhase.Defeat || simulation.CurrentWaveIndex != wave)
            return;
        simulation.TransitionTo(ECombatPhase.Player);
        PlayerPhasePipeline.Run(simulation, simulation.IsFirstPlayerPhase);
        simulation.ActivateNextTurnStartDiscard();
        if (simulation.Phase == ECombatPhase.Player)
            simulation.EnemyIntents.RefreshAll();
    }
}