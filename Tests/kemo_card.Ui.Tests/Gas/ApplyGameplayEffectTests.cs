using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Gas;

[TestFixture]
public sealed class ApplyGameplayEffectTests
{
    [Test]
    public void ApplyGameplayEffect_instant_add_updates_max_health_base()
    {
        var asc = GasTestHelper.CreateAscWithAttributes((AttributeIds.MaxHealth, 100f));
        var def = GasTestHelper.InstantAddModifier(AttributeIds.MaxHealth, 25f);
        var spec = new GameplayEffectSpec(def, targetAsc: asc);

        var result = asc.ApplyGameplayEffect(spec);

        Assert.That(result.Success, Is.True);
        Assert.That(result.Error, Is.Null);
        Assert.That(asc.GetBaseValue(AttributeIds.MaxHealth), Is.EqualTo(125f));
    }

    [Test]
    public void ApplyGameplayEffect_duration_effect_aggregates_stacks_by_target()
    {
        var asc = GasTestHelper.CreateAscWithAttributes((AttributeIds.Attack, 10f));
        var def = new GameplayEffectDefDto
        {
            Id = "ge.buff.attack",
            DurationPolicy = EDurationPolicy.HasDuration,
            DurationTurns = 2,
            StackingPolicy = EStackingPolicy.AggregateByTarget,
            MaxStacks = 3,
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
        var first = asc.ApplyGameplayEffect(new GameplayEffectSpec(def, targetAsc: asc));
        var second = asc.ApplyGameplayEffect(new GameplayEffectSpec(def, targetAsc: asc));

        Assert.That(first.Success, Is.True);
        Assert.That(second.Success, Is.True);
        Assert.That(asc.ActiveEffects, Has.Count.EqualTo(1));
        Assert.That(asc.ActiveEffects[0].Stacks, Is.EqualTo(2));
        Assert.That(asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f));
    }

