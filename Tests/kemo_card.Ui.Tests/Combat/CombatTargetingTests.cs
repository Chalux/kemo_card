using System.Globalization;
using System.Text.Json;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Combat;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// 界面出牌用的目标解析口径（战斗规格 §11.7.1）：哪些卡需要玩家点选、哪些自动填默认目标。
/// </summary>
[TestFixture]
public sealed class CombatTargetingTests
{
    private static CardDto Card(ETargetSide side, ETargetScope scope, int count = 1) => new()
    {
        Id = "card",
        TargetSide = side,
        TargetScope = scope,
        TargetCount = count,
    };

    [Test]
    [TestCase(ETargetSide.Enemy, ETargetScope.Single, true)]
    [TestCase(ETargetSide.Ally, ETargetScope.Single, true)]
    [TestCase(ETargetSide.Any, ETargetScope.Single, true)]
    [TestCase(ETargetSide.Self, ETargetScope.Single, false)]
    [TestCase(ETargetSide.Self, ETargetScope.Self, false)]
    [TestCase(ETargetSide.Enemy, ETargetScope.All, false)]
    [TestCase(ETargetSide.Ally, ETargetScope.Team, false)]
    [TestCase(ETargetSide.Enemy, ETargetScope.RandomN, false)]
    public void RequiresExplicitTarget_only_for_single_non_self(ETargetSide side, ETargetScope scope, bool expected)
    {
        Assert.That(CombatTargeting.RequiresExplicitTarget(Card(side, scope)), Is.EqualTo(expected));
    }

    [Test]
    public void Auto_targets_self_resolves_to_caster()
    {
        using var sim = CombatSimulationTestBuilder.StandardPlayerPhase();

        var ok = CombatTargeting.TryResolveAutoTargets(sim, Card(ETargetSide.Self, ETargetScope.Self), 2, out var targets);

        Assert.That(ok, Is.True);
        Assert.That(targets, Is.EqualTo(new[] { new CombatTargetRef(ECombatSide.Player, 2) }));
    }

    [Test]
    public void Auto_targets_team_resolves_to_ledger()
    {
        using var sim = CombatSimulationTestBuilder.StandardPlayerPhase();

        var ok = CombatTargeting.TryResolveAutoTargets(sim, Card(ETargetSide.Ally, ETargetScope.Team), 0, out var targets);

        Assert.That(ok, Is.True);
        Assert.That(targets, Is.EqualTo(new[] { CombatTargetRef.PlayerTeam }));
    }

    [Test]
    public void Auto_targets_all_enemies_skips_dead_units()
    {
        using var sim = CombatSimulationTestBuilder.StandardPlayerPhase();
        sim.EnemyTeam.ReplaceEnemies(
        [
            new EnemyUnit("e0", "slime", maxHp: 10),
            new EnemyUnit("e1", "slime", maxHp: 10),
            new EnemyUnit("e2", "slime", maxHp: 10),
        ]);
        sim.EnemyTeam.Enemies[1].ApplyDamage(10);

        var ok = CombatTargeting.TryResolveAutoTargets(sim, Card(ETargetSide.Enemy, ETargetScope.All), 0, out var targets);

        Assert.That(ok, Is.True);
        Assert.That(targets, Is.EqualTo(new[]
        {
            new CombatTargetRef(ECombatSide.Enemy, 0),
            new CombatTargetRef(ECombatSide.Enemy, 2),
        }));
    }

    [Test]
    public void Auto_targets_random_n_picks_distinct_legal_targets()
    {
        using var sim = CombatSimulationTestBuilder.StandardPlayerPhase();
        sim.EnemyTeam.ReplaceEnemies(
        [
            new EnemyUnit("e0", "slime", maxHp: 10),
            new EnemyUnit("e1", "slime", maxHp: 10),
            new EnemyUnit("e2", "slime", maxHp: 10),
        ]);

        var ok = CombatTargeting.TryResolveAutoTargets(sim, Card(ETargetSide.Enemy, ETargetScope.RandomN, count: 2), 0, out var targets);

        Assert.That(ok, Is.True);
        Assert.That(targets, Has.Count.EqualTo(2));
        Assert.That(targets.Distinct().Count(), Is.EqualTo(2));
        Assert.That(targets.All(target => target.Side == ECombatSide.Enemy), Is.True);
    }

