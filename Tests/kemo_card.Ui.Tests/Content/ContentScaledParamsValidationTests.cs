using System.Globalization;
using System.Text.Json;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Combat;
using KemoCard.Ui.Tests.Combat;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

/// <summary>
/// 2026-09-21 新增的"参数化机制"取值必须走内容准入校验：
/// <c>attackScaleFromOrbs</c> / <c>tiers</c> / <c>perCard</c> / <c>offset</c> /
/// <c>elementMask</c> / <c>oncePerTurn</c> 在运行期对非法取值一律静默退化
/// （漏写 <c>maxBonus</c> ⇒ 动态攻击系数恒为 1、<c>tiers</c> 写错 ⇒ 一个球都不发、
/// <c>oncePerTurn</c> 非布尔 ⇒ "每回合仅 1 次"失效），因此与 <c>damageType</c> 同口径：
/// 写错必须在加载阶段被拒，而不是在战斗中悄悄少打球 / 多触发被动。
/// </summary>
[TestFixture]
public sealed class ContentScaledParamsValidationTests
{
    private const string EffectId = "effect.scaled";
    private const string ActionId = "action.scaled";

    #region 合法内容不得误报

    [Test]
    public void Shipped_shapes_pass_validation()
    {
        // 出货内容里的两种真实写法：三重奏的动态攻击系数、康塔塔的分档发球。
        var store = StoreWith(
            effects:
            [
                Effect(EffectId, EEffectKind.GainOrbByDeckCount, Params(
                    ("orbTypeId", "green"),
                    ("elementMask", 4),
                    ("tiers", Json("[[0, 2], [4, 3], [7, 4]]")))),
            ],
            skillActions:
            [
                Action(ActionId, ESkillActionKind.ApplyGameplayEffect, Params(
                    ("gameplayEffectId", "ge.any"),
                    ("attackScaleFromOrbs", Json("""{ "elementMask": 4, "perOrb": 1, "maxBonus": 3 }""")))),
            ]);

        var errors = Validate(store);

        Assert.That(errors, Is.Empty, string.Join("; ", errors.Select(error => error.Message)));
    }

    [Test]
    public void Per_card_offset_and_once_per_turn_accept_valid_values()
    {
        var store = StoreWith(effects:
        [
            Effect(EffectId, EEffectKind.GainOrbPerPlayedCard, Params(
                ("orbTypeId", "green"),
                ("perCard", 1),
                ("offset", -1))),
            Effect("effect.once", EEffectKind.GainOrb, Params(
                ("orbTypeId", "green"),
                ("oncePerTurn", true))),
        ]);

        var errors = Validate(store);

        Assert.That(errors, Is.Empty, string.Join("; ", errors.Select(error => error.Message)));
    }

    #endregion

    #region 非法取值必须报错

    [TestCase("""{ "elementMask": 4, "perOrb": 1 }""", TestName = "Attack_scale_without_max_bonus_is_rejected")]
    [TestCase("""{ "elementMask": 4, "maxBonus": 0 }""", TestName = "Attack_scale_with_zero_max_bonus_is_rejected")]
    public void Attack_scale_without_a_positive_max_bonus_is_rejected(string raw)
    {
        var errors = Validate(StoreWith(skillActions:
        [
            Action(ActionId, ESkillActionKind.ApplyGameplayEffect, Params(
                ("gameplayEffectId", "ge.any"),
                ("attackScaleFromOrbs", Json(raw)))),
        ]));

        Assert.That(
            errors.Any(error => error.Message.Contains("attackScaleFromOrbs.maxBonus")),
            Is.True,
            $"缺 maxBonus 会让参数静默变成永远 +0%：{raw}");
    }

    [Test]
    public void Attack_scale_with_a_non_numeric_per_orb_is_rejected()
    {
        var errors = Validate(StoreWith(skillActions:
        [
            Action(ActionId, ESkillActionKind.ApplyGameplayEffect, Params(
                ("gameplayEffectId", "ge.any"),
                ("attackScaleFromOrbs", Json("""{ "perOrb": "fast", "maxBonus": 3 }""")))),
        ]));

        Assert.That(errors.Any(error => error.Message.Contains("perOrb")), Is.True);
    }

    [Test]
    public void Attack_scale_that_is_not_an_object_is_rejected()
    {
        var errors = Validate(StoreWith(skillActions:
        [
            Action(ActionId, ESkillActionKind.ApplyGameplayEffect, Params(
                ("gameplayEffectId", "ge.any"),
                ("attackScaleFromOrbs", 3))),
        ]));

        Assert.That(errors.Any(error => error.Message.Contains("must be an object")), Is.True);
    }

