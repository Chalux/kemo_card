using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Content.Keywords;
using KemoCard.Mod.Global.Def;
using KemoCard.Mod.Global.Ui;
using KemoCard.Mod.Global.Ui.Tip;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class CardSummaryBuilderTests
{
    private static string Tr(string key) => key switch
    {
        "UI_CARD_TIP_COST_SUFFIX" => "费",
        "UI_CARD_TIP_COST_SUFFIX_X" => "费",
        "UI_CARD_TIP_EXCLUSIVE_PREFIX" => "专属于此角色：",
        "UI_ELEMENT_RED" => "红",
        "UI_ELEMENT_BLUE" => "蓝",
        "UI_ROLE_ATTACK" => "主攻",
        "card.strike.name" => "打击",
        "char.chalux.name" => "克鲁克斯",
        "d1" => "造成 6 点伤害。",
        "d2" => "[url=kw:exhaust]消耗[/url]",
        _ => key,
    };

    [TestCase(ECostType.Energy, 3, "3费")]
    [TestCase(ECostType.X, 0, "X费")]
    [TestCase(ECostType.None, 5, "")]
    public void FormatCostForTip_formats_by_cost_type(ECostType costType, int cost, string expected)
    {
        Assert.That(CardUiDefinitions.FormatCostForTip(costType, cost, Tr), Is.EqualTo(expected));
    }

    [Test]
    public void TryGetCostTipSuffixKey_unknown_falls_back_to_normal()
    {
        Assert.That(CardUiDefinitions.TryGetCostTipSuffixKey(ECostType.Health, out var key), Is.True);
        Assert.That(key, Is.EqualTo("UI_CARD_TIP_COST_SUFFIX"));
    }

    [Test]
    public void StripRichText_removes_bbcode_keeps_inner()
    {
        Assert.That(
            CardSummaryBuilder.StripRichText("造成[url=kw:exhaust]消耗[/url]伤害"),
            Is.EqualTo("造成消耗伤害"));
    }

    [TestCase("己方全体2回合[+6攻击，充能球伤害+25%]。", "己方全体2回合[+6攻击，充能球伤害+25%]。")]
    [TestCase("all allies gain [Attack +6, Charge Orb damage +30%] for 2 turns.", "all allies gain [Attack +6, Charge Orb damage +30%] for 2 turns.")]
    [TestCase("[1星] 被动", "[1星] 被动")]
    [TestCase("[Ready]", "[Ready]")]
    public void StripRichText_preserves_literal_bracketed_prose(string input, string expected)
    {
        Assert.That(CardSummaryBuilder.StripRichText(input), Is.EqualTo(expected));
    }

    [TestCase("[b]粗体[/b]", "粗体")]
    [TestCase("[color=#888888]灰色[/color]", "灰色")]
    [TestCase("[font_size=16]标题[/font_size]", "标题")]
    [TestCase("造成[url=kw:exhaust]消耗[/url]伤害", "造成消耗伤害")]
    [TestCase("[wave amp=50 freq=2]波动[/wave]", "波动")]
    public void StripRichText_strips_known_bbcode_tags(string input, string expected)
    {
        Assert.That(CardSummaryBuilder.StripRichText(input), Is.EqualTo(expected));
    }

    [Test]
    public void StripRichText_unescapes_lb_and_rb()
    {
        Assert.That(
            CardSummaryBuilder.StripRichText("[lb]示例[rb]"),
            Is.EqualTo("[示例]"));
    }

    [Test]
    public void Build_formats_meta_effect_and_exclusive_lines()
    {
        var card = new CardDto
        {
            Id = "strike",
            DisplayNameId = "card.strike.name",
            CostType = ECostType.Energy,
            Cost = 3,
            Element = (int)EElement.Red,
            Role = ERole.Attack,
            IsExclusive = true,
            SkillRefs = [new SkillRefDto { SkillId = "s1" }],
        };

        var tip = CardSummaryBuilder.Build(
            card,
            id => id == "s1" ? new SkillDto { Id = "s1", DescId = "d1" } : null,
            Tr,
            cardId => cardId == "strike" ? "可萝" : null);

        Assert.That(tip.Title, Is.EqualTo("打击"));
        Assert.That(tip.Body, Is.EqualTo("3费 红 主攻\n造成 6 点伤害。\n专属于此角色：可萝"));
    }

    [Test]
    public void Build_omits_exclusive_when_resolver_returns_null()
    {
        var card = new CardDto
        {
            DisplayNameId = "card.strike.name",
            CostType = ECostType.X,
            Cost = 0,
            Element = 0,
            Role = ERole.None,
            IsExclusive = false,
            SkillRefs = [new SkillRefDto { SkillId = "s1" }],
        };

        var tip = CardSummaryBuilder.Build(
            card,
            id => id == "s1" ? new SkillDto { Id = "s1", DescId = "d1" } : null,
            Tr,
            _ => null);

        Assert.That(tip.Title, Is.EqualTo("打击"));
        Assert.That(tip.Body, Is.EqualTo("X费\n造成 6 点伤害。"));
    }

    [Test]
    public void Build_strips_bbcode_in_effect()
    {
        var card = new CardDto
        {
            DisplayNameId = "card.strike.name",
            CostType = ECostType.None,
            SkillRefs = [new SkillRefDto { SkillId = "s2" }],
        };

        var tip = CardSummaryBuilder.Build(
            card,
            id => id == "s2" ? new SkillDto { Id = "s2", DescId = "d2" } : null,
            Tr,
            _ => null);

        Assert.That(tip.Body, Is.EqualTo("消耗"));
    }

    [Test]
    public void BuildWithRaw_reuses_raw_description_for_keyword_tips()
    {
        var card = new CardDto
        {
            DisplayNameId = "card.strike.name",
            CostType = ECostType.None,
            SkillRefs = [new SkillRefDto { SkillId = "s2" }],
        };

        var tip = CardSummaryBuilder.BuildWithRaw(
            card,
            id => id == "s2" ? new SkillDto { Id = "s2", DescId = "d2" } : null,
            Tr,
            _ => null,
            out var rawDesc);

        Assert.That(tip.Body, Is.EqualTo("消耗"));
        Assert.That(rawDesc, Is.EqualTo("[url=kw:exhaust]消耗[/url]"));
    }

    /// <summary>专属卡归属角色反查（卡面 tip 与战斗界面的已标记卡图标共用）。</summary>
    [Test]
    public void ResolveExclusiveCharacterName_finds_owner_and_falls_back_to_null()
    {
        var store = new GameDefinitionStore();
        store.CharactersMutable["chalux"] = new CharacterDto
        {
            Id = "chalux",
            DisplayNameId = "char.chalux.name",
            Cards = ["chalux_orca_ice_rush"],
        };
        store.CharactersMutable["nameless"] = new CharacterDto
        {
            Id = "nameless",
            Cards = ["mystery_card"],
        };

        Assert.That(
            CardSummaryBuilder.ResolveExclusiveCharacterName(store, "chalux_orca_ice_rush", Tr),
            Is.EqualTo("克鲁克斯"));
        Assert.That(
            CardSummaryBuilder.ResolveExclusiveCharacterName(store, "mystery_card", Tr),
            Is.Null,
            "角色没有 displayNameId → null");
        Assert.That(
            CardSummaryBuilder.ResolveExclusiveCharacterName(store, "card.unknown", Tr),
            Is.Null);
    }

    [Test]
    public void GlacialDragonMight_keyword_keeps_square_brackets_and_resolves_tip()
    {
        const string rawDesc = "自身获得1层[url=kw:glacial_dragon_might][极寒龙威][/url]。";

        Assert.That(
            CardSummaryBuilder.StripRichText(rawDesc),
            Is.EqualTo("自身获得1层[极寒龙威]。"));

        var catalog = new KeywordCatalog();
        BuiltinKeywords.RegisterAll(catalog);
        var tips = KeywordTipService.BuildKeywordEffectTips(
            rawDesc,
            catalog,
            key => key switch
            {
                "KW_GLACIAL_DRAGON_MIGHT_TITLE" => "极寒龙威",
                "KW_GLACIAL_DRAGON_MIGHT_DESC" => "每层+2攻击",
                _ => key,
            });

        Assert.That(tips, Has.Count.EqualTo(1));
        Assert.That(tips[0].Title, Is.EqualTo("极寒龙威"));
        Assert.That(tips[0].Desc, Is.EqualTo("每层+2攻击"));
    }
}