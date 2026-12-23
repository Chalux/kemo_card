using System.Text.Json;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Condition;
using KemoCard.Frame.Gas;
using KemoCard.Frame.Gas.Executions;

namespace KemoCard.Frame.Content;

public sealed class ContentDefinitionValidationError
{
    public ContentDefinitionValidationError(
        EContentCategory category,
        string definitionId,
        string message)
    {
        Category = category;
        DefinitionId = definitionId;
        Message = message;
    }

    public EContentCategory Category { get; }

    public string DefinitionId { get; }

    public string Message { get; }
}

public sealed class ContentDefinitionValidator
{
    public List<ContentDefinitionValidationError> Validate(GameDefinitionStore store)
    {
        var errors = new List<ContentDefinitionValidationError>();
        ValidateCardGroups(store, errors);
        ValidateCharacters(store, errors);
        ValidateEnemies(store, errors);
        ValidateBattles(store, errors);
        ValidateEvents(store, errors);
        ValidateItems(store, errors);
        ValidateCards(store, errors);
        ValidateSkills(store, errors);
        ValidateBuffs(store, errors);
        ValidateEffects(store, errors);
        ValidateSkillActions(store, errors);
        ValidateReferenceCycles(store, errors);
        ValidateGameplayTags(store, errors);
        ValidateGameplayEffects(store, errors);
        ValidateStories(store, errors);
        ValidateOrbTypes(store, errors);
        return errors;
    }

