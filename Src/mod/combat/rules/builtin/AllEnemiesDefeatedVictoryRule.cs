namespace KemoCard.Mod.Combat.Rules.Builtin;

public sealed class AllEnemiesDefeatedVictoryRule : ICombatRule
{
    public const string RuleId = "builtin.all_enemies_defeated_victory";
    public string Id => RuleId;
    public int Priority => 1000;

    public void OnCheckEndCondition(CombatContext ctx, ref EndDecision decision)
    {
        // 已有决定就不再覆盖：判负规则 Priority(900) 先执行，同归于尽必须判负。
        if (decision.Kind != EEndDecisionKind.None)
            return;
        if (!ctx.Simulation.EnemyTeam.AllDefeated)
            return;
        if (ctx.Simulation.HasMoreWaves)
            return;
        decision.Kind = EEndDecisionKind.Victory;
    }
}