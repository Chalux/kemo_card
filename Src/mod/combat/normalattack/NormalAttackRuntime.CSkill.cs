using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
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

        var casts = new List<CSkillCast>();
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

            var source = new CombatTargetRef(ECombatSide.Player, slotIndex);
            casts.Add(new CSkillCast(
                slotIndex,
                cCount,
                skill,
                source,
                ResolveCSkillTargets(simulation, skill, slotIndex)));
        }

        try
        {
            // 表现上先依次亮起所有 C 技（C-Count 动效 / 高光）。
            foreach (var cast in casts)
                simulation.Presentation.Emit(new CSkillTriggeredEvent(cast.Slot, cast.Skill.Id, cast.CCount));

            // 逻辑上先结算所有 C 技的 Buff / 护盾 / 治疗 / 资源，再统一结算伤害。
            // 每个 cast 执行前重算 powerScale 与刷新已死亡敌方目标，避免前一位支援改变倍率或击杀目标后后续仍用旧快照。
            foreach (var cast in casts)
            {
                cast.Targets = RefreshCSkillTargets(simulation, cast.Skill, cast.Slot, cast.Targets);
                var powerScale = ResolveCSkillPowerScale(simulation, cast.Slot);
                using (simulation.EnterCSkillContext(cast.CCount, powerScale))
                    SkillPayloadExecutor.ExecutePhase(simulation, cast.Skill, cast.Source, cast.Targets, damagePhase: false);
            }

            foreach (var cast in casts)
            {
                cast.Targets = RefreshCSkillTargets(simulation, cast.Skill, cast.Slot, cast.Targets);
                var powerScale = ResolveCSkillPowerScale(simulation, cast.Slot);
                using (simulation.EnterCSkillContext(cast.CCount, powerScale))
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

    private static float ResolveCSkillPowerScale(CombatSimulation simulation, int slotIndex) =>
        MathF.Max(0f, 1f + simulation.PlayerTeam.Characters[slotIndex].Asc.GetCurrentValue(AttributeIds.CSkillPowerScale));

    /// <summary>敌方目标在支援/伤害阶段之间死亡或进入换条保护时重选目标；其余目标保持原锁定，避免额外消耗随机数。</summary>
    private static IReadOnlyList<CombatTargetRef> RefreshCSkillTargets(
        CombatSimulation simulation,
        SkillDto skill,
        int ownerSlotIndex,
        IReadOnlyList<CombatTargetRef> current)
    {
        var hasEnemy = false;
        var needsResolve = false;
        for (var i = 0; i < current.Count; i++)
        {
            var target = current[i];
            if (target.Side != ECombatSide.Enemy)
                continue;

            hasEnemy = true;
            if (!IsCSkillTargetable(simulation, target))
            {
                needsResolve = true;
                break;
            }
        }

        if (!hasEnemy || !needsResolve)
            return current;

        var spec = skill.TargetOverride;
        var side = spec?.Side ?? ETargetSide.Enemy;
        var scope = spec?.Scope ?? ETargetScope.Single;
        if (side != ETargetSide.Enemy)
            return current;

        var alive = AliveEnemies(simulation);
        if (alive.Count == 0)
            return [];

        if (scope == ETargetScope.All)
            return alive;

        if (scope == ETargetScope.RandomN)
        {
            // 保留仍合法的原锁定目标，仅对失效槽位补选差额，避免整组重抽消耗额外随机数。
            var kept = new List<CombatTargetRef>();
            foreach (var target in current)
            {
                if (target.Side == ECombatSide.Enemy && IsCSkillTargetable(simulation, target) && !kept.Contains(target))
                    kept.Add(target);
            }

            var wanted = Math.Min(Math.Max(1, spec?.TargetCount ?? 1), alive.Count);
            var missing = wanted - kept.Count;
            if (missing > 0)
            {
                var candidates = alive.Where(target => !kept.Contains(target)).ToList();
                if (candidates.Count > 0)
                {
                    var extra = CombatTargetResolver.PickRandomTargets(
                        candidates, Math.Min(missing, candidates.Count), simulation.RetargetRng);
                    kept.AddRange(extra);
                }
            }

            return kept;
        }

        // Single：原锁定目标失效时按聚焦 / 合法池重新选择一个可被伤害的目标。
        return ResolveCSkillTargets(simulation, skill, ownerSlotIndex);
    }

    private static bool IsCSkillTargetable(CombatSimulation simulation, CombatTargetRef target)
    {
        if (target.Side != ECombatSide.Enemy)
            return true;
        var enemies = simulation.EnemyTeam.Enemies;
        return target.Index >= 0 && target.Index < enemies.Count &&
            enemies[target.Index].IsAlive && !enemies[target.Index].IsAwaitingLifeBar;
    }

    private sealed class CSkillCast(
        int slot,
        int cCount,
        SkillDto skill,
        CombatTargetRef source,
        IReadOnlyList<CombatTargetRef> targets)
    {
        public int Slot { get; } = slot;

        public int CCount { get; } = cCount;

        public SkillDto Skill { get; } = skill;

        public CombatTargetRef Source { get; } = source;

        public IReadOnlyList<CombatTargetRef> Targets { get; set; } = targets;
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

            // Single：优先玩家聚焦（Focus）的可伤害敌人，否则取首个合法/存活目标
            var focused = simulation.MarbleFocusedEnemyIndex;
            if (focused >= 0 && focused < simulation.EnemyTeam.Enemies.Count &&
                simulation.EnemyTeam.Enemies[focused].IsAlive &&
                !simulation.EnemyTeam.Enemies[focused].IsAwaitingLifeBar)
            {
                return [new CombatTargetRef(ECombatSide.Enemy, focused)];
            }

            var legal = CombatTargeting.CollectLegalTargetsForScope(simulation, ETargetSide.Enemy, ETargetScope.Single, ownerSlotIndex)
                .Where(target => IsCSkillTargetable(simulation, target))
                .ToList();
            return legal.Count > 0 ? [legal[0]] : [alive[0]];
        }

        if (scope == ETargetScope.Team)
            return [CombatTargetRef.PlayerTeam];

        return CombatTargeting.ResolveActiveSkillTargets(simulation, skill, ownerSlotIndex, [], out _) ??
               [new CombatTargetRef(ECombatSide.Player, ownerSlotIndex)];
    }
}
