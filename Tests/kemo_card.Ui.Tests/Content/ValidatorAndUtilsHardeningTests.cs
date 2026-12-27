using System.Text.Json;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Presentation;
using KemoCard.Frame.Display;
using KemoCard.Frame.Locale;
using KemoCard.Frame.Logging;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Content;

[TestFixture]
[NonParallelizable]
public sealed class ValidatorAndUtilsHardeningTests
{
    [Test]
    public void Validator_rejects_SetDomain_turns_zero_in_effect_and_action_ref_override()
    {
        var store = new GameDefinitionStore();
        store.GameplayEffectsMutable["ge_dom"] = new GameplayEffectDefDto
        {
            Id = "ge_dom",
            DurationPolicy = EDurationPolicy.Infinite,
        };
        store.EffectsMutable["fx_dom"] = new EffectDto
        {
            Id = "fx_dom",
            Kind = EEffectKind.SetDomain,
            Params = new Dictionary<string, object> { ["gameplayEffectId"] = "ge_dom", ["turns"] = 0 },
        };
        store.SkillActionsMutable["act_dom"] = new SkillActionDto
        {
            Id = "act_dom",
            Kind = ESkillActionKind.SetDomain,
            Params = new Dictionary<string, object> { ["gameplayEffectId"] = "ge_dom" },
        };
        store.SkillActionsMutable["act_chain"] = new SkillActionDto
        {
            Id = "act_chain",
            Kind = ESkillActionKind.ChainActions,
            ActionRefs =
            [
                new SkillActionRefDto
                {
                    ActionId = "act_dom",
                    Params = new Dictionary<string, object> { ["turns"] = 0 },
                },
            ],
        };

        var errors = new ContentDefinitionValidator().Validate(store);

        Assert.That(errors.Any(e => e.DefinitionId == "fx_dom" && e.Message.Contains("turns")), Is.True);
        Assert.That(errors.Any(e => e.DefinitionId == "act_chain" && e.Message.Contains("turns")), Is.True);
    }

    [Test]
    public void Validator_rejects_non_numeric_GainShield_dynamic_source_key()
    {
        var store = new GameDefinitionStore();
        store.EffectsMutable["fx_bad_shield"] = new EffectDto
        {
            Id = "fx_bad_shield",
            Kind = EEffectKind.GainShield,
            Params = new Dictionary<string, object> { ["perMarbleCount"] = "not-a-number" },
        };

        var errors = new ContentDefinitionValidator().Validate(store);
        Assert.That(errors.Any(e => e.DefinitionId == "fx_bad_shield" && e.Message.Contains("finite number")), Is.True);
    }

    [Test]
    public void SyncCycleValidator_detects_parameterized_orb_self_cycle_without_blowup()
    {
        var store = new GameDefinitionStore();
        store.EffectsMutable["fx_gain_orb"] = new EffectDto
        {
            Id = "fx_gain_orb",
            Kind = EEffectKind.GainOrb,
        };
        store.OrbTypesMutable["orb_loop"] = new OrbTypeDto
        {
            Id = "orb_loop",
            DealsDamage = false,
            TriggerEffects =
            [
                new EffectRefDto
                {
                    EffectId = "fx_gain_orb",
                    Params = new Dictionary<string, object> { ["orbTypeId"] = "orb_loop" },
                },
                new EffectRefDto
                {
                    EffectId = "fx_gain_orb",
                    Params = new Dictionary<string, object> { ["orbTypeId"] = "orb_loop" },
                },
            ],
        };

        var errors = new ContentDefinitionValidator().Validate(store);
        Assert.That(errors.Any(e => e.Category == EContentCategory.OrbType && e.DefinitionId == "orb_loop"
            && e.Message.Contains("cycle", StringComparison.Ordinal)), Is.True);
    }

    [Test]
    public void SyncCycleValidator_detects_unguarded_broadcast_cycle_and_allows_oncePerTurn()
    {
        var unguarded = new GameDefinitionStore();
        unguarded.EffectsMutable["fx_shield"] = new EffectDto
        {
            Id = "fx_shield",
            Kind = EEffectKind.GainShield,
            Params = new Dictionary<string, object> { ["amount"] = 1 },
        };
        unguarded.BuffsMutable["buff_shield_loop"] = new BuffDto
        {
            Id = "buff_shield_loop",
            DurationType = EBuffDurationType.Permanent,
            Hooks = new BuffEffectHooksDto { OnAnyAllyShieldGained = [new EffectRefDto { EffectId = "fx_shield" }] },
        };
        Assert.That(new ContentDefinitionValidator().Validate(unguarded).Any(e => e.Message.Contains("cycle")), Is.True);

        var guarded = new GameDefinitionStore();
        guarded.EffectsMutable["fx_shield"] = unguarded.EffectsMutable["fx_shield"];
        guarded.BuffsMutable["buff_shield_ok"] = new BuffDto
        {
            Id = "buff_shield_ok",
            DurationType = EBuffDurationType.Permanent,
            Hooks = new BuffEffectHooksDto
            {
                OnAnyAllyShieldGained =
                [
                    new EffectRefDto
                    {
                        EffectId = "fx_shield",
                        Params = new Dictionary<string, object> { ["oncePerTurn"] = true },
                    },
                ],
            },
        };
        Assert.That(new ContentDefinitionValidator().Validate(guarded).Any(e => e.Message.Contains("cycle")), Is.False);
    }

