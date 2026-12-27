using KemoCard.Domain.Content.Keywords;
using KemoCard.Mod.Global.Def;
using KemoCard.Mod.Global.Glossary;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class TermCodexBuilderTests
{
    private KeywordCatalog _catalog = null!;

    [SetUp]
    public void SetUp()
    {
        _catalog = new KeywordCatalog();
        BuiltinKeywords.RegisterAll(_catalog);
    }

    [Test]
    public void Build_collects_key_terms_and_related_orbs()
    {
        var store = Combat.BaseGameContent.BuildRegistry().Store;
        var terms = TermCodexBuilder.Build(store, _catalog);
        var byId = terms.ToDictionary(t => t.Id, StringComparer.Ordinal);

        string[] expected =
        [
            "shared_hp", "decrescendo", "dot", "burn", "poison", "virus", "mark",
            "eternal", "normal_attack", "c_skill", "orb:red", "orb:black_hole",
        ];
        Assert.That(byId.Keys, Is.SupersetOf(expected));
        Assert.That(byId["eternal"].Category, Is.EqualTo(ETermCategory.Orb));
        Assert.That(byId["orb:black_hole"].DescKey, Is.EqualTo("orb.black_hole.desc"));
        Assert.That(byId["orb:black_hole"].RelatedTermIds, Does.Contain("eternal"));
    }

    [Test]
    public void Filter_supports_category_and_text_query()
    {
        var store = Combat.BaseGameContent.BuildRegistry().Store;
        var terms = TermCodexBuilder.Build(store, _catalog);

        var marbleOnly = TermCodexBuilder.Filter(terms, ETermCategory.MarbleAndCSkill, "", key => key);
        Assert.That(marbleOnly, Is.Not.Empty);
        Assert.That(marbleOnly.All(t => t.Category == ETermCategory.MarbleAndCSkill), Is.True);

        var dotHits = TermCodexBuilder.Filter(terms, ETermCategory.All, "KW_DOT", key => key);
        Assert.That(dotHits.Any(t => t.Id == "dot"), Is.True);
    }

    [Test]
    public void Build_hover_tips_includes_definition_source_and_related_panels()
    {
        var store = Combat.BaseGameContent.BuildRegistry().Store;
        var terms = TermCodexBuilder.Build(store, _catalog);
        var byId = terms.ToDictionary(t => t.Id, StringComparer.Ordinal);

        var tips = TermCodexBuilder.BuildHoverTips(byId["normal_attack"], byId, key => key);

        Assert.That(tips.Count, Is.EqualTo(3), "主面板 + follow_up + c_skill 两个关联词条面板");
        Assert.That(tips[0].Title, Is.EqualTo("KW_NORMAL_ATTACK_TITLE"));
        Assert.That(tips[0].Desc, Does.Contain("KW_NORMAL_ATTACK_DESC"));
        Assert.That(tips[0].Desc, Does.Contain("UI_TERM_TIP_CATEGORY"));
        Assert.That(tips[0].Desc, Does.Contain("UI_TERM_TIP_SOURCE"));
        Assert.That(tips[0].Desc, Does.Contain("UI_TERM_SOURCE_CORE"));
        Assert.That(tips[0].Desc, Does.Contain("UI_TERM_TIP_RELATED"));
        Assert.That(tips[1].Title, Is.EqualTo("KW_FOLLOW_UP_TITLE"));
        Assert.That(tips[2].Title, Is.EqualTo("KW_C_SKILL_TITLE"));
    }

    [Test]
    public void FormatDesc_tolerates_malformed_arguments()
    {
        var entry = new TermCodexEntry(
            Id: "broken",
            Category: ETermCategory.Status,
            TitleKey: "KW_BROKEN_TITLE",
            DescKey: "KW_BROKEN_DESC",
            DescArgs: new object[] { 1 },
            SourceKey: TermCodexBuilder.SourceCoreKey,
            SourceDetail: null,
            RelatedTermIds: [],
            RelatedEntityTitleKeys: []);

        Assert.That(
            TermCodexBuilder.FormatDesc(entry, key => key == "KW_BROKEN_DESC" ? "值 {0} {1}" : key),
            Is.EqualTo("值 {0} {1}"));
    }
}