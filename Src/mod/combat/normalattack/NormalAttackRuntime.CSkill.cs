using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Runtime;

namespace KemoCard.Mod.Combat.NormalAttack;

public sealed partial class NormalAttackRuntime
{
    /// <summary>
    /// C 技能结算（§3.2）：若本轮累计 <c>C-Count &gt; 0</c>，按当前轮值角色的专属 C 技执行。
    /// 若无敌方存活目标且技能只针对敌方，跳过伤害；C-Count &lt;= 0 时空过。
    /// </summary>
    public void SettleCSkill(CombatSimulation simulation)
    {
        ArgumentNullException.ThrowIfNull(simulation);

        var cCount = simulation.Marble.CCount;
        var slotIndex = ResolveSlotIndex(simulation);
        if (slotIndex < 0 || cCount <= 0)
            return;

        var owner = simulation.PlayerTeam.Characters[slotIndex];
        if (string.IsNullOrWhiteSpace(owner.CSkillId) ||
            !simulation.Definitions.Store.TryGetSkill(owner.CSkillId, out var skill))
            return;

        var powerScale = MathF.Max(0f, 1f + owner.Asc.GetCurrentValue(AttributeIds.CSkillPowerScale));
        var source = new CombatTargetRef(ECombatSide.Player, slotIndex);
        var targets = ResolveCSkillTargets(simulation, skill, slotIndex);

        simulation.Presentation.Emit(new CSkillTriggeredEvent(slotIndex, skill.Id, cCount));
        using (simulation.EnterCSkillContext(cCount, powerScale))
        {
            SkillPayloadExecutor.Execute(simulation, skill, source, targets);
        }

        simulation.Buffs.FireCSkillSettled(simulation, slotIndex);
    }

    private static IReadOnlyList<CombatTargetRef> ResolveCSkillTargets(
        CombatSimulation simulation,
        SkillDto skill,
        int ownerSlotIndex)
    {
        var spec = skill.TargetOverride;
        var side = spec?.Side ?? ETargetSide.Enemy;
        var scope = spec?.Scope ?? ETargetScope.Single;

        if (side == ETargetSide.Enemy)
        {
            var alive = AliveEnemies(simulation);
            if (alive.Count == 0)
                return [];

            if (scope == ETargetScope.All)
                return alive;

            if (scope == ETargetScope.RandomN)
            {
                var count = Math.Min(Math.Max(1, spec?.TargetCount ?? 1), alive.Count);
                return CombatTargetResolver.PickRandomTargets(new List<CombatTargetRef>(alive), count, simulation.RetargetRng);
            }

            // Single：优先已标记的存活敌人，否则取首个合法/存活目标
            var marked = simulation.MarbleMarkedEnemyIndex;
            if (marked >= 0 && marked < simulation.EnemyTeam.Enemies.Count &&
                simulation.EnemyTeam.Enemies[marked].IsAlive)
            {
                return [new CombatTargetRef(ECombatSide.Enemy, marked)];
            }

            var legal = CombatTargeting.CollectLegalTargetsForScope(simulation, ETargetSide.Enemy, ETargetScope.Single, ownerSlotIndex);
            return legal.Count > 0 ? [legal[0]] : [alive[0]];
        }

        if (scope == ETargetScope.Team)
            return [CombatTargetRef.PlayerTeam];

        return CombatTargeting.ResolveActiveSkillTargets(simulation, skill, ownerSlotIndex, [], out _) ??
               [new CombatTargetRef(ECombatSide.Player, ownerSlotIndex)];
    }
}
