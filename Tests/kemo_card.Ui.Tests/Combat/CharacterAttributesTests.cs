using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class CharacterAttributesTests
{
    [Test]
    public void Plus_sums_all_fields_and_merges_disjoint_keys()
    {
        var a = new CharacterAttributes(
            hpCap: 3, attack: 2, defense: 4, healPower: 5,
            damageScale: 6, damageTakenScale: -1, maxEnergy: 7, initialEnergy: 2);
        var b = new CharacterAttributes(new Dictionary<string, float>
        {
            [AttributeIds.MaxHealth] = 5,
            [AttributeIds.Attack] = 1,
            [AttributeIds.Defense] = 3,
            [AttributeIds.HealPower] = 2,
            [AttributeIds.Damage] = 4,
            [AttributeIds.DamageTakenScale] = 2,
            [AttributeIds.MaxEnergy] = 1,
            [AttributeIds.InitialEnergy] = 3,
            ["CustomAttr"] = 9f,
        });

        var sum = a + b;

        Assert.Multiple(() =>
        {
            Assert.That(sum.HpCap, Is.EqualTo(8));
            Assert.That(sum.Attack, Is.EqualTo(3));
            Assert.That(sum.Defense, Is.EqualTo(7));
            Assert.That(sum.HealPower, Is.EqualTo(7));
            Assert.That(sum.DamageScale, Is.EqualTo(10));
            Assert.That(sum.DamageTakenScale, Is.EqualTo(1));
            Assert.That(sum.MaxEnergy, Is.EqualTo(8));
            Assert.That(sum.InitialEnergy, Is.EqualTo(5));
            Assert.That(sum.Values["CustomAttr"], Is.EqualTo(9f));
        });
    }
}