    [Test]
    public void Explicit_single_target_card_is_not_auto_resolved()
    {
        using var sim = CombatSimulationTestBuilder.StandardPlayerPhase();

        var ok = CombatTargeting.TryResolveAutoTargets(sim, Card(ETargetSide.Enemy, ETargetScope.Single), 0, out var targets);

        Assert.That(ok, Is.False);
        Assert.That(targets, Is.Empty);
        Assert.That(CombatTargeting.IsLegalTarget(sim, Card(ETargetSide.Enemy, ETargetScope.Single), 0, new CombatTargetRef(ECombatSide.Enemy, 0)), Is.True);
        Assert.That(CombatTargeting.IsLegalTarget(sim, Card(ETargetSide.Enemy, ETargetScope.Single), 0, new CombatTargetRef(ECombatSide.Player, 0)), Is.False);
    }

    #region 显式筛选的奖励边界

    [TestCase(EEffectKind.GainShield)]
    [TestCase(EEffectKind.ModifyDrawCount)]
    [TestCase(EEffectKind.ModifyDrawCountByDiscard)]
    public void Empty_legacy_target_filter_must_not_reward_caster(EEffectKind kind)
    {
        using var sim = BuildFilterReviewSim();
        sim.SetLastDiscardCount(1);
        sim.Definitions.Store.EffectsMutable["review.effect"] = new()
        {
            Id = "review.effect", Kind = kind, Params = BlueTargetParameters()
        };

        sim.EffectExecutor.ExecuteEffectRef(new() { EffectId = "review.effect" }, sim, CombatTestHelper.Player(), [CombatTestHelper.Player()]);

        AssertUnrewarded(sim);
    }

    [TestCase(ESkillActionKind.GainShield)]
    [TestCase(ESkillActionKind.ModifyDrawCount)]
    [TestCase(ESkillActionKind.ModifyDrawCountByDiscard)]
    [TestCase(ESkillActionKind.DrawByDiscard)]
    public void Empty_action_target_filter_must_not_reward_caster(ESkillActionKind kind)
    {
        using var sim = BuildFilterReviewSim();
        sim.SetLastDiscardCount(1);
        sim.Definitions.Store.SkillActionsMutable["review.reward"] = new()
        {
            Id = "review.reward", Kind = kind, Params = BlueTargetParameters()
        };

        sim.EffectExecutor.ExecuteSkillActionRef(new() { ActionId = "review.reward" }, sim, CombatTestHelper.Player(), [CombatTestHelper.Player()]);

        AssertUnrewarded(sim);
    }

    [Test]
    public void Explicit_enemy_selector_must_not_fall_back_to_player_shield()
    {
        using var sim = BuildFilterReviewSim();
        sim.Definitions.Store.EffectsMutable["review.effect"] = new()
        {
            Id = "review.effect", Kind = EEffectKind.GainShield,
            Params = new() { ["amount"] = 10, ["hookTargets"] = "allEnemies" }
        };

        sim.EffectExecutor.ExecuteEffectRef(new() { EffectId = "review.effect" }, sim, CombatTestHelper.Player(), [CombatTestHelper.Player()]);

        AssertUnrewarded(sim);
    }

