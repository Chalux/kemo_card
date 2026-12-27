using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Gas;
using KemoCard.Mod.Combat.NormalAttack;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Runtime;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>旧版「自动全体普攻」回归夹具的逐次打击记录（生产路径已迁移为弹珠阶段 <c>SettleMarbles</c>）。</summary>
internal sealed record LegacyNormalAttackStrike(
    int SlotIndex,
    string CharacterDefinitionId,
    float Percent,
    EDamageKind Kind,
    EElement Element,
    int TargetCount,
    float Damage)
{
    public bool IsOwnerStrike { get; init; }
}

/// <summary>旧版「自动全体普攻」回归夹具的一次执行结果。</summary>
internal sealed record LegacyNormalAttackResult(
    int SlotIndex,
    string CharacterDefinitionId,
    EDamageKind Kind,
    EElement Element,
    int TargetCount,
    float TotalDamage,
    IReadOnlyList<LegacyNormalAttackStrike> Strikes,
    int Executions)
{
    public int ParticipantCount => Strikes.Select(strike => strike.SlotIndex).Distinct().Count();

    public float FollowUpDamage => Strikes.Where(strike => !strike.IsOwnerStrike).Sum(strike => strike.Damage);
}

/// <summary>
/// 仅在测试中保留的旧版全体普攻夹具：用于验证追打、普攻增伤/受伤倍率等属性口径；
/// 生产已不再调用 <c>NormalAttackRuntime.Execute</c>（现由弹珠阶段 Count 分配与追打结算驱动）。
/// </summary>
internal static class LegacyNormalAttackTestHelper
{
    public static LegacyNormalAttackResult? Execute(NormalAttackRuntime runtime, CombatSimulation simulation)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(simulation);

        var slotIndex = runtime.ResolveSlotIndex(simulation);
        if (slotIndex < 0)
            return null;

        var characters = simulation.PlayerTeam.Characters;
        var owner = characters[slotIndex];
        var executions = 1 + (int)MathF.Max(0f, owner.Asc.GetCurrentValue(AttributeIds.NormalAttackCount));
        var strikes = new List<LegacyNormalAttackStrike>();

        var ownerPercent = FollowUpAttack.ResolveOwnerMultiplier(owner);
        for (var round = 0; round < executions; round++)
        {
            Strike(simulation, slotIndex, percent: ownerPercent, isOwner: true, strikes);
            foreach (var (index, percent) in FollowUpAttack.ResolveParticipants(characters, slotIndex))
                Strike(simulation, index, percent / 100f, isOwner: false, strikes);
        }

        var ownerStrike = strikes.FirstOrDefault(strike => strike.IsOwnerStrike);
        return new LegacyNormalAttackResult(
            slotIndex,
            owner.DefinitionId,
            ownerStrike?.Kind ?? EDamageKind.Physical,
            ownerStrike?.Element ?? owner.Element,
            ownerStrike?.TargetCount ?? 0,
            strikes.Sum(strike => strike.Damage),
            strikes,
            executions);
    }

    private static void Strike(
        CombatSimulation simulation,
        int characterIndex,
        float percent,
        bool isOwner,
        List<LegacyNormalAttackStrike> strikes)
    {
        var attacker = simulation.PlayerTeam.Characters[characterIndex];
        var asc = attacker.Asc;
        var attack = asc.GetCurrentValue(AttributeIds.Attack);
        const EDamageKind kind = EDamageKind.Physical;
        var source = new CombatTargetRef(ECombatSide.Player, characterIndex);
        var dealtBonus =
            asc.GetCurrentValue(AttributeIds.DamageDealtScale) +
            asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale);
        var damage = 0f;
        var hitCount = 0;
        var targets = AliveEnemies(simulation);
        simulation.Presentation.Emit(new NormalAttackStrikeEvent(characterIndex, kind, attacker.Element, isOwner, targets));

        foreach (var target in targets)
        {
            var ignoreDefense = Math.Clamp(asc.GetCurrentValue(AttributeIds.NormalAttackIgnoreDefenseRatio), 0f, 1f);
            if (CombatTargetQueries.IsMarkedEnemy(simulation, target))
            {
                ignoreDefense = MathF.Max(
                    ignoreDefense,
                    Math.Clamp(asc.GetCurrentValue(AttributeIds.NormalAttackIgnoreDefenseVsMarked), 0f, 1f));
            }

            var defense = ResolveDefense(simulation, target, kind) * (1f - ignoreDefense);
            var baseDamage = MathF.Max(0f, (attack * percent * CombatConstants.NormalAttackScale) - defense);
            if (baseDamage <= 0f)
                continue;

            var multiplier = DamageScaling.CombineBonuses(
                dealtBonus,
                DamagePipeline.ResolveTakenScale(simulation, target, kind, EDamageCategory.Normal));
            var applied = simulation.EffectExecutor.ApplyFixedDamage(
                simulation,
                source,
                [target],
                baseDamage * multiplier,
                effectId: null,
                kind,
                attacker.Element);
            if (applied <= 0f)
                continue;

            damage += applied;
            hitCount++;
        }

        var shieldGain = damage * MathF.Max(0f, asc.GetCurrentValue(AttributeIds.NormalAttackShieldGainScale));
        if (shieldGain > 0f)
        {
            asc.SetBaseValue(AttributeIds.Shield, asc.GetBaseValue(AttributeIds.Shield) + shieldGain);
            simulation.Buffs.FireAnyAllyShieldGained(simulation, characterIndex);
        }

        strikes.Add(new LegacyNormalAttackStrike(
            characterIndex,
            attacker.DefinitionId,
            percent * 100f,
            kind,
            attacker.Element,
            hitCount,
            damage)
        {
            IsOwnerStrike = isOwner,
        });
    }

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
            if (simulation.EnemyTeam.Enemies[i].IsAlive)
                alive.Add(new CombatTargetRef(ECombatSide.Enemy, i));
        }

        return alive;
    }
}
