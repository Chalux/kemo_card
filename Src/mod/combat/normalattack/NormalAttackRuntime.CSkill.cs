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
    /// C 技能结算（§3.2）：回合结束时，每名角色用自己的 C-Count 结算自己的专属 C 技。
    /// 逻辑顺序：所有 C 技的非伤害载荷（Buff / 护盾 / 治疗 / 资源）→ 所有 C 技的伤害载荷 → 各自 C-Count 清零。
    /// </summary>
    public void SettleCSkill(CombatSimulation simulation)
    {
        ArgumentNullException.ThrowIfNull(simulation);

        var casts = new List<(int Slot, int CCount, SkillDto Skill, CombatTargetRef Source, IReadOnlyList<CombatTargetRef> Targets, float PowerScale)>();
        for (var slotIndex = 0; slotIndex < simulation.PlayerTeam.Characters.Count; slotIndex++)
        {
            var cCount = simulation.Marble.GetCCount(slotIndex);
            if (cCount <= 0)
                continue;

            var owner = simulation.PlayerTeam.Characters[slotIndex];
            if (string.IsNullOrWhiteSpace(owner.CSkillId) ||
                !simulation.Definitions.Store.TryGetSkill(owner.CSkillId, out var skill))
            {
                simulation.Marble.ClearCCount(slotIndex);
                continue;
            }

            var powerScale = MathF.Max(0f, 1f + owner.Asc.GetCurrentValue(AttributeIds.CSkillPowerScale));
            var source = new CombatTargetRef(ECombatSide.Player, slotIndex);
            var targets = ResolveCSkillTargets(simulation, skill, slotIndex);
            casts.Add((slotIndex, cCount, skill, source, targets, powerScale));
        }

        try
        {
            // 表现上先依次亮起所有 C 技（C-Count 动效 / 高光）。
            foreach (var cast in casts)
                simulation.Presentation.Emit(new CSkillTriggeredEvent(cast.Slot, cast.Skill.Id, cast.CCount));

            // 逻辑上先结算所有 C 技的 Buff / 护盾 / 治疗 / 资源，再统一结算伤害。
            foreach (var cast in casts)
            {
                using (simulation.EnterCSkillContext(cast.CCount, cast.PowerScale))
                    SkillPayloadExecutor.ExecutePhase(simulation, cast.Skill, cast.Source, cast.Targets, damagePhase: false);
            }

            foreach (var cast in casts)
            {
                using (simulation.EnterCSkillContext(cast.CCount, cast.PowerScale))
                    SkillPayloadExecutor.ExecutePhase(simulation, cast.Skill, cast.Source, cast.Targets, damagePhase: true);
            }

            foreach (var cast in casts)
                simulation.Buffs.FireCSkillSettled(simulation, cast.Slot);
        }
        finally
        {
            // 回合结束时所有角色的 C-Count 都清空；C 技自身追加的 C-Count 也不留到下回合。
            for (var slotIndex = 0; slotIndex < simulation.PlayerTeam.Characters.Count; slotIndex++)
                simulation.Marble.ClearCCount(slotIndex);
        }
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

            // Single：优先玩家聚焦（Focus）的存活敌人，否则取首个合法/存活目标
            var focused = simulation.MarbleFocusedEnemyIndex;
            if (focused >= 0 && focused < simulation.EnemyTeam.Enemies.Count &&
                simulation.EnemyTeam.Enemies[focused].IsAlive)
            {
                return [new CombatTargetRef(ECombatSide.Enemy, focused)];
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
