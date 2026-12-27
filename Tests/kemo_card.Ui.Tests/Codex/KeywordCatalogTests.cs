using KemoCard.Domain.Content.Keywords;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class KeywordCatalogTests
{
    [Test]
    public void Register_then_TryGet_returns_entry()
    {
        var catalog = new KeywordCatalog();
        catalog.Register(new KeywordEntry("exhaust", "KW_EXHAUST_TITLE", "KW_EXHAUST_DESC"));
        Assert.That(catalog.TryGet("exhaust", out var e), Is.True);
        Assert.That(e!.TitleKey, Is.EqualTo("KW_EXHAUST_TITLE"));
    }

    [Test]
    public void Register_same_id_overwrites()
    {
        var catalog = new KeywordCatalog();
        catalog.Register(new KeywordEntry("exhaust", "A", "B"));
        catalog.Register(new KeywordEntry("exhaust", "C", "D"));
        Assert.That(catalog.TryGet("exhaust", out var e), Is.True);
        Assert.That(e!.TitleKey, Is.EqualTo("C"));
        Assert.That(e.DescKey, Is.EqualTo("D"));
    }

    [Test]
    public void Register_same_id_invokes_warning_handler()
    {
        var catalog = new KeywordCatalog();
        string? warned = null;
        catalog.WarningHandler = msg => warned = msg;
        catalog.Register(new KeywordEntry("exhaust", "A", "B"));
        catalog.Register(new KeywordEntry("exhaust", "C", "D"));
        Assert.That(warned, Is.Not.Null);
        Assert.That(warned, Does.Contain("exhaust"));
    }

    [Test]
    public void Unregister_and_Clear_remove_entries()
    {
        var catalog = new KeywordCatalog();
        catalog.Register(new KeywordEntry("retain", "T", "D"));
        catalog.Unregister("retain");
        Assert.That(catalog.TryGet("retain", out _), Is.False);

        catalog.Register(new KeywordEntry("a", "t", "d"));
        catalog.Clear();
        Assert.That(catalog.TryGet("a", out _), Is.False);
    }

    [Test]
    public void TryRegister_does_not_overwrite_existing_entry_or_warn()
    {
        var catalog = new KeywordCatalog();
        string? warned = null;
        catalog.WarningHandler = msg => warned = msg;
        catalog.Register(new KeywordEntry("exhaust", "A", "B"));

        Assert.That(catalog.TryRegister(new KeywordEntry("exhaust", "C", "D")), Is.False);
        Assert.That(catalog.TryGet("exhaust", out var entry), Is.True);
        Assert.That(entry!.TitleKey, Is.EqualTo("A"));
        Assert.That(warned, Is.Null);
        Assert.That(catalog.TryRegister(new KeywordEntry("new_kw", "N", "ND")), Is.True);
    }

    [Test]
    public void Entries_returns_cached_snapshot_and_invalidates_on_mutation()
    {
        var catalog = new KeywordCatalog();
        catalog.Register(new KeywordEntry("a", "A", "AD"));

        var first = catalog.Entries;
        Assert.That(catalog.Entries, Is.SameAs(first));
        catalog.Register(new KeywordEntry("b", "B", "BD"));
        Assert.That(catalog.Entries, Is.Not.SameAs(first));
        Assert.That(catalog.Entries.Select(entry => entry.Id), Is.EqualTo(new[] { "a", "b" }));
    }
}

[TestFixture]
public sealed class KeywordTextFormatterTests
{
    [Test]
    public void ApplyParams_replaces_named_placeholders()
    {
        var text = KeywordTextFormatter.ApplyParams(
            "造成 {amount} 点伤害",
            new Dictionary<string, string> { ["amount"] = "5" });
        Assert.That(text, Is.EqualTo("造成 5 点伤害"));
    }

    [Test]
    public void ApplyParams_missing_keeps_placeholder()
    {
        var text = KeywordTextFormatter.ApplyParams(
            "造成 {amount} 点伤害",
            new Dictionary<string, string>());
        Assert.That(text, Is.EqualTo("造成 {amount} 点伤害"));
    }

    [Test]
    public void ApplyParams_null_or_empty_params_keeps_text()
    {
        Assert.That(KeywordTextFormatter.ApplyParams("无参数", null), Is.EqualTo("无参数"));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("没有任何标记的普通描述。")]
    public void ExtractKeywordIds_without_markup_returns_empty(string? text)
    {
        Assert.That(KeywordTextFormatter.ExtractKeywordIds(text), Is.Empty);
    }

    [Test]
    public void ExtractKeywordIds_returns_ids_in_order_and_dedupes()
    {
        const string text =
            "受 [url=kw:hand_slot_damage]手牌槽伤害[/url] 影响，并计入 [url=kw:chain]连携[/url]；"
            + "再次出现 [url=kw:hand_slot_damage]手牌槽伤害[/url] 时不再重复。";

        Assert.That(
            KeywordTextFormatter.ExtractKeywordIds(text),
            Is.EqualTo(new[] { "hand_slot_damage", "chain" }));
    }

    [Test]
    public void ExtractKeywordIds_ignores_non_keyword_urls_and_placeholders()
    {
        const string text = "[url=https://example.com]外链[/url] {percent} [url=kw:seal]封印[/url]";

        Assert.That(KeywordTextFormatter.ExtractKeywordIds(text), Is.EqualTo(new[] { "seal" }));
    }

    [Test]
    public void ExtractKeywordIds_accepts_dotted_and_hyphenated_ids()
    {
        const string text =
            "[url=kw:trait.follow_up]追打[/url] [url=kw:debuff.weak]虚弱[/url] [url=kw:slot-charge]充能[/url]";

        Assert.That(
            KeywordTextFormatter.ExtractKeywordIds(text),
            Is.EqualTo(new[] { "trait.follow_up", "debuff.weak", "slot-charge" }));
    }
}