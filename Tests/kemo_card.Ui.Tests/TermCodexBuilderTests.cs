using KemoCard.Frame.Content.Keywords;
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
    public void Build_collects_all_categories_and_excludes_retired_or_non_term_entries()
    {
        var store = Combat.BaseGameContent.BuildRegistry().Store;
        var terms = TermCodexBuilder.Build(store, _catalog);
        var byId = terms.ToDictionary(t => t.Id, StringComparer.Ordinal);

        Assert.That(byId.ContainsKey("shared_hp"), Is.True);
        Assert.That(byId.ContainsKey("decrescendo"), Is.True);
        Assert.That(byId.ContainsKey("dot"), Is.True);
        Assert.That(byId.ContainsKey("burn"), Is.True);
        Assert.That(byId.ContainsKey("poison"), Is.True);
        Assert.That(byId.ContainsKey("virus"), Is.True);
        Assert.That(byId.ContainsKey("mark"), Is.True);
        Assert.That(byId.ContainsKey("orb:red"), Is.True);
        Assert.That(byId.ContainsKey("orb:black_hole"), Is.True);
        Assert.That(byId.ContainsKey("eternal"), Is.True);
        Assert.That(byId["eternal"].Category, Is.EqualTo(ETermCategory.Orb));
        Assert.That(byId["orb:black_hole"].DescKey, Is.EqualTo("orb.black_hole.desc"));
        Assert.That(byId["orb:black_hole"].RelatedTermIds, Does.Contain("eternal"));
        Assert.That(byId.ContainsKey("normal_attack"), Is.True);
        Assert.That(byId.ContainsKey("c_skill"), Is.True);

        // 种族条目与具体内容 Buff 特例（如秘焰灼蚀、猎踪标记、目标锁定标记等）均不收录为名词
        Assert.That(terms.Any(t => t.Id.StartsWith("race_", StringComparison.Ordinal)), Is.False);
        Assert.That(terms.Any(t => t.Id.StartsWith("status:", StringComparison.Ordinal)), Is.False);
        Assert.That(byId.ContainsKey("status:fantasy_arcana_burn"), Is.False);
        Assert.That(byId.ContainsKey("status:kagi_hunters_mark_buff"), Is.False);
        Assert.That(byId.ContainsKey("status:kagi_target_mark"), Is.False);
        Assert.That(byId.ContainsKey("status:ghost_slot_seal"), Is.False);

        // 过期、未实装或手牌槽/模板词条不收录
        Assert.That(byId.ContainsKey("exhaust"), Is.False);
        Assert.That(byId.ContainsKey("retain"), Is.False);
        Assert.That(byId.ContainsKey("deal_damage"), Is.False);
        Assert.That(byId.ContainsKey("chain"), Is.False);
        Assert.That(byId.ContainsKey("hand_slot_damage"), Is.False);
        Assert.That(byId.ContainsKey("slot_storm"), Is.False);
        Assert.That(byId.ContainsKey("charge"), Is.False);
        Assert.That(byId.ContainsKey("high_cost"), Is.False);
        Assert.That(byId.ContainsKey("race_fantasy"), Is.False);
        Assert.That(byId["dot"].RelatedTermIds, Does.Not.Contain("race_fantasy"));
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
}