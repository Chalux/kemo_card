using KemoCard.Domain.Content.Definitions;

namespace KemoCard.Mod.Combat.Runtime;

/// <summary>
/// 战斗目标语义查询。集中维护容易被复制走样的判定，避免各调用点各写一套边界检查。
/// </summary>
internal static class CombatTargetQueries
{
    /// <summary>
    /// 敌方目标是否持有 <c>debuff.marked</c>「标记」。注意与玩家弹珠阶段的「聚焦」
    /// （<see cref="CombatSimulation.MarbleFocusedEnemyIndex"/>）区分：标记是内容 Buff，聚焦是 Count 分配优先级。
    /// </summary>
    public static bool IsMarkedEnemy(CombatSimulation simulation, CombatTargetRef target) =>
        target.Side == ECombatSide.Enemy && IsMarkedEnemy(simulation, target.Index);

    /// <summary>按敌方索引判断是否持有 <c>debuff.marked</c>「标记」；越界返回 false。</summary>
    public static bool IsMarkedEnemy(CombatSimulation simulation, int enemyIndex) =>
        enemyIndex >= 0 &&
        enemyIndex < simulation.EnemyTeam.Enemies.Count &&
        simulation.EnemyTeam.Enemies[enemyIndex].Buffs.HasTag(BuiltinBuffTags.Marked);
}
