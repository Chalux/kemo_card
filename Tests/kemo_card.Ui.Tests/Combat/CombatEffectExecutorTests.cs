using System.Globalization;
using System.Text.Json;
using KemoCard.Frame.Condition;
using KemoCard.Domain.Condition;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Condition;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Combat;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class CombatEffectExecutorTests
{
    [Test]
    public void Damage_preserves_fractional_amount()
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto>
            {
                ["hit"] = new()
                {
                    Id = "hit",
                    Kind = EEffectKind.Damage,
                    Params = new() { ["amount"] = 2.5f },
                },
            });
        var enemy = new EnemyUnit("e0", "slime", maxHp: 20);
        var sim = CombatSimulationTestBuilder.Minimal(enemy, registry, rules: []);
        var executor = new CombatEffectExecutor(registry);
        var source = new CombatTargetRef(ECombatSide.Player, 0);
        var target = new CombatTargetRef(ECombatSide.Enemy, 0);

        executor.ExecuteEffectRef(new EffectRefDto { EffectId = "hit" }, sim, source, [target]);

        Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(17.5f));
    }

    /// <summary>
    /// 直伤路径（不经 GAS DamageExecution）的缩放补齐：×(1 + 源 DamageDealtScale + 连携)，
    /// 与 DamageExecution 同桶加算（规格 §3），不再只乘连携。
    /// </summary>
    [Test]
    public void Direct_damage_scales_by_source_dealt_scale_and_chain_additively()
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto>
            {
                ["hit.scaled"] = new()
                {
                    Id = "hit.scaled",
                    Kind = EEffectKind.Damage,
                    Params = new() { ["amount"] = 10f },
                },
            });
        var enemy = new EnemyUnit("e0", "slime", maxHp: 100);
        var sim = CombatSimulationTestBuilder.Minimal(enemy, registry, rules: []);
        var executor = new CombatEffectExecutor(registry);
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.DamageDealtScale, 0.25f);
        sim.SetChainBonus(0.5f);
        var source = new CombatTargetRef(ECombatSide.Player, 0);
        var target = new CombatTargetRef(ECombatSide.Enemy, 0);

        executor.ExecuteEffectRef(new EffectRefDto { EffectId = "hit.scaled" }, sim, source, [target]);

        // 10 × (1 + 0.25 增伤) × (1 + 0.5 连携) = 18.75：增伤与连携分开，连携仍是乘算因子。
        Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(81.25f).Within(0.001f));
    }

    /// <summary>治疗吃源侧治疗强度（+ HealPower）再乘连携；DamageDealtScale 不参与治疗。</summary>
    [Test]
    public void Direct_heal_adds_source_heal_power_then_chain_multiplier()
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto>
            {
                ["mend"] = new() { Id = "mend", Kind = EEffectKind.Heal, Params = new() { ["amount"] = 10f } },
            });
        var enemy = new EnemyUnit("e0", "slime", maxHp: 100);
        var sim = CombatSimulationTestBuilder.Minimal(enemy, registry, rules: []);
        var executor = new CombatEffectExecutor(registry);
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.HealPower, 5f);
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.DamageDealtScale, 1f);
        sim.SetChainBonus(0.5f);
        var source = new CombatTargetRef(ECombatSide.Player, 0);
        var ledger = new CombatTargetRef(ECombatSide.Player, -1);
        // Minimal 阶段账本尚未被 BattleStart 冻结填充（当前 0 会触发败北短路），手工铺一份工作血量。
        sim.PlayerTeam.Asc.SetBaseValue(AttributeIds.MaxHealth, 200f);
        sim.PlayerTeam.Asc.SetBaseValue(AttributeIds.Health, 100f);
        var before = sim.PlayerTeam.SharedHpExact;

        executor.ExecuteEffectRef(new EffectRefDto { EffectId = "mend" }, sim, source, [ledger]);

        // (10 + 5 治疗强度) × (1 + 0.5 连携) = 22.5；100% 增伤不改变治疗量。
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(before + 22.5f).Within(0.001f));
    }

    /// <summary>
    /// 定值伤害通道的返回值必须是<b>真正写进血量</b>的数额：目标解析不出（索引越界）时
    /// 只过规则管线、不写血量，返回值必须为 0——否则普通攻击/充能球的战报会虚报伤害。
    /// </summary>
    [Test]
    public void Fixed_damage_reports_zero_when_the_target_cannot_be_written()
    {
        var registry = CombatTestHelper.CreateFullRegistry();
        var enemy = new EnemyUnit("e0", "slime", maxHp: 50);
        using var sim = CombatSimulationTestBuilder.Minimal(enemy, registry, rules: []);
        var source = new CombatTargetRef(ECombatSide.Player, 0);

        var written = sim.EffectExecutor.ApplyFixedDamage(
            sim,
            source,
            [new CombatTargetRef(ECombatSide.Enemy, 5)],
            12f);

        Assert.That(written, Is.Zero, "越界目标不该被计成已造成的伤害");
        Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(50f).Within(0.001f), "越界目标不受伤");

        // 正常目标仍照旧累计。
        var hit = sim.EffectExecutor.ApplyFixedDamage(
            sim,
            source,
            [new CombatTargetRef(ECombatSide.Enemy, 0)],
            12f);

        Assert.That(hit, Is.EqualTo(12f).Within(0.001f));
        Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(38f).Within(0.001f));
    }

    [Test]
    public void GainResource_adds_energy_to_available_pool_only()
    {
        var attrs = new CharacterAttributes(10, 0, 0, 0, 0, 0, 5, 1);
        var character = CharacterBattleInstance.CreateForTests("c0", attrs);
        character.RefillAvailableEnergy();
        using var sim = CombatSimulationTestBuilder.Create()
            .WithEffect(new EffectDto
            {
                Id = "gain_energy",
                Kind = EEffectKind.GainResource,
                Params = new Dictionary<string, object> { ["resource"] = "Energy", ["amount"] = 2 },
            })
            .WithCharacters(character)
            .WithSharedMaxHp(10)
            .WithEnemies(1, maxHp: 20)
            .Build();
        var executor = new CombatEffectExecutor(sim.Definitions);
        var source = CombatTestHelper.Player(0);

        executor.ExecuteEffectRef(new EffectRefDto { EffectId = "gain_energy" }, sim, source, [source]);

        Assert.That(character.AvailableEnergy, Is.EqualTo(3));
        Assert.That(character.CurrentEnergy, Is.EqualTo(1), "效果只灌可用池，不动当前能量");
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
                EffMechAttrs(attack: 0f),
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
            [new ConditionRefDto { Kind = BuiltinCombatConditions.IdentityMatch, Params = EffMechJson("""{"raceAll":["Machine"],"negate":true}""") }],
            new CombatCondContext(sim, 0, 0, (int)ERace.Machine),
            "test.negate");
        Assert.That(condEval, Is.False);
        var nonMachineEval = CombatConditionEvaluator.Pass(
            [new ConditionRefDto { Kind = BuiltinCombatConditions.IdentityMatch, Params = EffMechJson("""{"raceAll":["Machine"],"negate":true}""") }],
            new CombatCondContext(sim, 1, 0, (int)ERace.Human),
            "test.negate");
        Assert.That(nonMachineEval, Is.True);

        // TurnInCycle 测试
        var turn1Pass = CombatConditionEvaluator.Pass(
            [new ConditionRefDto { Kind = BuiltinCombatConditions.TurnInCycle, Params = EffMechJson("""{"cycle":3,"match":1}""") }],
            new CombatCondContext(sim, 0),
            "test.cycle");
        Assert.That(turn1Pass, Is.True);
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
                            Params = EffMechJson("""{"tag":"debuff.marked"}"""),
                        },
                    ],
                },
            });

        var chars = Enumerable.Range(0, 4)
            .Select(i => CharacterBattleInstance.CreateForTests($"c{i}", EffMechAttrs(attack: 0f)))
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
            .Select(i => CharacterBattleInstance.CreateForTests($"c{i}", EffMechAttrs(attack: 10f)))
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

    private static Dictionary<string, float> EffMechAttrs(float attack = 10f, float energy = 10f) => new(StringComparer.Ordinal)
    {
        [AttributeIds.MaxHealth] = 100f,
        [AttributeIds.Attack] = attack,
        [AttributeIds.Defense] = 0f,
        [AttributeIds.MaxEnergy] = energy,
        [AttributeIds.InitialEnergy] = energy,
    };

    private static Dictionary<string, object> EffMechJson(string raw) =>
        JsonSerializer.Deserialize<Dictionary<string, object>>(raw)!;

    private sealed class CaptureHost : IContentEffectScriptHost
    {
        public string? CalledMod { get; private set; }
        public bool TryExecute(string modId, string scriptPath, string scriptEntry,
            IReadOnlyDictionary<string, object>? context, out IReadOnlyList<Dictionary<string, object>> proposedEffects)
        {
            CalledMod = modId;
            proposedEffects = [];
            return true;
        }
    }

    [Test]
    public void Scripted_action_should_execute_in_its_definition_owner_mod()
    {
        var action = new SkillActionDto
        {
            Id = "foreign_action", Kind = ESkillActionKind.ExecuteScript,
            ScriptPath = "effects/foreign.js"
        };
        var registry = CombatTestHelper.CreateFullRegistry(skillActions: new Dictionary<string, SkillActionDto> { [action.Id] = action });
        var host = new CaptureHost();
        using var sim = BuildAuditExecSim(registry, scriptHost: host, modId: "battle.mod");
        Assert.That(registry.TryGetOwnerModId(EContentCategory.SkillAction, action.Id, out var owner), Is.True);
        sim.EffectExecutor.ExecuteSkillActionRef(new() { ActionId = action.Id }, sim, CombatTestHelper.Player(), [CombatTestHelper.Player()]);
        Assert.That(host.CalledMod, Is.EqualTo(owner));
    }

    [Test]
    public void Script_proposal_reentry_is_bounded_and_a_later_root_can_execute()
    {
        var action = new SkillActionDto { Id = "loop", Kind = ESkillActionKind.ExecuteScript, ScriptPath = "loop.js" };
        var host = new RecursiveHost();
        using var sim = BuildAuditExecSim(CombatTestHelper.CreateFullRegistry(skillActions: new Dictionary<string, SkillActionDto> { [action.Id] = action }), scriptHost: host);
        sim.EffectExecutor.ExecuteSkillActionRef(new() { ActionId = action.Id }, sim, CombatTestHelper.Player(), [CombatTestHelper.Player()]);
        Assert.That(host.Calls, Is.InRange(1, 32));
        Assert.That(sim.RejectedEffectExecutionCount, Is.GreaterThan(0));
        host.Recurse = false;
        var before = host.Calls;
        sim.EffectExecutor.ExecuteSkillActionRef(new() { ActionId = action.Id }, sim, CombatTestHelper.Player(), [CombatTestHelper.Player()]);
        Assert.That(host.Calls, Is.EqualTo(before + 1));
    }

    private sealed class RecursiveHost : IContentEffectScriptHost
    {
        public int Calls { get; private set; }
        public bool Recurse { get; set; } = true;
        public bool TryExecute(string modId, string scriptPath, string scriptEntry,
            IReadOnlyDictionary<string, object>? context, out IReadOnlyList<Dictionary<string, object>> proposedEffects)
        {
            Calls++;
            proposedEffects = Recurse ? [new() { ["actionId"] = "loop" }] : [];
            return true;
        }
    }

    [Test]
    public void Legacy_script_uses_effect_owner_even_if_action_has_the_same_id()
    {
        var effect = new EffectDto { Id = "same", Kind = EEffectKind.ExecuteScript, ScriptPath = "effect.js" };
        var action = new SkillActionDto { Id = "same", Kind = ESkillActionKind.ExecuteScript, ScriptPath = "action.js" };
        var registry = new GameDefinitionRegistry();
        registry.Rebuild([
            new ModContentBundle("effect.mod", ModDefinitionsBundle.Empty with { Effects = new Dictionary<string, EffectDto> { [effect.Id] = effect } }),
            new ModContentBundle("action.mod", ModDefinitionsBundle.Empty with { SkillActions = new Dictionary<string, SkillActionDto> { [action.Id] = action } })], out _);
        var host = new CaptureHost();
        using var sim = BuildAuditExecSim(registry, scriptHost: host, modId: "battle.mod");
        sim.EffectExecutor.ExecuteEffectRef(new() { EffectId = effect.Id }, sim, CombatTestHelper.Player(), [CombatTestHelper.Player()]);
        Assert.That(host.CalledMod, Is.EqualTo("effect.mod"));
    }


    [TestCase(false)]
    [TestCase(true)]
    public void Skill_payload_preserves_override_priority_without_mutating_definition_or_reference(bool legacy)
    {
        var defaults = new Dictionary<string, object> { ["amount"] = 1 };
        var reference = new Dictionary<string, object> { ["amount"] = 2 };
        var payload = new Dictionary<string, object> { ["amount"] = 3 };
        var action = new SkillActionDto { Id = "gain", Kind = ESkillActionKind.GainShield, Params = defaults };
        var effect = new EffectDto { Id = "gain", Kind = EEffectKind.GainShield, Params = defaults };
        using var sim = BuildAuditExecSim(CombatTestHelper.CreateFullRegistry(skillActions: new Dictionary<string, SkillActionDto> { [action.Id] = action },
            effects: new Dictionary<string, EffectDto> { [effect.Id] = effect }));
        var skill = new SkillDto
        {
            Id = "skill", ActionRefs = legacy ? [] : [new() { ActionId = action.Id, Params = reference }],
            EffectRefs = [new() { EffectId = effect.Id, Params = reference }]
        };
        SkillPayloadExecutor.Execute(sim, skill, CombatTestHelper.Player(), [CombatTestHelper.Player()], payload);
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(3));
        Assert.That(defaults["amount"], Is.EqualTo(1));
        Assert.That(reference["amount"], Is.EqualTo(2));
    }

    [Test]
    public void Nested_card_context_restores_outer_values_even_when_inner_execution_throws()
    {
        using var sim = BuildAuditExecSim(CombatTestHelper.CreateFullRegistry());
        using (sim.EnterCardContext(ECardType.Physics, 0, (int)EElement.Yellow, 0.5f))
        {
            Assert.Throws<InvalidOperationException>(() =>
            {
                using var inner = sim.EnterCardContext(ECardType.Magical, 1, (int)EElement.Green, 0.1f);
                throw new InvalidOperationException("test");
            });
            Assert.That((sim.CurrentCardType, sim.CurrentCardSourceIndex, sim.CurrentChainCardElementFlags, sim.CurrentChainBonus),
                Is.EqualTo(((ECardType?)ECardType.Physics, 0, (int)EElement.Yellow, 0.5f)));
        }
        Assert.That(sim.CurrentCardType, Is.Null);
        Assert.That(sim.CurrentCardSourceIndex, Is.EqualTo(-1));
        Assert.That(sim.CurrentChainCardElementFlags, Is.Zero);
        Assert.That(sim.CurrentChainBonus, Is.Zero);
    }



    private static CombatSimulation BuildAuditExecSim(GameDefinitionRegistry registry, int enemyCount = 1,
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

    private static CombatTargetRef Player(int index = 0) => new(ECombatSide.Player, index);
    private static CombatTargetRef Enemy(int index = 0) => new(ECombatSide.Enemy, index);

    private static SkillActionDto Action(string id, ESkillActionKind kind, Dictionary<string, object>? parameters = null) =>
        new() { Id = id, Kind = kind, Params = parameters };

    private static SkillDto SkillWithAction(string id, string actionId) =>
        new() { Id = id, ActionRefs = [new SkillActionRefDto { ActionId = actionId }] };

    #region Crescendo scaling

    [Test]
    public void GainShield_perCrescendo_adds_five_per_level_and_has_no_cap_when_omitted()
    {
        using var sim = CombatSimulationTestBuilder.PlayerPhaseWithHand(handSize: 0, deckSize: 10);
        sim.Definitions.Store.SkillActionsMutable["test.blood_ladder_shield"] = Action(
            "test.blood_ladder_shield", ESkillActionKind.GainShield,
            new Dictionary<string, object> { ["amount"] = 20, ["perCrescendo"] = 5f });
        var skill = SkillWithAction("test.blood_ladder", "test.blood_ladder_shield");

        sim.AdvanceCrescendo(3);
        SkillPayloadExecutor.Execute(sim, skill, Player(0), [Player(0)]);
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(35f).Within(0.01f),
            "20 + 5 × Crescendo 3 = 35");

        sim.AdvanceCrescendo(10); // 渐强 13：20 + 65 = 85，未配置 cap 不应封顶
        SkillPayloadExecutor.Execute(sim, skill, Player(0), [Player(0)]);
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(120f).Within(0.01f),
            "无 cap 时继续按 5/层累加");
    }

    [Test]
    public void Draw_perCrescendo_draws_two_per_level_and_keeps_default_count_one_when_omitted()
    {
        using var sim = CombatSimulationTestBuilder.PlayerPhaseWithHand(handSize: 0, characterCount: 1, deckSize: 30);
        sim.Definitions.Store.SkillActionsMutable["test.aishi_draw"] = Action(
            "test.aishi_draw", ESkillActionKind.Draw,
            new Dictionary<string, object> { ["perCrescendo"] = 2f });
        sim.Definitions.Store.SkillActionsMutable["test.default_draw"] = Action(
            "test.default_draw", ESkillActionKind.Draw);
        var perCrescendoSkill = SkillWithAction("test.aishi", "test.aishi_draw");
        var defaultSkill = SkillWithAction("test.default", "test.default_draw");
        var hand = sim.PlayerTeam.Characters[0].HandSlots;

        sim.AdvanceCrescendo(3);
        SkillPayloadExecutor.Execute(sim, perCrescendoSkill, Player(0), [Player(0)]);
        Assert.That(hand.Count(slot => !slot.IsEmpty), Is.EqualTo(6), "perCrescendo 2 × 渐强 3 = 抽 6 张（基础 count 缺省 0）");

        SkillPayloadExecutor.Execute(sim, defaultSkill, Player(0), [Player(0)]);
        Assert.That(hand.Count(slot => !slot.IsEmpty), Is.EqualTo(7), "未声明 perCrescendo 时保持默认抽 1 张");
    }

    [Test]
    public void Card_settlement_updates_crescendo_before_its_payload_runs()
    {
        using var sim = CombatSimulationTestBuilder.PlayerPhaseWithHand(cost: 2, energy: 5, handSize: 1, characterCount: 1, deckSize: 2);
        sim.Definitions.Store.SkillActionsMutable["test.card_shield"] = Action(
            "test.card_shield", ESkillActionKind.GainShield,
            new Dictionary<string, object> { ["amount"] = 20, ["perCrescendo"] = 5f });
        sim.Definitions.Store.SkillsMutable["skill.markable"] = SkillWithAction("skill.markable", "test.card_shield");

        var runtimeId = sim.PlayerTeam.Characters[0].HandSlots.First(slot => !slot.IsEmpty).RuntimeInstanceId!;
        var result = sim.TryApply(new KemoCard.Mod.Combat.Commands.PlayCardCommand(0, 0, [Enemy(0)], runtimeId));
        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(sim.CrescendoLevel, Is.EqualTo(1));
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(25f).Within(0.01f),
            "打牌时先更新渐强（首张=1），再执行卡牌载荷 → 20 + 5×1");
    }

    #endregion
}