    /// <summary>
    /// 充能球类型：悬空效果引用会静默失效（触发时无收益），伤害与元素声明必须自洽
    /// （元素球必须有元素、纯效果球必须有触发效果），因此与其它引用类定义同标准校验。
    /// </summary>
    private static void ValidateOrbTypes(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        foreach (var orb in store.OrbTypes.Values)
        {
            ValidateEffectRefs(EContentCategory.OrbType, orb.Id, orb.TriggerEffects, store, errors);

            if (!float.IsFinite(orb.PerOrbAmount) || orb.PerOrbAmount < 0f)
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.OrbType,
                    orb.Id,
                    "perOrbAmount must be finite and not negative."));
            }

            if (!float.IsFinite(orb.AttackBonusScale) || orb.AttackBonusScale < 0f)
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.OrbType,
                    orb.Id,
                    "attackBonusScale must be finite and not negative."));
            }

            // 纯效果球（dealsDamage: false）只跑 triggerEffects：两者皆空等于"空球"，必然是配置失误；
            // 元素球必须声明元素，否则伤害无可归属的属性（物理/魔法球不需要元素）。
            if (!orb.DealsDamage && orb.TriggerEffects.Count == 0)
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.OrbType,
                    orb.Id,
                    "Orb type must deal damage or declare at least one triggerEffect."));
            }

            if (orb.DealsDamage &&
                orb.DamageKind == EDamageKind.Elemental &&
                orb.Element == EElement.None)
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.OrbType,
                    orb.Id,
                    "Elemental orb kind requires a non-empty element."));
            }
        }
    }

    private static void ValidateStories(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        foreach (var story in store.Stories.Values)
        {
            var rings = new HashSet<int>();
            foreach (var pool in story.RingBattlePools)
            {
                if (pool.Ring < 1 || !rings.Add(pool.Ring) || pool.Battles.Count == 0)
                    errors.Add(new(EContentCategory.Story, story.Id, "ringBattlePools requires unique positive rings and nonempty pools."));
                var ids = new HashSet<string>(StringComparer.Ordinal);
                long totalWeight = 0;
                foreach (var reference in pool.Battles)
                {
                    totalWeight += reference.Weight;
                    if (reference.Weight < 1 || !ids.Add(reference.BattleId) || !store.TryGetBattle(reference.BattleId, out _))
                        errors.Add(new(EContentCategory.Story, story.Id, $"Invalid ring battle reference '{reference.BattleId}'."));
                }
                if (totalWeight > int.MaxValue)
                    errors.Add(new(EContentCategory.Story, story.Id, "Ring battle pool weight total exceeds Int32."));
            }
            var eventRings = new HashSet<int>();
            foreach (var pool in story.RingEventPools)
            {
                if (pool.Ring < 1 || !eventRings.Add(pool.Ring) || pool.Events.Sum(entry => (long)entry.Weight) > int.MaxValue)
                    errors.Add(new(EContentCategory.Story, story.Id, "Invalid ringEventPools ring or total weight."));
                var eventIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var reference in pool.Events)
                    if (reference.Weight < 1 || !eventIds.Add(reference.EventId) || !store.TryGetEvent(reference.EventId, out _))
                        errors.Add(new(EContentCategory.Story, story.Id, $"Invalid event reference '{reference.EventId}'."));
            }
            foreach (var id in story.ShopItemIds)
                if (!store.TryGetItem(id, out var item) || item.ShopPrice is null or < 0)
                    errors.Add(new(EContentCategory.Story, story.Id, $"Invalid shop item '{id}'."));
            if (story.Unlock is not { } unlock || unlock.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            var sourcePath = $"content/tables/json/tbstory.json:{story.Id}:unlock";
            if (!ConditionParser.TryParse<IPersistentCondContext>(
                    unlock,
                    ConditionDomains.Persistent,
                    sourcePath,
                    out _,
                    out var error))
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.Story,
                    story.Id,
                    error ?? "unlock 条件解析失败。"));
            }
        }
    }

    private static void ValidateCardGroups(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        var tierByGroup = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        foreach (var card in store.Cards.Values)
        {
            if (string.IsNullOrWhiteSpace(card.CardGroupId))
            {
                continue;
            }

            var tiers = tierByGroup.GetValueOrDefault(card.CardGroupId)
                ?? new HashSet<int>();
            if (tiers.Contains(card.UpgradeTier))
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.Card,
                    card.Id,
                    $"Duplicate upgradeTier {card.UpgradeTier} in cardGroup '{card.CardGroupId}'."));
            }

            tiers.Add(card.UpgradeTier);
            tierByGroup[card.CardGroupId] = tiers;
        }
    }

    private static void ValidateCharacters(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        foreach (var character in store.Characters.Values)
        {
            ValidateSkillRefs(EContentCategory.Character, character.Id, character.SkillRefs, store, errors);
            ValidatePassives(character, store, errors);
            for (var i = 0; i < character.ActiveSkillChain.Count; i++)
            {
                var tier = character.ActiveSkillChain[i];
                if (string.IsNullOrWhiteSpace(tier.SkillId))
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.Character,
                        character.Id,
                        $"activeSkillChain[{i}] requires skillId."));
                }
                else if (!store.TryGetSkill(tier.SkillId, out _))
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.Character,
                        character.Id,
                        $"Unknown activeSkillChain[{i}].skillId '{tier.SkillId}'."));
                }

                if (tier.Cooldown < 1)
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.Character,
                        character.Id,
                        $"activeSkillChain[{i}].cooldown must be >= 1."));
                }
            }

            if (!string.IsNullOrWhiteSpace(character.CSkillId) && !store.TryGetSkill(character.CSkillId, out _))
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.Character,
                    character.Id,
                    $"Unknown cSkillId '{character.CSkillId}'."));
            }

            foreach (var cardId in character.Cards)
            {
                if (!store.TryGetCard(cardId, out _))
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.Character,
                        character.Id,
                        $"Unknown cardId '{cardId}'."));
                }
            }
        }
    }

    private static void ValidatePassives(
        CharacterDto character,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        foreach (var passive in character.Passives)
        {
            if (passive.RequiredStars is < PassiveRefDto.MinRequiredStars or > PassiveRefDto.MaxRequiredStars)
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.Character,
                    character.Id,
                    $"Passive '{passive.BuffId}' requiredStars ({passive.RequiredStars}) must be in [{PassiveRefDto.MinRequiredStars}, {PassiveRefDto.MaxRequiredStars}]."));
            }

            if (!store.TryGetBuff(passive.BuffId, out _))
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.Character,
                    character.Id,
                    $"Unknown passive buffId '{passive.BuffId}'."));
            }
        }
    }

    private static void ValidateEnemies(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        foreach (var enemy in store.Enemies.Values)
        {
            var maxHealth = enemy.BaseAttributes.TryGetValue(AttributeIds.MaxHealth, out var value)
                ? value
                : enemy.MaxHp;
            if (!float.IsFinite(maxHealth) || maxHealth <= 0f)
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.Enemy,
                    enemy.Id,
                    "baseAttributes.MaxHealth/maxHp must be finite and greater than 0."));
            }

            foreach (var (attributeId, attributeValue) in enemy.BaseAttributes)
            {
                if (!float.IsFinite(attributeValue))
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.Enemy,
                        enemy.Id,
                        $"baseAttributes.{attributeId} must be finite."));
                }
            }

            ValidateSkillRefs(EContentCategory.Enemy, enemy.Id, enemy.SkillRefs, store, errors);
            ValidateBuffRefs(EContentCategory.Enemy, enemy.Id, enemy.BuffRefs, store, errors);
            ValidateSkillRefs(EContentCategory.Enemy, enemy.Id, enemy.EntrySkillRefs, store, errors);
            foreach (var bar in enemy.LifeBars)
            {
                ValidateSkillRefs(EContentCategory.Enemy, enemy.Id, bar.EntrySkillRefs, store, errors);
                var priorityConditions = (bar.RequiredAliveEnemyTag is not null ? 1 : 0) +
                    (bar.PrioritySummonCondition is not null ? 1 : 0);
                if (bar.PrioritySkillId is null ? priorityConditions != 0 : priorityConditions != 1 ||
                    !enemy.SkillRefs.Any(reference => reference.SkillId == bar.PrioritySkillId) ||
                    (bar.RequiredAliveEnemyTag is not null && string.IsNullOrWhiteSpace(bar.RequiredAliveEnemyTag)))
                    errors.Add(new(EContentCategory.Enemy, enemy.Id, "Life bar priority skill requires a declared skill and exactly one valid priority condition."));
                if (bar.PrioritySummonCondition is { } summon && (!store.TryGetEnemy(summon.EnemyId, out _) ||
                    summon.MaxAlive is < 1 or > 16 || summon.MaxSummons is < 1 or > 100))
                    errors.Add(new(EContentCategory.Enemy, enemy.Id, "Invalid prioritySummonCondition enemy, maxAlive (1..16) or maxSummons (1..100)."));
                ValidateMechanisms(EContentCategory.Enemy, enemy.Id, bar.TurnStartMechanisms, timed: true, errors);
                if (bar.MaxHp < 1 || bar.ActionSequence.Count == 0)
                    errors.Add(new(EContentCategory.Enemy, enemy.Id, "lifeBars requires positive maxHp and nonempty actionSequence."));
                foreach (var action in bar.ActionSequence)
                    if (action.ActionCount < 1 || !enemy.SkillRefs.Any(reference => reference.SkillId == action.SkillId))
                        errors.Add(new(EContentCategory.Enemy, enemy.Id, $"Invalid life bar action '{action.SkillId}'."));
            }
        }
    }

    private static void ValidateBattles(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        foreach (var battle in store.Battles.Values)
        {
            if (battle.Waves.Count == 0)
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.Battle,
                    battle.Id,
                    "waves must not be empty."));
            }

            for (var waveIndex = 0; waveIndex < battle.Waves.Count; waveIndex++)
            {
                var wave = battle.Waves[waveIndex];
                ValidateMechanisms(EContentCategory.Battle, battle.Id, wave.EntryMechanisms, timed: false, errors);
                if (wave.EnemySpawns.Count == 0)
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.Battle,
                        battle.Id,
                        $"waves[{waveIndex}].enemySpawns must not be empty."));
                }

                foreach (var spawn in wave.EnemySpawns)
                {
                    if (!store.TryGetEnemy(spawn.EnemyId, out var spawnDefinition))
                    {
                        errors.Add(new ContentDefinitionValidationError(
                            EContentCategory.Battle,
                            battle.Id,
                            $"Unknown enemyId '{spawn.EnemyId}'."));
                    }
                    else if (spawn.InitialActionIndex < 0 || (spawnDefinition.LifeBars.Count == 0
                        ? spawn.InitialActionIndex != 0 : spawn.InitialActionIndex >= spawnDefinition.LifeBars[0].ActionSequence.Count))
                        errors.Add(new(EContentCategory.Battle, battle.Id, "initialActionIndex must index the enemy's first life bar actionSequence."));

                    if (spawn.HpScale is { } hpScale && (!double.IsFinite(hpScale) || hpScale <= 0d))
                    {
                        errors.Add(new ContentDefinitionValidationError(
                            EContentCategory.Battle,
                            battle.Id,
                            $"spawn.hpScale for enemy '{spawn.EnemyId}' must be finite and greater than 0."));
                    }

                    if (spawn.SkillOverrides is not null)
                    {
                        ValidateSkillRefs(
                            EContentCategory.Battle,
                            battle.Id,
                            spawn.SkillOverrides,
                            store,
                            errors);
                    }
                }
            }

            ValidateBattleRewards(battle, store, errors);
        }
    }

    private static void ValidateBattleRewards(
        BattleDto battle,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        foreach (var entry in battle.Rewards.Entries)
        {
            switch (entry.Kind)
            {
                case ERewardKind.ItemGrant:
                    ValidateRewardItemId(battle.Id, entry, store, errors);
                    break;
                case ERewardKind.Effect:
                    ValidateRewardEffectId(battle.Id, entry, store, errors);
                    break;
                case ERewardKind.CardChoice:
                    ValidateRewardCardIds(battle.Id, entry, store, errors);
                    break;
            }
        }
    }

    private static void ValidateRewardItemId(
        string battleId,
        RewardEntryDto entry,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        var itemId = GetStringParam(entry.Params, "itemId");
        if (itemId is null)
        {
            errors.Add(new ContentDefinitionValidationError(
                EContentCategory.Battle,
                battleId,
                "ItemGrant reward requires params.itemId."));
            return;
        }

        if (!store.TryGetItem(itemId, out _))
        {
            errors.Add(new ContentDefinitionValidationError(
                EContentCategory.Battle,
                battleId,
                $"Unknown itemId '{itemId}' in reward."));
        }
    }

    private static void ValidateRewardEffectId(
        string battleId,
        RewardEntryDto entry,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        var effectId = GetStringParam(entry.Params, "effectId");
        if (effectId is null)
        {
            errors.Add(new ContentDefinitionValidationError(
                EContentCategory.Battle,
                battleId,
                "Effect reward requires params.effectId."));
            return;
        }

        if (!store.TryGetEffect(effectId, out _))
        {
            errors.Add(new ContentDefinitionValidationError(
                EContentCategory.Battle,
                battleId,
                $"Unknown effectId '{effectId}' in reward."));
        }
    }

    private static void ValidateRewardCardIds(
        string battleId,
        RewardEntryDto entry,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        var cardIds = GetStringListParam(entry.Params, "cardIds");
        if (cardIds is null)
        {
            return;
        }

        foreach (var cardId in cardIds)
        {
            if (!store.TryGetCard(cardId, out _))
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.Battle,
                    battleId,
                    $"Unknown cardId '{cardId}' in reward."));
            }
        }
    }

    private static void ValidateEvents(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        foreach (var eventDef in store.Events.Values)
        {
            switch (eventDef.EventKind)
            {
                case EEventKind.Data:
                    if (eventDef.Options.Count == 0)
                    {
                        errors.Add(new ContentDefinitionValidationError(
                            EContentCategory.Event,
                            eventDef.Id,
                            "Data event requires at least one option."));
                    }

                    foreach (var option in eventDef.Options)
                    {
                        foreach (var id in option.ItemRewards)
                            if (!store.TryGetItem(id, out _))
                                errors.Add(new(EContentCategory.Event, eventDef.Id, $"Invalid item reward '{id}'."));
                        ValidateEffectRefs(
                            EContentCategory.Event,
                            eventDef.Id,
                            option.EffectRefs,
                            store,
                            errors);
                    }

                    break;
                case EEventKind.Script:
                    if (string.IsNullOrWhiteSpace(eventDef.ScriptPath))
                    {
                        errors.Add(new ContentDefinitionValidationError(
                            EContentCategory.Event,
                            eventDef.Id,
                            "Script event requires scriptPath."));
                    }

                    break;
            }
        }
    }

    private static void ValidateItems(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        foreach (var item in store.Items.Values)
        {
            if (!Enum.IsDefined(item.Kind) || item.ShopPrice is < 0)
                errors.Add(new(EContentCategory.Item, item.Id, "Invalid item kind or negative shopPrice."));
            if (item.Kind == EItemKind.Consumable && item.UseSkillRefs.Count == 0)
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.Item,
                    item.Id,
                    "useSkillRefs must not be empty."));
            }

            ValidateSkillRefs(EContentCategory.Item, item.Id, item.UseSkillRefs, store, errors);
            ValidateSkillRefs(EContentCategory.Item, item.Id, item.BattleStartSkillRefs, store, errors);
        }
    }

    private static void ValidateCards(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        foreach (var card in store.Cards.Values)
        {
            if (card.Cost < 0)
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.Card,
                    card.Id,
                    "cost must be >= 0."));
            }

            if (card.TargetCount < 1)
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.Card,
                    card.Id,
                    "targetCount must be >= 1."));
            }

            ValidateSkillRefs(EContentCategory.Card, card.Id, card.SkillRefs, store, errors);
            ValidateCombatConditions(EContentCategory.Card, card.Id, card.PlayConditions, errors);
            foreach (var mod in card.CostModifiers)
                ValidateCombatConditions(EContentCategory.Card, card.Id, mod.Conditions, errors);
        }
    }

    private static void ValidateSkills(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        var cSkillIds = store.Characters.Values
            .Select(character => character.CSkillId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.Ordinal);

        foreach (var skill in store.Skills.Values)
        {
            if (skill.EnemyRandomTargetRepeats < 1 || skill.EnemyRandomTargetRepeats > 100 ||
                (skill.EnemyRandomTargetRepeats > 1 && (skill.TargetOverride?.Scope != ETargetScope.RandomN ||
                 skill.TargetOverride.TargetCount != 1 || skill.TargetOverride.Side != ETargetSide.Enemy)))
                errors.Add(new(EContentCategory.Skill, skill.Id, "enemyRandomTargetRepeats requires 1..100 repeats and an Enemy RandomN target with targetCount 1."));
            if (skill.ActionRefs.Count > 0)
            {
                ValidateActionRefs(EContentCategory.Skill, skill.Id, skill.ActionRefs, store, errors);
                if (cSkillIds.Contains(skill.Id))
                    ValidateCSkillPayloadPhases(EContentCategory.Skill, skill.Id, skill.ActionRefs, store, errors);
            }
            else
            {
                ValidateEffectRefs(
                    EContentCategory.Skill,
                    skill.Id,
                    skill.EffectRefs,
                    store,
                    errors);
            }
        }
    }

    private static void ValidateBuffs(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        foreach (var buff in store.Buffs.Values)
        {
            if (buff.DeferFirstTurnEnd && (buff.DurationType != EBuffDurationType.Turns || buff.StackRule == EBuffStackRule.Add))
                errors.Add(new(EContentCategory.Buff, buff.Id, "deferFirstTurnEnd requires Turns duration with Independent, Refresh or Replace stacking."));
            foreach (var modifier in buff.Modifiers)
                if (modifier.Magnitude.Kind is not (EMagnitudeKind.Scalar or EMagnitudeKind.SetByCaller or
                    EMagnitudeKind.PartyCountScaled or EMagnitudeKind.TeamMaxHealthScaled or
                    EMagnitudeKind.PegColorCountScaled or EMagnitudeKind.TeamMaxHealthStepScaled or
                    EMagnitudeKind.BuffStacksScaled))
                    errors.Add(new(EContentCategory.Buff, buff.Id, $"Unsupported buff magnitude kind '{modifier.Magnitude.Kind}'."));
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnApply, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnTurnStart, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnTurnEnd, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnStackChanged, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnRemove, store, errors);
            // 2026-09-19 buff 运行时新增的三条钩子（chalux 被动全靠它们接线）：
            // 悬空 effectId 会静默失效，必须与旧钩子同标准校验。
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnWaveStart, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnActiveSkillCast, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnSlotCardPlayed, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnSlotChargeTriggered, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnEnemyEntered, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnCardSettled, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnOrbTriggered, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnOrbGranted, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnOrbAutoTriggered, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnStarburst, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnShieldDepleted, store, errors);
            // 2026-09-25 受击钩子（参宿四被动4）：悬空 effectId 会让"受击回血"完全静默。
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnDamaged, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnBeforeFatalDamage, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnAnyAllyActiveSkillCast, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnAnyAllyCardSettled, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnAnyAllyCounterattack, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnAnyAllyShieldGained, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnDebuffAppliedToEnemy, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnEnemyKilled, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnBeforeMarbleAttackSettle, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnMarbleSettled, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnMarbleBallSettled, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnMarbleLaunched, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnCSkillSettled, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnCardDiscarded, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnMarbleCountMilestone, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnMarblePhaseStart, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnMarbleChainTriggered, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnChargePegTriggered, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnDestructionTriggered, store, errors);
            ValidateEffectRefs(EContentCategory.Buff, buff.Id, buff.Hooks.OnHealDestructionTriggered, store, errors);

            // 持有者条件（2026-09-26 统一为战斗条件列表）与连携属性注入：
            // 条件写错 = buff 永远休眠，注入写错 = 连携统计静默缺属性，都必须拦下。
            ValidateCombatConditions(EContentCategory.Buff, buff.Id, buff.Conditions, errors);
            foreach (var inject in buff.ChainElementInject)
            {
                if (inject.Add.Count == 0)
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.Buff,
                        buff.Id,
                        "chainElementInject.add 不能为空。"));
                }
            }
        }
    }

    private static void ValidateEffects(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        foreach (var effect in store.Effects.Values)
        {
            if (effect.Kind == EEffectKind.ModifyStat)
                errors.Add(new(EContentCategory.Effect, effect.Id, "ModifyStat is not implemented; use buff modifiers or ApplyGameplayEffect."));
            if (effect.Kind == EEffectKind.ExecuteScript && string.IsNullOrWhiteSpace(effect.ScriptPath))
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.Effect,
                    effect.Id,
                    "ExecuteScript requires scriptPath."));
            }

            if (effect.Kind == EEffectKind.ChainEffects)
            {
                ValidateEffectRefs(EContentCategory.Effect, effect.Id, effect.EffectRefs, store, errors);
            }

            if (effect.Kind == EEffectKind.ApplyBuff)
            {
                ValidateBuffIdInParams(effect, store, errors);
            }

            if (effect.Kind == EEffectKind.DetonateBuff)
            {
                ValidateDetonateBuffParams(EContentCategory.Effect, effect.Id, effect.Params, store, errors);
            }

            if (effect.Kind == EEffectKind.RemoveBuff)
            {
                ValidateBuffRemovalParams(EContentCategory.Effect, effect.Id, effect.Params, store, errors);
            }

            if (effect.Kind is EEffectKind.GainOrb or EEffectKind.GainOrbPerPlayedCard or EEffectKind.GainOrbByDeckCount)
            {
                ValidateOrbTypeIdInParams(EContentCategory.Effect, effect.Id, effect.Params, store, errors);
            }

            if (effect.Kind == EEffectKind.AttachSlotBuff)
            {
                ValidateAttachSlotParams(EContentCategory.Effect, effect.Id, effect.Params, store, errors);
            }

            if (effect.Kind == EEffectKind.SetDomain)
            {
                ValidateGameplayEffectIdParam(EContentCategory.Effect, effect.Id, effect.Kind.ToString(), effect.Params, store, errors);
            }

            // 抽卡数量修正（2026-09-26 效果通道）：amount 非整数 / 缺失 ⇒ 运行期无操作，
            // 常驻抽卡光环会静默失效，必须在内容准入阶段拦下。
            if (effect.Kind == EEffectKind.ModifyDrawCount && effect.Params is not null)
            {
                ValidateIntParam(EContentCategory.Effect, effect.Id, effect.Params, "amount", errors, allowNegative: true);
            }

            // 护盾授予（2026-09-26 效果通道）：amount 非整数 ⇒ 发不出护盾（受击抵扣也就永远不生效）。
            if (effect.Kind == EEffectKind.GainShield && effect.Params is not null)
            {
                ValidateIntParam(EContentCategory.Effect, effect.Id, effect.Params, "amount", errors, allowNegative: false);
            }

            // 按弃牌数补抽（2026-09-27 效果通道）：perCard 非整数 / 为负 ⇒ 运行期回落缺省或按 0 处理
            // （"弃 X 张抽 X 张"静默变成不补抽），与 ModifyDrawCount 的 amount 同口径拦下。
            if (effect.Kind == EEffectKind.ModifyDrawCountByDiscard && effect.Params is not null)
            {
                ValidateIntParam(EContentCategory.Effect, effect.Id, effect.Params, "perCard", errors, allowNegative: false);
            }

            if (effect.Kind == EEffectKind.Sacrifice)
            {
                ValidateSacrificeParams(EContentCategory.Effect, effect.Id, effect.Params, errors);
            }

            ValidateCombatConditions(EContentCategory.Effect, effect.Id, effect.Conditions, errors);
            ValidateTargetFilterCondition(EContentCategory.Effect, effect.Id, effect.Params, errors);
            ValidateScaledRuntimeParams(EContentCategory.Effect, effect.Id, effect.Params, errors);
        }
    }

    /// <summary>
    /// 战斗条件（<c>EffectDto.conditions</c> / <c>BuffDto.conditions</c>）必须能在 Combat 域解析：
    /// 运行期对未知 CondType / 非法参数是"条件不通过"的静默失败，写错类型键会让效果永远不触发，
    /// 必须在内容准入阶段拦下。
    /// </summary>
    private static void ValidateCombatConditions(
        EContentCategory category,
        string ownerId,
        IReadOnlyList<ConditionRefDto> conditions,
        List<ContentDefinitionValidationError> errors)
    {
        foreach (var condition in conditions)
        {
            var sourcePath = $"{category}:{ownerId}:conditions.{condition.Kind}";
            if (!ConditionDomains.Combat.TryGet(condition.Kind, out var handler) || handler is null)
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    ownerId,
                    $"Unknown condition kind '{condition.Kind}'."));
                continue;
            }

            var args = JsonSerializer.SerializeToElement(
                condition.Params ?? new Dictionary<string, object>(StringComparer.Ordinal));
            if (!handler.TryParse(args, sourcePath, out _, out var conditionError))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    ownerId,
                    conditionError ?? $"Invalid params for condition '{condition.Kind}'."));
            }
        }
    }

    /// <summary>
    /// 目标筛选（<c>params.targetFilter</c>，2026-09-26 统一）：只允许 <c>self</c> / <c>excludeSelf</c> /
    /// <c>condition</c> 三个键。旧扁平写法（<c>elementAny</c> / <c>raceAny</c> / <c>raceAll</c> / <c>matchAll</c>）
    /// 已删除：运行期遇到未知键会保守回退到 [来源]（旧实现会静默命中全队），必须在准入阶段拒绝，
    /// 否则"筛选子集"会静默失效。
    /// <c>condition</c> 写错在运行期只会让候选全部落选（静默空放），同样必须拦下。
    /// </summary>
    private static void ValidateTargetFilterCondition(
        EContentCategory category,
        string ownerId,
        IReadOnlyDictionary<string, object>? parameters,
        List<ContentDefinitionValidationError> errors)
    {
        if (parameters is null || !parameters.TryGetValue("targetFilter", out var filterValue) || filterValue is null)
            return;

        if (!TryEnumerateObjectProperties(filterValue, out var properties))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                ownerId,
                "params.targetFilter 不是合法对象。"));
            return;
        }

        ConditionRefDto? condition = null;
        foreach (var (name, value) in properties)
        {
            switch (name)
            {
                case "self":
                case "excludeSelf":
                    break;
                case "condition":
                    condition = TryParseConditionRef(value);
                    if (condition is null)
                    {
                        errors.Add(new ContentDefinitionValidationError(
                            category,
                            ownerId,
                            "params.targetFilter.condition 不是合法对象。"));
                    }

                    break;
                default:
                    errors.Add(new ContentDefinitionValidationError(
                        category,
                        ownerId,
                        $"params.targetFilter 未知参数 '{name}'（可用：self / excludeSelf / condition）。"));
                    break;
            }
        }

        if (condition is null)
            return;

        if (string.IsNullOrWhiteSpace(condition.Kind))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                ownerId,
                "params.targetFilter.condition.kind 不能为空。"));
            return;
        }

        ValidateCombatConditions(category, ownerId, [condition], errors);
    }

    /// <summary>把 <c>targetFilter</c> 的两种形态（JSON 对象 / 程序化字典）统一枚举成 (键, 值)。</summary>
    private static bool TryEnumerateObjectProperties(
        object value,
        out List<(string Name, object Value)> properties)
    {
        switch (value)
        {
            case JsonElement { ValueKind: JsonValueKind.Object } element:
                properties = [.. element.EnumerateObject().Select(property => (property.Name, (object)property.Value))];
                return true;
            case IReadOnlyDictionary<string, object> readOnly:
                properties = [.. readOnly.Select(pair => (pair.Key, pair.Value))];
                return true;
            default:
                properties = [];
                return false;
        }
    }

    /// <summary>解析单条 <c>condition</c>（对象形态原样序列化再读）；非法 JSON 返回 null。</summary>
    private static ConditionRefDto? TryParseConditionRef(object value)
    {
        try
        {
            var json = value is JsonElement element ? element.GetRawText() : JsonSerializer.Serialize(value);
            return JsonSerializer.Deserialize<ConditionRefDto>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void ValidateSkillActions(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        foreach (var action in store.SkillActions.Values)
        {
            if (action.Kind == ESkillActionKind.SummonEnemy)
                ValidateSummonParams(EContentCategory.SkillAction, action.Id, action.Params, store, errors);
            if (action.Kind == ESkillActionKind.ExecuteScript && string.IsNullOrWhiteSpace(action.ScriptPath))
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.SkillAction,
                    action.Id,
                    "ExecuteScript requires scriptPath."));
            }

            if (action.Kind == ESkillActionKind.ChainActions)
            {
                ValidateActionRefs(EContentCategory.SkillAction, action.Id, action.ActionRefs, store, errors);
            }

            if (action.Kind is ESkillActionKind.ApplyGameplayEffect or ESkillActionKind.RemoveGameplayEffect or ESkillActionKind.SetDomain)
            {
                ValidateGameplayEffectIdParam(EContentCategory.SkillAction, action.Id, action.Kind.ToString(), action.Params, store, errors);
            }

            // buff 类技能动作（2026-09-19 buff 运行时启用）：buffId 悬空 / 槽位索引非法
            // 在运行期都是静默失败，必须在内容准入阶段拒绝。
            if (action.Kind is ESkillActionKind.ApplyBuff or ESkillActionKind.AttachSlotBuff)
            {
                var buffId = GetStringParam(action.Params, "buffId");
                if (string.IsNullOrWhiteSpace(buffId))
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.SkillAction,
                        action.Id,
                        $"{action.Kind} requires params.buffId."));
                }
                else if (!store.TryGetBuff(buffId, out _))
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.SkillAction,
                        action.Id,
                        $"Unknown buffId '{buffId}'."));
                }
            }

            if (action.Kind == ESkillActionKind.DetonateBuff)
            {
                ValidateDetonateBuffParams(EContentCategory.SkillAction, action.Id, action.Params, store, errors);
            }

            if (action.Kind == ESkillActionKind.RemoveBuff)
            {
                ValidateBuffRemovalParams(EContentCategory.SkillAction, action.Id, action.Params, store, errors);
            }

            if (action.Kind == ESkillActionKind.AttachSlotBuff)
            {
                ValidateAttachSlotParams(EContentCategory.SkillAction, action.Id, action.Params, store, errors);
            }

            // 护盾授予（2026-09-26）：amount 非整数 ⇒ 发不出护盾，卡面效果静默失效。
            if (action.Kind == ESkillActionKind.GainShield && action.Params is not null)
            {
                ValidateIntParam(EContentCategory.SkillAction, action.Id, action.Params, "amount", errors, allowNegative: false);
            }

            // 按弃牌数补抽（2026-09-27）：perCard 非整数 / 为负 ⇒ "弃 X 张抽 X 张"静默不补抽或反向减抽。
            // DiscardAndRecord 的 count 由 ValidateScaledRuntimeParams 统一校验（>= 0），与 Discard 同口径。
            if (action.Kind is ESkillActionKind.ModifyDrawCountByDiscard or ESkillActionKind.DrawByDiscard && action.Params is not null)
            {
                ValidateIntParam(EContentCategory.SkillAction, action.Id, action.Params, "perCard", errors, allowNegative: false);
            }

            if (action.Kind == ESkillActionKind.GainOrb)
            {
                ValidateOrbTypeIdInParams(EContentCategory.SkillAction, action.Id, action.Params, store, errors);
            }

            if (action.Kind == ESkillActionKind.Sacrifice)
            {
                ValidateSacrificeParams(EContentCategory.SkillAction, action.Id, action.Params, errors);
            }

            ValidateScaledRuntimeParams(EContentCategory.SkillAction, action.Id, action.Params, errors);
            ValidateTargetFilterCondition(EContentCategory.SkillAction, action.Id, action.Params, errors);
        }
    }

    /// <summary>
    /// 2026-09-21 新增的"参数化机制"取值校验。这些参数在运行期对非法 / 缺失一律<b>静默退化</b>：
    /// <list type="bullet">
    /// <item><c>attackScaleFromOrbs</c> 漏写或写错 <c>maxBonus</c> ⇒ <c>attackScale</c> 恒为 1（参数完全无效，卡面伤害静默变低）；</item>
    /// <item><c>tiers</c> 结构写错 ⇒ 一个球都不发；</item>
    /// <item><c>perCard</c> / <c>offset</c> / <c>elementMask</c> 非数字 ⇒ 回落缺省；</item>
    /// <item><c>oncePerTurn</c> 非布尔 ⇒ 恒为 false（"每回合仅 1 次"失效，被动每张牌都触发）。</item>
    /// <item><c>oncePerWave</c> 非布尔 ⇒ 恒为 false（"每阶层仅 1 次"失效）。</item>
    /// <item><c>count</c>（SetActionCount）非整数 ⇒ 回落 2；<c>turns</c>（SetDomain）非整数 ⇒ 领域不自动收起。</item>
    /// <item><c>slotIndex</c>（DiscardSlot / 暴风载荷）非整数 ⇒ 弃不掉任何牌；<c>adjacentSlots</c> 同理。</item>
    /// <item><c>AttackCount</c> / <c>AttackCountMinusDiscard</c> 非整数 ⇒ 次数回落 1（"打 N 次"静默变成打 1 次）；
    /// <c>AttackCountByChain</c> 非布尔 ⇒ 恒为 false（"按连携人数打"静默变成固定 1 次）。</item>
    /// <item><c>costThreshold</c> / <c>perExcessCostStacks</c> 非整数 ⇒ 高阶溢价静默失效或全卡生效；
    /// <c>perExcessCostDamageScale</c> 非数字 ⇒ 高费增伤恒为 0。</item>
    /// </list>
    /// 与 <c>damageType</c> / 效果条件的校验同口径：这类"静默失败"必须在内容准入阶段拦下。
    /// </summary>
    private static void ValidateScaledRuntimeParams(
        EContentCategory category,
        string definitionId,
        Dictionary<string, object>? parameters,
        List<ContentDefinitionValidationError> errors)
    {
        if (parameters is null || parameters.Count == 0)
        {
            return;
        }

        ValidateIntParam(category, definitionId, parameters, "perCard", errors, allowNegative: true);
        ValidateIntParam(category, definitionId, parameters, "offset", errors, allowNegative: true);
        ValidateIntParam(category, definitionId, parameters, "elementMask", errors, allowNegative: false);
        ValidateIntParam(category, definitionId, parameters, "count", errors, allowNegative: false);
        ValidateIntParam(category, definitionId, parameters, "turns", errors, allowNegative: false);
        ValidateIntParam(category, definitionId, parameters, "slotIndex", errors, allowNegative: false);
        ValidateIntParam(category, definitionId, parameters, "adjacentSlots", errors, allowNegative: false);
        ValidateIntParam(category, definitionId, parameters, "stacks", errors, allowNegative: false);
        ValidateIntParam(category, definitionId, parameters, "stackMultiplier", errors, allowNegative: false);
        // 高费溢价（2026-12-08）：阈值与每超出 1 费的叠层数都必须是非负整数；
        // 拼错阈值会静默回落 0，让所有卡都吃到超额叠层加成。
        ValidateIntParam(category, definitionId, parameters, "costThreshold", errors, allowNegative: false);
        ValidateIntParam(category, definitionId, parameters, "perExcessCostStacks", errors, allowNegative: false, maximum: 100);
        ValidateNumberParam(category, definitionId, parameters, "perExcessCostDamageScale", errors, allowNegative: true);
        // [祝福] 治疗倍率与颜色缩放 C 技系数：非数字 / 组大小非法都只会静默退化。
        ValidateIntParam(category, definitionId, parameters, "blessingCostThreshold", errors, allowNegative: true);
        ValidateNumberParam(category, definitionId, parameters, "blessingMultiplier", errors, allowNegative: false);
        ValidateIntParam(category, definitionId, parameters, "scalePegGroupSize", errors, allowNegative: false);
        ValidateNumberParam(category, definitionId, parameters, "perCCountPerPegGroupAttackScale", errors, allowNegative: true);
        if (parameters.ContainsKey("scalePegGroupSize") && parameters["scalePegGroupSize"] is not null &&
            GetIntParam(parameters, "scalePegGroupSize") is { } pegGroupSize && pegGroupSize < 1)
        {
            errors.Add(new ContentDefinitionValidationError(category, definitionId, "params.scalePegGroupSize must be >= 1."));
        }
        foreach (var key in new[] { "stacks", "stackMultiplier" })
            if (parameters.ContainsKey(key) && ContentParameters.ReadInt(parameters, key, 0) is < 1 or > 100)
                errors.Add(new(category, definitionId, $"{key} must be an integer in 1..100."));
        // 攻击次数（2026-09-27）：固定次数与"基准次数"都必须是 >= 0 的整数，按连携人数取次数必须是布尔。
        ValidateIntParam(category, definitionId, parameters, "AttackCount", errors, allowNegative: false, maximum: DamageExecution.MaxAttackCount);
        ValidateIntParam(category, definitionId, parameters, "AttackCountMinusDiscard", errors, allowNegative: false, maximum: DamageExecution.MaxAttackCount);
        ValidateBoolParam(category, definitionId, parameters, "AttackCountByChain", errors);
        ValidateNumberParam(category, definitionId, parameters, "healPowerScale", errors, allowNegative: false);
        ValidateNumberParam(category, definitionId, parameters, "amountPerPlayedCard", errors, allowNegative: true);
        ValidateNumberParam(category, definitionId, parameters, "amountPerDiscard", errors, allowNegative: true);
        ValidateBoolParam(category, definitionId, parameters, "additive", errors);
        ValidateBoolParam(category, definitionId, parameters, "random", errors);
        ValidateBoolParam(category, definitionId, parameters, "allowFewer", errors);
        ValidateBoolParam(category, definitionId, parameters, "oncePerTurn", errors);
        ValidateBoolParam(category, definitionId, parameters, "anyProducer", errors);
        ValidateIntParam(category, definitionId, parameters, "maxPerTurn", errors, allowNegative: false);
        ValidateIntParam(category, definitionId, parameters, "triggerInterval", errors, allowNegative: false);
        if (parameters.ContainsKey("triggerInterval") && parameters["triggerInterval"] is not null &&
            GetIntParam(parameters, "triggerInterval") is { } triggerInterval && triggerInterval < 1)
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, "params.triggerInterval must be >= 1."));
        }
        ValidateIntParam(category, definitionId, parameters, "maxTriggersPerTurn", errors, allowNegative: false);
        ValidateIntParam(category, definitionId, parameters, "chainCharges", errors, allowNegative: false);
        ValidateIntParam(category, definitionId, parameters, "chainTargets", errors, allowNegative: false);
        ValidateBoolParam(category, definitionId, parameters, "oncePerWave", errors);
        ValidateBoolParam(category, definitionId, parameters, "oncePerCombat", errors);
        ValidateBoolParam(category, definitionId, parameters, "eternal", errors);
        ValidateBoolParam(category, definitionId, parameters, "nonSpecialOnly", errors);
        ValidateNumberParam(category, definitionId, parameters, "flatDamage", errors, allowNegative: false);
        ValidateNumberParam(category, definitionId, parameters, "baseAttackScale", errors, allowNegative: false);
        ValidateNumberParam(category, definitionId, parameters, "damagePerStack", errors, allowNegative: false);
        ValidateNumberParam(category, definitionId, parameters, "attackScalePerStack", errors, allowNegative: false);
        ValidateDamageCategoryParams(category, definitionId, parameters, errors);
        ValidateOrbTiers(category, definitionId, parameters, errors);
        ValidateAttackScaleFromOrbs(category, definitionId, parameters, errors);
    }

    /// <summary>[献祭]：<c>params.percent</c> 必须是 0..100 的有限数值（缺失 / 非法时运行期只能按 0 处理而仍扣 1 点）。</summary>
    private static void ValidateSacrificeParams(
        EContentCategory category,
        string definitionId,
        Dictionary<string, object>? parameters,
        List<ContentDefinitionValidationError> errors)
    {
        if (parameters is null ||
            !parameters.TryGetValue("percent", out var value) ||
            value is null ||
            !ContentParameters.TryFloat(value, out var percent) ||
            !float.IsFinite(percent) ||
            percent < 0f ||
            percent > 100f)
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, "Sacrifice requires params.percent as a finite number in 0..100."));
        }
    }

    private static void ValidateDamageCategoryParams(
        EContentCategory category,
        string definitionId,
        Dictionary<string, object> parameters,
        List<ContentDefinitionValidationError> errors)
    {
        if (parameters.TryGetValue("category", out var rawCategory) && rawCategory is not null)
        {
            var text = rawCategory is JsonElement { ValueKind: JsonValueKind.String } el ? el.GetString() : rawCategory.ToString();
            if (!TryParseDamageCategoryName(text, out _))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category, definitionId, $"params.category '{rawCategory}' is not a valid EDamageCategory."));
            }
        }

        if (!parameters.TryGetValue("extraCategories", out var rawExtras) || rawExtras is null)
            return;

        var items = new List<string?>();
        switch (rawExtras)
        {
            case JsonElement { ValueKind: JsonValueKind.Array } array:
                foreach (var item in array.EnumerateArray())
                    items.Add(item.ValueKind == JsonValueKind.String ? item.GetString() : null);
                break;
            case IEnumerable<object> enumerable:
                foreach (var item in enumerable)
                    items.Add(item as string);
                break;
            default:
                errors.Add(new ContentDefinitionValidationError(
                    category, definitionId, "params.extraCategories must be a non-empty array of EDamageCategory names."));
                return;
        }

        if (items.Count == 0)
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, "params.extraCategories must not be empty."));
            return;
        }

        foreach (var item in items)
        {
            if (!TryParseDamageCategoryName(item, out var parsed) ||
                parsed == EDamageCategory.Generic)
            {
                errors.Add(new ContentDefinitionValidationError(
                    category, definitionId,
                    $"params.extraCategories entry '{item}' must be a valid non-Generic EDamageCategory."));
            }
        }
    }

    /// <summary>
    /// 只接受已定义的 <see cref="EDamageCategory"/> 枚举名；拒绝纯数字字符串
    /// （<c>Enum.TryParse</c> 会把任意数字当成未定义枚举值放行）。
    /// </summary>
    private static bool TryParseDamageCategoryName(string? text, out EDamageCategory category)
    {
        category = EDamageCategory.Generic;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var trimmed = text.Trim();
        if (char.IsDigit(trimmed[0]) || trimmed[0] is '-' or '+')
            return false;

        return Enum.TryParse(trimmed, ignoreCase: true, out category) && Enum.IsDefined(category);
    }

    /// <summary>
    /// 浮点参数校验（<c>healPowerScale</c> 等）：非数字 ⇒ 运行期静默回落缺省，
    /// 与整数参数同口径必须在内容准入阶段拦下。
    /// </summary>
    private static void ValidateNumberParam(
        EContentCategory category,
        string definitionId,
        Dictionary<string, object> parameters,
        string key,
        List<ContentDefinitionValidationError> errors,
        bool allowNegative)
    {
        if (!parameters.TryGetValue(key, out var value) || value is null)
        {
            return;
        }

        double? parsed = value switch
        {
            double d => d,
            float f => f,
            int i => i,
            long l => l,
            JsonElement { ValueKind: JsonValueKind.Number } element when element.TryGetDouble(out var number) => number,
            _ => double.TryParse(
                value.ToString(),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out var fallback)
                ? fallback
                : null,
        };

        if (parsed is null || !double.IsFinite(parsed.Value))
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, $"params.{key} must be a finite number."));
            return;
        }

        if (!allowNegative && parsed < 0)
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, $"params.{key} must be >= 0."));
        }
    }

    private static void ValidateIntParam(
        EContentCategory category,
        string definitionId,
        Dictionary<string, object> parameters,
        string key,
        List<ContentDefinitionValidationError> errors,
        bool allowNegative,
        int? maximum = null)
    {
        if (!parameters.ContainsKey(key) || parameters[key] is null)
        {
            return;
        }

        if (GetIntParam(parameters, key) is not { } parsed)
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, $"params.{key} must be an integer."));
            return;
        }

        if (!allowNegative && parsed < 0)
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, $"params.{key} must be >= 0."));
        }
        if (maximum is { } limit && parsed > limit)
            errors.Add(new(category, definitionId, $"params.{key} must be <= {limit}."));
    }

    private static void ValidateBoolParam(
        EContentCategory category,
        string definitionId,
        Dictionary<string, object> parameters,
        string key,
        List<ContentDefinitionValidationError> errors)
    {
        if (!parameters.TryGetValue(key, out var value) || value is null)
        {
            return;
        }

        var valid = value switch
        {
            bool => true,
            JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False } => true,
            JsonElement { ValueKind: JsonValueKind.String } element =>
                bool.TryParse(element.GetString(), out _),
            string text => bool.TryParse(text, out _),
            _ => false,
        };
        if (!valid)
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, $"params.{key} must be a boolean."));
        }
    }

    /// <summary><c>params.tiers</c>：非空的 <c>[最小张数, 球数]</c> 整数对列表（写成别的一律不发球）。</summary>
    private static void ValidateOrbTiers(
        EContentCategory category,
        string definitionId,
        Dictionary<string, object> parameters,
        List<ContentDefinitionValidationError> errors)
    {
        if (!parameters.TryGetValue("tiers", out var value) || value is null)
        {
            return;
        }

        if (!TryGetParamItems(value, out var tiers) || tiers.Count == 0)
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                "params.tiers must be a non-empty array of [minCount, orbCount] pairs."));
            return;
        }

        foreach (var tier in tiers)
        {
            if (!TryGetParamItems(tier, out var pair) || pair.Count != 2 ||
                !TryGetIntValue(pair[0], out var minCount) ||
                !TryGetIntValue(pair[1], out var orbCount))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    definitionId,
                    "each params.tiers entry must be [minCount, orbCount] with integers."));
                return;
            }

            if (minCount < 0 || orbCount < 0)
            {
                errors.Add(new ContentDefinitionValidationError(
                    category, definitionId, "params.tiers values must be >= 0."));
                return;
            }
        }
    }

    /// <summary>
    /// <c>params.attackScaleFromOrbs</c>：<c>{ elementMask, perOrb, maxBonus }</c>。
    /// <c>maxBonus</c> 必须为正——它同时是"是否启用"的开关（<c>min(maxBonus, perOrb × 球数)</c>），
    /// 缺省 0 会让这个参数静默变成「永远 +0%」。
    /// </summary>
    private static void ValidateAttackScaleFromOrbs(
        EContentCategory category,
        string definitionId,
        Dictionary<string, object> parameters,
        List<ContentDefinitionValidationError> errors)
    {
        if (!parameters.TryGetValue("attackScaleFromOrbs", out var value) || value is null)
        {
            return;
        }

        if (!TryGetParamMembers(value, out var members))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                "params.attackScaleFromOrbs must be an object { elementMask, perOrb, maxBonus }."));
            return;
        }

        if (!TryGetFloatMember(members, "maxBonus", out var maxBonus) || !float.IsFinite(maxBonus) || maxBonus <= 0f)
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                "params.attackScaleFromOrbs.maxBonus must be a finite positive number"
                + " (missing/0 makes attackScale stay 1, i.e. the parameter does nothing)."));
        }

        if (members.ContainsKey("perOrb") && (!TryGetFloatMember(members, "perOrb", out var perOrb) || !float.IsFinite(perOrb)))
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, "params.attackScaleFromOrbs.perOrb must be a finite number."));
        }

        if (members.ContainsKey("elementMask") && !TryGetIntValue(members["elementMask"], out _))
        {
            errors.Add(new ContentDefinitionValidationError(
                category, definitionId, "params.attackScaleFromOrbs.elementMask must be an integer."));
        }
    }

    /// <summary>参数值 → 数组元素（接受 JSON 反序列化来的 <see cref="JsonElement"/> 与程序化构造的列表）。</summary>
    private static bool TryGetParamItems(object value, out IReadOnlyList<object> items)
    {
        if (value is JsonElement { ValueKind: JsonValueKind.Array } element)
        {
            items = element.EnumerateArray().Select(item => (object)item).ToArray();
            return true;
        }

        if (value is IEnumerable<object> list)
        {
            items = list.ToArray();
            return true;
        }

        items = [];
        return false;
    }

    /// <summary>参数值 → 对象成员（同样的两种来源）。</summary>
    private static bool TryGetParamMembers(object value, out IReadOnlyDictionary<string, object> members)
    {
        if (value is JsonElement { ValueKind: JsonValueKind.Object } element)
        {
            members = element.EnumerateObject().ToDictionary(
                property => property.Name,
                property => (object)property.Value,
                StringComparer.Ordinal);
            return true;
        }

        if (value is IReadOnlyDictionary<string, object> readOnly)
        {
            members = readOnly;
            return true;
        }

        if (value is IDictionary<string, object> dictionary)
        {
            members = new Dictionary<string, object>(dictionary, StringComparer.Ordinal);
            return true;
        }

        members = new Dictionary<string, object>(StringComparer.Ordinal);
        return false;
    }

    private static bool TryGetIntValue(object value, out int parsed)
    {
        switch (value)
        {
            case int i:
                parsed = i;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                parsed = (int)l;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } element:
                return element.TryGetInt32(out parsed);
            case string text:
                return int.TryParse(text, out parsed);
            default:
                parsed = 0;
                return false;
        }
    }

    private static bool TryGetFloatMember(IReadOnlyDictionary<string, object> members, string key, out float parsed)
    {
        parsed = 0f;
        if (!members.TryGetValue(key, out var value) || value is null)
        {
            return false;
        }

        switch (value)
        {
            case float f:
                parsed = f;
                return true;
            case double d:
                parsed = (float)d;
                return true;
            case int i:
                parsed = i;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } element:
                return element.TryGetSingle(out parsed);
            default:
                return false;
        }
    }

    /// <summary>
    /// 槽位 buff 挂载（同名技能动作与效果共用）：<c>buffId</c> 必填且必须存在；
    /// 槽位三选一——非负 <c>slotIndex</c>、<c>slotSelection: "randomNonEmpty"</c>（随机一张手牌）、
    /// <c>slotSelection: "all"</c>（全部手牌槽）。
    /// </summary>
    private static void ValidateAttachSlotParams(
        EContentCategory category,
        string definitionId,
        Dictionary<string, object>? parameters,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        var buffId = GetStringParam(parameters, "buffId");
        if (string.IsNullOrWhiteSpace(buffId))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                "AttachSlotBuff requires params.buffId."));
        }
        else if (!store.TryGetBuff(buffId, out _))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                $"Unknown buffId '{buffId}'."));
        }

        var hasExplicitSlot = GetIntParam(parameters, "slotIndex") is >= 0;
        if (!hasExplicitSlot && !IsKnownSlotSelection(parameters))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                "AttachSlotBuff requires a non-negative params.slotIndex or params.slotSelection = \"randomNonEmpty\"/\"random\"/\"all\"."));
        }
        if (parameters is not null && parameters.ContainsKey("timerTurns") && GetIntParam(parameters, "timerTurns") is not > 0)
            errors.Add(new ContentDefinitionValidationError(category, definitionId, "timerTurns must be a positive integer."));
        if (parameters is not null && !string.IsNullOrWhiteSpace(buffId) && store.TryGetBuff(buffId, out var buff) && buff.EffectiveTags.Contains(BuiltinBuffTags.SlotTimer) &&
            (!TryGetFloatMember(parameters, "amount", out var timerDamage) || !float.IsFinite(timerDamage) || timerDamage < 0))
            errors.Add(new ContentDefinitionValidationError(category, definitionId, "Slot timer amount must be finite and non-negative."));
    }

    /// <summary><c>params.slotSelection</c> 取值判定（AttachSlotBuff 的槽位选择写法）。</summary>
    private static bool IsKnownSlotSelection(Dictionary<string, object>? parameters)
    {
        var selection = GetStringParam(parameters, "slotSelection");
        return string.Equals(selection, "randomNonEmpty", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(selection, "random", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(selection, "all", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>充能球授予（效果 / 技能动作）：<c>orbTypeId</c> 必填且必须存在，否则静默不发球。</summary>
    private static void ValidateOrbTypeIdInParams(
        EContentCategory category,
        string definitionId,
        Dictionary<string, object>? parameters,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        var orbTypeId = GetStringParam(parameters, "orbTypeId");
        if (string.IsNullOrWhiteSpace(orbTypeId))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                "GainOrb requires params.orbTypeId."));
            return;
        }

        if (!store.TryGetOrbType(orbTypeId, out _))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                $"Unknown orbTypeId '{orbTypeId}'."));
        }
    }

    /// <summary>驱散类参数校验：<c>buffId</c> 或非空 <c>withTags</c> 至少其一，且 buffId 必须存在。</summary>
    private static void ValidateBuffRemovalParams(
        EContentCategory category,
        string definitionId,
        Dictionary<string, object>? parameters,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        var buffId = GetStringParam(parameters, "buffId");
        var hasTags = GetStringListParam(parameters, "withTags") is { Count: > 0 };

        if (string.IsNullOrWhiteSpace(buffId) && !hasTags)
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                "RemoveBuff requires params.buffId or a non-empty params.withTags."));
            return;
        }

        if (!string.IsNullOrWhiteSpace(buffId) && !store.TryGetBuff(buffId, out _))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                $"Unknown buffId '{buffId}'."));
        }
    }

    private static void ValidateGameplayTags(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        foreach (var gameplayTag in store.GameplayTags.Values)
        {
            if (!IsValidGameplayTagString(gameplayTag.Id))
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.GameplayTag,
                    gameplayTag.Id,
                    $"Invalid gameplay tag id '{gameplayTag.Id}'."));
            }

            if (!string.IsNullOrWhiteSpace(gameplayTag.Parent))
            {
                if (!IsValidGameplayTagString(gameplayTag.Parent!))
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.GameplayTag,
                        gameplayTag.Id,
                        $"Invalid gameplay tag parent '{gameplayTag.Parent}'."));
                }
                else if (!store.TryGetGameplayTag(gameplayTag.Parent!, out _))
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.GameplayTag,
                        gameplayTag.Id,
                        $"Unknown gameplay tag parent '{gameplayTag.Parent}'."));
                }
            }
        }
    }

    private static void ValidateGameplayEffects(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        foreach (var gameplayEffect in store.GameplayEffects.Values)
        {
            if (!float.IsFinite(gameplayEffect.LifestealScale) || gameplayEffect.LifestealScale < 0f)
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.GameplayEffect,
                    gameplayEffect.Id,
                    "lifestealScale must be finite and not negative."));
            }

            ValidateDamageExecutions(gameplayEffect, errors);
            ValidateBuffRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.DomainBuffRefs, store, errors);
            foreach (var reference in gameplayEffect.DomainBuffRefs)
                if (store.TryGetBuff(reference.BuffId, out var domainBuff) &&
                    (domainBuff.DurationType != EBuffDurationType.Permanent || domainBuff.ApplyScope != EBuffApplyScope.Self ||
                        domainBuff.EffectiveTags.Any(tag => tag.StartsWith("slot.", StringComparison.Ordinal))))
                    errors.Add(new(EContentCategory.GameplayEffect, gameplayEffect.Id,
                        $"Domain buff '{reference.BuffId}' must be permanent, applyScope Self, and not a slot effect."));

            foreach (var modifier in gameplayEffect.Modifiers)
            {
                if (!store.TryGetAttribute(modifier.AttributeId, out _))
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.GameplayEffect,
                        gameplayEffect.Id,
                        $"Unknown attributeId '{modifier.AttributeId}' in modifier."));
                }

                if (modifier.Magnitude.Kind is not (EMagnitudeKind.Scalar or EMagnitudeKind.SetByCaller or EMagnitudeKind.AttributeBased))
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.GameplayEffect,
                        gameplayEffect.Id,
                        $"Unsupported gameplay effect magnitude kind '{modifier.Magnitude.Kind}'."));
                }

                if (!float.IsFinite(modifier.Magnitude.Scalar) || !float.IsFinite(modifier.Magnitude.Coefficient))
                {
                    errors.Add(new ContentDefinitionValidationError(
                        EContentCategory.GameplayEffect,
                        gameplayEffect.Id,
                        $"Modifier on '{modifier.AttributeId}' requires finite scalar/coefficient."));
                }
            }

            // Hooks 里的 actionId 此前完全没有校验：悬空引用会静默入库，直到运行期才无声失效。
            ValidateActionRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.Hooks.OnApply, store, errors);
            ValidateActionRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.Hooks.OnTurnStart, store, errors);
            ValidateActionRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.Hooks.OnTurnEnd, store, errors);
            ValidateActionRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.Hooks.OnStackChanged, store, errors);
            ValidateActionRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.Hooks.OnRemove, store, errors);

            // 注意：GameplayTags.Count > 0 这个守卫是「出货内容尚未提供 tags 定义」的临时兼容，
            // 不是正确语义（tag 表为空时任何 tag 引用必然非法）。补齐 tags 内容后才可去掉，
            // 否则会立刻把现有带 grantedTags 的定义全部判非法并剔除。
            if (store.GameplayTags.Count > 0)
            {
                ValidateGameplayTagRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.GrantedTags, store, errors);
                ValidateGameplayTagRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.ApplicationRequiredTags, store, errors);
                ValidateGameplayTagRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.ApplicationBlockedTags, store, errors);
                ValidateGameplayTagRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.OngoingRequiredTags, store, errors);
                ValidateGameplayTagRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.ImmunityTags, store, errors);
                ValidateGameplayTagRefs(EContentCategory.GameplayEffect, gameplayEffect.Id, gameplayEffect.RemoveEffectsWithTags, store, errors);
            }
        }
    }

    /// <summary>
    /// 伤害执行的 <c>damageType</c> / <c>element</c> 必须可解析：运行期 <c>DamageTypeParser</c> 对未知取值
    /// 是"回落物理无属性"的静默行为，写错一个字母就会让伤害按统一 Attack − Defense 结算，必须在内容准入阶段拦下。
    /// </summary>
    private static void ValidateDamageExecutions(
        GameplayEffectDefDto gameplayEffect,
        List<ContentDefinitionValidationError> errors)
    {
        foreach (var execution in gameplayEffect.Executions)
        {
            if (!string.Equals(execution.Kind, DamageExecution.DamageKind, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!float.IsFinite(execution.AttackScale))
            {
                errors.Add(new ContentDefinitionValidationError(
                    EContentCategory.GameplayEffect,
                    gameplayEffect.Id,
                    "Damage execution attackScale must be finite."));
            }

            if (DamageTypeParser.TryParse(execution.DamageType, execution.Element, out _, out var error))
            {
                continue;
            }

            errors.Add(new ContentDefinitionValidationError(
                EContentCategory.GameplayEffect,
                gameplayEffect.Id,
                error ?? "Invalid damageType/element on Damage execution."));
        }
    }

    private static void ValidateSkillRefs(
        EContentCategory category,
        string definitionId,
        IReadOnlyList<SkillRefDto> skillRefs,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        foreach (var skillRef in skillRefs)
        {
            if (!store.TryGetSkill(skillRef.SkillId, out _))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    definitionId,
                    $"Unknown skillId '{skillRef.SkillId}'."));
            }
        }
    }

    private static void ValidateBuffRefs(
        EContentCategory category,
        string definitionId,
        IReadOnlyList<BuffRefDto> buffRefs,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        foreach (var buffRef in buffRefs)
        {
            if (!store.TryGetBuff(buffRef.BuffId, out _))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    definitionId,
                    $"Unknown buffId '{buffRef.BuffId}'."));
            }
        }
    }

    private static void ValidateDetonateBuffParams(
        EContentCategory category,
        string definitionId,
        Dictionary<string, object>? parameters,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        var buffId = GetStringParam(parameters, "buffId");
        var buffTag = GetStringParam(parameters, "buffTag");
        if (string.IsNullOrWhiteSpace(buffId) && string.IsNullOrWhiteSpace(buffTag))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                "DetonateBuff requires params.buffId or params.buffTag."));
            return;
        }

        if (!string.IsNullOrWhiteSpace(buffId) && !store.TryGetBuff(buffId, out _))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                $"Unknown buffId '{buffId}'."));
        }

        if (!string.IsNullOrWhiteSpace(buffTag))
        {
            // 按标签引爆匹配的是 Buff 的 EffectiveTags；标签不存在时整条效果静默空转。
            if (!IsValidGameplayTagString(buffTag))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    definitionId,
                    $"Invalid buffTag '{buffTag}'."));
            }
            else if (!store.Buffs.Values.Any(buff => buff.EffectiveTags.Contains(buffTag, StringComparer.Ordinal)))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    definitionId,
                    $"Unknown buffTag '{buffTag}'."));
            }
        }
    }

    private static void ValidateBuffIdInParams(
        EffectDto effect,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        var buffId = GetStringParam(effect.Params, "buffId");
        if (buffId is null)
        {
            errors.Add(new ContentDefinitionValidationError(
                EContentCategory.Effect,
                effect.Id,
                "ApplyBuff requires params.buffId."));
            return;
        }

        if (!store.TryGetBuff(buffId, out _))
        {
            errors.Add(new ContentDefinitionValidationError(
                EContentCategory.Effect,
                effect.Id,
                $"Unknown buffId '{buffId}'."));
        }
    }

    private static void ValidateEffectRefs(
        EContentCategory category,
        string definitionId,
        IReadOnlyList<EffectRefDto> effectRefs,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        foreach (var effectRef in effectRefs)
        {
            if (!store.TryGetEffect(effectRef.EffectId, out var referencedEffect))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    definitionId,
                    $"Unknown effectId '{effectRef.EffectId}'."));
            }
            else if (referencedEffect.Kind == EEffectKind.SetDomain &&
                     effectRef.Params is not null &&
                     effectRef.Params.ContainsKey("gameplayEffectId"))
            {
                ValidateGameplayEffectIdParam(category, definitionId, referencedEffect.Kind.ToString(), effectRef.Params, store, errors);
            }

            // 钩子 ref 的 targetFilter 与运行时参数覆盖同样在准入阶段校验。
            ValidateTargetFilterCondition(category, definitionId, effectRef.Params, errors);
            ValidateScaledRuntimeParams(category, definitionId, effectRef.Params, errors);
        }
    }

    private static void ValidateReferenceCycles(GameDefinitionStore store, List<ContentDefinitionValidationError> errors) =>
        ContentSynchronousCycleValidator.Validate(store, errors);

    #region 战斗机制与召唤参数

    private static void ValidateMechanisms(EContentCategory category, string id,
        IReadOnlyList<TeamHpMechanismDto> mechanisms, bool timed, List<ContentDefinitionValidationError> errors)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mechanism in mechanisms)
            if (string.IsNullOrWhiteSpace(mechanism.Id) || !ids.Add(mechanism.Id) ||
                !float.IsFinite(mechanism.MaxHpDamagePercent) || mechanism.MaxHpDamagePercent is <= 0 or > 100000 ||
                (timed ? mechanism.Turn < 1 : mechanism.Turn != 0))
                errors.Add(new(category, id, "Mechanisms require unique nonempty IDs, finite maxHpDamagePercent in (0,100000] and a valid trigger turn."));
    }

    private static void ValidateSummonParams(EContentCategory category, string id, Dictionary<string, object>? parameters,
        GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        if (parameters is null || !store.TryGetEnemy(GetStringParam(parameters, "enemyId") ?? "", out _))
        {
            errors.Add(new(category, id, "SummonEnemy requires a valid params.enemyId."));
            return;
        }
        foreach (var key in new[] { "count", "maxAlive" })
        {
            var value = ContentParameters.ReadInt(parameters, key, key == "count" ? 1 : 0);
            if (value is < 1 or > 16)
                errors.Add(new(category, id, $"SummonEnemy {key} must be an integer in 1..16."));
            ValidateIntParam(category, id, parameters, key, errors, allowNegative: false, maximum: 16);
        }
        ValidateBoolParam(category, id, parameters, "trackLifeBarSummons", errors);
        ValidateIntParam(category, id, parameters, "maxSummons", errors, allowNegative: false, maximum: 100);
        if (parameters.TryGetValue("trackLifeBarSummons", out var track) &&
            bool.TryParse(track?.ToString(), out var enabled) && enabled &&
            ContentParameters.ReadInt(parameters, "maxSummons", 0) < 1)
            errors.Add(new(category, id, "Tracked SummonEnemy requires maxSummons in 1..100."));
    }

    #endregion

    private static void ValidateActionRefs(
        EContentCategory category,
        string definitionId,
        IReadOnlyList<SkillActionRefDto> actionRefs,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        foreach (var actionRef in actionRefs)
        {
            if (!store.TryGetSkillAction(actionRef.ActionId, out var referencedAction))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    definitionId,
                    $"Unknown actionId '{actionRef.ActionId}'."));
            }
            else
            {
                if (referencedAction.Kind == ESkillActionKind.SummonEnemy)
                {
                    ValidateSummonParams(category, definitionId,
                        new Dictionary<string, object>(ContentParameters.Merge(referencedAction.Params, actionRef.Params)), store, errors);
                }

                if (referencedAction.Kind is ESkillActionKind.ApplyGameplayEffect or ESkillActionKind.RemoveGameplayEffect or ESkillActionKind.SetDomain &&
                    actionRef.Params is not null &&
                    actionRef.Params.ContainsKey("gameplayEffectId"))
                {
                    ValidateGameplayEffectIdParam(category, definitionId, referencedAction.Kind.ToString(), actionRef.Params, store, errors);
                }
            }

            ValidateTargetFilterCondition(category, definitionId, actionRef.Params, errors);
            ValidateScaledRuntimeParams(category, definitionId, actionRef.Params, errors);
        }
    }

    /// <summary>
    /// C 技两段结算要求每个载荷能明确落到 Support / Damage。链式动作按子动作展开；
    /// 复合 GE（伤害 + Modifier / 领域 Buff / 非伤害执行）无法安全分相，必须显式声明 payloadPhase。
    /// </summary>
    private static void ValidateCSkillPayloadPhases(
        EContentCategory category,
        string definitionId,
        IReadOnlyList<SkillActionRefDto> actionRefs,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors,
        int depth = 0)
    {
        if (depth > 32)
            return;

        foreach (var actionRef in actionRefs)
        {
            if (actionRef.PayloadPhase != EPayloadPhase.Auto ||
                !store.TryGetSkillAction(actionRef.ActionId, out var action))
            {
                continue;
            }

            if (action.Kind == ESkillActionKind.ChainActions)
            {
                ValidateCSkillPayloadPhases(category, definitionId, action.ActionRefs, store, errors, depth + 1);
                continue;
            }

            if (action.Kind != ESkillActionKind.ApplyGameplayEffect)
                continue;

            if (TryGetMergedGameplayEffect(action.Params, actionRef.Params, store, out var gameplayEffect) &&
                HasMixedExecutions(gameplayEffect))
            {
                errors.Add(new(
                    category,
                    definitionId,
                    $"C-skill payload GE '{gameplayEffect.Id}' mixes damage and support; set payloadPhase on the actionRef."));
            }
        }
    }

    /// <summary>合并动作定义与引用参数后解析 GE；供分相 / 引用校验共用。</summary>
    private static bool TryGetMergedGameplayEffect(
        Dictionary<string, object>? actionParams,
        Dictionary<string, object>? refParams,
        GameDefinitionStore store,
        out GameplayEffectDefDto gameplayEffect)
    {
        var merged = ContentParameters.Merge(actionParams, refParams);
        var gameplayEffectId = merged.TryGetValue("gameplayEffectId", out var rawValue)
            ? rawValue?.ToString()
            : null;
        gameplayEffect = null!;
        return !string.IsNullOrWhiteSpace(gameplayEffectId) &&
            store.TryGetGameplayEffect(gameplayEffectId, out gameplayEffect);
    }

    /// <summary>GE 是否同时包含伤害与非伤害载荷（运行期无法安全分相）。</summary>
    private static bool HasMixedExecutions(GameplayEffectDefDto gameplayEffect)
    {
        var hasDamage = gameplayEffect.Executions.Any(execution =>
            string.Equals(execution.Kind, DamageExecution.DamageKind, StringComparison.Ordinal));
        var hasSupport = gameplayEffect.Modifiers.Count > 0 ||
            gameplayEffect.DomainBuffRefs.Count > 0 ||
            gameplayEffect.Executions.Any(execution =>
                !string.Equals(execution.Kind, DamageExecution.DamageKind, StringComparison.Ordinal));
        return hasDamage && hasSupport;
    }

    private static void ValidateGameplayEffectIdParam(
        EContentCategory category,
        string definitionId,
        string kindName,
        Dictionary<string, object>? parameters,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        var gameplayEffectId = GetStringParam(parameters, "gameplayEffectId");
        if (string.IsNullOrWhiteSpace(gameplayEffectId))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                $"{kindName} requires params.gameplayEffectId."));
        }
        else if (store.GameplayEffects.Count > 0 && !store.TryGetGameplayEffect(gameplayEffectId, out _))
        {
            errors.Add(new ContentDefinitionValidationError(
                category,
                definitionId,
                $"Unknown gameplayEffectId '{gameplayEffectId}'."));
        }
    }

    private static void ValidateGameplayTagRefs(
        EContentCategory category,
        string definitionId,
        IReadOnlyList<string> tags,
        GameDefinitionStore store,
        List<ContentDefinitionValidationError> errors)
    {
        foreach (var gameplayTag in tags)
        {
            if (!IsValidGameplayTagString(gameplayTag))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    definitionId,
                    $"Invalid gameplay tag '{gameplayTag}'."));
                continue;
            }

            if (!store.TryGetGameplayTag(gameplayTag, out _))
            {
                errors.Add(new ContentDefinitionValidationError(
                    category,
                    definitionId,
                    $"Unknown gameplay tag '{gameplayTag}'."));
            }
        }
    }

    private static bool IsValidGameplayTagString(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return false;
        }

        if (tag.StartsWith(".", StringComparison.Ordinal) || tag.EndsWith(".", StringComparison.Ordinal))
        {
            return false;
        }

        if (tag.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var ch in tag)
        {
            if (char.IsLetterOrDigit(ch) || ch == '.' || ch == '_' || ch == '-')
            {
                continue;
            }

            return false;
        }

        return true;
    }

    private static string? GetStringParam(Dictionary<string, object>? parameters, string key)
    {
        if (parameters is null || !parameters.TryGetValue(key, out var value))
        {
            return null;
        }

        if (value is string text)
        {
            return text;
        }

        if (value is System.Text.Json.JsonElement element && element.ValueKind == System.Text.Json.JsonValueKind.String)
        {
            return element.GetString();
        }

        return value.ToString();
    }

    private static int? GetIntParam(Dictionary<string, object>? parameters, string key)
    {
        if (parameters is null || !parameters.TryGetValue(key, out var value))
        {
            return null;
        }

        return ContentParameters.TryInt(value, out var parsed) ? parsed : null;
    }

    private static IReadOnlyList<string>? GetStringListParam(Dictionary<string, object>? parameters, string key)
    {
        if (parameters is null || !parameters.TryGetValue(key, out var value))
        {
            return null;
        }

        if (value is System.Text.Json.JsonElement element && element.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            var result = new List<string>();
            foreach (var item in element.EnumerateArray())
            {
                if (item.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    var text = item.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        result.Add(text);
                    }
                }
            }

            return result;
        }

        // 程序化构造的 store（测试 / 工具）传内存列表，与 JSON 反序列化路径同语义。
        if (value is IEnumerable<object> list)
        {
            var result = list
                .Select(item => item.ToString() ?? string.Empty)
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .ToList();
            return result.Count > 0 ? result : null;
        }

        return null;
    }
}