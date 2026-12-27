using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Combat;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class CharacterInstanceTests
{
    private static CharacterDto CreateDefinition(params string[] exclusiveCards) => new()
    {
        Id = "kemo",
        Cards = exclusiveCards.ToList(),
    };

    [Test]
    public void Constructor_from_dto_keeps_all_definition_cards_as_readonly_starter_deck()
    {
        var instance = new CharacterInstance(CreateDefinition("c1", "c2"));

        Assert.That(instance.StarterCardIds, Is.EqualTo(new[] { "c1", "c2" }));
        Assert.That(instance.BuildDeckCardIds(null), Is.EqualTo(new[] { "c1", "c2" }));
    }

    [Test]
    public void BuildDeckCardIds_merges_role_pool_cards_and_deduplicates()
    {
        var instance = new CharacterInstance(CreateDefinition("base_a", "base_b"));

        var deck = instance.BuildDeckCardIds(["acquired_a", "base_a", "acquired_a", "acquired_b"]);

        Assert.That(deck, Is.EqualTo(new[] { "base_a", "base_b", "acquired_a", "acquired_b" }));
    }

    [Test]
    public void ComputeAttributes_sums_starter_and_role_pool_card_stats()
    {
        var registry = CombatTestHelper.CreateRegistry(
            new CardDto { Id = "strike", Stats = new CardStatBlockDto { HpCap = 4, Attack = 2 } },
            new CardDto { Id = "bonus", Role = ERole.Attack, Stats = new CardStatBlockDto { HpCap = 3, Attack = 1 } });
        var instance = new CharacterInstance(new CharacterDto
        {
            Id = "kemo",
            Role = ERole.Attack,
            Cards = ["strike"],
        });

        var attrs = instance.ComputeAttributes(registry, ["bonus"]);

        Assert.That(attrs.HpCap, Is.EqualTo(7));
        Assert.That(attrs.Attack, Is.EqualTo(3));
    }

    [Test]
    public void Stars_start_at_zero_increment_monotonically_to_two_and_gate_passives()
    {
        var instance = new CharacterInstance(CreateDefinition("c1"));
        var p1 = new PassiveRefDto { BuffId = "p1", RequiredStars = 1 };
        var p3 = new PassiveRefDto { BuffId = "p3", RequiredStars = 2 };

        Assert.That(instance.Stars, Is.Zero);
        Assert.That(instance.TryAddStars(0), Is.False);
        Assert.That(instance.TryAddStars(1), Is.True);
        Assert.That(instance.IsPassiveUnlocked(p1), Is.True);
        Assert.That(instance.IsPassiveUnlocked(p3), Is.False);
        Assert.That(instance.TryAddStars(1), Is.True);
        Assert.That(instance.TryAddStars(1), Is.False, "满 2 星后不再提升");
        Assert.That(instance.Stars, Is.EqualTo(CharacterInstance.MaxStars));
        Assert.That(instance.IsPassiveUnlocked(p3), Is.True);
    }
}