    [Test]
    public void Shield_without_selector_must_preserve_source_fallback_for_enemy_targeted_card()
    {
        using var sim = BuildFilterReviewSim();
        sim.Definitions.Store.EffectsMutable["review.effect"] = new()
        {
            Id = "review.effect", Kind = EEffectKind.GainShield, Params = new() { ["amount"] = 10 }
        };

        sim.EffectExecutor.ExecuteEffectRef(new() { EffectId = "review.effect" }, sim, CombatTestHelper.Player(), [CombatTestHelper.Enemy()]);

        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(10));
    }

    #endregion

    private static CombatSimulation BuildFilterReviewSim()
    {
        var characters = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests($"c{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 40
            },
            drawPile: Enumerable.Range(0, 5).Select(j => new CardRuntimeEntry("xuanyu_thunder_raid", $"card{i}.{j}")),
            activeSkillChain: [new() { SkillId = "review.skill", Cooldown = 5 }], element: EElement.Red)).ToArray();
        characters[0].DrawCards(1);
        var enemies = new[] { new EnemyUnit("e", "unknown", new Dictionary<string, float> { [AttributeIds.MaxHealth] = 1000 }) };
        return new(new PlayerTeamState(characters, 1000), new EnemyTeamState(enemies), new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(), initialPhase: ECombatPhase.Player);
    }

    private static Dictionary<string, object> BlueTargetParameters() => JsonSerializer.Deserialize<Dictionary<string, object>>(
        """{"amount":10,"targetFilter":{"condition":{"kind":"IdentityMatch","params":{"elementAny":["Blue"]}}}}""")!;

    private static void AssertUnrewarded(CombatSimulation sim)
    {
        var character = sim.PlayerTeam.Characters[0];
        Assert.That(character.Asc.GetCurrentValue(AttributeIds.Shield), Is.Zero);
        Assert.That(character.ComputeDrawCount(), Is.EqualTo(1));
        Assert.That(character.HandSlots.Count(slot => !slot.IsEmpty), Is.EqualTo(1));
    }

    [Test]
    public void All_target_active_skill_should_reject_duplicate_subset()
    {
        var skill = new SkillDto { Id = "active", TargetOverride = new() { Side = ETargetSide.Enemy, Scope = ETargetScope.All } };
        using var sim = BuildAuditTargetSim(CombatTestHelper.CreateFullRegistry(skills: new Dictionary<string, SkillDto> { [skill.Id] = skill }), enemyCount: 2);
        var result = sim.TryApply(new CastActiveSkillCommand(0, [CombatTestHelper.Enemy(), CombatTestHelper.Enemy()]));
        Assert.That(result.Success, Is.False);
    }

    [Test]
    public void Failed_random_card_mark_does_not_advance_target_rng()
    {
        var card = new CardDto
        {
            Id = "random", CostType = ECostType.Energy, Cost = 10,
            TargetSide = ETargetSide.Enemy, TargetScope = ETargetScope.RandomN
        };
        using var a = BuildAuditTargetSim(CombatTestHelper.CreateRegistry(card), enemyCount: 3);
        using var b = BuildAuditTargetSim(CombatTestHelper.CreateRegistry(card), enemyCount: 3);
        a.PlayerTeam.Characters[0].HandSlots[0].PlaceCard(card.Id, "rt");
        Assert.That(a.TryApply(new PlayCardCommand(0, 0, [])).Success, Is.False);
        Assert.That(a.RetargetRng.NextInt(0, 1000000), Is.EqualTo(b.RetargetRng.NextInt(0, 1000000)));
    }

    [Test]
    public void Command_and_presentation_keep_immutable_target_snapshots()
    {
        var card = new CardDto { Id = "card", TargetSide = ETargetSide.Enemy, TargetScope = ETargetScope.Single };
        using var sim = BuildAuditTargetSim(CombatTestHelper.CreateRegistry(card), enemyCount: 2);
        var targets = new List<KemoCard.Mod.Combat.Runtime.CombatTargetRef> { CombatTestHelper.Enemy() };
        var command = new PlayCardCommand(0, 0, targets);
        sim.PlayerTeam.Characters[0].HandSlots[0].PlaceCard(card.Id, "rt");
        targets[0] = CombatTestHelper.Enemy(1);
        Assert.That(sim.TryApply(command).Success, Is.True);
        Assert.That(sim.Presentation.Drain().OfType<CardSettleStartedEvent>().Single().Targets.Single(), Is.EqualTo(CombatTestHelper.Enemy()));
        sim.Presentation.Emit(new CardSettleStartedEvent(0, 0, card.Id, targets));
        targets.Clear();
        Assert.That(sim.Presentation.Pending.OfType<CardSettleStartedEvent>().Single().Targets.Single(), Is.EqualTo(CombatTestHelper.Enemy(1)));
        Assert.Throws<NotSupportedException>(() => ((IList<KemoCard.Mod.Combat.Runtime.CombatTargetRef>)command.Targets).Clear());
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Invalid_single_target_set_does_not_spend_energy_or_remove_a_card(bool duplicateTargets)
    {
        var card = new CardDto
        {
            Id = "card", CostType = ECostType.Energy, Cost = 2,
            TargetSide = ETargetSide.Enemy, TargetScope = ETargetScope.Single
        };
        using var sim = BuildAuditTargetSim(CombatTestHelper.CreateRegistry(card));
        var holder = sim.PlayerTeam.Characters[0];
        holder.HandSlots[0].PlaceCard(card.Id, "rt");
        IReadOnlyList<KemoCard.Mod.Combat.Runtime.CombatTargetRef> targets =
            duplicateTargets ? [CombatTestHelper.Enemy(), CombatTestHelper.Enemy()] : [];
        Assert.That(sim.TryApply(new PlayCardCommand(0, 0, targets)).Success, Is.False);
        Assert.That(holder.AvailableEnergy, Is.EqualTo(5));
        Assert.That(holder.HandSlots[0].RuntimeInstanceId, Is.EqualTo("rt"));
    }


    [Test]
    public void Magic_damage_target_filter_reads_each_candidate_instead_of_the_source()
    {
        BaseGameContent.RegisterBuiltinConditions();
        using var sim = BuildAuditTargetSim(CombatTestHelper.CreateFullRegistry());
        sim.EffectExecutor.ApplyFixedDamage(sim, CombatTestHelper.Enemy(), [CombatTestHelper.Player(1)], 1, kind: EDamageKind.Physical);
        sim.RollDamageTurnLedger();
        using var filter = JsonDocument.Parse("{\"condition\":{\"kind\":\"TookDamageLastTurn\"}}");
        var targets = CombatTargetSelector.Resolve(sim, CombatTestHelper.Player(), new Dictionary<string, object> { ["targetFilter"] = filter.RootElement });
        Assert.That(targets, Is.EqualTo(new[] { CombatTestHelper.Player(1) }));
    }

    [TestCase("{\"self\":true}", 0)]
    [TestCase("{\"excludeSelf\":true}", 4)]
    public void Enemy_source_cannot_alias_a_player_in_identity_filters(string json, int expectedCount)
    {
        using var sim = BuildAuditTargetSim(CombatTestHelper.CreateFullRegistry());
        using var filter = JsonDocument.Parse(json);
        var targets = CombatTargetSelector.Resolve(sim, CombatTestHelper.Enemy(), new Dictionary<string, object> { ["targetFilter"] = filter.RootElement });
        Assert.That(targets.Count, Is.EqualTo(expectedCount));
    }


    [Test]
    public void enemy_source_should_not_read_player_magic_damage_ledger()
    {
        BaseGameContent.RegisterBuiltinConditions();
        var effect = new EffectDto
        {
            Id = "conditional", Kind = EEffectKind.GainShield, Params = new() { ["amount"] = 1 },
            Conditions = [new() { Kind = "TookDamageLastTurn" }]
        };
        using var sim = BuildAuditTargetSim(CombatTestHelper.CreateFullRegistry(effects: new Dictionary<string, EffectDto> { [effect.Id] = effect }));
        sim.EffectExecutor.ApplyFixedDamage(sim, CombatTestHelper.Enemy(), [CombatTestHelper.Player()], 1, kind: EDamageKind.Physical);
        sim.RollDamageTurnLedger();
        sim.EffectExecutor.ExecuteEffectRef(new() { EffectId = effect.Id }, sim, CombatTestHelper.Enemy(), [CombatTestHelper.Player()]);
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Shield), Is.Zero,
            "Enemy index 0 and player index 0 refer to different entities");
    }



    private static CombatSimulation BuildAuditTargetSim(GameDefinitionRegistry registry, int enemyCount = 1,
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
