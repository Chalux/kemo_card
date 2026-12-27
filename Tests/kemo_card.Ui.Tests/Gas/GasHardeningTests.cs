using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Gas;
using KemoCard.Frame.Gas;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Gas;

[TestFixture]
public sealed class GasHardeningTests
{
    [Test]
    public void RefreshAllSuspensions_reruns_when_observer_mutates_tags_during_recalculation()
    {
        var asc = new AbilitySystemComponent();
        asc.Attributes.InitAttribute(AttributeIds.Attack, 10f);

        var effect1 = new GameplayEffectDefDto
        {
            Id = "ge_1",
            DurationPolicy = EDurationPolicy.Infinite,
            OngoingRequiredTags = ["state.a"],
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.Attack,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 5f },
                },
            ],
        };
        var effect2 = new GameplayEffectDefDto
        {
            Id = "ge_2",
            DurationPolicy = EDurationPolicy.Infinite,
            OngoingRequiredTags = ["state.b"],
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.Attack,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 100f },
                },
            ],
        };

        asc.ApplyGameplayEffect(new GameplayEffectSpec(effect1, asc, asc));
        asc.ApplyGameplayEffect(new GameplayEffectSpec(effect2, asc, asc));

        var grantedB = false;
        asc.Attributes.AttributeChanged += (_, args) =>
        {
            if (!grantedB && args.AttributeId == AttributeIds.Attack && asc.GetCurrentValue(AttributeIds.Attack) >= 15f)
            {
                grantedB = true;
                asc.Tags.AddTag("state.b");
            }
        };

        asc.Tags.AddTag("state.a");
        Assert.That(asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(115f).Within(0.001f));
    }

    [Test]
    public void ApplyActiveEffect_max_stack_refresh_invokes_RefreshSpec_and_ActiveEffectRegistered()
    {
        var asc = new AbilitySystemComponent();
        var def = new GameplayEffectDefDto
        {
            Id = "ge_cap",
            DurationPolicy = EDurationPolicy.HasDuration,
            DurationTurns = 2,
            StackingPolicy = EStackingPolicy.AggregateByTarget,
            MaxStacks = 1,
        };

        var registeredCount = 0;
        var spec1 = new GameplayEffectSpec(def, asc, asc, activeEffectRegistered: _ => registeredCount++);
        var spec2 = new GameplayEffectSpec(def, asc, asc, activeEffectRegistered: _ => registeredCount++);
        asc.ApplyGameplayEffect(spec1);
        asc.ApplyGameplayEffect(spec2);

        Assert.That(registeredCount, Is.EqualTo(2));
        Assert.That(ReferenceEquals(asc.ActiveEffects[0].Spec, spec2), Is.True);
    }

    [Test]
    public void DamageExecution_does_not_reduce_damage_when_ignoring_negative_defense()
    {
        var source = new AbilitySystemComponent();
        var target = new AbilitySystemComponent();
        source.Attributes.InitAttribute(AttributeIds.Attack, 10f);
        target.Attributes.InitAttribute(AttributeIds.Defense, -10f);
        target.Attributes.InitAttribute(AttributeIds.Health, 100f);

        var dmgDef = new GameplayEffectDefDto
        {
            Id = "dmg",
            DurationPolicy = EDurationPolicy.Instant,
            Executions = [new ExecutionDefDto { Kind = "Damage", DamageType = "Physical" }],
        };
        var spec = new GameplayEffectSpec(dmgDef, source, target,
            new Dictionary<string, float> { ["Amount"] = 0f, ["IgnoreDefenseRatio"] = 1f });

        source.ApplyGameplayEffect(new GameplayEffectSpec(new GameplayEffectDefDto { Id = "noop", DurationPolicy = EDurationPolicy.Instant }));
        target.ApplyGameplayEffect(spec);

        Assert.That(target.GetCurrentValue(AttributeIds.Health), Is.EqualTo(80f).Within(0.001f));
    }

    [Test]
    public void ConsumeCurrentValue_respects_positive_MinValue_bound()
    {
        var set = new AttributeSet();
        var agg = new AttributeAggregator(set);
        set.InitAttribute("Energy", 10f);
        agg.SetAttributeBounds("Energy", allowNegative: false, minValue: 5f, maxValue: 100f);

        var first = agg.ConsumeCurrentValue("Energy", 10f);
        var second = agg.ConsumeCurrentValue("Energy", 10f);

        Assert.That(first, Is.EqualTo(5f).Within(0.001f));
        Assert.That(second, Is.EqualTo(0f).Within(0.001f));
        Assert.That(set.GetCurrentValue("Energy"), Is.EqualTo(5f).Within(0.001f));
    }

    [Test]
    public void RegisterEffectModifiers_clears_stale_modifier_when_stack_overflows_to_infinity()
    {
        var asc = new AbilitySystemComponent();
        asc.Attributes.InitAttribute(AttributeIds.Attack, 10f);
        var def = new GameplayEffectDefDto
        {
            Id = "ge_mul_overflow",
            DurationPolicy = EDurationPolicy.Infinite,
            StackingPolicy = EStackingPolicy.AggregateByTarget,
            MaxStacks = 3,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.Attack,
                    Operation = EAttributeModifierOp.Multiply,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 1e20f },
                },
            ],
        };

        asc.ApplyGameplayEffect(new GameplayEffectSpec(def, asc, asc));
        Assert.That(asc.GetCurrentValue(AttributeIds.Attack), Is.GreaterThan(1e10f));

        // 第 2 层 (1e20)^2 = Infinity -> 旧的 1e20 修饰器必须被清理，恢复基础值 10。
        asc.ApplyGameplayEffect(new GameplayEffectSpec(def, asc, asc));
        Assert.That(asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(10f).Within(0.001f));
    }
}
