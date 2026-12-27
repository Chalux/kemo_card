using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Combat.Presentation;

namespace KemoCard.Mod.Combat.Runtime;

/// <summary>玩家阶段预定技能；界面刷新不消耗随机数，敌方阶段复用预定结果。</summary>
internal sealed class EnemyIntentRuntime(CombatSimulation simulation)
{
    private readonly Dictionary<string, EnemyIntentChangedEvent> _published = new();

    public void RefreshAll()
    {
        for (var index = 0; index < simulation.EnemyTeam.Enemies.Count; index++)
            Refresh(index);
    }

    public void Refresh(int index)
    {
        var enemy = simulation.EnemyTeam.Enemies[index];
        if (!enemy.IsAlive || enemy.IsAwaitingLifeBar)
            enemy.PlannedSkillId = null;
        else
        {
            enemy.RefreshPriorityAction(simulation);
            enemy.PlannedSkillId = enemy.NextAction?.SkillId ?? enemy.PlannedSkillId ??
                simulation.EnemyAi.ChooseSkill(enemy, simulation.EnemyAiRng);
        }
        var name = "";
        var description = "";
        SkillDto? plannedSkill = null;
        if (enemy.PlannedSkillId is { } skillId && simulation.Definitions.Store.TryGetSkill(skillId, out var skill))
        {
            plannedSkill = skill;
            name = skill.DisplayNameId;
            description = skill.DescId;
        }
        var intentKind = ClassifyIntent(plannedSkill, enemy.IsAwaitingLifeBar, simulation.Definitions.Store);
        var intent = new EnemyIntentChangedEvent(index, name, description, enemy.ActionCount, enemy.IsAwaitingLifeBar, intentKind);
        enemy.Intent = intent;
        if (!_published.TryGetValue(enemy.RuntimeId, out var previous) || previous != intent)
        {
            _published[enemy.RuntimeId] = intent;
            if (previous is not null || name.Length > 0 || enemy.IsAwaitingLifeBar)
                simulation.Presentation.Emit(intent);
        }
    }

    /// <summary>
    /// 仅根据技能定义静态归类敌方意图徽章；不解析、也不暴露任何友方目标槽位或角色名。
    /// </summary>
    internal static EEnemyIntentKind ClassifyIntent(SkillDto? skill, bool awaitingLifeBar, GameDefinitionStore store)
    {
        if (awaitingLifeBar)
            return EEnemyIntentKind.LifeBar;

        if (skill is null)
            return EEnemyIntentKind.None;

        var flags = new IntentFlags();
        var visitedEffects = new HashSet<string>(StringComparer.Ordinal);
        var visitedActions = new HashSet<string>(StringComparer.Ordinal);

        if (skill.Tags.Any(t => t.Contains("summon", StringComparison.OrdinalIgnoreCase))
            || skill.Id.Contains("summon", StringComparison.OrdinalIgnoreCase))
        {
            flags.HasSummon = true;
        }

        foreach (var effectRef in skill.EffectRefs)
            InspectEffect(effectRef.EffectId, store, visitedEffects, ref flags);

        foreach (var actionRef in skill.ActionRefs)
            InspectAction(actionRef.ActionId, store, visitedActions, ref flags);

        if (flags.HasDamage)
            return skill.EnemyRandomTargetRepeats > 1 || flags.DamageCount > 1
                ? EEnemyIntentKind.MultiAttack
                : EEnemyIntentKind.Attack;

        if (flags.HasSummon)
            return EEnemyIntentKind.Summon;

        if (flags.HasHeal)
            return EEnemyIntentKind.Heal;

        if (flags.HasDefend)
            return EEnemyIntentKind.Defend;

        if (flags.HasDebuff)
            return EEnemyIntentKind.Debuff;

        if (flags.HasBuff)
            return EEnemyIntentKind.Buff;

        return EEnemyIntentKind.Special;
    }

    private struct IntentFlags
    {
        public bool HasDamage;
        public int DamageCount;
        public bool HasHeal;
        public bool HasDefend;
        public bool HasSummon;
        public bool HasDebuff;
        public bool HasBuff;
    }

    private static void InspectEffect(
        string effectId,
        GameDefinitionStore store,
        HashSet<string> inStack,
        ref IntentFlags flags)
    {
        if (string.IsNullOrWhiteSpace(effectId) || !store.TryGetEffect(effectId, out var effect))
            return;

        if (!inStack.Add(effectId))
            return;

        try
        {
            switch (effect.Kind)
            {
                case EEffectKind.Damage:
                    flags.HasDamage = true;
                    flags.DamageCount++;
                    break;
                case EEffectKind.Heal:
                    flags.HasHeal = true;
                    break;
                case EEffectKind.GainShield:
                    flags.HasDefend = true;
                    break;
                case EEffectKind.AttachSlotBuff:
                case EEffectKind.Discard:
                case EEffectKind.DiscardSlot:
                case EEffectKind.ModifyCardCost:
                    flags.HasDebuff = true;
                    break;
                case EEffectKind.ApplyBuff:
                    if (effect.TargetOverride is { Side: ETargetSide.Self or ETargetSide.Ally })
                        flags.HasBuff = true;
                    else
                        flags.HasDebuff = true;
                    break;
                case EEffectKind.GainResource:
                case EEffectKind.ModifyStat:
                case EEffectKind.SetDomain:
                    flags.HasBuff = true;
                    break;
                case EEffectKind.ChainEffects:
                    foreach (var child in effect.EffectRefs)
                        InspectEffect(child.EffectId, store, inStack, ref flags);
                    break;
            }
        }
        finally
        {
            inStack.Remove(effectId);
        }
    }

    private static void InspectAction(
        string actionId,
        GameDefinitionStore store,
        HashSet<string> inStack,
        ref IntentFlags flags)
    {
        if (string.IsNullOrWhiteSpace(actionId) || !store.TryGetSkillAction(actionId, out var action))
            return;

        if (!inStack.Add(actionId))
            return;

        try
        {
            switch (action.Kind)
            {
                case ESkillActionKind.SummonEnemy:
                    flags.HasSummon = true;
                    break;
                case ESkillActionKind.GainShield:
                    flags.HasDefend = true;
                    break;
                case ESkillActionKind.AttachSlotBuff:
                case ESkillActionKind.Discard:
                case ESkillActionKind.DiscardSlot:
                case ESkillActionKind.DiscardAndRecord:
                case ESkillActionKind.ModifyCardCost:
                    flags.HasDebuff = true;
                    break;
                case ESkillActionKind.ApplyBuff:
                case ESkillActionKind.ApplyGameplayEffect:
                    if (actionId.Contains("debuff", StringComparison.OrdinalIgnoreCase)
                        || actionId.Contains("seal", StringComparison.OrdinalIgnoreCase)
                        || actionId.Contains("curse", StringComparison.OrdinalIgnoreCase))
                    {
                        flags.HasDebuff = true;
                    }
                    else
                    {
                        flags.HasBuff = true;
                    }
                    break;
                case ESkillActionKind.GainResource:
                case ESkillActionKind.SetDomain:
                    flags.HasBuff = true;
                    break;
                case ESkillActionKind.ChainActions:
                    foreach (var child in action.ActionRefs)
                        InspectAction(child.ActionId, store, inStack, ref flags);
                    break;
            }
        }
        finally
        {
            inStack.Remove(actionId);
        }
    }
}