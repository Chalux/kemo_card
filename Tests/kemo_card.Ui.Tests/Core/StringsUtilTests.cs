using KemoCard.Frame.Locale;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class StringsUtilTests
{
    [TestCase(0, "zh_CN", "0")]
    [TestCase(9999, "zh_CN", "9999")]
    [TestCase(10000, "zh_CN", "1万")]
    [TestCase(12345, "zh-CN", "1.23万")]
    [TestCase(-12500, "zh", "-1.25万")]
    [TestCase(99_999_999, "zh_CN", "9999.99万")]
    [TestCase(100_000_000, "zh_CN", "1亿")]
    [TestCase(100_000_000, "zh-Hant", "1億")]
    [TestCase(100_000_000, "zh_TW.UTF-8", "1億")]
    [TestCase(100_000_000, "zh_CN.UTF-8", "1亿")]
    [TestCase(12.5, "en", "12.5")]
    [TestCase(999, "en", "999")]
    [TestCase(1000, "en", "1k")]
    [TestCase(10000, "en_US", "10k")]
    [TestCase(1_000_000, "en-GB", "1m")]
    [TestCase(100_000_000, "en", "100m")]
    [TestCase(1_250_000_000, "en", "1.25b")]
    [TestCase(double.NaN, "en", "0")]
    [TestCase(-0.001, "en", "0")]
    [TestCase(-0.001, "zh_CN", "0")]
    [TestCase(1500, null, "1.5k")]
    [TestCase(1500, "", "1.5k")]
    public void Formats_battle_values(double value, string? locale, string expected) =>
        Assert.That(StringsUtil.FormatNumber(value, locale), Is.EqualTo(expected));

    [Test]
    public void Formats_with_explicit_decimals_and_rejects_invalid_precision()
    {
        Assert.That(StringsUtil.FormatNumber(12345, "zh_CN", 0), Is.EqualTo("1万"));
        Assert.That(StringsUtil.FormatNumber(12345, "zh_CN", 1), Is.EqualTo("1.2万"));
        Assert.Throws<ArgumentOutOfRangeException>(() => StringsUtil.FormatNumber(10, "en", 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => StringsUtil.FormatNumber(10, "en", -1));
    }

    [Test]
    public void Truncates_toward_zero_in_below_step_branch()
    {
        Assert.That(StringsUtil.FormatNumber(999.999, "en", 2), Is.EqualTo("999.99"));
        Assert.That(StringsUtil.FormatNumber(999.999, "en", 0), Is.EqualTo("999"));
        Assert.That(StringsUtil.FormatNumber(-999.999, "en", 2), Is.EqualTo("-999.99"));
        Assert.That(StringsUtil.FormatNumber(0.009, "en", 2), Is.EqualTo("0"));
        Assert.That(StringsUtil.FormatNumber(0.29, "en", 2), Is.EqualTo("0.29"));
        Assert.That(StringsUtil.FormatNumber(9999.999, "en", 2), Is.EqualTo("9.99k"));
    }
}
