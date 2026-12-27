using KemoCard.Frame.Condition;
using KemoCard.Domain.Condition;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Condition;

[TestFixture]
public sealed class CombatCondContextDefaultsTests
{
    private sealed class MinimalContext : ICombatCondContext
    {
        public int TurnNumber => 0;

        public int TurnsIntoWave => 0;

        public int SourceCharacterIndex => 0;

        public int SubjectElementFlags => 0;

        public int SubjectRaceFlags => 0;

        public int CountCardsPlayedThisTurn(int characterIndex, int elementFlags) => 3;

        public int CountChainParticipants(int elementFlags) => 0;

        public int CountPartyIdentityMatches(int elementFlags, int raceFlags, bool matchAll) => 0;

        public bool OrbTriggeredInBatch(int elementMask, string? orbTypeId) => false;

        public bool SubjectTookDamageLastTurn() => false;

        public bool HasChargePeg => true;
    }

    [Test]
    public void Extended_card_played_count_only_falls_back_for_empty_filters()
    {
        ICombatCondContext ctx = new MinimalContext();
        Assert.That(ctx.CountCardsPlayedThisTurn(0, 0, 0, false, false), Is.EqualTo(3));
        Assert.That(ctx.CountCardsPlayedThisTurn(0, 0, 0, false, false, matchAll: true), Is.EqualTo(3));

        Assert.That(ctx.CountCardsPlayedThisTurn(0, 0, 1, false, false), Is.EqualTo(0));
        Assert.That(ctx.CountCardsPlayedThisTurn(0, 0, 0, true, false), Is.EqualTo(0));
        Assert.That(ctx.CountCardsPlayedThisTurn(0, 0, 0, false, true), Is.EqualTo(0));
    }

    [Test]
    public void HasChargePegMatching_only_ignores_empty_prefix()
    {
        ICombatCondContext ctx = new MinimalContext();
        Assert.That(ctx.HasChargePegMatching(null), Is.True);
        Assert.That(ctx.HasChargePegMatching(""), Is.True);
        Assert.That(ctx.HasChargePegMatching("  "), Is.True);
        Assert.That(ctx.HasChargePegMatching("charge_"), Is.False);
    }
}