    [TestCase("[]", TestName = "Tiers_empty_array_is_rejected")]
    [TestCase("[[0, 2], [4]]", TestName = "Tiers_pair_with_one_element_is_rejected")]
    [TestCase("""[[0, 2], [4, "three"]]""", TestName = "Tiers_non_integer_count_is_rejected")]
    [TestCase("[0, 2]", TestName = "Tiers_flat_array_is_rejected")]
    [TestCase("[[-1, 2]]", TestName = "Tiers_negative_threshold_is_rejected")]
    public void Malformed_tiers_are_rejected(string raw)
    {
        var errors = Validate(StoreWith(effects:
        [
            Effect(EffectId, EEffectKind.GainOrbByDeckCount, Params(
                ("orbTypeId", "green"),
                ("tiers", Json(raw)))),
        ]));

        Assert.That(
            errors.Any(error => error.Message.Contains("tiers")),
            Is.True,
            $"写错的 tiers 会静默发 0 个球：{raw}");
    }

    [Test]
    public void Non_integer_per_card_or_offset_is_rejected()
    {
        var errors = Validate(StoreWith(effects:
        [
            Effect(EffectId, EEffectKind.GainOrbPerPlayedCard, Params(
                ("orbTypeId", "green"),
                ("perCard", "many"),
                ("offset", "lots"))),
        ]));

        Assert.That(errors.Any(error => error.Message.Contains("params.perCard")), Is.True);
        Assert.That(errors.Any(error => error.Message.Contains("params.offset")), Is.True);
    }

    [Test]
    public void Negative_element_mask_is_rejected()
    {
        var errors = Validate(StoreWith(effects:
        [
            Effect(EffectId, EEffectKind.GainOrbByDeckCount, Params(
                ("orbTypeId", "green"),
                ("elementMask", -1),
                ("tiers", Json("[[0, 2]]")))),
        ]));

        Assert.That(errors.Any(error => error.Message.Contains("params.elementMask")), Is.True);
    }

    [Test]
    public void Non_boolean_once_per_turn_is_rejected()
    {
        var errors = Validate(StoreWith(effects:
        [
            Effect(EffectId, EEffectKind.GainOrb, Params(
                ("orbTypeId", "green"),
                ("oncePerTurn", "yes"))),
        ]));

        Assert.That(
            errors.Any(error => error.Message.Contains("params.oncePerTurn")),
            Is.True,
            "非布尔的 oncePerTurn 会让「每回合仅 1 次」失效，被动每张牌都触发");
    }

    #endregion

    #region 装配

    private static List<ContentDefinitionValidationError> Validate(GameDefinitionStore store) =>
        new ContentDefinitionValidator().Validate(store);

    private static EffectDto Effect(
        string id,
        EEffectKind kind,
        Dictionary<string, object> parameters) => new()
        {
            Id = id,
            Kind = kind,
            Params = parameters,
        };

    private static SkillActionDto Action(
        string id,
        ESkillActionKind kind,
        Dictionary<string, object> parameters) => new()
        {
            Id = id,
            Kind = kind,
            Params = parameters,
        };

    /// <summary>内容 JSON 反序列化后参数值是 <see cref="JsonElement"/>，校验器必须吃得下这种形态。</summary>
    private static JsonElement Json(string raw) => JsonDocument.Parse(raw).RootElement.Clone();

