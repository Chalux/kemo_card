using System.Linq;
using KemoCard.Frame.Locale;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class LocaleRegistryTests
{
    [SetUp]
    public void SetUp() => LocaleRegistry.ResetToBuiltinsForTests();

    [TearDown]
    public void TearDown() => LocaleRegistry.ResetToBuiltinsForTests();

    [Test]
    public void Builtins_zh_and_en()
    {
        Assert.That(LocaleRegistry.All.Select(e => e.Code), Is.EqualTo(new[] { "zh_CN", "en" }));
    }

    [Test]
    public void Register_appends_locale()
    {
        LocaleRegistry.Register(new LocaleEntry("ja", "UI_LOCALE_JA"));
        Assert.That(LocaleRegistry.TryGet("ja", out var e), Is.True);
        Assert.That(e.DisplayNameKey, Is.EqualTo("UI_LOCALE_JA"));
    }

    [Test]
    public void Register_rejects_blank_fields_and_TryGet_guards_blank_code()
    {
        Assert.Throws<System.ArgumentException>(() => LocaleRegistry.Register(new LocaleEntry(" ", "UI_LOCALE_X")));
        Assert.Throws<System.ArgumentException>(() => LocaleRegistry.Register(new LocaleEntry("ja", " ")));
        Assert.That(LocaleRegistry.TryGet(" ", out _), Is.False);
        Assert.That(LocaleRegistry.TryGet("", out _), Is.False);
    }
}