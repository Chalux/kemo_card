using System.Text.Json;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Ui.Tests.Combat;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class ContentDefinitionTests
{
    [Test]
    public void Load_deserializes_strike_card_chain()
    {
        using var root = new TempTestDirectory("kemo_mod_tests");
        var modDir = ContentModTestHelper.CreateModFolder(root, "base", "base.game");
        ContentModTestHelper.AddEffect(modDir, "strike_damage", """
			{ "kind": "Damage", "params": { "amount": 6 } }
			""");
        ContentModTestHelper.AddSkill(modDir, "strike_hit", """
			{
			  "displayNameId": "skill.strike_hit.name",
			  "descId": "skill.strike_hit.desc",
			  "effectRefs": [{ "effectId": "strike_damage" }]
			}
			""");
        ContentModTestHelper.AddCard(modDir, "strike", """
			{
			  "displayNameId": "card.strike.name",
			  "costType": "Energy",
			  "cost": 1,
			  "skillRefs": [{ "skillId": "strike_hit" }],
			  "cardType": "Physics",
			  "targetSide": "Enemy",
			  "targetScope": "Single",
			  "rarity": "Common",
			  "artPath": "cards/strike.png"
			}
			""");

        var discovery = new ContentModDiscovery();
        var bundle = ContentModLoader.Load(discovery.Scan(root).ValidMods[0]);
        var registry = new GameDefinitionRegistry();
        registry.Rebuild(new[] { bundle }, out var report);

        Assert.That(report.ValidationErrors, Is.Empty);
        Assert.That(registry.Store.TryGetCard("strike", out var card), Is.True);
        Assert.That(card.SkillRefs[0].SkillId, Is.EqualTo("strike_hit"));
        Assert.That(registry.Store.TryGetSkill("strike_hit", out var skill), Is.True);
        Assert.That(skill.EffectRefs[0].EffectId, Is.EqualTo("strike_damage"));
        Assert.That(registry.Store.TryGetEffect("strike_damage", out var effect), Is.True);
        Assert.That(effect.Kind, Is.EqualTo(EEffectKind.Damage));
    }

    [Test]
    public void CardDto_round_trips_through_json()
    {
        var original = new CardDto
        {
            Id = "strike",
            DisplayNameId = "card.strike.name",
            ArtistNameId = "card.strike.artist",
            CostType = ECostType.Energy,
            Cost = 1,
            BaseValue = 6,
            CardType = ECardType.Physics,
            Rarity = ERarity.Common,
            SkillRefs = [new SkillRefDto { SkillId = "strike_hit" }],
        };

        var json = JsonSerializer.Serialize(original, ContentDefinitionJson.Options);
        var restored = JsonSerializer.Deserialize<CardDto>(json, ContentDefinitionJson.Options);

        Assert.That(restored, Is.Not.Null);
        Assert.That(restored!.Id, Is.EqualTo("strike"));
        Assert.That(restored.CardType, Is.EqualTo(ECardType.Physics));
        Assert.That(restored.SkillRefs[0].SkillId, Is.EqualTo("strike_hit"));
        Assert.That(restored.BaseValue, Is.EqualTo(6));
        Assert.That(restored.ArtistNameId, Is.EqualTo("card.strike.artist"));
        Assert.That(json, Does.Contain("baseValue"));
        Assert.That(json, Does.Contain("artistNameId"));
    }

    [Test]
    public void Validation_rejects_unknown_skill_reference()
    {
        var bundle = ContentModTestHelper.Bundle(
            "base",
            ModDefinitionsBundle.Empty with
            {
                Cards = new Dictionary<string, CardDto>
                {
                    ["bad_card"] = new()
                    {
                        Id = "bad_card",
                        SkillRefs = [new SkillRefDto { SkillId = "missing_skill" }],
                    },
                },
            });

        var registry = new GameDefinitionRegistry();
        registry.Rebuild(new[] { bundle }, out var report);

        Assert.That(report.ValidationErrors, Is.Empty);
        Assert.That(report.RemovedValidationErrors, Has.Count.EqualTo(1));
        Assert.That(registry.Contains(EContentCategory.Card, "bad_card"), Is.False);
    }

    [TestCase(-1)]
    [TestCase(3)]
    public void Validation_rejects_out_of_range_passive_required_stars(int badStars)
    {
        var bundle = ContentModTestHelper.Bundle(
            "base",
            ModDefinitionsBundle.Empty with
            {
                Buffs = new Dictionary<string, BuffDto> { ["kemo_talent"] = new() { Id = "kemo_talent" } },
                Characters = new Dictionary<string, CharacterDto>
                {
                    ["kemo"] = new()
                    {
                        Id = "kemo",
                        Passives = [new PassiveRefDto { BuffId = "kemo_talent", RequiredStars = badStars }],
                    },
                },
            });

        var registry = new GameDefinitionRegistry();
        registry.Rebuild([bundle], out var report);

        Assert.That(report.ValidationErrors, Is.Empty);
        Assert.That(report.RemovedValidationErrors, Has.Count.EqualTo(1));
        Assert.That(report.RemovedValidationErrors.Any(e => e.Message.Contains("requiredStars")), Is.True);
        Assert.That(registry.Contains(EContentCategory.Character, "kemo"), Is.False);
    }

    [Test]
    public void Validation_rejects_unknown_enemy_in_battle()
    {
        var bundle = ContentModTestHelper.Bundle(
            "base",
            ModDefinitionsBundle.Empty with
            {
                Battles = new Dictionary<string, BattleDto>
                {
                    ["bad_battle"] = new()
                    {
                        Id = "bad_battle",
                        Waves = [new BattleWaveDto { EnemySpawns = [new EnemySpawnDto { EnemyId = "missing_enemy" }] }],
                    },
                },
            });

        var registry = new GameDefinitionRegistry();
        registry.Rebuild([bundle], out var report);

        Assert.That(report.ValidationErrors, Is.Empty);
        Assert.That(report.RemovedValidationErrors, Has.Count.EqualTo(1));
        Assert.That(registry.Contains(EContentCategory.Battle, "bad_battle"), Is.False);
    }

    [Test]
    public void Validation_rejects_script_event_without_script_path()
    {
        var bundle = ContentModTestHelper.Bundle(
            "base",
            ModDefinitionsBundle.Empty with
            {
                Events = new Dictionary<string, EventDto>
                {
                    ["script_event"] = new() { Id = "script_event", EventKind = EEventKind.Script },
                },
            });

        var registry = new GameDefinitionRegistry();
        registry.Rebuild([bundle], out var report);

        Assert.That(report.ValidationErrors, Is.Empty);
        Assert.That(report.RemovedValidationErrors, Has.Count.EqualTo(1));
        Assert.That(registry.Contains(EContentCategory.Event, "script_event"), Is.False);
    }

    [Test]
    public void Validation_rejects_item_without_use_skill_refs()
    {
        var bundle = ContentModTestHelper.Bundle(
            "base",
            ModDefinitionsBundle.Empty with
            {
                Items = new Dictionary<string, ItemDto> { ["empty_potion"] = new() { Id = "empty_potion" } },
            });

        var registry = new GameDefinitionRegistry();
        registry.Rebuild([bundle], out var report);

        Assert.That(report.ValidationErrors, Is.Empty);
        Assert.That(report.RemovedValidationErrors, Has.Count.EqualTo(1));
        Assert.That(registry.Contains(EContentCategory.Item, "empty_potion"), Is.False);
    }

    [Test]
    public void Registry_rebuild_cascades_removal_from_invalid_effect_to_skill_card_and_character()
    {
        var bundle = ModDefinitionsBundle.Empty with
        {
            Effects = new Dictionary<string, EffectDto>
            {
                ["eff.bad"] = new() { Id = "eff.bad", Kind = EEffectKind.ModifyStat },
            },
            Skills = new Dictionary<string, SkillDto>
            {
                ["skill.uses_bad"] = new()
                {
                    Id = "skill.uses_bad",
                    EffectRefs = [new EffectRefDto { EffectId = "eff.bad" }],
                },
            },
            Cards = new Dictionary<string, CardDto>
            {
                ["card.uses_bad"] = new()
                {
                    Id = "card.uses_bad",
                    SkillRefs = [new SkillRefDto { SkillId = "skill.uses_bad" }],
                },
            },
            Characters = new Dictionary<string, CharacterDto>
            {
                ["char.uses_bad"] = new()
                {
                    Id = "char.uses_bad",
                    Cards = ["card.uses_bad"],
                },
            },
        };

        var registry = new GameDefinitionRegistry();
        registry.Rebuild([new ModContentBundle("test.mod", bundle)], out var report);

        Assert.That(registry.Contains(EContentCategory.Effect, "eff.bad"), Is.False);
        Assert.That(registry.Contains(EContentCategory.Skill, "skill.uses_bad"), Is.False);
        Assert.That(registry.Contains(EContentCategory.Card, "card.uses_bad"), Is.False);
        Assert.That(registry.Contains(EContentCategory.Character, "char.uses_bad"), Is.False);
        Assert.That(report.RemovedValidationErrors.Select(e => e.Category), Does.Contain(EContentCategory.Character));
        Assert.That(new ContentDefinitionValidator().Validate(registry.Store), Is.Empty);
    }

    [Test]
    public void Validator_rejects_dangling_active_skill_chain_and_invalid_cooldown()
    {
        var store = new GameDefinitionStore();
        store.SkillsMutable["skill.ok"] = new SkillDto { Id = "skill.ok" };
        store.CharactersMutable["char.bad_chain"] = new CharacterDto
        {
            Id = "char.bad_chain",
            ActiveSkillChain =
            [
                new ActiveSkillChainEntryDto { SkillId = "skill.missing", Cooldown = 2 },
                new ActiveSkillChainEntryDto { SkillId = "skill.ok", Cooldown = 0 },
            ],
        };

        var errors = new ContentDefinitionValidator().Validate(store);

        Assert.That(errors.Any(e => e.Category == EContentCategory.Character && e.Message.Contains("skill.missing")), Is.True);
        Assert.That(errors.Any(e => e.Category == EContentCategory.Character && e.Message.Contains("cooldown")), Is.True);
    }

    [Test]
    public void Validator_rejects_dangling_gameplay_effect_id_on_actions_effects_and_ref_overrides()
    {
        var store = new GameDefinitionStore();
        store.GameplayEffectsMutable["ge.existing"] = new GameplayEffectDefDto { Id = "ge.existing" };
        store.EffectsMutable["eff.domain_missing"] = new EffectDto
        {
            Id = "eff.domain_missing",
            Kind = EEffectKind.SetDomain,
            Params = new Dictionary<string, object> { ["gameplayEffectId"] = "ge.ghost" },
        };
        store.SkillActionsMutable["act.ge_missing"] = new SkillActionDto
        {
            Id = "act.ge_missing",
            Kind = ESkillActionKind.ApplyGameplayEffect,
            Params = new Dictionary<string, object> { ["gameplayEffectId"] = "ge.ghost" },
        };
        store.SkillActionsMutable["act.domain_ok"] = new SkillActionDto
        {
            Id = "act.domain_ok",
            Kind = ESkillActionKind.SetDomain,
            Params = new Dictionary<string, object> { ["gameplayEffectId"] = "ge.existing" },
        };
        store.SkillsMutable["skill.bad_override"] = new SkillDto
        {
            Id = "skill.bad_override",
            ActionRefs =
            [
                new SkillActionRefDto
                {
                    ActionId = "act.domain_ok",
                    Params = new Dictionary<string, object> { ["gameplayEffectId"] = "ge.ghost_override" },
                },
            ],
        };

        var errors = new ContentDefinitionValidator().Validate(store);

        Assert.That(errors.Any(e => e.Category == EContentCategory.Effect && e.DefinitionId == "eff.domain_missing"), Is.True);
        Assert.That(errors.Any(e => e.Category == EContentCategory.SkillAction && e.DefinitionId == "act.ge_missing"), Is.True);
        Assert.That(errors.Any(e => e.Category == EContentCategory.Skill && e.DefinitionId == "skill.bad_override"), Is.True);
    }

    [Test]
    public void Validator_rejects_non_finite_numeric_values_negative_card_cost_and_unsupported_ge_magnitude()
    {
        var store = new GameDefinitionStore();
        store.AttributesMutable[AttributeIds.Health] = new AttributeDefDto { Id = AttributeIds.Health };
        store.EnemiesMutable["enemy.nan"] = new EnemyDto
        {
            Id = "enemy.nan",
            MaxHp = 10,
            BaseAttributes = new Dictionary<string, float> { [AttributeIds.Attack] = float.PositiveInfinity },
        };
        store.BattlesMutable["battle.nan"] = new BattleDto
        {
            Id = "battle.nan",
            Waves =
            [
                new BattleWaveDto
                {
                    EnemySpawns = [new EnemySpawnDto { EnemyId = "enemy.nan", HpScale = double.NaN }],
                },
            ],
        };
        store.OrbTypesMutable["orb.nan"] = new OrbTypeDto
        {
            Id = "orb.nan",
            DealsDamage = true,
            DamageKind = EDamageKind.Physical,
            PerOrbAmount = float.NaN,
        };
        store.CardsMutable["card.neg_cost"] = new CardDto
        {
            Id = "card.neg_cost",
            Cost = -1,
            TargetCount = 0,
        };
        store.GameplayEffectsMutable["ge.bad_mag"] = new GameplayEffectDefDto
        {
            Id = "ge.bad_mag",
            LifestealScale = float.NaN,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.Health,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Custom },
                },
            ],
        };

        var errors = new ContentDefinitionValidator().Validate(store);

        Assert.That(errors.Any(e => e.Category == EContentCategory.Enemy && e.DefinitionId == "enemy.nan"), Is.True);
        Assert.That(errors.Any(e => e.Category == EContentCategory.Battle && e.DefinitionId == "battle.nan"), Is.True);
        Assert.That(errors.Any(e => e.Category == EContentCategory.OrbType && e.DefinitionId == "orb.nan"), Is.True);
        Assert.That(errors.Any(e => e.Category == EContentCategory.Card && e.Message.Contains("cost")), Is.True);
        Assert.That(errors.Any(e => e.Category == EContentCategory.Card && e.Message.Contains("targetCount")), Is.True);
        Assert.That(errors.Any(e => e.Category == EContentCategory.GameplayEffect && e.Message.Contains("lifestealScale")), Is.True);
        Assert.That(errors.Any(e => e.Category == EContentCategory.GameplayEffect && e.Message.Contains("Custom")), Is.True);
    }

    [Test]
    public void CombatContentValidator_rejects_player_slot_heal_on_items_and_action_refs()
    {
        var healGe = new GameplayEffectDefDto
        {
            Id = "ge.heal_instant",
            DurationPolicy = EDurationPolicy.Instant,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.Health,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 15f },
                },
            ],
        };
        var bundle = ModDefinitionsBundle.Empty with
        {
            Attributes = new Dictionary<string, AttributeDefDto> { [AttributeIds.Health] = new() { Id = AttributeIds.Health } },
            GameplayEffects = new Dictionary<string, GameplayEffectDefDto> { [healGe.Id] = healGe },
            SkillActions = new Dictionary<string, SkillActionDto>
            {
                ["act.heal"] = new()
                {
                    Id = "act.heal",
                    Kind = ESkillActionKind.ApplyGameplayEffect,
                    Params = new Dictionary<string, object> { ["gameplayEffectId"] = healGe.Id },
                },
            },
            Skills = new Dictionary<string, SkillDto>
            {
                ["skill.heal"] = new()
                {
                    Id = "skill.heal",
                    ActionRefs = [new SkillActionRefDto { ActionId = "act.heal" }],
                },
            },
            Items = new Dictionary<string, ItemDto>
            {
                ["item.bad_heal"] = new()
                {
                    Id = "item.bad_heal",
                    Kind = EItemKind.Consumable,
                    TargetSpec = new TargetSpecDto { Side = ETargetSide.Self, Scope = ETargetScope.Self },
                    UseSkillRefs = [new SkillRefDto { SkillId = "skill.heal" }],
                },
            },
        };
        var registry = new GameDefinitionRegistry();
        registry.Rebuild([new ModContentBundle("test.mod", bundle)], out _);

        Assert.That(CombatContentValidator.TryValidateHealTargeting(registry, out var error), Is.False);
        Assert.That(error, Does.Contain("item.bad_heal"));
    }

    [Test]
    public void CombatContentValidator_TryValidateMarbleActiveSkills_rejects_unmarked_discard_skill()
    {
        var badDiscardBundle = ModDefinitionsBundle.Empty with
        {
            SkillActions = new Dictionary<string, SkillActionDto>
            {
                ["act.discard"] = new()
                {
                    Id = "act.discard",
                    Kind = ESkillActionKind.Discard,
                    Params = new Dictionary<string, object> { ["count"] = 1 },
                },
            },
            Skills = new Dictionary<string, SkillDto>
            {
                ["skill.unmarked_discard"] = new()
                {
                    Id = "skill.unmarked_discard",
                    ActionRefs = [new SkillActionRefDto { ActionId = "act.discard" }],
                },
            },
            Characters = new Dictionary<string, CharacterDto>
            {
                ["char.test"] = new()
                {
                    Id = "char.test",
                    ActiveSkillChain = [new ActiveSkillChainEntryDto { SkillId = "skill.unmarked_discard", Cooldown = 1 }],
                },
            },
        };
        var badRegistry = new GameDefinitionRegistry();
        badRegistry.Rebuild([new ModContentBundle("test.mod", badDiscardBundle)], out _);

        Assert.That(CombatContentValidator.TryValidateMarbleActiveSkills(badRegistry, out var discardError), Is.False);
        Assert.That(discardError, Does.Contain("skill.unmarked_discard"));
    }

    [Test]
    public void CharacterDto_disabled_round_trips_and_EnabledCharacters_filters()
    {
        var defaultDto = JsonSerializer.Deserialize<CharacterDto>("""{ "id": "en" }""", ContentDefinitionJson.Options);
        var disabledDto = JsonSerializer.Deserialize<CharacterDto>("""{ "id": "dis", "disabled": true }""", ContentDefinitionJson.Options);

        Assert.That(defaultDto, Is.Not.Null);
        Assert.That(defaultDto!.Disabled, Is.False);
        Assert.That(disabledDto, Is.Not.Null);
        Assert.That(disabledDto!.Disabled, Is.True);

        using var root = new TempTestDirectory("kemo_mod_tests");
        var modDir = ContentModTestHelper.CreateModFolder(root, "base", "base.game");
        ContentModTestHelper.AddCharacter(modDir, "en", """{ "displayNameId": "char.en.name" }""");
        ContentModTestHelper.AddCharacter(modDir, "dis", """{ "displayNameId": "char.dis.name", "disabled": true }""");

        var bundle = ContentModTestHelper.CreateBundleFromFolder(root, "base.game");
        var registry = new GameDefinitionRegistry();
        registry.Rebuild([bundle], out var report);

        Assert.That(report.ValidationErrors, Is.Empty);
        Assert.That(registry.Store.Characters["en"].Disabled, Is.False);
        Assert.That(registry.Store.Characters["dis"].Disabled, Is.True);
        Assert.That(registry.Store.EnabledCharacters.Select(c => c.Id), Is.EqualTo(new[] { "en" }));
    }

    [Test]
    public void Validator_handles_null_and_missing_required_params_without_throwing()
    {
        var store = new GameDefinitionStore();
        store.SkillActionsMutable["act.apply"] = new()
        {
            Id = "act.apply",
            Kind = ESkillActionKind.ApplyBuff,
            Params = new Dictionary<string, object> { ["buffId"] = null! },
        };
        store.SkillActionsMutable["act.shield"] = new()
        {
            Id = "act.shield",
            Kind = ESkillActionKind.GainShield,
            Params = new Dictionary<string, object> { ["amount"] = null! },
        };
        store.EffectsMutable["eff.draw"] = new()
        {
            Id = "eff.draw",
            Kind = EEffectKind.ModifyDrawCount,
            Params = new Dictionary<string, object>(),
        };

        List<ContentDefinitionValidationError> errors = null!;
        Assert.DoesNotThrow(() => { errors = new ContentDefinitionValidator().Validate(store); });

        Assert.That(errors.Any(e => e.DefinitionId == "act.apply" && e.Message.Contains("requires params.buffId")), Is.True);
        Assert.That(errors.Any(e => e.DefinitionId == "act.shield" && e.Message.Contains("params.amount")), Is.True);
        Assert.That(errors.Any(e => e.DefinitionId == "eff.draw" && e.Message.Contains("params.amount")), Is.True);
    }

    [Test]
    public void Validator_rejects_dangling_gameplay_effect_even_when_no_gameplay_effects_are_defined()
    {
        var store = new GameDefinitionStore();
        store.SkillActionsMutable["act.domain"] = new()
        {
            Id = "act.domain",
            Kind = ESkillActionKind.SetDomain,
            Params = new Dictionary<string, object> { ["gameplayEffectId"] = "ghost" },
        };

        var errors = new ContentDefinitionValidator().Validate(store);

        Assert.That(errors.Any(e => e.DefinitionId == "act.domain" && e.Message.Contains("Unknown gameplayEffectId 'ghost'")), Is.True);
    }

    [Test]
    public void Validator_rejects_invalid_buff_structure_and_scaled_magnitude_fields()
    {
        var store = new GameDefinitionStore();
        store.AttributesMutable[AttributeIds.Attack] = new AttributeDefDto { Id = AttributeIds.Attack };
        store.BuffsMutable["buff.bad"] = new()
        {
            Id = "buff.bad",
            DurationType = EBuffDurationType.Turns,
            Duration = 0,
            MaxStacks = 0,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = "MissingAttribute",
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto
                    {
                        Kind = EMagnitudeKind.BuffStacksScaled,
                        BuffId = "missing.buff",
                    },
                },
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.Attack,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto
                    {
                        Kind = EMagnitudeKind.TeamMaxHealthStepScaled,
                        Step = 0f,
                    },
                },
            ],
        };

        var errors = new ContentDefinitionValidator().Validate(store);

        Assert.That(errors.Any(e => e.DefinitionId == "buff.bad" && e.Message.Contains("maxStacks")), Is.True);
        Assert.That(errors.Any(e => e.DefinitionId == "buff.bad" && e.Message.Contains("duration")), Is.True);
        Assert.That(errors.Any(e => e.DefinitionId == "buff.bad" && e.Message.Contains("MissingAttribute")), Is.True);
        Assert.That(errors.Any(e => e.DefinitionId == "buff.bad" && e.Message.Contains("missing.buff")), Is.True);
        Assert.That(errors.Any(e => e.DefinitionId == "buff.bad" && e.Message.Contains("step")), Is.True);
    }

    [Test]
    public void Validator_rejects_card_stats_element_event_pages_and_gameplay_tag_parent_cycle()
    {
        var store = new GameDefinitionStore();
        store.AttributesMutable[AttributeIds.Health] = new AttributeDefDto { Id = AttributeIds.Health };
        store.CardsMutable["card.bad"] = new()
        {
            Id = "card.bad",
            Element = 16,
            Stats = new CardStatBlockDto
            {
                Attributes = new Dictionary<string, float>(StringComparer.Ordinal)
                {
                    ["MissingAttribute"] = 1f,
                    [AttributeIds.Health] = float.NaN,
                },
            },
        };
        store.EventsMutable["event.bad"] = new()
        {
            Id = "event.bad",
            EventKind = EEventKind.Data,
            Pages = [new EventPageDto { TextId = "page.0" }],
            Options =
            [
                new EventOptionDto
                {
                    OptionId = "option",
                    LabelId = "option.label",
                    NextPageIndex = 1,
                    Conditions = [new ConditionRefDto { Kind = "" }],
                },
            ],
        };
        store.GameplayTagsMutable["tag.a"] = new() { Id = "tag.a", Parent = "tag.b" };
        store.GameplayTagsMutable["tag.b"] = new() { Id = "tag.b", Parent = "tag.a" };

        var errors = new ContentDefinitionValidator().Validate(store);

        Assert.That(errors.Any(e => e.DefinitionId == "card.bad" && e.Message.Contains("element")), Is.True);
        Assert.That(errors.Any(e => e.DefinitionId == "card.bad" && e.Message.Contains("MissingAttribute")), Is.True);
        Assert.That(errors.Any(e => e.DefinitionId == "card.bad" && e.Message.Contains("must be finite")), Is.True);
        Assert.That(errors.Any(e => e.DefinitionId == "event.bad" && e.Message.Contains("nextPageIndex")), Is.True);
        Assert.That(errors.Any(e => e.DefinitionId == "event.bad" && e.Message.Contains("non-empty kind")), Is.True);
        Assert.That(errors.Any(e => e.DefinitionId == "tag.a" && e.Message.Contains("cycle")), Is.True);
        Assert.That(errors.Any(e => e.DefinitionId == "tag.b" && e.Message.Contains("cycle")), Is.True);
    }

    [Test]
    public void Validator_rejects_reference_param_overrides_that_bypass_kind_checks()
    {
        var store = new GameDefinitionStore();
        store.BuffsMutable["buff.ok"] = new() { Id = "buff.ok" };
        store.EffectsMutable["eff.apply"] = new()
        {
            Id = "eff.apply",
            Kind = EEffectKind.ApplyBuff,
            Params = new Dictionary<string, object> { ["buffId"] = "buff.ok" },
        };
        store.EffectsMutable["eff.chain"] = new()
        {
            Id = "eff.chain",
            Kind = EEffectKind.ChainEffects,
            EffectRefs =
            [
                new EffectRefDto
                {
                    EffectId = "eff.apply",
                    Params = new Dictionary<string, object> { ["buffId"] = "buff.missing" },
                },
            ],
        };
        store.SkillActionsMutable["act.clear"] = new()
        {
            Id = "act.clear",
            Kind = ESkillActionKind.RemoveBuff,
            Params = new Dictionary<string, object> { ["buffId"] = "buff.ok" },
        };
        store.SkillsMutable["skill.bad"] = new()
        {
            Id = "skill.bad",
            ActionRefs =
            [
                new SkillActionRefDto
                {
                    ActionId = "act.clear",
                    Params = new Dictionary<string, object> { ["buffId"] = null! },
                },
            ],
        };

        var errors = new ContentDefinitionValidator().Validate(store);

        Assert.That(errors.Any(e => e.DefinitionId == "eff.chain" && e.Message.Contains("buff.missing")), Is.True);
        Assert.That(errors.Any(e => e.DefinitionId == "skill.bad" && e.Message.Contains("withTags")), Is.True);
    }

    [Test]
    public void GameDefinitionStore_TryGet_and_Contains_handle_null_ids()
    {
        var store = new GameDefinitionStore();
        Assert.That(store.TryGetCard(null!, out _), Is.False);
        Assert.That(store.TryGetBuff(null!, out _), Is.False);
        Assert.That(store.TryGetGameplayEffect(null!, out _), Is.False);
        Assert.That(store.Contains(EContentCategory.Card, null!), Is.False);
    }

    [Test]
    public void Registry_removes_buff_with_cyclic_parent_tag_and_reports_validation_errors()
    {
        var bundle = ContentModTestHelper.Bundle(
            "base",
            ModDefinitionsBundle.Empty with
            {
                GameplayTags = new Dictionary<string, GameplayTagDefDto>
                {
                    ["tag.a"] = new() { Id = "tag.a", Parent = "tag.b" },
                    ["tag.b"] = new() { Id = "tag.b", Parent = "tag.a" },
                },
            });

        var registry = new GameDefinitionRegistry();
        registry.Rebuild([bundle], out var report);

        Assert.That(registry.Contains(EContentCategory.GameplayTag, "tag.a"), Is.False);
        Assert.That(registry.Contains(EContentCategory.GameplayTag, "tag.b"), Is.False);
        Assert.That(report.RemovedValidationErrors.Any(e =>
            e.Category == EContentCategory.GameplayTag && e.Message.Contains("cycle")), Is.True);
    }
}