    private static Dictionary<string, object> Params(params (string Key, object Value)[] entries) =>
        entries.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);

    /// <summary>直接构造 store，绕开 Rebuild 的「先校验后剔除」，以便断言校验器本身的行为。</summary>
    private static GameDefinitionStore StoreWith(
        IReadOnlyList<EffectDto>? effects = null,
        IReadOnlyList<SkillActionDto>? skillActions = null)
    {
        var store = new GameDefinitionStore();
        // orbTypeId 的存在性也在准入校验里，发球类效果需要一个真实球类型做参照。
        store.OrbTypesMutable["green"] = new OrbTypeDto { Id = "green", Element = EElement.Green };
        store.GameplayEffectsMutable["ge.any"] = new GameplayEffectDefDto { Id = "ge.any" };
        if (effects is not null)
        {
            foreach (var effect in effects)
            {
                store.EffectsMutable[effect.Id] = effect;
            }
        }

        if (skillActions is not null)
        {
            foreach (var action in skillActions)
            {
                store.SkillActionsMutable[action.Id] = action;
            }
        }

        return store;
    }

    #endregion

    [Test]
    public void Runtime_numeric_parameters_are_invariant_finite_and_range_checked()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            using var sim = BuildAuditParamSim(CombatTestHelper.CreateFullRegistry(effects: new Dictionary<string, EffectDto>
            {
                ["hit"] = new() { Id = "hit", Kind = EEffectKind.Damage, Params = new() { ["amount"] = "1.5" } },
            }));
            sim.EffectExecutor.ExecuteEffectRef(new() { EffectId = "hit" }, sim, CombatTestHelper.Player(), [CombatTestHelper.Enemy()]);
            Assert.That(sim.EnemyTeam.Enemies[0].Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(98.5f));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }


    [Test]
    public void Unsupported_effect_and_buff_magnitude_are_rejected_explicitly()
    {
        var store = new GameDefinitionStore();
        store.EffectsMutable["unsupported"] = new() { Id = "unsupported", Kind = EEffectKind.ModifyStat };
        store.BuffsMutable["unsupported"] = new()
        {
            Id = "unsupported", Modifiers =
            [new() { AttributeId = AttributeIds.Attack, Magnitude = new() { Kind = EMagnitudeKind.AttributeBased } }]
        };
        var errors = new ContentDefinitionValidator().Validate(store);
        Assert.That(errors.Any(error => error.Category == EContentCategory.Effect && error.Message.Contains("not implemented")), Is.True);
        Assert.That(errors.Any(error => error.Category == EContentCategory.Buff && error.Message.Contains("Unsupported")), Is.True);
    }

    [TestCase("2", true, 2)]
    [TestCase("2.0", true, 2)]
    [TestCase("2.5", false, 0)]
    [TestCase("2147483647", true, int.MaxValue)]
    [TestCase("2147483648", false, 0)]
    public void Integer_parameters_have_the_same_integrality_and_range_rules_for_json_and_memory(string json, bool expected, int result)
    {
        using var document = JsonDocument.Parse(json);
        Assert.That(ContentParameters.TryInt(document.RootElement, out var fromJson), Is.EqualTo(expected));
        Assert.That(ContentParameters.TryInt(decimal.Parse(json, CultureInfo.InvariantCulture), out var fromMemory), Is.EqualTo(expected));
        if (expected)
            Assert.That((fromJson, fromMemory), Is.EqualTo((result, result)));
    }

    [Test]
    public void Numeric_parameters_are_culture_independent_and_reject_nonfinite_values()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            foreach (var value in new object[] { 1.25f, 1.25d, 1.25m, "1.25" })
                Assert.That(ContentParameters.TryFloat(value, out var parsed) && parsed == 1.25f, Is.True);
            foreach (var value in new object[] { double.MaxValue, float.NaN, double.PositiveInfinity, "NaN", "1,25" })
                Assert.That(ContentParameters.TryFloat(value, out _), Is.False);
            Assert.That(ContentParameters.TryInt(1.000000000000000000001m, out _), Is.False);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }


    private static CombatSimulation BuildAuditParamSim(GameDefinitionRegistry registry, int enemyCount = 1,
        IReadOnlyList<ICombatRule>? rules = null, BattleDto? battle = null,
        IContentEffectScriptHost? scriptHost = null, string modId = "test.mod")
    {
        var characters = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            $"c{i}", new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 25,
                [AttributeIds.Attack] = 10,
                [AttributeIds.InitialEnergy] = 5,
                [AttributeIds.MaxEnergy] = 5,
            }, activeSkillChain: [new() { SkillId = "active", Cooldown = 1 }])).ToArray();
        foreach (var c in characters)
        {
            c.RefillAvailableEnergy();
            c.TickSkillCounter();
        }
        return new CombatSimulation(new PlayerTeamState(characters, 100),
            new EnemyTeamState(Enumerable.Range(0, enemyCount).Select(i => new EnemyUnit($"e{i}", "slime", 100))),
            new CombatRuleEngine(rules ?? []), registry, initialPhase: ECombatPhase.Player, battle: battle,
            scriptHost: scriptHost, modId: modId);
    }

    private static AttributeModifierDefDto Add(string attribute, float amount) => new()
    {
        AttributeId = attribute,
        Operation = EAttributeModifierOp.Add,
        Magnitude = new() { Kind = EMagnitudeKind.Scalar, Scalar = amount },
    };
}
