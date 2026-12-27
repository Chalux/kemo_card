using System.Globalization;
using System.Text.Json;
using KemoCard.Frame.Condition;
using KemoCard.Domain.Condition;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Gas.Executions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Condition;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Gas;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Combat;
using KemoCard.Ui.Tests.Combat;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Gas;

[TestFixture]
public sealed class GameplayEffectTurnTests
{
    [Test]
    public void HasDuration_expires_after_two_turn_ends()
    {
        var asc = GasTestHelper.CreateAscWithAttributes((AttributeIds.Attack, 10f));
        var def = new GameplayEffectDefDto
        {
            Id = "ge.duration.turn",
            DurationPolicy = EDurationPolicy.HasDuration,
            DurationTurns = 2,
            StackingPolicy = EStackingPolicy.None,
            MaxStacks = 1,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.Attack,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 5f },
                },
            ],
        };
        var apply = asc.ApplyGameplayEffect(new GameplayEffectSpec(def, targetAsc: asc));

        Assert.That(apply.Success, Is.True);
        Assert.That(asc.ActiveEffects, Has.Count.EqualTo(1));
        Assert.That(asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(15f));

        asc.OnTurnEnd();

        Assert.That(asc.ActiveEffects, Has.Count.EqualTo(1));
        Assert.That(asc.ActiveEffects[0].RemainingTurns, Is.EqualTo(1));

        asc.OnTurnEnd();

        Assert.That(asc.ActiveEffects, Is.Empty);
        Assert.That(asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(10f));
    }

    [Test]
    public void Periodic_fires_every_n_turns()
    {
        var asc = GasTestHelper.CreateAscWithAttributes((AttributeIds.MaxHealth, 100f));
        var def = new GameplayEffectDefDto
        {
            Id = "ge.periodic.test",
            DurationPolicy = EDurationPolicy.Infinite,
            PeriodTurns = 2,
            StackingPolicy = EStackingPolicy.None,
            MaxStacks = 1,
        };
        asc.ApplyGameplayEffect(new GameplayEffectSpec(def, targetAsc: asc));

        var periodicCount = 0;
        asc.OnPeriodicTriggered += _ => periodicCount++;

        asc.OnTurnStart();
        Assert.That(periodicCount, Is.EqualTo(0));

        asc.OnTurnStart();
        Assert.That(periodicCount, Is.EqualTo(1));

        asc.OnTurnStart();
        Assert.That(periodicCount, Is.EqualTo(1));

        asc.OnTurnStart();
        Assert.That(periodicCount, Is.EqualTo(2));
    }

    [Test]
    public void OnTurnStart_fires_turn_start_hooks_via_dispatcher()
    {
        var asc = GasTestHelper.CreateAscWithAttributes((AttributeIds.MaxHealth, 100f));
        var def = new GameplayEffectDefDto
        {
            Id = "ge.hooks.turn_start",
            DurationPolicy = EDurationPolicy.Infinite,
            StackingPolicy = EStackingPolicy.None,
            MaxStacks = 1,
            Hooks = new GameplayEffectHooksDto
            {
                OnTurnStart = [new SkillActionRefDto { ActionId = "tick_damage" }],
            },
        };
        asc.ApplyGameplayEffect(new GameplayEffectSpec(def, targetAsc: asc));

        var dispatcher = new RecordingHookDispatcher();
        asc.HookDispatcher = dispatcher;

        asc.OnTurnStart();

        Assert.That(dispatcher.TurnStartCount, Is.EqualTo(1));
        Assert.That(dispatcher.LastTurnStartActionId, Is.EqualTo("tick_damage"));
    }

    private sealed class RecordingHookDispatcher : IGameplayEffectHookDispatcher
    {
        public int TurnStartCount { get; private set; }
        public string? LastTurnStartActionId { get; private set; }

        public void DispatchTurnStart(ActiveGameplayEffect effect, IReadOnlyList<SkillActionRefDto> actions)
        {
            TurnStartCount++;
            LastTurnStartActionId = actions.Count > 0 ? actions[0].ActionId : null;
        }

        public void DispatchTurnEnd(ActiveGameplayEffect _, IReadOnlyList<SkillActionRefDto> __) { }

        public void DispatchRemove(ActiveGameplayEffect _, IReadOnlyList<SkillActionRefDto> __) { }
    }

    [Test]
    public void One_turn_ge_fires_on_turn_end_and_mid_turn_tag_unsuspends_ongoing_ge()
    {
        var asc = new AbilitySystemComponent();
        asc.Attributes.InitAttribute(AttributeIds.Attack, 10f);
        var dispatcher = new CountingHookDispatcher();
        asc.HookDispatcher = dispatcher;

        var oneTurnGe = new GameplayEffectDefDto
        {
            Id = "ge.one_turn",
            DurationPolicy = EDurationPolicy.HasDuration,
            DurationTurns = 1,
            Hooks = new GameplayEffectHooksDto
            {
                OnTurnEnd = [new SkillActionRefDto { ActionId = "a1" }],
                OnRemove = [new SkillActionRefDto { ActionId = "a2" }],
            },
        };
        var ongoingGe = new GameplayEffectDefDto
        {
            Id = "ge.ongoing",
            DurationPolicy = EDurationPolicy.Infinite,
            OngoingRequiredTags = ["state.enraged"],
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.Attack,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 25f },
                },
            ],
        };

        asc.ApplyGameplayEffect(new GameplayEffectSpec(oneTurnGe, targetAsc: asc));
        asc.ApplyGameplayEffect(new GameplayEffectSpec(ongoingGe, targetAsc: asc));
        Assert.That(asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(10f), "缺少 OngoingRequiredTags 时应休眠");

        // 回合中补上标签应立刻解除休眠并生效。
        asc.Tags.AddTag("state.enraged");
        Assert.That(asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(35f), "标签变化应即时刷新 OngoingRequiredTags 休眠状态");

        asc.OnTurnEnd();
        Assert.That(dispatcher.TurnEndCount, Is.EqualTo(1), "1 回合 GE 到期前必须触发 1 次 OnTurnEnd");
        Assert.That(dispatcher.RemoveCount, Is.EqualTo(1), "1 回合 GE 到期后触发 1 次 OnRemove");
        Assert.That(asc.ActiveEffects.Any(e => e.Def.Id == oneTurnGe.Id), Is.False);
    }


    private sealed class CountingHookDispatcher : IGameplayEffectHookDispatcher
    {
        public int TurnEndCount { get; private set; }
        public int RemoveCount { get; private set; }

        public void DispatchTurnStart(ActiveGameplayEffect _, IReadOnlyList<SkillActionRefDto> __) { }
        public void DispatchTurnEnd(ActiveGameplayEffect _, IReadOnlyList<SkillActionRefDto> __) => TurnEndCount++;
        public void DispatchRemove(ActiveGameplayEffect _, IReadOnlyList<SkillActionRefDto> __) => RemoveCount++;
    }

    private static CombatSimulation NewGeTurnAlignSim(
        GameDefinitionRegistry registry,
        int playerCount = 1,
        float playerMaxHp = 100f,
        float enemyMaxHp = 100f)
    {
        var characters = Enumerable.Range(0, playerCount).Select(i => CharacterBattleInstance.CreateForTests(
            $"c{i}",
            new Dictionary<string, float>(StringComparer.Ordinal)
            {
                [AttributeIds.MaxHealth] = playerMaxHp,
                [AttributeIds.Attack] = 10f,
                [AttributeIds.MaxEnergy] = 10f,
                [AttributeIds.InitialEnergy] = 10f,
            })).ToArray();
        var enemies = new[] { new EnemyUnit("e0", "slime", (int)enemyMaxHp) };
        return new CombatSimulation(
            new PlayerTeamState(characters, sharedMaxHp: (int)(playerCount * playerMaxHp)),
            new EnemyTeamState(enemies),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 42);
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public void Sustained_ge_expires_on_character_team_and_enemy_in_real_turns(int holderKind)
    {
        var ge = new GameplayEffectDefDto { Id = "duration", DurationPolicy = EDurationPolicy.HasDuration, DurationTurns = 2 };
        using var sim = BuildAuditGeSim(CombatTestHelper.CreateFullRegistry(gameplayEffects: new Dictionary<string, GameplayEffectDefDto> { [ge.Id] = ge }));
        var target = holderKind switch { 0 => CombatTestHelper.Player(), 1 => KemoCard.Mod.Combat.Runtime.CombatTargetRef.PlayerTeam, _ => CombatTestHelper.Enemy() };
        var asc = KemoCard.Mod.Combat.Gas.CombatGasBridge.ResolveTargetAsc(sim, target)!;
        new GameplayEffectApplicator(sim.Definitions).ApplyToTargets(sim, CombatTestHelper.Player(), [target], ge.Id);
        for (var i = 0; i < 2; i++)
        {
            sim.TransitionTo(ECombatPhase.Enemy);
            sim.AdvancePhase();
        }
        Assert.That(asc.ActiveEffects, Is.Empty);
    }

    [Test]
    public void Periodic_effect_keeps_enemy_source_identity_after_that_enemy_dies()
    {
        var ge = new GameplayEffectDefDto
        {
            Id = "periodic", DurationPolicy = EDurationPolicy.Infinite, PeriodTurns = 1,
            Executions = [new() { Kind = "Damage", AttackScale = 0 }]
        };
        using var sim = BuildAuditGeSim(CombatTestHelper.CreateFullRegistry(gameplayEffects: new Dictionary<string, GameplayEffectDefDto> { [ge.Id] = ge }));
        new GameplayEffectApplicator(sim.Definitions).ApplyToTargets(sim, CombatTestHelper.Enemy(), [CombatTestHelper.Player()], ge.Id, new Dictionary<string, object> { ["Amount"] = 10 });
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.Shield, 6);
        sim.EnemyTeam.Enemies[0].ApplyDamage(1000);
        sim.DomainManager.FireTurnStartHooks();
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(96));
    }

    [Test]
    public void Ge_added_to_a_later_holder_during_tick_waits_until_the_next_batch()
    {
        var action = new SkillActionDto { Id = "add", Kind = ESkillActionKind.ApplyGameplayEffect, Params = new() { ["gameplayEffectId"] = "new" } };
        var original = new GameplayEffectDefDto
        {
            Id = "original", DurationPolicy = EDurationPolicy.HasDuration, DurationTurns = 2,
            Hooks = new() { OnTurnEnd = [new() { ActionId = action.Id }] }
        };
        var added = new GameplayEffectDefDto { Id = "new", DurationPolicy = EDurationPolicy.HasDuration, DurationTurns = 1 };
        using var sim = BuildAuditGeSim(CombatTestHelper.CreateFullRegistry(
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto> { [original.Id] = original, [added.Id] = added },
            skillActions: new Dictionary<string, SkillActionDto> { [action.Id] = action }));
        new GameplayEffectApplicator(sim.Definitions).ApplyToTargets(sim, CombatTestHelper.Player(), [CombatTestHelper.Player()], original.Id);
        sim.DomainManager.FireTurnEndHooks();
        Assert.That(sim.PlayerTeam.Characters[0].Asc.ActiveEffects.Single(effect => effect.Def.Id == "new").RemainingTurns, Is.EqualTo(1));
    }


    private static CombatSimulation BuildAuditGeSim(GameDefinitionRegistry registry, int enemyCount = 1,
        IReadOnlyList<ICombatRule>? rules = null, BattleDto? battle = null,
        IContentEffectScriptHost? scriptHost = null, string modId = "test.mod")
    {
        var characters = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            $"c{i}", new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 25,
                [AttributeIds.Attack] = 10,
                [AttributeIds.InitialEnergy] = 5,
                [AttributeIds.MaxEnergy] = 5,
            }, activeSkillChain: [new() { SkillId = "active", Cooldown = 1 }])).ToArray();
        foreach (var c in characters)
        {
            c.RefillAvailableEnergy();
            c.TickSkillCounter();
        }
        return new CombatSimulation(new PlayerTeamState(characters, 100),
            new EnemyTeamState(Enumerable.Range(0, enemyCount).Select(i => new EnemyUnit($"e{i}", "slime", 100))),
            new CombatRuleEngine(rules ?? []), registry, initialPhase: ECombatPhase.Player, battle: battle,
            scriptHost: scriptHost, modId: modId);
    }

    private static AttributeModifierDefDto Add(string attribute, float amount) => new()
    {
        AttributeId = attribute,
        Operation = EAttributeModifierOp.Add,
        Magnitude = new() { Kind = EMagnitudeKind.Scalar, Scalar = amount },
    };
}
