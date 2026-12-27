using Godot;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Global.Def;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class CardUiDefinitionsTests
{
    [Test]
    public void CardTypeLocaleKeys_cover_all_card_types()
    {
        foreach (ECardType type in Enum.GetValues<ECardType>())
        {
            Assert.That(CardUiDefinitions.TryGetCardTypeLocaleKey(type, out var key), Is.True, type.ToString());
            Assert.That(key, Does.StartWith("UI_CARD_TYPE_"));
        }
    }

    [Test]
    public void CardFramePaths_cover_all_rarities()
    {
        foreach (ERarity rarity in Enum.GetValues<ERarity>())
        {
            Assert.That(CardUiDefinitions.TryGetCardFramePath(rarity, out var path), Is.True, rarity.ToString());
            Assert.That(path, Does.StartWith("res://Resource/Assets/CardFrame/"));
            Assert.That(path, Does.EndWith(".png"));
        }
    }

    [Test]
    public void CollectElementColors_maps_flags_in_order_and_caps_at_three()
    {
        var none = CardUiDefinitions.CollectElementColors(0);
        Assert.That(none, Is.EqualTo(new[] { ColorDefinitions.NoneElement }));

        var single = CardUiDefinitions.CollectElementColors((int)EElement.Red);
        Assert.That(single, Is.EqualTo(new[] { ColorDefinitions.RedElement }));

        var three = CardUiDefinitions.CollectElementColors((int)(EElement.Red | EElement.Blue | EElement.Green));
        Assert.That(three, Is.EqualTo(new[]
        {
            ColorDefinitions.RedElement,
            ColorDefinitions.BlueElement,
            ColorDefinitions.GreenElement,
        }));

        var truncated = CardUiDefinitions.CollectElementColors(
            (int)(EElement.Red | EElement.Blue | EElement.Green | EElement.Yellow));
        Assert.That(truncated, Is.EqualTo(three), "超过三色只保留 flag 顺序中的前三个");
    }

    [Test]
    public void TryGetElementColor_maps_known_elements()
    {
        Assert.That(CardUiDefinitions.TryGetElementColor(EElement.Yellow, out var c), Is.True);
        Assert.That(c, Is.EqualTo(ColorDefinitions.YellowElement));
        Assert.That(CardUiDefinitions.TryGetElementColor(EElement.None, out _), Is.False);
    }

    [Test]
    public void FormatCost_rules()
    {
        Assert.That(CardUiDefinitions.FormatCost(ECostType.None, 3), Is.EqualTo(""));
        Assert.That(CardUiDefinitions.FormatCost(ECostType.X, 0), Is.EqualTo("X"));
        Assert.That(CardUiDefinitions.FormatCost(ECostType.Energy, 2), Is.EqualTo("2"));
    }
}