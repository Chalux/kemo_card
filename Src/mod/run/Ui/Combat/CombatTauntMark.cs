using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Runtime;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 嘲讽标识（Run 规格 §14.2）：给"当前嘲讽值最高"的队友或存活敌人打 Crosshair 准星。
/// 与敌方 AI、玩家选目标、弹珠聚焦共用 <see cref="CombatTauntPolicy"/> 同一判定口径。
/// </summary>
public static class CombatTauntMarks
{
    /// <summary>读全队当前嘲讽值（<see cref="AttributeIds.Taunt"/>）后判定；索引与 <c>PlayerTeam.Characters</c> 对齐。</summary>
    public static bool[] Resolve(CombatSimulation simulation)
    {
        ArgumentNullException.ThrowIfNull(simulation);

        var characters = simulation.PlayerTeam.Characters;
        var values = new float[characters.Count];
        for (var i = 0; i < characters.Count; i++)
        {
            values[i] = characters[i].Asc.GetCurrentValue(AttributeIds.Taunt);
        }

        return Resolve(values);
    }

    /// <summary>读敌方存活单位当前嘲讽值后判定；索引与 <c>EnemyTeam.Enemies</c> 对齐，已阵亡者恒为 false。</summary>
    public static bool[] ResolveEnemies(CombatSimulation simulation)
    {
        ArgumentNullException.ThrowIfNull(simulation);

        var enemies = simulation.EnemyTeam.Enemies;
        var marks = new bool[enemies.Count];
        var aliveIndices = new List<int>(enemies.Count);
        var aliveTaunts = new List<float>(enemies.Count);
        for (var i = 0; i < enemies.Count; i++)
        {
            if (!enemies[i].IsAlive)
                continue;
            aliveIndices.Add(i);
            aliveTaunts.Add(enemies[i].Asc.GetCurrentValue(AttributeIds.Taunt));
        }

        if (!CombatTauntPolicy.TryFindHighestNonZero(aliveTaunts, out var highest))
            return marks;

        for (var i = 0; i < aliveIndices.Count; i++)
            marks[aliveIndices[i]] = CombatTauntPolicy.IsHighest(aliveTaunts[i], highest);

        return marks;
    }

    /// <summary>按槽位给出是否显示 Crosshair（索引与 <c>PlayerTeam.Characters</c> 对齐）。</summary>
    public static bool[] Resolve(IReadOnlyList<float> taunts)
    {
        ArgumentNullException.ThrowIfNull(taunts);

        var marks = new bool[taunts.Count];
        if (!CombatTauntPolicy.TryFindHighestNonZero(taunts, out var highest))
            return marks;

        for (var i = 0; i < taunts.Count; i++)
            marks[i] = CombatTauntPolicy.IsHighest(taunts[i], highest);

        return marks;
    }
}