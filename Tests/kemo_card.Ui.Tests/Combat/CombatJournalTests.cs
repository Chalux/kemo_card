using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// 战斗日志 / 统计聚合：<see cref="CombatJournal"/> 由 <see cref="CombatPresentationLog"/> 同步驱动，
/// 不受界面 Drain 影响；统计口径覆盖伤害占比、治疗、出牌、回合、击败与承伤。
/// </summary>
[TestFixture]
public sealed class CombatJournalTests
{
    private static readonly IReadOnlyList<CombatTargetRef> Enemy0 = [new CombatTargetRef(ECombatSide.Enemy, 0)];

    [Test]
    public void Journal_captures_card_play_and_damage_after_presentation_log_is_drained()
    {
        using var sim = CombatSimulationTestBuilder.PlayerPhaseWithHand(cost: 1, energy: 5, handSize: 1);
        var enemy = sim.EnemyTeam.Enemies[0];
        var hpBefore = enemy.CurrentHp;
        var entryCountBefore = sim.Journal.Entries.Count;

        Assert.That(sim.TryApply(new PlayCardCommand(0, 0, Enemy0)).Success, Is.True);
        sim.Presentation.Drain();

        var entries = sim.Journal.Entries.Skip(entryCountBefore).ToList();
        var played = entries.OfType<CardPlayedJournalEntry>().Single();
        Assert.That(played.CharacterIndex, Is.Zero);
        Assert.That(played.CardId, Is.EqualTo(CombatSimulationTestBuilder.MarkableCardId));

        var damage = entries.OfType<DamageJournalEntry>().First();
        Assert.That(damage.Amount, Is.GreaterThan(0f));
        Assert.That(damage.Amount, Is.EqualTo(hpBefore - enemy.CurrentHp).Within(0.001f));
        Assert.That(damage.Source.Side, Is.EqualTo(ECombatSide.Player));
        Assert.That(damage.Target.Side, Is.EqualTo(ECombatSide.Enemy));

        var stats = sim.Journal.Stats;
        Assert.That(stats.TotalDamageDealt, Is.EqualTo(damage.Amount).Within(0.001f));
        Assert.That(stats.Characters[0].DamageDealt, Is.EqualTo(damage.Amount).Within(0.001f));
        Assert.That(stats.GetDamageShare(0), Is.EqualTo(1f).Within(0.001f));
        Assert.That(stats.CardsPlayed, Is.EqualTo(1));
        Assert.That(stats.Characters[0].CardsPlayed, Is.EqualTo(1));
    }

