using System.Text.Json;
using KemoCard.Domain.Condition;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Gas;
using KemoCard.Domain.Gas.Executions;
using KemoCard.Frame.Condition;
using KemoCard.Frame.Content;
using KemoCard.Frame.Gas;

namespace KemoCard.Domain.Content;
public sealed partial class ContentDefinitionValidator
{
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

            var sourcePath = $"story:{story.Id}:unlock";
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
        foreach (var card in store.Cards.Values.OrderBy(static card => card.Id, StringComparer.Ordinal))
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

                    for (var optionIndex = 0; optionIndex < eventDef.Options.Count; optionIndex++)
                    {
                        var option = eventDef.Options[optionIndex];
                        if (option.NextPageIndex is { } nextPage &&
                            (nextPage < 0 || nextPage >= eventDef.Pages.Count))
                        {
                            errors.Add(new ContentDefinitionValidationError(
                                EContentCategory.Event,
                                eventDef.Id,
                                $"options[{optionIndex}].nextPageIndex ({nextPage}) is out of range 0..{eventDef.Pages.Count - 1}."));
                        }

                        foreach (var condition in option.Conditions)
                        {
                            if (string.IsNullOrWhiteSpace(condition.Kind))
                            {
                                errors.Add(new ContentDefinitionValidationError(
                                    EContentCategory.Event,
                                    eventDef.Id,
                                    $"options[{optionIndex}] condition requires a non-empty kind."));
                            }
                        }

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

    private static void ValidateSummonParams(EContentCategory category, string id, IReadOnlyDictionary<string, object>? parameters,
        GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        if (parameters is null || !store.TryGetEnemy(GetStringParam(parameters, "enemyId") ?? "", out _))
        {
            errors.Add(new(category, id, "SummonEnemy requires a valid params.enemyId."));
            return;
        }

        foreach (var key in new[] { "count", "maxAlive" })
        {
            var hasKey = parameters.TryGetValue(key, out var raw);
            if (!hasKey)
            {
                if (key == "maxAlive")
                {
                    errors.Add(new(category, id, "SummonEnemy maxAlive must be an integer in 1..16."));
                }

                continue;
            }

            if (raw is null || !ContentParameters.TryInt(raw, out var value) || value is < 1 or > 16)
            {
                errors.Add(new(category, id, $"SummonEnemy {key} must be an integer in 1..16."));
            }
        }

        ValidateBoolParam(category, id, parameters, "trackLifeBarSummons", errors);
        ValidateIntParam(category, id, parameters, "maxSummons", errors, allowNegative: false, maximum: 100);
        if (parameters.TryGetValue("trackLifeBarSummons", out var track) &&
            bool.TryParse(track?.ToString(), out var enabled) && enabled &&
            ContentParameters.ReadInt(parameters, "maxSummons", 0) < 1)
            errors.Add(new(category, id, "Tracked SummonEnemy requires maxSummons in 1..100."));
    }


}