    [Test]
    public void SyncCycleValidator_allows_oncePerWave_and_oncePerCombat_guards()
    {
        foreach (var guardKey in new[] { "oncePerWave", "oncePerCombat" })
        {
            var store = new GameDefinitionStore();
            store.EffectsMutable["fx_shield"] = new EffectDto
            {
                Id = "fx_shield",
                Kind = EEffectKind.GainShield,
                Params = new Dictionary<string, object> { ["amount"] = 1 },
            };
            store.BuffsMutable["buff_guarded"] = new BuffDto
            {
                Id = "buff_guarded",
                DurationType = EBuffDurationType.Permanent,
                Hooks = new BuffEffectHooksDto
                {
                    OnAnyAllyShieldGained =
                    [
                        new EffectRefDto
                        {
                            EffectId = "fx_shield",
                            Params = new Dictionary<string, object> { [guardKey] = true },
                        },
                    ],
                },
            };

            Assert.That(
                new ContentDefinitionValidator().Validate(store).Any(e => e.Message.Contains("cycle", StringComparison.Ordinal)),
                Is.False,
                $"Expected {guardKey} to break synchronous cycle.");
        }
    }

    [Test]
    public void SyncCycleValidator_matches_hierarchical_RemoveEffectsWithTags_and_DispelDebuffs_GE()
    {
        // 1. Hierarchical prefix match in RemoveEffectsWithTags: "debuff" removes "debuff.poison" GE.
        var prefixStore = new GameDefinitionStore();
        prefixStore.SkillActionsMutable["act_apply_poison"] = new SkillActionDto
        {
            Id = "act_apply_poison",
            Kind = ESkillActionKind.ApplyGameplayEffect,
            Params = new Dictionary<string, object> { ["gameplayEffectId"] = "ge_poison" },
        };
        prefixStore.GameplayEffectsMutable["ge_poison"] = new GameplayEffectDefDto
        {
            Id = "ge_poison",
            DurationPolicy = EDurationPolicy.Infinite,
            GrantedTags = ["debuff.poison"],
            RemoveEffectsWithTags = ["debuff"],
            Hooks = new GameplayEffectHooksDto
            {
                OnRemove = [new SkillActionRefDto { ActionId = "act_apply_poison" }],
            },
        };
        Assert.That(
            new ContentDefinitionValidator().Validate(prefixStore).Any(e => e.Message.Contains("cycle", StringComparison.Ordinal)),
            Is.True);

        // 2. DispelDebuffs removes debuff GE (without undispellable) and triggers its OnRemove hook.
        var dispelStore = new GameDefinitionStore();
        dispelStore.SkillActionsMutable["act_dispel"] = new SkillActionDto
        {
            Id = "act_dispel",
            Kind = ESkillActionKind.DispelDebuffs,
        };
        dispelStore.SkillActionsMutable["act_apply_ge_debuff"] = new SkillActionDto
        {
            Id = "act_apply_ge_debuff",
            Kind = ESkillActionKind.ApplyGameplayEffect,
            Params = new Dictionary<string, object> { ["gameplayEffectId"] = "ge_debuff" },
        };
        dispelStore.GameplayEffectsMutable["ge_debuff"] = new GameplayEffectDefDto
        {
            Id = "ge_debuff",
            DurationPolicy = EDurationPolicy.Infinite,
            GrantedTags = ["debuff.burn"],
            Hooks = new GameplayEffectHooksDto
            {
                OnApply = [new SkillActionRefDto { ActionId = "act_dispel" }],
                OnRemove = [new SkillActionRefDto { ActionId = "act_apply_ge_debuff" }],
            },
        };
        Assert.That(
            new ContentDefinitionValidator().Validate(dispelStore).Any(e => e.Message.Contains("cycle", StringComparison.Ordinal)),
            Is.True);

        // 3. Undispellable debuff GE is NOT removed by DispelDebuffs.
        dispelStore.GameplayEffectsMutable["ge_debuff"] = new GameplayEffectDefDto
        {
            Id = "ge_debuff",
            DurationPolicy = EDurationPolicy.Infinite,
            GrantedTags = ["debuff.burn", BuiltinBuffTags.Undispellable],
            Hooks = new GameplayEffectHooksDto
            {
                OnApply = [new SkillActionRefDto { ActionId = "act_dispel" }],
                OnRemove = [new SkillActionRefDto { ActionId = "act_apply_ge_debuff" }],
            },
        };
        Assert.That(
            new ContentDefinitionValidator().Validate(dispelStore).Any(e => e.Message.Contains("cycle", StringComparison.Ordinal)),
            Is.False);

        // 4. RemoveBuff withTags accepts JsonElement strings inside IEnumerable<object>.
        var jsonTagStore = new GameDefinitionStore();
        using var tagDoc = JsonDocument.Parse("\"tag.loop\"");
        var boxedJsonTag = tagDoc.RootElement.Clone();
        jsonTagStore.EffectsMutable["fx_rm_tag"] = new EffectDto
        {
            Id = "fx_rm_tag",
            Kind = EEffectKind.RemoveBuff,
            Params = new Dictionary<string, object> { ["withTags"] = new object[] { boxedJsonTag } },
        };
        jsonTagStore.EffectsMutable["fx_add_tag"] = new EffectDto
        {
            Id = "fx_add_tag",
            Kind = EEffectKind.ApplyBuff,
            Params = new Dictionary<string, object> { ["buffId"] = "buff_tag" },
        };
        jsonTagStore.BuffsMutable["buff_tag"] = new BuffDto
        {
            Id = "buff_tag",
            DurationType = EBuffDurationType.Permanent,
            Tags = ["tag.loop"],
            Hooks = new BuffEffectHooksDto
            {
                OnApply = [new EffectRefDto { EffectId = "fx_rm_tag" }],
                OnRemove = [new EffectRefDto { EffectId = "fx_add_tag" }],
            },
        };
        Assert.That(
            new ContentDefinitionValidator().Validate(jsonTagStore).Any(e => e.Message.Contains("cycle", StringComparison.Ordinal)),
            Is.True);
    }

