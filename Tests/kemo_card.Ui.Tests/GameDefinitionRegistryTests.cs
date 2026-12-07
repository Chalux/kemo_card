using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class GameDefinitionRegistryTests
{
    [Test]
    public void Contains_reflects_registered_and_unknown_cards()
    {
        var reg = new GameDefinitionRegistry();
        var bundle = ContentModTestHelper.Bundle(
            "base.game",
            ModDefinitionsBundle.Empty with
            {
                Cards = new Dictionary<string, CardDto>
                {
                    ["strike"] = new() { Id = "strike", DisplayNameId = "card.strike.name" },
                },
            });

        reg.Rebuild(new[] { bundle }, out var report);

        Assert.That(reg.Contains(EContentCategory.Card, "strike"), Is.True);
        Assert.That(reg.Contains(EContentCategory.Card, "missing"), Is.False);
        Assert.That(reg.Store.TryGetCard("strike", out var card), Is.True);
        Assert.That(card.DisplayNameId, Is.EqualTo("card.strike.name"));
        Assert.That(report.IdConflicts, Is.Empty);
        Assert.That(reg.DefinitionVersion, Is.EqualTo(1));
    }
}