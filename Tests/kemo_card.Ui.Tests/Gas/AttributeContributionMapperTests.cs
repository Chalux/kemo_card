using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Gas;

[TestFixture]
public sealed class AttributeContributionMapperTests
{
    [Test]
    public void MapCardStats_maps_legacy_hp_cap_to_max_health()
    {
        var stats = new CardStatBlockDto
        {
            HpCap = 4,
            Attack = 6,
        };

        var mapped = AttributeContributionMapper.MapCardStats(stats);

        Assert.That(mapped[AttributeIds.MaxHealth], Is.EqualTo(4f));
        Assert.That(mapped[AttributeIds.Attack], Is.EqualTo(6f));
    }

    [Test]
    public void MapCardStats_converges_legacy_physical_and_magic_aliases_to_the_maximum()
    {
        var stats = new CardStatBlockDto
        {
            Attributes = new Dictionary<string, float>(StringComparer.Ordinal)
            {
                ["physicalAttack"] = 6,
                ["magicAttack"] = 9,
            },
        };

        var mapped = AttributeContributionMapper.MapCardStats(stats);

        Assert.That(mapped[AttributeIds.Attack], Is.EqualTo(9f), "同一来源的物攻/魔攻按最大值收敛，而不是相加");
    }

    [Test]
    public void MapCardStats_preserves_negative_base_attack()
    {
        var stats = new CardStatBlockDto
        {
            Attributes = new Dictionary<string, float>(StringComparer.Ordinal)
            {
                [AttributeIds.Attack] = -3,
            },
        };

        var mapped = AttributeContributionMapper.MapCardStats(stats);

        Assert.That(mapped[AttributeIds.Attack], Is.EqualTo(-3f), "负的攻击基础值不能被 max(0, value) 吞掉");
    }

    [Test]
    public void MapCardStats_maps_legacy_top_level_physical_and_magic_fields_to_unified_maximum()
    {
        var stats = new CardStatBlockDto
        {
            PhysicalAttack = 5,
            MagicAttack = 7,
            PhysicalDefense = 2,
            MagicDefense = 4,
        };

        var mapped = AttributeContributionMapper.MapCardStats(stats);

        Assert.That(mapped[AttributeIds.Attack], Is.EqualTo(7f), "旧版顶层物攻/魔攻仍须贡献攻击且取最大值");
        Assert.That(mapped[AttributeIds.Defense], Is.EqualTo(4f), "旧版顶层物防/魔防仍须贡献防御且取最大值");
    }

    [Test]
    public void BuildEnemyBaseAttributes_falls_back_to_max_hp()
    {
        var enemy = new EnemyDto
        {
            Id = "slime",
            MaxHp = 30,
        };

        var mapped = AttributeContributionMapper.BuildEnemyBaseAttributes(enemy);

        Assert.That(mapped[AttributeIds.MaxHealth], Is.EqualTo(30f));
    }

    [Test]
    public void MapCardStats_ignores_non_finite_contributions()
    {
        var stats = new CardStatBlockDto
        {
            Attributes = new Dictionary<string, float>(StringComparer.Ordinal)
            {
                [AttributeIds.Attack] = float.NaN,
                [AttributeIds.Defense] = float.PositiveInfinity,
                [AttributeIds.HealPower] = 5f,
            },
        };

        var mapped = AttributeContributionMapper.MapCardStats(stats);

        Assert.That(mapped.ContainsKey(AttributeIds.Attack), Is.False);
        Assert.That(mapped.ContainsKey(AttributeIds.Defense), Is.False);
        Assert.That(mapped[AttributeIds.HealPower], Is.EqualTo(5f));
    }
}