    [Test]
    public void DamageTypeParser_rejects_empty_element_segments()
    {
        Assert.That(DamageTypeParser.TryParse("Physical", ",", out _, out _), Is.False);
        Assert.That(DamageTypeParser.TryParse("Physical", "|||", out _, out _), Is.False);
        Assert.That(DamageTypeParser.TryParse("Physical", "Red,,Blue", out _, out _), Is.False);
        Assert.That(DamageTypeParser.TryParse("Physical", "Red|Blue", out var spec, out _), Is.True);
        Assert.That(spec.Element, Is.EqualTo(EElement.Red | EElement.Blue));
    }

    [Test]
    public void StringsUtil_clamps_BitDecrement_step_and_validates_decimals_first()
    {
        Assert.That(StringsUtil.FormatNumber(Math.BitDecrement(1000.0), "en", 2), Is.EqualTo("999.99"));
        Assert.That(StringsUtil.FormatNumber(Math.BitDecrement(10000.0), "zh_CN", 2), Is.EqualTo("9999.99"));
        Assert.Throws<ArgumentOutOfRangeException>(() => StringsUtil.FormatNumber(0, "en", -1));
    }

    [Test]
    public void DisplaySettingsParser_trims_and_ignores_case()
    {
        GamePresentationDefaults.ConfigureDisplay();
        var parsed = DisplaySettingsParser.Parse(new Dictionary<string, string>
        {
            [DisplaySettingKeys.WindowMode] = "  WINDOWED ",
            [DisplaySettingKeys.Resolution] = " 1920X1080 ",
            [DisplaySettingKeys.VSync] = " false ",
            [DisplaySettingKeys.MaxFps] = " 60 ",
        });

        Assert.That(parsed.WindowMode, Is.EqualTo(WindowModeIds.Windowed));
        Assert.That(parsed.ResolutionId, Is.EqualTo("1920x1080"));
        Assert.That(parsed.VSync, Is.False);
        Assert.That(parsed.MaxFps, Is.EqualTo(60));
    }

    [Test]
    public void AppLog_Configure_rejects_StaticAppLogBridge_to_prevent_stack_overflow()
    {
        Assert.Throws<ArgumentException>(() => AppLog.Configure(new StaticAppLogBridge()));
    }

    [Test]
    public void Validator_reports_single_error_for_invalid_SummonEnemy_action()
    {
        var store = new GameDefinitionStore();
        store.SkillActionsMutable["act_summon_bad"] = new SkillActionDto
        {
            Id = "act_summon_bad",
            Kind = ESkillActionKind.SummonEnemy,
            Params = new Dictionary<string, object> { ["enemyId"] = "missing_enemy" },
        };

        var errors = new ContentDefinitionValidator().Validate(store)
            .Where(e => e.Category == EContentCategory.SkillAction && e.DefinitionId == "act_summon_bad")
            .ToList();
        Assert.That(errors, Has.Count.EqualTo(1));
    }

    [Test]
    public void IContentLookup_Contains_rejects_numeric_and_combined_enum_strings()
    {
        var registry = new GameDefinitionRegistry();
        registry.Rebuild(
            [new ModContentBundle("test.mod", ModDefinitionsBundle.Empty with
            {
                Cards = new Dictionary<string, CardDto> { ["c1"] = new CardDto { Id = "c1" } },
            })],
            out _);

        KemoCard.Frame.Scripting.IContentLookup lookup = registry;
        Assert.That(lookup.Contains("Card", "c1"), Is.True);
        Assert.That(lookup.Contains("card", "c1"), Is.True);
        Assert.That(lookup.Contains("0", "c1"), Is.False);
        Assert.That(lookup.Contains("1", "c1"), Is.False);
        Assert.That(lookup.Contains("Character,Enemy", "c1"), Is.False);
    }
}
