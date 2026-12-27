using System.Text.Json;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content.Definitions;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class FlagsEnumJsonConverterTests
{
    private static JsonSerializerOptions Opts()
    {
        var o = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        o.Converters.Add(new FlagsEnumJsonConverter<ERace>());
        return o;
    }

    private sealed class Wrap
    {
        public ERace Race { get; init; }
    }

    [Test]
    public void Deserialize_single_string()
    {
        var w = JsonSerializer.Deserialize<Wrap>("""{"race":"Human"}""", Opts());
        Assert.That(w!.Race, Is.EqualTo(ERace.Human));
    }

    [Test]
    public void Deserialize_string_array_ors_flags()
    {
        var w = JsonSerializer.Deserialize<Wrap>("""{"race":["Human","Animal"]}""", Opts());
        Assert.That(w!.Race, Is.EqualTo(ERace.Human | ERace.Animal));
    }

    [TestCase("999")]
    [TestCase("1")]
    [TestCase("-1")]
    public void Deserialize_rejects_undefined_numeric_flag_values(string raw)
    {
        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<Wrap>($$"""{"race":"{{raw}}"}""", Opts()));
    }

    [Test]
    public void ContentDefinitionJson_rejects_numeric_string_enum_values()
    {
        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<CardDto>(
                """{"costType":"999"}""",
                ContentDefinitionJson.Options));
    }

    [Test]
    public void DamageTypeParser_rejects_undefined_numeric_enum_values()
    {
        Assert.That(DamageTypeParser.TryParse("999", null, out _, out _), Is.False);
        Assert.That(DamageTypeParser.TryParse("Physical", "999", out _, out _), Is.False);
        Assert.That(DamageTypeParser.TryParse("Physical", "Red", out var spec, out _), Is.True);
        Assert.That(spec, Is.EqualTo(new DamageTypeSpec(EDamageKind.Physical, EElement.Red)));
    }
}