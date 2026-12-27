using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Domain.Gas.Executions;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Gas;

[TestFixture]
public sealed class DamageExecutionTests
{
    [Test]
    public void DamageExecution_reads_set_by_caller_and_attack_defense_then_reduces_health()
    {
        var source = GasTestHelper.CreateAscWithAttributes((AttributeIds.Attack, 10f));
        var target = GasTestHelper.CreateAscWithAttributes(
            (AttributeIds.Defense, 3f),
            (AttributeIds.Health, 20f));
        var spec = new GameplayEffectSpec(
            CreateDamageExecutionGe(),
            sourceAsc: source,
            targetAsc: target,
            setByCaller: new Dictionary<string, float> { ["Amount"] = 6f });

        var runner = new ExecutionRunner();
        runner.Run(spec, target);

        Assert.That(target.GetCurrentValue(AttributeIds.Health), Is.EqualTo(7f));
    }

    [Test]
    public void ApplyGameplayEffect_instant_executes_execution_list()
    {
        var source = GasTestHelper.CreateAscWithAttributes((AttributeIds.Attack, 10f));
        var target = GasTestHelper.CreateAscWithAttributes(
            (AttributeIds.Defense, 3f),
            (AttributeIds.Health, 20f));
        var spec = new GameplayEffectSpec(
            CreateDamageExecutionGe(),
            sourceAsc: source,
            targetAsc: target,
            setByCaller: new Dictionary<string, float> { ["Amount"] = 6f });

        var result = target.ApplyGameplayEffect(spec);

        Assert.That(result.Success, Is.True);
        Assert.That(target.GetCurrentValue(AttributeIds.Health), Is.EqualTo(7f));
    }

    [Test]
    public void DamageExecution_applies_damage_taken_scale_multiplier()
    {
        var source = GasTestHelper.CreateAscWithAttributes((AttributeIds.Attack, 4f));
        var target = GasTestHelper.CreateAscWithAttributes(
            (AttributeIds.Defense, 0f),
            (AttributeIds.DamageTakenScale, 1f),
            (AttributeIds.Health, 20f));
        var spec = new GameplayEffectSpec(
            CreateDamageExecutionGe(),
            sourceAsc: source,
            targetAsc: target,
            setByCaller: new Dictionary<string, float> { ["Amount"] = 3f });

        var runner = new ExecutionRunner();
        runner.Run(spec, target);

        Assert.That(target.GetCurrentValue(AttributeIds.Health), Is.EqualTo(6f));
    }

    [Test]
    public void DamageExecution_fallback_updates_base_health_and_survives_recalculation()
    {
        var source = GasTestHelper.CreateAscWithAttributes((AttributeIds.Attack, 10f));
        var target = GasTestHelper.CreateAscWithAttributes(
            (AttributeIds.Defense, 0f),
            (AttributeIds.Health, 20f));
        var spec = new GameplayEffectSpec(
            CreateDamageExecutionGe(),
            sourceAsc: source,
            targetAsc: target,
            setByCaller: new Dictionary<string, float> { ["Amount"] = 5f });

        new ExecutionRunner().Run(spec, target);

        Assert.That(target.GetCurrentValue(AttributeIds.Health), Is.EqualTo(5f));
        Assert.That(target.GetBaseValue(AttributeIds.Health), Is.EqualTo(5f), "回退路径必须同步基础值");
        target.Aggregator.RecalculateAll();
        Assert.That(target.GetCurrentValue(AttributeIds.Health), Is.EqualTo(5f), "重算不得把扣掉的生命恢复");
    }

    [Test]
    public void DamageExecution_filters_non_finite_inputs()
    {
        var source = GasTestHelper.CreateAscWithAttributes((AttributeIds.Attack, 10f));
        var target = GasTestHelper.CreateAscWithAttributes(
            (AttributeIds.Defense, 0f),
            (AttributeIds.Health, 20f));
        var nanAmount = new GameplayEffectSpec(
            CreateDamageExecutionGe(),
            sourceAsc: source,
            targetAsc: target,
            setByCaller: new Dictionary<string, float> { ["Amount"] = float.NaN });

        new ExecutionRunner().Run(nanAmount, target);

        Assert.That(target.GetCurrentValue(AttributeIds.Health), Is.EqualTo(10f), "NaN 输入应按 0 处理，不能污染生命值");

        var received = new List<float>();
        var nanScale = new GameplayEffectSpec(
            CreateDamageExecutionGe(),
            sourceAsc: source,
            targetAsc: target,
            setByCaller: new Dictionary<string, float>
            {
                ["Amount"] = 5f,
                ["AttackScale"] = float.NaN,
            },
            damageReceiver: (_, amount) => received.Add(amount));

        new ExecutionRunner().Run(nanScale, target);

        Assert.That(received, Has.Count.EqualTo(1));
        Assert.That(float.IsFinite(received[0]), Is.True, "宿主接收器不得收到 NaN/Infinity");
        Assert.That(received[0], Is.EqualTo(5f));
    }

    private static GameplayEffectDefDto CreateDamageExecutionGe() => new()
    {
        Id = "ge.test.damage.execution",
        DurationPolicy = EDurationPolicy.Instant,
        Executions =
        [
            new ExecutionDefDto
            {
                Kind = "Damage",
                DamageType = "Physical",
            },
        ],
    };
}