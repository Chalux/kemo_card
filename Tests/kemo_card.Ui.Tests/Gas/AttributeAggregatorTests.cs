using KemoCard.Frame.Condition;
using KemoCard.Domain.Condition;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Gas.Executions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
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

    [Test]
    public void Aggregator_respects_order_across_operations()
    {
        var set = GasTestHelper.CreateAttributeSet((AttributeIds.Attack, 10f));
        var agg = new AttributeAggregator(set);
        agg.SetModifiers(AttributeIds.Attack,
        [
            new AttributeModifier(EAttributeModifierOp.Override, 100f, order: 0),
            new AttributeModifier(EAttributeModifierOp.Add, 5f, order: 1),
        ]);
        Assert.That(set.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(105f), "较早 Order 的 Override 不应吞掉较晚 Order 的 Add");

        agg.SetModifiers(AttributeIds.Attack,
        [
            new AttributeModifier(EAttributeModifierOp.Multiply, 2f, order: 0),
            new AttributeModifier(EAttributeModifierOp.Add, 5f, order: 1),
        ]);
        Assert.That(set.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(25f), "Order 段应依次作用：先乘后加");
    }

    [Test]
    public void Aggregator_clears_consumed_when_capacity_drops_to_zero_and_preserves_negative_values()
    {
        var set = GasTestHelper.CreateAttributeSet((AttributeIds.Shield, -10f));
        var agg = new AttributeAggregator(set);
        var handle = Guid.NewGuid();
        agg.SetModifiersForHandle(AttributeIds.Shield, handle,
            [new AttributeModifier(EAttributeModifierOp.Add, 20f, sourceHandle: handle)]);
        Assert.That(set.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(10f));

        Assert.That(agg.ConsumeCurrentValue(AttributeIds.Shield, 5f), Is.EqualTo(5f));
        Assert.That(set.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(5f));

        agg.RemoveModifiersForHandle(handle);
        agg.RecalculateAll();
        Assert.That(set.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(-10f), "消耗清空后应恢复 AllowNegative 负值，不得永久夹成 0");

        // 后续重新授予不应再被已清空的旧消耗抵扣。
        var next = Guid.NewGuid();
        agg.SetModifiersForHandle(AttributeIds.Shield, next,
            [new AttributeModifier(EAttributeModifierOp.Add, 20f, sourceHandle: next)]);
        Assert.That(set.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(10f));
    }

    [Test]
    public void Refreshing_a_handle_advances_sequence_for_same_order_override()
    {
        var asc = GasTestHelper.CreateAscWithAttributes((AttributeIds.Attack, 10f));
        var h1 = Guid.NewGuid();
        var h2 = Guid.NewGuid();
        asc.Aggregator.SetModifiersForHandle(AttributeIds.Attack, h1,
            [new AttributeModifier(EAttributeModifierOp.Override, 20f, order: 0, h1)]);
        asc.Aggregator.SetModifiersForHandle(AttributeIds.Attack, h2,
            [new AttributeModifier(EAttributeModifierOp.Override, 99f, order: 0, h2)]);
        Assert.That(asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(99f));

        asc.Aggregator.SetModifiersForHandle(AttributeIds.Attack, h1,
            [new AttributeModifier(EAttributeModifierOp.Override, 15f, order: 0, h1)]);
        Assert.That(asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(15f), "主动刷新的句柄应排到最后并覆盖较旧句柄");
    }

    [Test]
    public void RemoveModifiersForHandle_recalculates_by_default_and_can_defer()
    {
        var set = GasTestHelper.CreateAttributeSet((AttributeIds.Attack, 10f));
        var agg = new AttributeAggregator(set);
        var h1 = Guid.NewGuid();
        var h2 = Guid.NewGuid();

        agg.SetModifiersForHandle(AttributeIds.Attack, h1, [new AttributeModifier(EAttributeModifierOp.Add, 5f, sourceHandle: h1)]);
        Assert.That(set.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(15f));
        agg.RemoveModifiersForHandle(h1);
        Assert.That(set.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(10f));

        agg.SetModifiersForHandle(AttributeIds.Attack, h2, [new AttributeModifier(EAttributeModifierOp.Add, 7f, sourceHandle: h2)]);
        Assert.That(set.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(17f));
        agg.RemoveModifiersForHandle(h2, recalculate: false);
        Assert.That(set.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(17f));
        agg.RecalculateAll();
        Assert.That(set.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(10f));
    }
}