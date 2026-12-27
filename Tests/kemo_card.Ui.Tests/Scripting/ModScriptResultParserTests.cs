using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class ModScriptResultParserTests
{
    [Test]
    public void ProposedEffects_accepts_empty_managed_array()
    {
        var raw = new Dictionary<string, object> { ["proposedEffects"] = new List<object>() };

        var ok = ModScriptResultParser.TryParseProposedEffects(raw, out var effects, out var error);

        Assert.That(ok, Is.True, error);
        Assert.That(effects, Is.Empty);
    }

    [Test]
    public void ProposedEffects_preserves_params_and_extended_reference_fields()
    {
        var raw = new Dictionary<string, object>
        {
            ["proposedEffects"] = new List<object>
            {
                new Dictionary<string, object>
                {
                    ["kind"] = "Damage",
                    ["params"] = new Dictionary<string, object> { ["amount"] = 5 },
                },
                new Dictionary<string, object>
                {
                    ["effectId"] = "fx_a",
                    ["params"] = new Dictionary<string, object> { ["percent"] = 25 },
                },
                new Dictionary<string, object>
                {
                    ["actionId"] = "act_a",
                    ["scriptPath"] = "effects/other.js",
                    ["scriptEntry"] = "run",
                },
            },
        };

        var ok = ModScriptResultParser.TryParseProposedEffects(raw, out var effects, out var error);

        Assert.That(ok, Is.True, error);
        Assert.That(effects, Has.Count.EqualTo(3));
        Assert.That(((Dictionary<string, object>)effects[0]["params"])["amount"], Is.EqualTo(5));
        Assert.That(effects[1]["effectId"], Is.EqualTo("fx_a"));
        Assert.That(effects[1].ContainsKey("kind"), Is.False);
        Assert.That(effects[2]["actionId"], Is.EqualTo("act_a"));
        Assert.That(effects[2]["scriptPath"], Is.EqualTo("effects/other.js"));
        Assert.That(effects[2]["scriptEntry"], Is.EqualTo("run"));
    }

    [TestCase("missing discriminator", true)]
    [TestCase("wrong params", false)]
    public void ProposedEffects_rejects_invalid_items(string variant, bool missingDiscriminator)
    {
        Dictionary<string, object> item;
        if (missingDiscriminator)
        {
            item = new Dictionary<string, object> { ["params"] = new Dictionary<string, object>() };
        }
        else
        {
            item = new Dictionary<string, object>
            {
                ["kind"] = "Damage",
                ["params"] = new List<object> { "not-an-object" },
            };
        }

        var raw = new Dictionary<string, object> { ["proposedEffects"] = new List<object> { item } };

        Assert.That(ModScriptResultParser.TryParseProposedEffects(raw, out _, out var error), Is.False);
        Assert.That(error, Is.Not.Null.And.Not.Empty, variant);
    }

    [Test]
    public void StoryOptions_accepts_empty_and_parses_next()
    {
        var empty = new Dictionary<string, object> { ["options"] = new List<object>() };
        Assert.That(ModScriptResultParser.TryParseStoryOptions(empty, out var noOptions, out var error),
            Is.True, error);
        Assert.That(noOptions, Is.Empty);

        var withNext = new Dictionary<string, object>
        {
            ["options"] = new List<object>
            {
                new Dictionary<string, object>
                {
                    ["optionId"] = "o1",
                    ["labelId"] = "L1",
                    ["next"] = new Dictionary<string, object> { ["nodeType"] = "battle", ["nodeId"] = "b1" },
                },
            },
        };
        Assert.That(ModScriptResultParser.TryParseStoryOptions(withNext, out var options, out error),
            Is.True, error);
        Assert.That(options, Has.Count.EqualTo(1));
        Assert.That(options[0], Is.EqualTo(new StoryScriptOption("o1", "L1", "battle", "b1")));
    }

    [Test]
    public void EnemyAi_weights_reject_bad_values_without_throwing()
    {
        var invalidWeights = new object[]
        {
            double.NaN,
            double.PositiveInfinity,
            double.NegativeInfinity,
            9e20,
            2.5,
            "abc",
        };

        foreach (var invalid in invalidWeights)
        {
            var raw = new Dictionary<string, object>
            {
                ["weights"] = new Dictionary<string, object> { ["skill_a"] = invalid },
            };

            Assert.That(
                ModScriptResultParser.TryParseEnemyAiResult(raw, out var result, out var error),
                Is.False,
                $"weight {invalid} 应被拒绝");
            Assert.That(error, Does.Contain("weights"));
            Assert.That(result.Weights, Is.Null);
        }
    }

    [Test]
    public void EnemyAi_weights_accepts_integral_and_invariant_string_values()
    {
        var raw = new Dictionary<string, object>
        {
            ["weights"] = new Dictionary<string, object>
            {
                ["skill_a"] = 2,
                ["skill_b"] = "3",
            },
        };

        Assert.That(ModScriptResultParser.TryParseEnemyAiResult(raw, out var result, out var error),
            Is.True, error);
        Assert.That(result.Weights, Is.Not.Null);
        Assert.That(result.Weights!["skill_a"], Is.EqualTo(2));
        Assert.That(result.Weights["skill_b"], Is.EqualTo(3));
    }

    [Test]
    public void Event_and_battle_results_parse_empty_and_non_empty_arrays()
    {
        var eventRaw = new Dictionary<string, object>
        {
            ["pages"] = new List<object> { "p1", "p2" },
            ["options"] = new List<object>
            {
                new Dictionary<string, object> { ["optionId"] = "o1", ["labelId"] = "L1" },
            },
        };
        Assert.That(ModScriptResultParser.TryParseEventResult(eventRaw, out var eventResult, out var error),
            Is.True, error);
        Assert.That(eventResult.Pages, Is.EqualTo(new[] { "p1", "p2" }));
        Assert.That(eventResult.Options, Has.Count.EqualTo(1));

        var battleRaw = new Dictionary<string, object>
        {
            ["phase"] = "win",
            ["hooks"] = new List<object>(),
        };
        Assert.That(ModScriptResultParser.TryParseBattleResult(battleRaw, out var battleResult, out error),
            Is.True, error);
        Assert.That(battleResult.Phase, Is.EqualTo("win"));
        Assert.That(battleResult.Hooks, Is.Empty);
    }
}
