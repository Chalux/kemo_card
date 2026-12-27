using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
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

        reg.Rebuild([bundle], out var report);

        Assert.That(reg.Contains(EContentCategory.Card, "strike"), Is.True);
        Assert.That(reg.Contains(EContentCategory.Card, "missing"), Is.False);
        Assert.That(reg.Store.TryGetCard("strike", out var card), Is.True);
        Assert.That(card!.DisplayNameId, Is.EqualTo("card.strike.name"));
        Assert.That(report.IdConflicts, Is.Empty);
        Assert.That(reg.DefinitionVersion, Is.EqualTo(1));
    }

    [Test]
    public void TryGetOwnerModId_returns_winner_mod_after_merge()
    {
        var registry = new GameDefinitionRegistry();
        var baseEffects = new Dictionary<string, EffectDto>(StringComparer.Ordinal)
        {
            ["fx_a"] = new() { Id = "fx_a", Kind = EEffectKind.Damage },
        };
        var addonEffects = new Dictionary<string, EffectDto>(StringComparer.Ordinal)
        {
            ["fx_a"] = new() { Id = "fx_a", Kind = EEffectKind.Damage },
        };
        var baseBundle = ContentModTestHelper.Bundle("base.game", ModDefinitionsBundle.Empty with { Effects = baseEffects });
        var addonBundle = ContentModTestHelper.Bundle("addon.mod", ModDefinitionsBundle.Empty with { Effects = addonEffects });

        registry.Rebuild([baseBundle, addonBundle], out _);

        Assert.That(registry.TryGetOwnerModId(EContentCategory.Effect, "fx_a", out var modId), Is.True);
        Assert.That(modId, Is.EqualTo("base.game"));
    }

    [Test]
    public void Merge_skips_later_duplicate_in_same_category()
    {
        var store = new GameDefinitionStore();
        var merger = new ContentRegistryMerger();
        var strike = new CardDto { Id = "strike" };
        var bundles = new[]
        {
            ContentModTestHelper.Bundle("a", ModDefinitionsBundle.Empty with
            {
                Cards = new Dictionary<string, CardDto>(StringComparer.Ordinal) { ["strike"] = strike },
            }),
            ContentModTestHelper.Bundle("b", ModDefinitionsBundle.Empty with
            {
                Cards = new Dictionary<string, CardDto>(StringComparer.Ordinal) { ["strike"] = strike },
            }),
        };

        var result = merger.Merge(bundles, store);

        Assert.That(store.Contains(EContentCategory.Card, "strike"), Is.True);
        Assert.That(result.IdConflicts, Has.Count.EqualTo(1));
        Assert.That(result.IdConflicts[0].WinnerModId, Is.EqualTo("a"));
        Assert.That(result.IdConflicts[0].LoserModId, Is.EqualTo("b"));
    }

    [Test]
    public void Merge_allows_same_id_in_different_categories()
    {
        var store = new GameDefinitionStore();
        var merger = new ContentRegistryMerger();
        var bundles = new[]
        {
            ContentModTestHelper.Bundle("a", ModDefinitionsBundle.Empty with
            {
                Cards = new Dictionary<string, CardDto>(StringComparer.Ordinal) { ["foo"] = new() { Id = "foo" } },
                Skills = new Dictionary<string, SkillDto>(StringComparer.Ordinal) { ["foo"] = new() { Id = "foo" } },
            }),
        };

        var result = merger.Merge(bundles, store);

        Assert.That(store.Contains(EContentCategory.Card, "foo"), Is.True);
        Assert.That(store.Contains(EContentCategory.Skill, "foo"), Is.True);
        Assert.That(result.IdConflicts, Is.Empty);
    }
}
