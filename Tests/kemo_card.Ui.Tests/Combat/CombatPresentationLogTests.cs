using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Orbs;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// 战斗规格 §16 表现事件流：逻辑只在编排层记录值事件，界面 Drain 后播放。
/// 守卫事件顺序与载荷（hpAfter / 槽位索引 / 相位），以及 Drain 语义。
/// </summary>
[TestFixture]
public sealed class CombatPresentationLogTests
{
    private static readonly IReadOnlyList<CombatTargetRef> Enemy0 = [new CombatTargetRef(ECombatSide.Enemy, 0)];

    [Test]
    public void Log_emit_and_drain_round_trip()
    {
        var log = new CombatPresentationLog();
        Assert.That(log.Count, Is.Zero);
        Assert.That(log.Drain(), Is.Empty);

        log.Emit(new BattleStartedEvent());
        log.Emit(new WaveStartedEvent(1));
        Assert.That(log.Count, Is.EqualTo(2));

        var drained = log.Drain();
        Assert.That(drained, Has.Count.EqualTo(2));
        Assert.That(drained[0], Is.TypeOf<BattleStartedEvent>());
        Assert.That(drained[1], Is.EqualTo(new WaveStartedEvent(1)));
        Assert.That(log.Count, Is.Zero, "Drain 后清空");
        Assert.That(log.Drain(), Is.Empty);
    }

    [Test]
    public void PlayCard_emits_the_owners_energy_change()
    {
        using var sim = CombatSimulationTestBuilder.PlayerPhaseWithHand(cost: 2, energy: 5);
        sim.Presentation.Clear();

        var result = sim.TryApply(new PlayCardCommand(0, 0, Enemy0));

        Assert.That(result.Success, Is.True, result.Error);
        var events = sim.Presentation.Drain();
        Assert.That(events.OfType<EnergyChangedEvent>().Single(), Is.EqualTo(new EnergyChangedEvent(0, Current: 5, Available: 3, Max: 5)));
    }

    [Test]
    public void Immediate_play_emits_card_removal_and_damage_in_order()
    {
        using var sim = CombatSimulationTestBuilder.PlayerPhaseWithHand(cost: 1, energy: 5, handSize: 1);
        var enemy = sim.EnemyTeam.Enemies[0];
        var hpBefore = enemy.CurrentHp;
        Assert.That(sim.TryApply(new PlayCardCommand(0, 0, Enemy0)).Success, Is.True);
        var events = sim.Presentation.Drain();

        var settleStart = events.OfType<CardSettleStartedEvent>().Single();
        Assert.That(settleStart.CharacterIndex, Is.Zero);
        Assert.That(settleStart.SlotIndex, Is.Zero);
        Assert.That(settleStart.CardId, Is.EqualTo(CombatSimulationTestBuilder.MarkableCardId));
        Assert.That(settleStart.Targets, Is.EqualTo(Enemy0));

        var damage = events.OfType<DamageDealtEvent>().First();
        Assert.That(damage.Target, Is.EqualTo(Enemy0[0]));
        Assert.That(damage.Source, Is.EqualTo(new CombatTargetRef(ECombatSide.Player, 0)));
        Assert.That(damage.Amount, Is.GreaterThan(0f));
        Assert.That(damage.TargetHpAfter, Is.LessThan(hpBefore));
        Assert.That(damage.TargetMaxHp, Is.EqualTo(enemy.MaxHp));
        Assert.That(damage.TargetAlive, Is.True);

        var settleEnd = events.OfType<CardSettleEndedEvent>().Single();
        var discard = events.OfType<CardDiscardedEvent>().Single(evt => evt.CharacterIndex == 0);
        Assert.That(discard.SlotIndex, Is.Zero);
        Assert.That(discard.Channel, Is.EqualTo(EDiscardChannel.CardExecution));

        var order = events.ToList();
        Assert.That(order.IndexOf(settleStart), Is.LessThan(order.IndexOf(damage)));
        Assert.That(order.IndexOf(damage), Is.LessThan(order.IndexOf(settleEnd)));
        Assert.That(order.IndexOf(discard), Is.LessThan(order.IndexOf(damage)));

        Assert.That(events.OfType<PhaseChangedEvent>(), Is.Empty);
    }

