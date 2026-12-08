using System.Text.Json;
using KemoCard.Frame.Condition;
using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Condition;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class NewCombatMechanicsTests
{
    [OneTimeSetUp]
    public void EnsureCombatConditionsRegistered()
    {
        ConditionDomains.Combat.Clear();
        BuiltinCombatConditions.RegisterAll(ConditionDomains.Combat);
    }

    private static Dictionary<string, float> DefaultAttrs(float attack = 10f, float energy = 10f) => new(StringComparer.Ordinal)
    {
        [AttributeIds.MaxHealth] = 100f,
        [AttributeIds.Attack] = attack,
        [AttributeIds.Defense] = 0f,
        [AttributeIds.MaxEnergy] = energy,
        [AttributeIds.InitialEnergy] = energy,
    };

    private static Dictionary<string, object> JsonDict(string raw) =>
        JsonSerializer.Deserialize<Dictionary<string, object>>(raw)!;

    [Test]
    public void Crescendo_increments_on_strict_plus_one_cost_and_resets_otherwise()
    {
        CardDto MakeCard(string id, int cost) => new()
        {
            Id = id,
            CostType = ECostType.Energy,
            Cost = cost,
            TargetSide = ETargetSide.Enemy,
            TargetScope = ETargetScope.Single,
            TargetCount = 1,
            SkillRefs = [new SkillRefDto { SkillId = "skill.noop" }],
        };

        var registry = CombatTestHelper.CreateFullRegistry(
            cards: new Dictionary<string, CardDto>
            {
                ["c.0"] = MakeCard("c.0", 0),
                ["c.1"] = MakeCard("c.1", 1),
                ["c.2"] = MakeCard("c.2", 2),
                ["c.5"] = MakeCard("c.5", 5),
            },
            skills: new Dictionary<string, SkillDto>
            {
                ["skill.noop"] = new() { Id = "skill.noop" },
            });

        // 抽牌从抽牌堆顶部依次取 4 张（倒序或正序均可按手牌 RuntimeInstanceId 查找）
        var deck = new[]
        {
            new CardRuntimeEntry("c.0", "i0"),
            new CardRuntimeEntry("c.1", "i1"),
            new CardRuntimeEntry("c.2", "i2"),
            new CardRuntimeEntry("c.5", "i3"),
        };

        var chars = new[]
        {
            CharacterBattleInstance.CreateForTests("c0", DefaultAttrs(), drawPile: deck),
            CharacterBattleInstance.CreateForTests("c1", DefaultAttrs()),
            CharacterBattleInstance.CreateForTests("c2", DefaultAttrs()),
            CharacterBattleInstance.CreateForTests("c3", DefaultAttrs()),
        };

        using var sim = new CombatSimulation(
            new PlayerTeamState(chars, 400),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: 500)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 1);

        sim.BeginNextTurn(incrementTurnsIntoWave: true);
        chars[0].DrawCards(4);
        var target = new[] { new CombatTargetRef(ECombatSide.Enemy, 0) };
        int SlotOf(string cardId) => chars[0].HandSlots.First(s => s.CardId == cardId).SlotIndex;

        Assert.That(sim.TryApply(new PlayCardCommand(0, SlotOf("c.0"), target, "i0")).Success, Is.True);
        Assert.That(sim.CrescendoLevel, Is.EqualTo(1));

        Assert.That(sim.TryApply(new PlayCardCommand(0, SlotOf("c.1"), target, "i1")).Success, Is.True);
        Assert.That(sim.CrescendoLevel, Is.EqualTo(2));

        Assert.That(sim.TryApply(new PlayCardCommand(0, SlotOf("c.2"), target, "i2")).Success, Is.True);
        Assert.That(sim.CrescendoLevel, Is.EqualTo(3));

        // 跳费打出 5 费：打破严格 +1 连续序列，重置为 1
        Assert.That(sim.TryApply(new PlayCardCommand(0, SlotOf("c.5"), target, "i3")).Success, Is.True);
        Assert.That(sim.CrescendoLevel, Is.EqualTo(1));
    }

    [Test]
    public void Decrescendo_increments_on_strict_minus_one_cost_and_resets_otherwise()
    {
        CardDto MakeCard(string id, int cost) => new()
        {
            Id = id,
            CostType = ECostType.Energy,
            Cost = cost,
            TargetSide = ETargetSide.Enemy,
            TargetScope = ETargetScope.Single,
            TargetCount = 1,
            SkillRefs = [new SkillRefDto { SkillId = "skill.noop" }],
        };

        var registry = CombatTestHelper.CreateFullRegistry(
            cards: new Dictionary<string, CardDto>
            {
                ["c.3"] = MakeCard("c.3", 3),
                ["c.2"] = MakeCard("c.2", 2),
                ["c.1"] = MakeCard("c.1", 1),
                ["c.4"] = MakeCard("c.4", 4),
            },
            skills: new Dictionary<string, SkillDto>
            {
                ["skill.noop"] = new() { Id = "skill.noop" },
            });

        var deck = new[]
        {
            new CardRuntimeEntry("c.3", "i3"),
            new CardRuntimeEntry("c.2", "i2"),
            new CardRuntimeEntry("c.1", "i1"),
            new CardRuntimeEntry("c.4", "i4"),
        };

        var chars = new[]
        {
            CharacterBattleInstance.CreateForTests("c0", DefaultAttrs(energy: 12f), drawPile: deck),
            CharacterBattleInstance.CreateForTests("c1", DefaultAttrs()),
            CharacterBattleInstance.CreateForTests("c2", DefaultAttrs()),
            CharacterBattleInstance.CreateForTests("c3", DefaultAttrs()),
        };

        using var sim = new CombatSimulation(
            new PlayerTeamState(chars, 400),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: 500)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 1);

        sim.BeginNextTurn(incrementTurnsIntoWave: true);
        chars[0].DrawCards(4);
        var target = new[] { new CombatTargetRef(ECombatSide.Enemy, 0) };
        int SlotOf(string cardId) => chars[0].HandSlots.First(s => s.CardId == cardId).SlotIndex;

        Assert.That(sim.TryApply(new PlayCardCommand(0, SlotOf("c.3"), target, "i3")).Success, Is.True);
        Assert.That(sim.DecrescendoLevel, Is.EqualTo(1));

        Assert.That(sim.TryApply(new PlayCardCommand(0, SlotOf("c.2"), target, "i2")).Success, Is.True);
        Assert.That(sim.DecrescendoLevel, Is.EqualTo(2));

        Assert.That(sim.TryApply(new PlayCardCommand(0, SlotOf("c.1"), target, "i1")).Success, Is.True);
        Assert.That(sim.DecrescendoLevel, Is.EqualTo(3));

        // 跳费打出 4 费：打破严格 -1 连续序列，重置为 1
        Assert.That(sim.TryApply(new PlayCardCommand(0, SlotOf("c.4"), target, "i4")).Success, Is.True);
        Assert.That(sim.DecrescendoLevel, Is.EqualTo(1));
    }

    [Test]
    public void Card_cost_modifiers_and_conditional_cost_offsets_work_and_expire_on_turn_end()
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            cards: new Dictionary<string, CardDto>
            {
                ["c.base"] = new()
                {
                    Id = "c.base",
                    CostType = ECostType.Energy,
                    Cost = 3,
                    CostModifiers =
                    [
                        new ConditionalCostOffsetDto
                        {
                            Delta = -2,
                            Conditions =
                            [
                                new ConditionRefDto
                                {
                                    Kind = BuiltinCombatConditions.CrescendoAtLeast,
                                    Params = JsonDict("""{"level":2}"""),
                                },
                            ],
                        },
                    ],
                    TargetSide = ETargetSide.Enemy,
                    TargetScope = ETargetScope.Single,
                    TargetCount = 1,
                    SkillRefs = [new SkillRefDto { SkillId = "skill.hit" }],
                },
                ["c.zero"] = new()
                {
                    Id = "c.zero",
                    CostType = ECostType.Energy,
                    Cost = 0,
                    TargetSide = ETargetSide.Enemy,
                    TargetScope = ETargetScope.Single,
                    TargetCount = 1,
                    SkillRefs = [new SkillRefDto { SkillId = "skill.noop" }],
                },
                ["c.one"] = new()
                {
                    Id = "c.one",
                    CostType = ECostType.Energy,
                    Cost = 1,
                    TargetSide = ETargetSide.Enemy,
                    TargetScope = ETargetScope.Single,
                    TargetCount = 1,
                    SkillRefs = [new SkillRefDto { SkillId = "skill.noop" }],
                },
            },
            skills: new Dictionary<string, SkillDto>
            {
                ["skill.noop"] = new() { Id = "skill.noop" },
                ["skill.hit"] = new()
                {
                    Id = "skill.hit",
                    ActionRefs = [new SkillActionRefDto { ActionId = "act.cost_down" }],
                },
            },
            skillActions: new Dictionary<string, SkillActionDto>
            {
                ["act.cost_down"] = new()
                {
                    Id = "act.cost_down",
                    Kind = ESkillActionKind.ModifyCardCost,
                    Params = new Dictionary<string, object> { ["delta"] = -1, ["scope"] = "handAll", ["expiresTurnEnd"] = true },
                },
            });

        var deck = new[]
        {
            new CardRuntimeEntry("c.zero", "i0"),
            new CardRuntimeEntry("c.one", "i1"),
            new CardRuntimeEntry("c.base", "i2"),
        };
        var chars = Enumerable.Range(0, 4)
            .Select(i => CharacterBattleInstance.CreateForTests($"c{i}", DefaultAttrs(), drawPile: i == 0 ? deck : null))
            .ToArray();

        using var sim = new CombatSimulation(
            new PlayerTeamState(chars, 400),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: 500)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 2);

        sim.BeginNextTurn(incrementTurnsIntoWave: true);
        chars[0].DrawCards(3);
        HandSlot SlotOf(string cardId) => chars[0].HandSlots.First(s => s.CardId == cardId);
        var baseSlot = SlotOf("c.base");

        // 初始 Crescendo=0，c.base 为 3 费
        Assert.That(CardCostCalculator.Compute(sim, 0, baseSlot, registry.Store.Cards["c.base"]), Is.EqualTo(3));

        var target = new[] { new CombatTargetRef(ECombatSide.Enemy, 0) };
        Assert.That(sim.TryApply(new PlayCardCommand(0, SlotOf("c.zero").SlotIndex, target, "i0")).Success, Is.True); // Crescendo=1
        Assert.That(sim.TryApply(new PlayCardCommand(0, SlotOf("c.one").SlotIndex, target, "i1")).Success, Is.True);  // Crescendo=2 -> ConditionalCostOffset 激活 (-2)

        Assert.That(sim.CrescendoLevel, Is.EqualTo(2));
        Assert.That(CardCostCalculator.Compute(sim, 0, baseSlot, registry.Store.Cards["c.base"]), Is.EqualTo(1));

        // 施加 handAll 临时降费
        sim.EffectExecutor.ExecuteSkillActionRef(
            new SkillActionRefDto { ActionId = "act.cost_down" },
            sim,
            new CombatTargetRef(ECombatSide.Player, 0),
            target);
        Assert.That(CardCostCalculator.Compute(sim, 0, baseSlot, registry.Store.Cards["c.base"]), Is.EqualTo(0));

        // 跨回合后临时 handAll 降费失效（条件减费仍在，Crescendo 依然为 2）
        sim.RollTurnLedgers();
        Assert.That(CardCostCalculator.Compute(sim, 0, baseSlot, registry.Store.Cards["c.base"]), Is.EqualTo(1));
    }

    [Test]
    public void Player_damage_reduction_is_soft_capped_at_minus_50_percent_on_both_direct_and_gas()
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto>
            {
                ["eff.direct"] = new()
                {
                    Id = "eff.direct",
                    Kind = EEffectKind.Damage,
                    Params = new Dictionary<string, object> { ["amount"] = 100, ["category"] = "Skill" },
                },
                ["eff.gas"] = new()
                {
                    Id = "eff.gas",
                    Kind = EEffectKind.Damage,
                    Params = new Dictionary<string, object>
                    {
                        ["amount"] = 100,
                        ["damageGameplayEffectId"] = "ge.phys",
                        ["category"] = "Skill",
                    },
                },
            },
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto>
            {
                ["ge.phys"] = new()
                {
                    Id = "ge.phys",
                    DurationPolicy = EDurationPolicy.Instant,
                    Executions = [new ExecutionDefDto { Kind = "Damage", DamageType = "Physical", AttackScale = 0f }],
                },
            });

        var chars = Enumerable.Range(0, 4)
            .Select(i => CharacterBattleInstance.CreateForTests($"c{i}", DefaultAttrs(attack: 0f)))
            .ToArray();
        // -0.4 DamageTakenScale + -0.4 SkillDamageTakenScale = -0.8 -> 软上限夹紧为 -0.5
        chars[0].Asc.SetBaseValue(AttributeIds.DamageTakenScale, -0.4f);
        chars[0].Asc.SetBaseValue(AttributeIds.SkillDamageTakenScale, -0.4f);

        using var sim = new CombatSimulation(
            new PlayerTeamState(chars, 400),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: 500)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 3);

        var source = new CombatTargetRef(ECombatSide.Enemy, 0);
        var playerTarget = new[] { new CombatTargetRef(ECombatSide.Player, 0) };

        sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = "eff.direct" }, sim, source, playerTarget);
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(350), "直伤应受 -50% 减伤软上限约束（100 * 0.5 = 50）");

        sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = "eff.gas" }, sim, source, playerTarget);
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(300), "GAS 伤害也应受 -50% 减伤软上限约束（100 * 0.5 = 50）");
    }

    [Test]
    public void CSkill_settles_with_ccount_and_power_scale_during_marble_settlement()
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            skills: new Dictionary<string, SkillDto>
            {
                ["skill.cskill_test"] = new()
                {
                    Id = "skill.cskill_test",
                    ActionRefs = [new SkillActionRefDto { ActionId = "act.cskill_dmg" }],
                },
            },
            skillActions: new Dictionary<string, SkillActionDto>
            {
                ["act.cskill_dmg"] = new()
                {
                    Id = "act.cskill_dmg",
                    Kind = ESkillActionKind.ApplyGameplayEffect,
                    Params = new Dictionary<string, object>
                    {
                        ["gameplayEffectId"] = "ge.cskill",
                        ["Amount"] = 10f,
                        ["perCCount"] = 5f,
                    },
                },
            },
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto>
            {
                ["ge.cskill"] = new()
                {
                    Id = "ge.cskill",
                    DurationPolicy = EDurationPolicy.Instant,
                    Executions = [new ExecutionDefDto { Kind = "Damage", DamageType = "Elemental" }],
                },
            });

        var chars = Enumerable.Range(0, 4)
            .Select(i => CharacterBattleInstance.CreateForTests(
                $"c{i}",
                DefaultAttrs(attack: 0f),
                cSkillId: "skill.cskill_test"))
            .ToArray();

        using var sim = new CombatSimulation(
            new PlayerTeamState(chars, 400),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: 500)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 4);

        sim.BeginNextTurn(incrementTurnsIntoWave: true);
        var ownerSlot = sim.NormalAttacks.ResolveSlotIndex(sim);
        chars[ownerSlot].Asc.SetBaseValue(AttributeIds.CSkillPowerScale, 0.5f); // 1.5x C-Skill

        sim.BeginMarblePhase();
        sim.Marble.AddCCount(4); // (10 + 4 * 5) * 1.5 = 45
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        sim.AdvancePhase();

        var events = sim.Presentation.Drain();
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHp, Is.EqualTo(500 - 45), "C 技应按 C-Count 与 CSkillPowerScale 结算");
        Assert.That(events.OfType<CSkillTriggeredEvent>().Count(), Is.EqualTo(1));
    }

    [Test]
    public void DetonateBuff_and_SetActionCount_cooldown_and_conditions_work()
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            buffs: new Dictionary<string, BuffDto>
            {
                ["buff.burn"] = new()
                {
                    Id = "buff.burn",
                    DescId = "buff.burn.desc",
                    Tags = ["debuff"],
                    MaxStacks = 99,
                    StackRule = EBuffStackRule.Add,
                },
            },
            effects: new Dictionary<string, EffectDto>
            {
                ["eff.detonate"] = new()
                {
                    Id = "eff.detonate",
                    Kind = EEffectKind.DetonateBuff,
                    Params = new Dictionary<string, object>
                    {
                        ["buffId"] = "buff.burn",
                        ["damagePerStack"] = 10f,
                        ["consume"] = true,
                    },
                },
                ["eff.delay"] = new()
                {
                    Id = "eff.delay",
                    Kind = EEffectKind.SetActionCount,
                    Params = new Dictionary<string, object>
                    {
                        ["count"] = 2,
                        ["cooldownTurns"] = 2,
                    },
                },
            });

        var chars = Enumerable.Range(0, 4)
            .Select(i => CharacterBattleInstance.CreateForTests(
                $"c{i}",
                DefaultAttrs(attack: 0f),
                race: i == 0 ? ERace.Machine : ERace.Human))
            .ToArray();
        var enemy = new EnemyUnit("e0", "slime", maxHp: 500);

        using var sim = new CombatSimulation(
            new PlayerTeamState(chars, 400),
            new EnemyTeamState([enemy]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 5);

        sim.BeginNextTurn(incrementTurnsIntoWave: false);
        var source = new CombatTargetRef(ECombatSide.Player, 0);
        var enemyTarget = new CombatTargetRef(ECombatSide.Enemy, 0);
        for (var i = 0; i < 3; i++)
            sim.Buffs.Apply(sim, enemyTarget, "buff.burn");

        sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = "eff.detonate" }, sim, source, [enemyTarget]);
        Assert.That(enemy.CurrentHp, Is.EqualTo(470), "引爆 3 层 × 10 = 30 伤害");
        Assert.That(enemy.Buffs.Find("buff.burn"), Is.Null, "consume=true 引爆后应清除 Buff");

        // SetActionCount 冷却测试
        sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = "eff.delay" }, sim, source, [enemyTarget]);
        var countAfterFirst = enemy.ActionCount;
        // 同一回合内再施放：受 cooldownTurns=2 限制不得再延后
        sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = "eff.delay" }, sim, source, [enemyTarget]);
        Assert.That(enemy.ActionCount, Is.EqualTo(countAfterFirst));

        // IdentityMatch negate 测试
        var condEval = CombatConditionEvaluator.Pass(
            [new ConditionRefDto { Kind = BuiltinCombatConditions.IdentityMatch, Params = JsonDict("""{"raceAll":["Machine"],"negate":true}""") }],
            new CombatCondContext(sim, 0, 0, (int)ERace.Machine),
            "test.negate");
        Assert.That(condEval, Is.False);
        var nonMachineEval = CombatConditionEvaluator.Pass(
            [new ConditionRefDto { Kind = BuiltinCombatConditions.IdentityMatch, Params = JsonDict("""{"raceAll":["Machine"],"negate":true}""") }],
            new CombatCondContext(sim, 1, 0, (int)ERace.Human),
            "test.negate");
        Assert.That(nonMachineEval, Is.True);

        // TurnInCycle 测试
        var turn1Pass = CombatConditionEvaluator.Pass(
            [new ConditionRefDto { Kind = BuiltinCombatConditions.TurnInCycle, Params = JsonDict("""{"cycle":3,"match":1}""") }],
            new CombatCondContext(sim, 0),
            "test.cycle");
        Assert.That(turn1Pass, Is.True);
    }

    [Test]
    public void Destruction_and_ModifyMarbleBoard_integrate_with_simulation()
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto>
            {
                ["eff.destruct"] = new()
                {
                    Id = "eff.destruct",
                    Kind = EEffectKind.Destruction,
                    Params = new Dictionary<string, object> { ["amount"] = 12, ["addCCount"] = 3 },
                },
                ["eff.enqueue"] = new()
                {
                    Id = "eff.enqueue",
                    Kind = EEffectKind.EnqueueMarbleBall,
                    Params = new Dictionary<string, object> { ["count"] = 2, ["color"] = "Red", ["points"] = 4 },
                },
                ["eff.charge_peg"] = new()
                {
                    Id = "eff.charge_peg",
                    Kind = EEffectKind.ModifyMarbleBoard,
                    Params = new Dictionary<string, object>
                    {
                        ["op"] = "convertPegsToEffect",
                        ["count"] = 2,
                        ["pegEffectKind"] = "Charge",
                    },
                },
            });

        var chars = Enumerable.Range(0, 4)
            .Select(i => CharacterBattleInstance.CreateForTests($"c{i}", DefaultAttrs()))
            .ToArray();

        using var sim = new CombatSimulation(
            new PlayerTeamState(chars, 400),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: 500)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 6);

        var initialQueueCount = sim.Marble.Queue.Count;
        var source = new CombatTargetRef(ECombatSide.Player, 0);
        sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = "eff.destruct" }, sim, source, []);
        sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = "eff.enqueue" }, sim, source, []);
        sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = "eff.charge_peg" }, sim, source, []);

        Assert.That(sim.Marble.Count, Is.EqualTo(12));
        Assert.That(sim.Marble.CCount, Is.EqualTo(3));
        Assert.That(sim.Marble.Queue.Count, Is.EqualTo(initialQueueCount + 2));
        Assert.That(sim.Marble.HasChargePeg(), Is.True);
    }

    [Test]
    public void Counterattack_category_scales_with_counter_dealt_scale_and_fires_hook_once_without_recursion()
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            buffs: new Dictionary<string, BuffDto>
            {
                ["buff.counter_watch"] = new()
                {
                    Id = "buff.counter_watch",
                    DescId = "buff.counter_watch.desc",
                    DurationType = EBuffDurationType.Permanent,
                    Hooks = new BuffEffectHooksDto
                    {
                        OnAnyAllyCounterattack =
                        [
                            new EffectRefDto
                            {
                                EffectId = "eff.counter_followup",
                                Params = new Dictionary<string, object> { ["hookTargets"] = "allEnemies" },
                            },
                        ],
                    },
                },
            },
            effects: new Dictionary<string, EffectDto>
            {
                ["eff.counter_hit"] = new()
                {
                    Id = "eff.counter_hit",
                    Kind = EEffectKind.Damage,
                    Params = new Dictionary<string, object> { ["amount"] = 20, ["category"] = "Counter" },
                },
                ["eff.counter_followup"] = new()
                {
                    Id = "eff.counter_followup",
                    Kind = EEffectKind.Damage,
                    Params = new Dictionary<string, object> { ["amount"] = 5, ["category"] = "Counter" },
                },
            });

        var chars = Enumerable.Range(0, 4)
            .Select(i => CharacterBattleInstance.CreateForTests($"c{i}", DefaultAttrs(attack: 0f)))
            .ToArray();
        chars[0].Asc.SetBaseValue(AttributeIds.CounterDamageDealtScale, 0.5f); // +50% 反击伤
        var enemy = new EnemyUnit("e0", "slime", maxHp: 500);

        using var sim = new CombatSimulation(
            new PlayerTeamState(chars, 400),
            new EnemyTeamState([enemy]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 7);

        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 1), "buff.counter_watch");
        sim.EffectExecutor.ExecuteEffectRef(
            new EffectRefDto { EffectId = "eff.counter_hit" },
            sim,
            new CombatTargetRef(ECombatSide.Player, 0),
            [new CombatTargetRef(ECombatSide.Enemy, 0)]);

        // 主反击：20 * 1.5 = 30；onAnyAllyCounterattack 触发队友反击 5（且内部重入被 EnterCounterattackScope 拦截，不无限递归）
        Assert.That(enemy.CurrentHp, Is.EqualTo(500 - 30 - 5));
        Assert.That(sim.CounteredThisTurn, Is.True);
    }

    [Test]
    public void Target_scoped_condition_only_affects_marked_target()
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            buffs: new Dictionary<string, BuffDto>
            {
                ["buff.marked"] = new()
                {
                    Id = "buff.marked",
                    DescId = "buff.marked.desc",
                    DurationType = EBuffDurationType.Permanent,
                    Tags = ["debuff.marked"],
                },
            },
            effects: new Dictionary<string, EffectDto>
            {
                ["eff.target_hit"] = new()
                {
                    Id = "eff.target_hit",
                    Kind = EEffectKind.Damage,
                    Params = new Dictionary<string, object> { ["amount"] = 10 },
                    Conditions =
                    [
                        new ConditionRefDto
                        {
                            Kind = BuiltinCombatConditions.TargetHasBuffTag,
                            Params = JsonDict("""{"tag":"debuff.marked"}"""),
                        },
                    ],
                },
            });

        var chars = Enumerable.Range(0, 4)
            .Select(i => CharacterBattleInstance.CreateForTests($"c{i}", DefaultAttrs(attack: 0f)))
            .ToArray();
        var enemy0 = new EnemyUnit("e0", "slime", maxHp: 500);
        var enemy1 = new EnemyUnit("e1", "slime", maxHp: 500);

        using var sim = new CombatSimulation(
            new PlayerTeamState(chars, 400),
            new EnemyTeamState([enemy0, enemy1]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 11);

        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Enemy, 0), "buff.marked");
        sim.EffectExecutor.ExecuteEffectRef(
            new EffectRefDto { EffectId = "eff.target_hit" },
            sim,
            new CombatTargetRef(ECombatSide.Player, 0),
            [new CombatTargetRef(ECombatSide.Enemy, 0), new CombatTargetRef(ECombatSide.Enemy, 1)]);

        Assert.That(enemy0.CurrentHp, Is.EqualTo(490f));
        Assert.That(enemy1.CurrentHp, Is.EqualTo(500f));
    }

    [Test]
    public void Zero_damage_counterattack_still_counts_as_triggered()
    {
        var registry = CombatTestHelper.CreateFullRegistry();
        var chars = Enumerable.Range(0, 4)
            .Select(i => CharacterBattleInstance.CreateForTests($"c{i}", DefaultAttrs(attack: 0f)))
            .ToArray();
        var enemy = new EnemyUnit("e0", "slime", maxHp: 500);

        using var sim = new CombatSimulation(
            new PlayerTeamState(chars, 400),
            new EnemyTeamState([enemy]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 12);

        DamagePipeline.Settle(
            sim,
            new CombatTargetRef(ECombatSide.Player, 0),
            new CombatTargetRef(ECombatSide.Enemy, 0),
            0f,
            category: EDamageCategory.Counter);

        Assert.That(sim.CounteredThisTurn, Is.True, "零伤害反击仍应记账");
    }

    [Test]
    public void ExecutePhase_expands_chain_actions_and_splits_support_before_damage()
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            buffs: new Dictionary<string, BuffDto>
            {
                ["buff.phase"] = new()
                {
                    Id = "buff.phase",
                    DurationType = EBuffDurationType.Permanent,
                },
            },
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto>
            {
                ["ge.phase_damage"] = new()
                {
                    Id = "ge.phase_damage",
                    DurationPolicy = EDurationPolicy.Instant,
                    Executions = [new() { Kind = "Damage", AttackScale = 1f }],
                },
            },
            skillActions: new Dictionary<string, SkillActionDto>
            {
                ["act.phase_buff"] = new()
                {
                    Id = "act.phase_buff",
                    Kind = ESkillActionKind.ApplyBuff,
                    Params = new Dictionary<string, object> { ["buffId"] = "buff.phase" },
                },
                ["act.phase_damage"] = new()
                {
                    Id = "act.phase_damage",
                    Kind = ESkillActionKind.ApplyGameplayEffect,
                    Params = new Dictionary<string, object> { ["gameplayEffectId"] = "ge.phase_damage" },
                },
                ["act.phase_chain"] = new()
                {
                    Id = "act.phase_chain",
                    Kind = ESkillActionKind.ChainActions,
                    ActionRefs =
                    [
                        new SkillActionRefDto { ActionId = "act.phase_buff" },
                        new SkillActionRefDto { ActionId = "act.phase_damage" },
                    ],
                },
            });

        var characters = Enumerable.Range(0, 4)
            .Select(i => CharacterBattleInstance.CreateForTests($"c{i}", DefaultAttrs(attack: 10f)))
            .ToArray();
        var enemy = new EnemyUnit("e0", "slime", maxHp: 500);
        using var sim = new CombatSimulation(
            new PlayerTeamState(characters, 400),
            new EnemyTeamState([enemy]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 13);

        var skill = new SkillDto
        {
            Id = "skill.phase",
            ActionRefs = [new SkillActionRefDto { ActionId = "act.phase_chain" }],
        };
        var source = new CombatTargetRef(ECombatSide.Player, 0);
        var targets = new[] { new CombatTargetRef(ECombatSide.Enemy, 0) };

        SkillPayloadExecutor.ExecutePhase(sim, skill, source, targets, damagePhase: false);
        Assert.That(enemy.CurrentHp, Is.EqualTo(500f), "Support 阶段不得结算伤害");
        Assert.That(enemy.Buffs.All.Any(buff => buff.Def.Id == "buff.phase"), Is.True,
            "链式动作中的 Buff 应在 Support 阶段生效");

        SkillPayloadExecutor.ExecutePhase(sim, skill, source, targets, damagePhase: true);
        Assert.That(enemy.CurrentHp, Is.EqualTo(490f), "Damage 阶段应结算链式动作中的伤害");
    }
}