    [Test]
    public void RemoveActiveEffect_removes_registered_modifiers()
    {
        var asc = GasTestHelper.CreateAscWithAttributes((AttributeIds.Attack, 10f));
        var def = new GameplayEffectDefDto
        {
            Id = "ge.buff.attack.remove",
            DurationPolicy = EDurationPolicy.Infinite,
            StackingPolicy = EStackingPolicy.None,
            MaxStacks = 1,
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
        var apply = asc.ApplyGameplayEffect(new GameplayEffectSpec(def, targetAsc: asc));
        Assert.That(apply.Handle, Is.Not.Null);
        Assert.That(asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(15f));

        var removed = asc.RemoveActiveEffect(apply.Handle!.Value);

        Assert.That(removed, Is.True);
        Assert.That(asc.ActiveEffects, Is.Empty);
        Assert.That(asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(10f));
    }

    [Test]
    public void ApplyGameplayEffect_rejects_immediately_expired_duration_effect()
    {
        var asc = GasTestHelper.CreateAscWithAttributes((AttributeIds.Attack, 10f));
        var def = new GameplayEffectDefDto
        {
            Id = "ge.zero.duration",
            DurationPolicy = EDurationPolicy.HasDuration,
            DurationTurns = 0,
            OngoingRequiredTags = ["state.combat"],
            StackingPolicy = EStackingPolicy.None,
            MaxStacks = 1,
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
        asc.Tags.AddTag("state.combat");
        var result = asc.ApplyGameplayEffect(new GameplayEffectSpec(def, targetAsc: asc));

        Assert.That(result.Success, Is.False);
        Assert.That(result.Error, Is.EqualTo("Effect expired immediately."));
        Assert.That(asc.ActiveEffects, Is.Empty);
        Assert.That(asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(10f));
    }

    [Test]
    public void Stack_scaling_follows_operation_type()
    {
        var asc = GasTestHelper.CreateAscWithAttributes(
            (AttributeIds.Attack, 10f),
            (AttributeIds.MaxHealth, 100f),
            (AttributeIds.Defense, 100f),
            (AttributeIds.HealPower, 10f));
        var def = new GameplayEffectDefDto
        {
            Id = "ge.stack.scaling",
            DurationPolicy = EDurationPolicy.Infinite,
            StackingPolicy = EStackingPolicy.AggregateByTarget,
            MaxStacks = 3,
            Modifiers =
            [
                ScalarModifier(AttributeIds.Attack, EAttributeModifierOp.Add, 5f),
                ScalarModifier(AttributeIds.MaxHealth, EAttributeModifierOp.Multiply, 0.5f),
                ScalarModifier(AttributeIds.Defense, EAttributeModifierOp.Divide, 2f),
                ScalarModifier(AttributeIds.HealPower, EAttributeModifierOp.Override, 7f),
            ],
        };

        asc.ApplyGameplayEffect(new GameplayEffectSpec(def, targetAsc: asc));
        asc.ApplyGameplayEffect(new GameplayEffectSpec(def, targetAsc: asc));

        Assert.That(asc.ActiveEffects.Single().Stacks, Is.EqualTo(2));
        Assert.That(asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f), "Add 按层数线性缩放");
        Assert.That(asc.GetCurrentValue(AttributeIds.MaxHealth), Is.EqualTo(25f), "Multiply 按层数幂缩放 100 × 0.5²");
        Assert.That(asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(25f), "Divide 按层数幂缩放 100 ÷ 2²");
        Assert.That(asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(7f), "Override 不随层数翻倍");
    }

    [Test]
    public void Stack_refresh_uses_new_set_by_caller()
    {
        var asc = GasTestHelper.CreateAscWithAttributes((AttributeIds.Attack, 10f));
        var def = new GameplayEffectDefDto
        {
            Id = "ge.stack.set_by_caller",
            DurationPolicy = EDurationPolicy.HasDuration,
            DurationTurns = 2,
            StackingPolicy = EStackingPolicy.AggregateByTarget,
            MaxStacks = 2,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.Attack,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.SetByCaller, CallerName = "Amount" },
                },
            ],
        };

        asc.ApplyGameplayEffect(new GameplayEffectSpec(def, targetAsc: asc,
            setByCaller: new Dictionary<string, float> { ["Amount"] = 3f }));
        Assert.That(asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(13f));

        asc.OnTurnEnd();
        var second = asc.ApplyGameplayEffect(new GameplayEffectSpec(def, targetAsc: asc,
            setByCaller: new Dictionary<string, float> { ["Amount"] = 7f }));

        Assert.That(second.Success, Is.True);
        Assert.That(asc.ActiveEffects.Single().Stacks, Is.EqualTo(2));
        Assert.That(asc.ActiveEffects.Single().RemainingTurns, Is.EqualTo(2));
        Assert.That(asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(24f), "叠层刷新应使用新 Spec 的 SetByCaller：7 × 2");

        // 满层重施时若 SetByCaller 参数变化，仍需按新参数刷新，且持续回合续期。
        asc.OnTurnEnd();
        var third = asc.ApplyGameplayEffect(new GameplayEffectSpec(def, targetAsc: asc,
            setByCaller: new Dictionary<string, float> { ["Amount"] = 9f }));
        Assert.That(third.Success, Is.True);
        Assert.That(asc.ActiveEffects.Single().Stacks, Is.EqualTo(2));
        Assert.That(asc.ActiveEffects.Single().RemainingTurns, Is.EqualTo(2));
        Assert.That(asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(28f), "满层刷新新 SetByCaller：9 × 2");
    }

    [Test]
    public void New_effect_self_satisfies_ongoing_required_tags()
    {
        var asc = GasTestHelper.CreateAscWithAttributes((AttributeIds.Attack, 10f));
        var def = new GameplayEffectDefDto
        {
            Id = "ge.self.ongoing",
            DurationPolicy = EDurationPolicy.Infinite,
            OngoingRequiredTags = ["buff.self"],
            GrantedTags = ["buff.self"],
            Modifiers = [ScalarModifier(AttributeIds.Attack, EAttributeModifierOp.Add, 5f)],
        };

        var result = asc.ApplyGameplayEffect(new GameplayEffectSpec(def, targetAsc: asc));

        Assert.That(result.Success, Is.True);
        Assert.That(asc.ActiveEffects.Single().IsSuspended, Is.False);
        Assert.That(asc.Tags.HasTag("buff.self"), Is.True);
        Assert.That(asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(15f));
    }

    [Test]
    public void Suspended_effect_apply_and_remove_hooks_stay_paired()
    {
        var asc = GasTestHelper.CreateAscWithAttributes((AttributeIds.Attack, 10f));
        var dispatcher = new CountingHookDispatcher();
        asc.HookDispatcher = dispatcher;
        var def = new GameplayEffectDefDto
        {
            Id = "ge.suspended.hooks",
            DurationPolicy = EDurationPolicy.Infinite,
            OngoingRequiredTags = ["state.combat"],
            Hooks = new GameplayEffectHooksDto
            {
                OnApply = [new SkillActionRefDto { ActionId = "apply" }],
                OnRemove = [new SkillActionRefDto { ActionId = "remove" }],
            },
        };

        var apply = asc.ApplyGameplayEffect(new GameplayEffectSpec(def, targetAsc: asc));
        Assert.That(apply.Success, Is.True);
        Assert.That(asc.ActiveEffects.Single().IsSuspended, Is.True);
        Assert.That(dispatcher.ApplyCount, Is.EqualTo(0), "休眠期间不应触发 onApply");

        asc.Tags.AddTag("state.combat");
        Assert.That(asc.ActiveEffects.Single().IsSuspended, Is.False);
        Assert.That(dispatcher.ApplyCount, Is.EqualTo(1));

        asc.Tags.RemoveTag("state.combat");
        Assert.That(asc.ActiveEffects.Single().IsSuspended, Is.True);
        Assert.That(dispatcher.RemoveCount, Is.EqualTo(0), "挂起不触发移除钩子");

        asc.RemoveActiveEffect(apply.Handle!.Value);
        Assert.That(dispatcher.RemoveCount, Is.EqualTo(1), "曾激活过的效果移除时必须触发 onRemove，即使当前处于挂起");

        // 从未激活过的休眠效果移除时不应补发 onRemove。
        var neverApplied = asc.ApplyGameplayEffect(new GameplayEffectSpec(def, targetAsc: asc));
        asc.RemoveActiveEffect(neverApplied.Handle!.Value);
        Assert.That(dispatcher.RemoveCount, Is.EqualTo(1));
    }

    private static AttributeModifierDefDto ScalarModifier(string attributeId, EAttributeModifierOp operation, float scalar) => new()
    {
        AttributeId = attributeId,
        Operation = operation,
        Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = scalar },
    };

    private sealed class CountingHookDispatcher : IGameplayEffectHookDispatcher
    {
        public int ApplyCount { get; private set; }
        public int RemoveCount { get; private set; }

        public void DispatchApply(ActiveGameplayEffect effect, IReadOnlyList<SkillActionRefDto> actions) => ApplyCount++;
        public void DispatchTurnStart(ActiveGameplayEffect effect, IReadOnlyList<SkillActionRefDto> actions) { }
        public void DispatchTurnEnd(ActiveGameplayEffect effect, IReadOnlyList<SkillActionRefDto> actions) { }
        public void DispatchRemove(ActiveGameplayEffect effect, IReadOnlyList<SkillActionRefDto> actions) => RemoveCount++;
    }
}