    [Test]
    public void Stats_track_damage_share_healing_turns_orbs_and_damage_taken()
    {
        using var sim = CombatSimulationTestBuilder.PlayerPhaseWithHand(characterCount: 3);
        var journal = sim.Journal;
        var stats = journal.Stats;

        journal.Record(
            new DamageDealtEvent(CombatTestHelper.Player(0), CombatTestHelper.Enemy(0), 30f,
                EDamageKind.Physical, EElement.Red, null, 70, 100, true),
            sim);
        journal.Record(
            new DamageDealtEvent(CombatTestHelper.Player(1), CombatTestHelper.Enemy(0), 10f,
                EDamageKind.Elemental, EElement.Blue, null, 60, 100, true),
            sim);
        journal.Record(
            new DamageDealtEvent(CombatTargetRef.PlayerTeam, CombatTestHelper.Enemy(0), 10f,
                EDamageKind.Physical, EElement.None, null, 50, 100, true),
            sim);
        journal.Record(
            new DamageDealtEvent(CombatTestHelper.Enemy(0), CombatTargetRef.PlayerTeam, 12f,
                EDamageKind.Elemental, EElement.None, null, 88, 100, true),
            sim);
        journal.Record(new HealedEvent(CombatTestHelper.Player(2), CombatTargetRef.PlayerTeam, 25f, 100, 100), sim);
        journal.Record(new CardSettleStartedEvent(1, 0, "card.test", Enemy0), sim);
        journal.Record(new PhaseChangedEvent(ECombatPhase.Enemy, ECombatPhase.Player, 3), sim);
        journal.Record(new OrbsTriggeredEvent(["orb.a", "orb.b"], Automatic: true), sim);

        Assert.That(stats.TotalDamageDealt, Is.EqualTo(50f).Within(0.001f));
        Assert.That(stats.PhysicalDamageDealt, Is.EqualTo(40f).Within(0.001f));
        Assert.That(stats.ElementalDamageDealt, Is.EqualTo(10f).Within(0.001f));
        Assert.That(stats.GetDamageShare(0), Is.EqualTo(0.6f).Within(0.001f));
        Assert.That(stats.GetDamageShare(1), Is.EqualTo(0.2f).Within(0.001f));
        Assert.That(stats.GetDamageShare(2), Is.Zero);
        Assert.That(stats.Team.DamageDealt, Is.EqualTo(10f).Within(0.001f));
        Assert.That(stats.TeamDamageShare, Is.EqualTo(0.2f).Within(0.001f));
        Assert.That(stats.Characters[0].DamageDealt, Is.EqualTo(30f).Within(0.001f));

        Assert.That(stats.TotalHealingDone, Is.EqualTo(25f).Within(0.001f));
        Assert.That(stats.Characters[2].HealingDone, Is.EqualTo(25f).Within(0.001f));
        Assert.That(stats.TotalDamageTaken, Is.EqualTo(12f).Within(0.001f));

        Assert.That(stats.CardsPlayed, Is.EqualTo(1));
        Assert.That(stats.Characters[1].CardsPlayed, Is.EqualTo(1));
        Assert.That(stats.Turns, Is.EqualTo(3));
        Assert.That(stats.OrbsTriggered, Is.EqualTo(2));

        Assert.That(journal.Entries.OfType<DamageJournalEntry>().Count(), Is.EqualTo(4));
        Assert.That(journal.Entries.OfType<HealJournalEntry>().Single().Amount, Is.EqualTo(25f));
        Assert.That(journal.Entries.OfType<TurnStartedJournalEntry>().Single().TurnNumber, Is.EqualTo(3));
    }

    [Test]
    public void Enemy_defeat_is_counted_once_and_reset_on_next_wave()
    {
        using var sim = CombatSimulationTestBuilder.PlayerPhaseWithHand();
        var journal = sim.Journal;
        var stats = journal.Stats;

        journal.Record(
            new DamageDealtEvent(CombatTestHelper.Player(0), CombatTestHelper.Enemy(0), 50f,
                EDamageKind.Physical, EElement.None, null, 0, 50, TargetAlive: false),
            sim);
        journal.Record(
            new DamageDealtEvent(CombatTestHelper.Player(0), CombatTestHelper.Enemy(0), 5f,
                EDamageKind.Physical, EElement.None, null, 0, 50, TargetAlive: false),
            sim);

        Assert.That(stats.EnemiesDefeated, Is.EqualTo(1));
        Assert.That(journal.Entries.OfType<EnemyDefeatedJournalEntry>().Count(), Is.EqualTo(1));

        journal.Record(new WaveStartedEvent(1), sim);
        journal.Record(
            new DamageDealtEvent(CombatTestHelper.Player(0), CombatTestHelper.Enemy(0), 50f,
                EDamageKind.Physical, EElement.None, null, 0, 50, TargetAlive: false),
            sim);

        Assert.That(stats.EnemiesDefeated, Is.EqualTo(2), "新波同下标敌人的击杀应重新计数");
        Assert.That(journal.Entries.OfType<EnemyDefeatedJournalEntry>().Count(), Is.EqualTo(2));
    }

    [Test]
    public void Presentation_log_observer_receives_events_before_drain()
    {
        var observed = new List<CombatPresentationEvent>();
        var log = new CombatPresentationLog(observed.Add);

        log.Emit(new BattleStartedEvent());
        Assert.That(observed, Has.Count.EqualTo(1));

        log.Drain();
        Assert.That(observed, Has.Count.EqualTo(1), "Drain 只清空待播放队列，不影响同步观察者");
        Assert.That(log.Count, Is.Zero);
    }
}
