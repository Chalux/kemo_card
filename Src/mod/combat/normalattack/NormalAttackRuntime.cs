using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Gas;
using KemoCard.Mod.Combat.Runtime;

namespace KemoCard.Mod.Combat.NormalAttack;

/// <summary>
/// 普通攻击 / 弹珠阶段相关结算的共享口径与助手：
/// 轮值槽位、目标受伤倍率（通用 + 普攻专属同桶加算）、防御与存活目标枚举。
/// 弹珠阶段的轮值普攻/追打结算见 <c>NormalAttackRuntime.Marble.cs</c>；
/// C 技能结算见 <c>NormalAttackRuntime.CSkill.cs</c>；弹珠治疗见 <c>NormalAttackRuntime.MarbleHeal.cs</c>。
/// </summary>
public sealed partial class NormalAttackRuntime
{
    /// <summary>
    /// 本回合的普攻归属槽位（0-based）；队伍为空返回 -1。
    /// </summary>
    public int ResolveSlotIndex(CombatSimulation simulation)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        return ResolveSlotIndex(simulation.TurnNumber, simulation.PlayerTeam.Characters.Count);
    }

    /// <summary>归属槽位的纯函数口径：<c>(回合 - 1) % 队伍人数</c>（队伍为空返回 -1）。</summary>
    public static int ResolveSlotIndex(int turnNumber, int characterCount)
    {
        if (characterCount <= 0)
            return -1;

        return (((turnNumber - 1) % characterCount) + characterCount) % characterCount;
    }

    /// <summary>
    /// 目标受伤倍率（普攻口径）：通用受伤倍率与 NormalAttackDamageTakenScale 同桶加算，
    /// 与 <c>DamagePipeline.ResolveTakenScale</c> 的队伍账本回落规则保持一致。
    /// </summary>
    private static float ResolveTakenScale(CombatSimulation simulation, CombatTargetRef target, EDamageKind kind) =>
        DamagePipeline.ResolveTakenScale(simulation, target, kind, EDamageCategory.Normal);

    /// <summary>统一减目标 Defense；元素类伤害或带有防御归零标记的目标不吃防御。</summary>
    private static float ResolveDefense(CombatSimulation simulation, CombatTargetRef target, EDamageKind kind)
    {
        if (kind == EDamageKind.Elemental)
            return 0f;

        if (target.Side == ECombatSide.Enemy && target.Index >= 0 && target.Index < simulation.EnemyTeam.Enemies.Count &&
            simulation.EnemyTeam.Enemies[target.Index].Buffs.HasTag("debuff.defense_zero"))
        {
            return 0f;
        }

        var asc = CombatGasBridge.ResolveTargetAsc(simulation, target);
        return asc?.GetCurrentValue(AttributeIds.Defense) ?? 0f;
    }

    private static IReadOnlyList<CombatTargetRef> AliveEnemies(CombatSimulation simulation)
    {
        var alive = new List<CombatTargetRef>();
        for (var i = 0; i < simulation.EnemyTeam.Enemies.Count; i++)
        {
            var enemy = simulation.EnemyTeam.Enemies[i];
            if (enemy.IsAlive && !enemy.IsAwaitingLifeBar)
                alive.Add(new CombatTargetRef(ECombatSide.Enemy, i));
        }

        return alive;
    }
}