    [Test]
    public void AdvanceAutomaticPhases_runs_execution_and_enemy_phase_back_to_player()
    {
        using var sim = CombatSimulationTestBuilder.PlayerPhaseWithHand(cost: 1, energy: 5, handSize: 1);
        Assert.That(sim.TryApply(new PlayCardCommand(0, 0, Enemy0)).Success, Is.True);
        Assert.That(sim.TryApply(new EndTurnCommand()).Success, Is.True);
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Marble));
        MarblePhaseTests.ShootQueuedBalls(sim);
        sim.Presentation.Clear();

        sim.AdvanceAutomaticPhases();

        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Player), "执行 → 敌方 → 回到玩家阶段");
        Assert.That(sim.TurnNumber, Is.EqualTo(2));
        var phases = sim.Presentation.Drain().OfType<PhaseChangedEvent>().Select(evt => evt.To).ToList();
        Assert.That(phases, Is.EqualTo(new[] { ECombatPhase.Enemy, ECombatPhase.Player }));
    }

    [Test]
    public void Damage_event_reports_target_defeated()
    {
        using var sim = CombatSimulationTestBuilder.PlayerPhaseWithHand();
        var enemy = sim.EnemyTeam.Enemies[0];
        enemy.ApplyDamage(enemy.CurrentHp - 1);
        sim.Presentation.Clear();

        Assert.That(sim.TryApply(new PlayCardCommand(0, 0, Enemy0)).Success, Is.True);

        var damage = sim.Presentation.Drain().OfType<DamageDealtEvent>().First();
        Assert.That(damage.TargetHpAfter, Is.Zero);
        Assert.That(damage.TargetAlive, Is.False);
    }

    [Test]
    public void Orb_grant_and_trigger_emit_orb_events()
    {
        var registry = CombatTestHelper.CreateFullRegistry(orbs: new Dictionary<string, OrbTypeDto>(StringComparer.Ordinal)
        {
            [BuiltinOrbTypes.Blue] = new()
            {
                Id = BuiltinOrbTypes.Blue,
                DamageKind = EDamageKind.Elemental,
                Element = EElement.Blue,
                PerOrbAmount = 6f,
                AttackBonusScale = 1f,
            },
        });
        var characters = Enumerable.Range(0, 4)
            .Select(i => CharacterBattleInstance.CreateForTests(
                $"c{i}",
                new Dictionary<string, float>(StringComparer.Ordinal) { [AttributeIds.MaxHealth] = 10f }))
            .ToArray();
        using var sim = new CombatSimulation(
            new PlayerTeamState(characters, sharedMaxHp: 40),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: 200)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player);
        sim.Presentation.Clear();

        sim.Orbs.Grant(sim, BuiltinOrbTypes.Blue, producerIndex: 0, count: 4);
        var gained = sim.Presentation.Drain().OfType<OrbGainedEvent>().ToList();
        Assert.That(gained, Has.Count.EqualTo(4));
        Assert.That(gained.Select(evt => evt.QueueCount), Is.EqualTo(new[] { 1, 2, 3, 4 }));

        Assert.That(sim.TryApply(new TriggerOrbsCommand()).Success, Is.True);
        var triggered = sim.Presentation.Drain().OfType<OrbsTriggeredEvent>().Single();
        Assert.That(triggered.Automatic, Is.False);
        Assert.That(triggered.OrbTypeIds, Is.EqualTo(new[] { BuiltinOrbTypes.Blue, BuiltinOrbTypes.Blue, BuiltinOrbTypes.Blue, BuiltinOrbTypes.Blue }));
    }

    [TestCase(0f)]
    [TestCase(10f)]
    [TestCase(30f)]
    public void Enemy_hit_precedes_health_loss_even_when_fully_absorbed(float amount)
    {
        using var sim = CombatSimulationTestBuilder.PlayerPhaseWithHand();
        sim.PlayerTeam.Characters[2].Asc.SetBaseValue(AttributeIds.Shield, 20f);
        sim.Presentation.Clear();
        var target = new CombatTargetRef(ECombatSide.Player, 2);

        DamagePipeline.Settle(sim, new(ECombatSide.Enemy, 0), target, amount);

        var events = sim.Presentation.Drain();
        var hit = events.OfType<EnemyAttackHitEvent>().Single();
        Assert.That(hit, Is.EqualTo(new EnemyAttackHitEvent(0, target)));
        var damage = events.OfType<DamageDealtEvent>().SingleOrDefault();
        if (amount <= 20f)
            Assert.That(damage, Is.Null, "完全吸收仍播命中，但不伪造损血事件");
        else
        {
            Assert.That(damage, Is.Not.Null);
            Assert.That(events.ToList().IndexOf(hit), Is.LessThan(events.ToList().IndexOf(damage!)));
        }
    }

    [Test]
    public void Repeated_enemy_hits_keep_actual_targets_and_friendly_damage_has_no_enemy_hit()
    {
        using var sim = CombatSimulationTestBuilder.PlayerPhaseWithHand();
        sim.Presentation.Clear();
        foreach (var slot in new[] { 1, 3, 1 })
            DamagePipeline.Settle(sim, new(ECombatSide.Enemy, 0), new(ECombatSide.Player, slot), 1f);
        DamagePipeline.Settle(sim, new(ECombatSide.Player, 0), new(ECombatSide.Player, 0), 1f);
        DamagePipeline.Settle(sim, new(ECombatSide.Player, 0), new(ECombatSide.Enemy, 0), 1f);

        var hits = sim.Presentation.Drain().OfType<EnemyAttackHitEvent>().ToArray();
        Assert.That(hits.Select(hit => hit.Target.Index), Is.EqualTo(new[] { 1, 3, 1 }));
    }

    [Test]
    public void Emit_freezes_retained_orbs_and_marble_fx_lists()
    {
        var log = new CombatPresentationLog();
        var retained = new List<OrbInstance> { new("blue", 0), new("green", 1) };
        var hitPegIds = new List<string> { "p0" };

        log.Emit(new OrbsTriggeredEvent(["blue", "green"], Automatic: true, RetainedOrbs: retained));
        log.Emit(new MarbleFxEvent(new MarbleLaserFiredEvent(
            EMarbleLaserDirection.Top,
            EMarbleLaserWidth.Normal,
            MarbleColor.None,
            new MarbleVec(260f, 0f),
            new MarbleVec(260f, 640f),
            hitPegIds)));

        // 入队后调用方继续修改原可变列表不得污染日志内的事件。
        retained.Clear();
        hitPegIds.Clear();

        var drained = log.Drain();
        var orbEvent = drained.OfType<OrbsTriggeredEvent>().Single();
        Assert.That(orbEvent.OrbTypeIds, Is.EqualTo(new[] { "blue", "green" }));
        Assert.That(orbEvent.RetainedOrbs, Is.Not.Null);
        Assert.That(orbEvent.RetainedOrbs!.Select(orb => orb.OrbTypeId), Is.EqualTo(new[] { "blue", "green" }));

        var laser = drained.OfType<MarbleFxEvent>().Single().Event as MarbleLaserFiredEvent;
        Assert.That(laser, Is.Not.Null);
        Assert.That(laser!.HitPegIds, Is.EqualTo(new[] { "p0" }));
    }
}