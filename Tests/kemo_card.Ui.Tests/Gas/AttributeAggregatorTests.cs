using KemoCard.Frame.Condition;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Content;
using KemoCard.Frame.Gas.Executions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Condition;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Gas;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Combat;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Gas;

[TestFixture]
public sealed class AttributeAggregatorTests
{
    [Test]
    public void Aggregator_applies_add_then_multiply_then_override()
    {
        var set = GasTestHelper.CreateAttributeSet((AttributeIds.Attack, 10f));
        var agg = new AttributeAggregator(set);
        agg.SetModifiers(AttributeIds.Attack,
        [
            new AttributeModifier(EAttributeModifierOp.Add, 5f, order: 0),
            new AttributeModifier(EAttributeModifierOp.Multiply, 0.5f, order: 1),
            new AttributeModifier(EAttributeModifierOp.Override, 99f, order: 2),
        ]);
        agg.Recalculate(AttributeIds.Attack);
        Assert.That(set.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(99f));
    }

    [Test]
    public void Aggregator_formula_without_override()
    {
        var set = GasTestHelper.CreateAttributeSet((AttributeIds.Attack, 10f));
        var agg = new AttributeAggregator(set);
        agg.SetModifiers(AttributeIds.Attack,
        [
            new AttributeModifier(EAttributeModifierOp.Add, 5f, order: 0),
            new AttributeModifier(EAttributeModifierOp.Multiply, 0.5f, order: 1),
        ]);
        agg.Recalculate(AttributeIds.Attack);
        Assert.That(set.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(7.5f));
    }

    [Test]
    public void Aggregator_applies_divide_modifiers_sequentially()
    {
        var set = GasTestHelper.CreateAttributeSet((AttributeIds.Attack, 100f));
        var agg = new AttributeAggregator(set);
        agg.SetModifiers(AttributeIds.Attack,
        [
            new AttributeModifier(EAttributeModifierOp.Divide, 2f, order: 0),
            new AttributeModifier(EAttributeModifierOp.Divide, 5f, order: 1),
        ]);
        agg.Recalculate(AttributeIds.Attack);
        Assert.That(set.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(10f));
    }

    [Test]
    public void Aggregator_override_is_deterministic_by_insertion_order_and_enforces_attribute_bounds()
    {
        var asc = new CombatAscFactory().BuildAsc(
            new Dictionary<string, AttributeDefDto>(StringComparer.Ordinal)
            {
                [AttributeIds.Shield] = new() { Id = AttributeIds.Shield, DefaultBase = 0f, AllowNegative = false, MaxValue = 50f },
                [AttributeIds.Attack] = new() { Id = AttributeIds.Attack, DefaultBase = 10f, AllowNegative = true },
            },
            new Dictionary<string, float>(StringComparer.Ordinal));

        asc.SetBaseValue(AttributeIds.Shield, -20f);
        Assert.That(asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(0f), "AllowNegative=false 下负值应夹紧为 0");
        asc.SetBaseValue(AttributeIds.Shield, 80f);
        Assert.That(asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(50f), "超过 MaxValue 应夹紧到上限");

        var h1 = Guid.NewGuid();
        var h2 = Guid.NewGuid();
        asc.Aggregator.SetModifiersForHandle(AttributeIds.Attack, h1, [new AttributeModifier(EAttributeModifierOp.Override, 20f, order: 0, h1)]);
        asc.Aggregator.SetModifiersForHandle(AttributeIds.Attack, h2, [new AttributeModifier(EAttributeModifierOp.Override, 99f, order: 0, h2)]);
        Assert.That(asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(99f), "同 Order Override 确定性取后注册句柄");
    }
}
