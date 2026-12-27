using KemoCard.Frame.Condition;
using KemoCard.Domain.Condition;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Condition;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// Phase 1 Batch 2 共享引擎原语（丘比特 / 德古拉 / 爱因斯坦 / 恩尼格玛重做前置）：
/// 条件条件、祝福治疗、献祭、毁灭钩子、全队层数缩放、卡牌伤害类别、跃迁、红钉强化与颜色缩放 C 技系数。
/// </summary>
[TestFixture]
public sealed class Batch2ReworkEnginePrimitivesTests
{
    private static CombatTargetRef Player(int index = 0) => new(ECombatSide.Player, index);
    private static CombatTargetRef Enemy(int index = 0) => new(ECombatSide.Enemy, index);

    [SetUp]
    public void SetUp() => BaseGameContent.RegisterBuiltinConditions();

    #region 1. PlayedCardCostAtMost

    [TestCase(3, 3, true)]
    [TestCase(4, 3, false)]
    [TestCase(0, 0, true)]
    [TestCase(1, 0, false)]
    [TestCase(-1, 0, true)]
    [TestCase(-2, -2, true)]
    [TestCase(-1, -2, false)]
    [TestCase(0, -2, false)]
    public void PlayedCardCostAtMost_compares_paid_cost_with_any_int_threshold(int paid, int threshold, bool expected)
    {
        using var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(1, maxHp: 100, healPower: 0)
            .WithEnemies(1, maxHp: 1000)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
        sim.SetCurrentCardPaidCost(paid);

        var condition = new ConditionRefDto
        {
            Kind = BuiltinCombatConditions.PlayedCardCostAtMost,
            Params = new Dictionary<string, object> { ["cost"] = threshold },
        };
        Assert.That(
            CombatConditionEvaluator.Pass(condition, new CombatCondContext(sim, 0), "test"),
            Is.EqualTo(expected));
    }

    [Test]
    public void PlayedCardCostAtMost_validator_accepts_zero_and_negative_cost()
    {
        var registry = new GameDefinitionRegistry();
        registry.Rebuild([new ModContentBundle("test.mod", ModDefinitionsBundle.Empty with
        {
            Effects = new Dictionary<string, EffectDto>
            {
                ["effect.neg_cost"] = new()
                {
                    Id = "effect.neg_cost",
                    Kind = EEffectKind.Damage,
                    Conditions =
                    [
                        new ConditionRefDto
                        {
                            Kind = BuiltinCombatConditions.PlayedCardCostAtMost,
                            Params = new Dictionary<string, object> { ["cost"] = -2 },
                        },
                    ],
                },
            },
        })], out var report);

        Assert.That(report.ValidationErrors, Is.Empty);
        Assert.That(report.RemovedValidationErrors, Is.Empty);
        Assert.That(registry.Store.TryGetEffect("effect.neg_cost", out _), Is.True);
    }

    #endregion

    #region 2. MarbleCountAtLeast

    [Test]
    public void MarbleCountAtLeast_reads_floored_round_count()
    {
        using var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(1, maxHp: 100, healPower: 0)
            .WithEnemies(1, maxHp: 1000)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
        var context = new CombatCondContext(sim, 0);
        bool Eval(int required) => CombatConditionEvaluator.Pass(
            new ConditionRefDto
            {
                Kind = BuiltinCombatConditions.MarbleCountAtLeast,
                Params = new Dictionary<string, object> { ["count"] = required },
            },
            context,
            "test");

        Assert.That(Eval(0), Is.True);
        Assert.That(Eval(1), Is.False);
        Assert.That(Eval(-1), Is.False, "负参数视为非法条件参数（不通过）");

        sim.Marble.AddDestructionCount(5.9d);
        Assert.That(Eval(5), Is.True, "FloorCount(5.9) = 5");
        Assert.That(Eval(6), Is.False);
    }

    #endregion

    #region 3. [祝福] heal multiplier

    private static (CombatSimulation Sim, SkillDto Skill) BuildBlessingHealSim(float multiplier = 2f, bool omitMultiplier = false, int threshold = 4)
    {
        var parameters = new Dictionary<string, object>
        {
            ["amount"] = 20f,
            ["blessingCostThreshold"] = threshold,
        };
        if (!omitMultiplier)
            parameters["blessingMultiplier"] = multiplier;

        var effect = new EffectDto
        {
            Id = "effect.blessed_heal",
            Kind = EEffectKind.Heal,
            Params = parameters,
        };
        var skill = new SkillDto
        {
            Id = "skill.blessed_heal",
            EffectRefs = [new EffectRefDto { EffectId = effect.Id }],
        };
        var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(1, maxHp: 1000, healPower: 0)
            .WithEnemies(1, maxHp: 1000)
            .WithEffect(effect)
            .WithSkill(skill)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
        return (sim, skill);
    }

    private static float ExecuteBlessingHeal(CombatSimulation sim, int paidCost)
    {
        var before = sim.PlayerTeam.SharedHpExact;
        sim.SetCurrentCardPaidCost(paidCost);
        sim.EffectExecutor.ExecuteEffectRef(
            new EffectRefDto { EffectId = "effect.blessed_heal" },
            sim,
            Player(0),
            [CombatTargetRef.PlayerTeam]);
        return sim.PlayerTeam.SharedHpExact - before;
    }

    [Test]
    public void Blessing_heal_multiplier_applies_below_at_and_above_threshold()
    {
        var (sim, skill) = BuildBlessingHealSim();
        using var _ = sim;
        sim.PlayerTeam.ApplySharedDamage(500f);
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(500f));

        Assert.That(ExecuteBlessingHeal(sim, 3), Is.EqualTo(20f).Within(0.001f), "低于阈值不触发祝福");
        Assert.That(ExecuteBlessingHeal(sim, 4), Is.EqualTo(40f).Within(0.001f), "达到阈值治疗 ×2");
        Assert.That(ExecuteBlessingHeal(sim, 5), Is.EqualTo(40f).Within(0.001f), "高于阈值同样 ×2");
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(600f).Within(0.001f));

        // 预览与执行同口径（effectiveCost 优先，缺省回落 CurrentCardPaidCost）。
        var entry = SkillPayloadInspector.CollectEntries(sim.Definitions.Store, skill).Single();
        Assert.That(CombatSkillValuePreview.PreviewHeal(sim, 0, skill, entry, effectiveCost: 3), Is.EqualTo(20));
        Assert.That(CombatSkillValuePreview.PreviewHeal(sim, 0, skill, entry, effectiveCost: 4), Is.EqualTo(40));
        Assert.That(CombatSkillValuePreview.PreviewHeal(sim, 0, skill, entry, effectiveCost: 5), Is.EqualTo(40));
        sim.SetCurrentCardPaidCost(4);
        Assert.That(CombatSkillValuePreview.PreviewHeal(sim, 0, skill, entry), Is.EqualTo(40),
            "未传 effectiveCost 时使用当前卡牌支付费用");
    }

    [Test]
    public void Blessing_heal_multiplier_defaults_to_two_and_clamps_negative_to_zero()
    {
        var (sim, _) = BuildBlessingHealSim(omitMultiplier: true);
        using (sim)
        {
            sim.PlayerTeam.ApplySharedDamage(500f);
            Assert.That(ExecuteBlessingHeal(sim, 4), Is.EqualTo(40f).Within(0.001f), "缺省 blessingMultiplier = 2");
        }

        var (negativeSim, _) = BuildBlessingHealSim(multiplier: -3f);
        using (negativeSim)
        {
            negativeSim.PlayerTeam.ApplySharedDamage(500f);
            Assert.That(ExecuteBlessingHeal(negativeSim, 4), Is.EqualTo(0f).Within(0.001f),
                "负倍率按 MathF.Max(0, multiplier) 归零");
        }
    }

    #endregion

    #region 4. Sacrifice effect & skill action

    private static CombatSimulation BuildSacrificeSim(
        float percent,
        int sharedMaxHp = 1000)
    {
        var effect = new EffectDto
        {
            Id = "effect.sacrifice",
            Kind = EEffectKind.Sacrifice,
            Params = new Dictionary<string, object> { ["percent"] = percent },
        };
        var action = new SkillActionDto
        {
            Id = "action.sacrifice",
            Kind = ESkillActionKind.Sacrifice,
            Params = new Dictionary<string, object> { ["percent"] = percent },
        };
        var probeMark = new BuffDto
        {
            Id = "buff.damaged_mark",
            DurationType = EBuffDurationType.Permanent,
        };
        var probe = new BuffDto
        {
            Id = "buff.damaged_probe",
            DurationType = EBuffDurationType.Permanent,
            Hooks = new BuffEffectHooksDto
            {
                OnDamaged = [new EffectRefDto { EffectId = "effect.probe_mark" }],
            },
        };
        var probeEffect = new EffectDto
        {
            Id = "effect.probe_mark",
            Kind = EEffectKind.ApplyBuff,
            Params = new Dictionary<string, object> { ["buffId"] = probeMark.Id },
        };
        return CombatSimulationTestBuilder.Create()
            .WithCharacters(1, maxHp: sharedMaxHp, healPower: 0)
            .WithEnemies(1, maxHp: 1000)
            .WithEffect(effect)
            .WithEffect(probeEffect)
            .WithSkillAction(action)
            .WithBuff(probeMark)
            .WithBuff(probe)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
    }

    [Test]
    public void Sacrifice_deducts_percent_floor_bypasses_shield_and_does_not_fire_on_damaged()
    {
        using var sim = BuildSacrificeSim(25f, sharedMaxHp: 1000);
        var character = sim.PlayerTeam.Characters[0];
        var enemy = sim.EnemyTeam.Enemies[0];
        character.Asc.SetBaseValue(AttributeIds.Shield, 50f);
        sim.Buffs.Apply(sim, Player(0), "buff.damaged_probe");
        sim.Presentation.Drain();

        sim.EffectExecutor.ExecuteEffectRef(
            new EffectRefDto { EffectId = "effect.sacrifice" }, sim, Player(0), [Player(0)]);

        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(750f).Within(0.001f), "1000 × 25% = 250");
        Assert.That(character.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(50f).Within(0.001f), "献祭无视护盾");
        Assert.That(character.Buffs.Find("buff.damaged_mark"), Is.Null, "不触发 onDamaged");
        Assert.That(sim.CounteredThisTurn, Is.False, "不触发反击");
        Assert.That(enemy.CurrentHp, Is.EqualTo(enemy.MaxHp), "敌方不受伤");
        var events = sim.Presentation.Drain();
        Assert.That(events.OfType<EnemyAttackHitEvent>(), Is.Empty, "不产生敌方受击事件");
        var damageEvent = events.OfType<DamageDealtEvent>().Single();
        Assert.That(damageEvent.Amount, Is.EqualTo(250f).Within(0.001f));
        Assert.That(damageEvent.Target, Is.EqualTo(CombatTargetRef.PlayerTeam));
    }

    [Test]
    public void Sacrifice_skill_action_and_floor_minimum_one_and_defeat_check()
    {
        using (var sim = BuildSacrificeSim(25f, sharedMaxHp: 1000))
        {
            sim.EffectExecutor.ExecuteSkillActionRef(
                new SkillActionRefDto { ActionId = "action.sacrifice" }, sim, Player(0), [Player(0)]);
            Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(750f).Within(0.001f), "技能动作通道同公式");
        }

        using (var sim = BuildSacrificeSim(0.5f, sharedMaxHp: 100))
        {
            sim.EffectExecutor.ExecuteSkillActionRef(
                new SkillActionRefDto { ActionId = "action.sacrifice" }, sim, Player(0), [Player(0)]);
            Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(99f).Within(0.001f),
                "100 × 0.5% = 0.5 向下取整 0 → 至少消耗 1 点");
        }

        using (var sim = BuildSacrificeSim(10f, sharedMaxHp: 105))
        {
            sim.EffectExecutor.ExecuteSkillActionRef(
                new SkillActionRefDto { ActionId = "action.sacrifice" }, sim, Player(0), [Player(0)]);
            Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(95f).Within(0.001f),
                "105 × 10% = 10.5 → 向下取整 10");
        }

        using (var sim = BuildSacrificeSim(100f, sharedMaxHp: 33))
        {
            sim.EffectExecutor.ExecuteSkillActionRef(
                new SkillActionRefDto { ActionId = "action.sacrifice" }, sim, Player(0), [Player(0)]);
            Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(0f).Within(0.001f), "loss 上限不超过队伍剩余生命");
            Assert.That(sim.PlayerTeam.IsDefeated, Is.True);
            Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Defeat), "ExecuteSacrifice 结束后执行 CheckEndConditions");
        }
    }

    #endregion

    #region 5. onDestructionTriggered / onHealDestructionTriggered

    private static CombatSimulation BuildDestructionHookSim(
        out EffectDto destruction,
        out EffectDto healDestruction,
        bool loopHook = false)
    {
        var destMark = new BuffDto { Id = "buff.dest_mark", DurationType = EBuffDurationType.Permanent };
        var healMark = new BuffDto { Id = "buff.heal_dest_mark", DurationType = EBuffDurationType.Permanent };
        var markDest = new EffectDto
        {
            Id = "effect.mark_dest",
            Kind = EEffectKind.ApplyBuff,
            Params = new Dictionary<string, object> { ["buffId"] = destMark.Id },
        };
        var markHeal = new EffectDto
        {
            Id = "effect.mark_heal_dest",
            Kind = EEffectKind.ApplyBuff,
            Params = new Dictionary<string, object> { ["buffId"] = healMark.Id },
        };
        destruction = new EffectDto
        {
            Id = "effect.destruction",
            Kind = EEffectKind.Destruction,
            Params = new Dictionary<string, object> { ["amount"] = 10 },
        };
        healDestruction = new EffectDto
        {
            Id = "effect.destruction_heal",
            Kind = EEffectKind.Destruction,
            Params = new Dictionary<string, object> { ["amount"] = 5, ["heal"] = true },
        };
        var probe = new BuffDto
        {
            Id = "buff.dest_probe",
            DurationType = EBuffDurationType.Permanent,
            Hooks = new BuffEffectHooksDto
            {
                OnDestructionTriggered = [new EffectRefDto { EffectId = markDest.Id }],
                OnHealDestructionTriggered = [new EffectRefDto { EffectId = markHeal.Id }],
            },
        };

        var effects = new Dictionary<string, EffectDto>
        {
            [destruction.Id] = destruction,
            [healDestruction.Id] = healDestruction,
            [markDest.Id] = markDest,
            [markHeal.Id] = markHeal,
        };
        var buffs = new Dictionary<string, BuffDto>
        {
            [destMark.Id] = destMark,
            [healMark.Id] = healMark,
            [probe.Id] = probe,
        };
        if (loopHook)
        {
            var loopEffect = new EffectDto
            {
                Id = "effect.destruction_loop",
                Kind = EEffectKind.Destruction,
                Params = new Dictionary<string, object> { ["amount"] = 1 },
            };
            effects[loopEffect.Id] = loopEffect;
            buffs[probe.Id] = new BuffDto
            {
                Id = "buff.dest_loop_probe",
                DurationType = EBuffDurationType.Permanent,
                Hooks = new BuffEffectHooksDto
                {
                    OnDestructionTriggered = [new EffectRefDto { EffectId = loopEffect.Id }],
                },
            };
            probe = buffs[probe.Id];
        }

        var builder = CombatSimulationTestBuilder.Create()
            .WithCharacters(2, maxHp: 100, healPower: 0)
            .WithEnemies(1, maxHp: 1000)
            .WithInitialPhase(ECombatPhase.Player);
        foreach (var effect in effects.Values)
            builder.WithEffect(effect);
        foreach (var buff in buffs.Values)
            builder.WithBuff(buff);
        return builder.Build();
    }

    [Test]
    public void Destruction_hooks_fire_separately_for_normal_and_heal_variants_for_all_player_characters()
    {
        using var sim = BuildDestructionHookSim(out _, out _);
        // 两名角色各持一份监听被动（保持默认 Self 作用域）：FireForAllPlayerCharacters 遍历每名玩家角色。
        sim.Buffs.Apply(sim, Player(0), "buff.dest_probe");
        sim.Buffs.Apply(sim, Player(1), "buff.dest_probe");
        var chars = sim.PlayerTeam.Characters;

        sim.EffectExecutor.ExecuteEffectRef(
            new EffectRefDto { EffectId = "effect.destruction" }, sim, Player(0), [Player(0)]);
        Assert.That(sim.Marble.Count, Is.EqualTo(10d).Within(0.001));
        Assert.That(sim.Marble.HealCount, Is.EqualTo(0d).Within(0.001));
        foreach (var character in chars)
        {
            Assert.That(character.Buffs.Find("buff.dest_mark"), Is.Not.Null, "毁灭钩子按全队角色分发（默认目标为各自自身）");
            Assert.That(character.Buffs.Find("buff.heal_dest_mark"), Is.Null, "毁灭不触发治疗毁灭钩子");
        }

        sim.EffectExecutor.ExecuteEffectRef(
            new EffectRefDto { EffectId = "effect.destruction_heal" }, sim, Player(0), [Player(0)]);
        Assert.That(sim.Marble.Count, Is.EqualTo(10d).Within(0.001), "治疗毁灭不增加普通 Count");
        Assert.That(sim.Marble.HealCount, Is.EqualTo(5d).Within(0.001));
        foreach (var character in chars)
            Assert.That(character.Buffs.Find("buff.heal_dest_mark"), Is.Not.Null, "治疗毁灭钩子独立触发");
    }

    [Test]
    public void Destruction_hook_dispatch_is_bounded_by_effect_execution_budget()
    {
        // 内容准入现已拒绝未守卫的同步广播死循环；效仿 ContentChainCycleTests 直接向 Store 注入，
        // 专门验证运行期 EffectExecutionBudget 的兜底拦截。
        using var sim = BuildDestructionHookSim(out _, out _, loopHook: false);
        var loopEffect = new EffectDto
        {
            Id = "effect.destruction_loop",
            Kind = EEffectKind.Destruction,
            Params = new Dictionary<string, object> { ["amount"] = 1 },
        };
        sim.Definitions.Store.EffectsMutable[loopEffect.Id] = loopEffect;
        sim.Definitions.Store.BuffsMutable["buff.dest_loop_probe"] = new BuffDto
        {
            Id = "buff.dest_loop_probe",
            DurationType = EBuffDurationType.Permanent,
            Hooks = new BuffEffectHooksDto
            {
                OnDestructionTriggered = [new EffectRefDto { EffectId = loopEffect.Id }],
            },
        };
        sim.Buffs.Apply(sim, Player(0), "buff.dest_loop_probe");

        var effectId = sim.PlayerTeam.Characters[0].Buffs.Find("buff.dest_loop_probe")!.Def.Hooks
            .OnDestructionTriggered[0].EffectId;
        Assert.That(effectId, Is.EqualTo("effect.destruction_loop"));

        Assert.DoesNotThrow(() => sim.EffectExecutor.ExecuteEffectRef(
            new EffectRefDto { EffectId = "effect.destruction_loop" }, sim, Player(0), [Player(0)]));
        Assert.That(sim.RejectedEffectExecutionCount, Is.GreaterThan(0), "EffectExecutionBudget 必须拦截无限递归");
        Assert.That(sim.Marble.Count, Is.LessThan(100d), "递归层数受预算上限约束");
    }

    #endregion

    #region 6. BuffStacksScaled teamWide / perGroup / cap & Batch 1 compatibility

    [Test]
    public void BuffStacksScaled_teamWide_aggregates_all_players_per_group_and_caps()
    {
        var pact = new BuffDto
        {
            Id = "buff.pact",
            MaxStacks = 10,
            StackRule = EBuffStackRule.Add,
            DurationType = EBuffDurationType.Permanent,
        };
        var teamHeal = new BuffDto
        {
            Id = "buff.team_heal",
            StackRule = EBuffStackRule.Replace,
            DurationType = EBuffDurationType.Permanent,
            ApplyScope = EBuffApplyScope.AllAllies,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.HealingDealtScale,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto
                    {
                        Kind = EMagnitudeKind.BuffStacksScaled,
                        BuffId = pact.Id,
                        TeamWide = true,
                        PerGroup = 3,
                        ValuePerStep = 0.25f,
                        Cap = 0.5f,
                    },
                },
            ],
        };
        using var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(3, maxHp: 250, healPower: 0)
            .WithEnemies(1, maxHp: 1000)
            .WithBuff(pact)
            .WithBuff(teamHeal)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
        var chars = sim.PlayerTeam.Characters;

        sim.Buffs.Apply(sim, Player(0), teamHeal.Id);
        foreach (var ch in chars)
            Assert.That(ch.Asc.GetCurrentValue(AttributeIds.HealingDealtScale), Is.EqualTo(0f).Within(0.001f));

        for (var i = 0; i < 2; i++)
            sim.Buffs.Apply(sim, Player(0), pact.Id);
        sim.Buffs.Apply(sim, Player(1), pact.Id);
        for (var i = 0; i < 3; i++)
            sim.Buffs.Apply(sim, Player(2), pact.Id);
        // 全队共 6 层 → 6 / 3 = 2 档 → 2 × 0.25 = 0.5，全员立即生效（含未直接叠层的角色）。
        foreach (var ch in chars)
            Assert.That(ch.Asc.GetCurrentValue(AttributeIds.HealingDealtScale), Is.EqualTo(0.5f).Within(0.001f));

        // 再叠层：封顶 0.5。
        sim.Buffs.Apply(sim, Player(0), pact.Id);
        sim.Buffs.Apply(sim, Player(1), pact.Id);
        Assert.That(sim.PlayerTeam.CountTeamBuffStacks(pact.Id), Is.EqualTo(8));
        foreach (var ch in chars)
            Assert.That(ch.Asc.GetCurrentValue(AttributeIds.HealingDealtScale), Is.EqualTo(0.5f).Within(0.001f), "cap 0.5 封顶");

        // 驱散玩家 2 的 3 层 → 全队剩 5 层 → 1 档 0.25，其他角色修正即时回落。
        sim.Buffs.Dispel(sim, Player(2), pact.Id);
        Assert.That(sim.PlayerTeam.CountTeamBuffStacks(pact.Id), Is.EqualTo(5));
        foreach (var ch in chars)
            Assert.That(ch.Asc.GetCurrentValue(AttributeIds.HealingDealtScale), Is.EqualTo(0.25f).Within(0.001f));
    }

    [Test]
    public void BuffStacksScaled_defaults_keep_single_holder_batch1_semantics_unchanged()
    {
        var might = new BuffDto
        {
            Id = "buff.might",
            MaxStacks = 6,
            StackRule = EBuffStackRule.Add,
            DurationType = EBuffDurationType.Permanent,
        };
        var passive = new BuffDto
        {
            Id = "buff.passive",
            StackRule = EBuffStackRule.Replace,
            DurationType = EBuffDurationType.Permanent,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.MaxHealth,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto
                    {
                        Kind = EMagnitudeKind.BuffStacksScaled,
                        BuffId = might.Id,
                        ValuePerStack = 10f,
                    },
                },
            ],
        };
        using var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(2, maxHp: 250, attack: 20)
            .WithEnemies(1, maxHp: 1000)
            .WithBuff(might)
            .WithBuff(passive)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
        var chars = sim.PlayerTeam.Characters;
        sim.Buffs.Apply(sim, Player(0), passive.Id);
        for (var i = 0; i < 3; i++)
            sim.Buffs.Apply(sim, Player(0), might.Id);

        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.MaxHealth), Is.EqualTo(280f).Within(0.01f),
            "3 层 × 10 = +30（默认 perGroup 1 / valuePerStep 0 → valuePerStack）");
        Assert.That(chars[1].Asc.GetCurrentValue(AttributeIds.MaxHealth), Is.EqualTo(250f).Within(0.01f),
            "teamWide 默认 false：仅持有者自身生效");
        Assert.That(sim.PlayerTeam.MaxHp, Is.EqualTo(530));

        sim.Buffs.Dispel(sim, Player(0), might.Id);
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.MaxHealth), Is.EqualTo(250f).Within(0.01f));
        Assert.That(sim.PlayerTeam.MaxHp, Is.EqualTo(500));
    }

    #endregion

    #region 7. CardDamageDealtScale on explicit Card category

    private static CombatSimulation BuildCardCategorySim(out SkillDto cardSkill)
    {
        var direct = new EffectDto
        {
            Id = "effect.card_category",
            Kind = EEffectKind.Damage,
            Params = new Dictionary<string, object>
            {
                ["amount"] = 10f,
                ["category"] = "Card",
            },
        };
        var directExtra = new EffectDto
        {
            Id = "effect.extra_card",
            Kind = EEffectKind.Damage,
            Params = new Dictionary<string, object>
            {
                ["amount"] = 10f,
                ["category"] = "Skill",
                ["extraCategories"] = new List<object> { "Card" },
            },
        };
        var plain = new EffectDto
        {
            Id = "effect.plain_damage",
            Kind = EEffectKind.Damage,
            Params = new Dictionary<string, object> { ["amount"] = 10f },
        };
        var gas = new EffectDto
        {
            Id = "effect.gas_card_category",
            Kind = EEffectKind.Damage,
            Params = new Dictionary<string, object>
            {
                ["damageGameplayEffectId"] = "ge.card_probe",
                ["amount"] = 10f,
                ["attackScale"] = 0f,
                ["category"] = "Card",
            },
        };
        var ge = new GameplayEffectDefDto
        {
            Id = "ge.card_probe",
            Executions =
            [
                new ExecutionDefDto { Kind = "Damage", DamageType = "Elemental", Element = "Yellow", AttackScale = 0f },
            ],
        };
        cardSkill = new SkillDto
        {
            Id = "skill.card_category",
            EffectRefs = [new EffectRefDto { EffectId = gas.Id }],
        };
        var builder = CombatSimulationTestBuilder.Create()
            .WithCharacters(2, maxHp: 100, healPower: 0)
            .WithEnemies(1, maxHp: 100000)
            .WithGameplayEffect(ge)
            .WithSkill(cardSkill)
            .WithInitialPhase(ECombatPhase.Player);
        foreach (var definition in new[] { direct, directExtra, plain, gas })
            builder.WithEffect(definition);
        return builder.Build();
    }

    private static float ExecuteDamageEffect(CombatSimulation sim, string effectId, int sourceIndex = 0)
    {
        var enemy = sim.EnemyTeam.Enemies[0];
        var before = enemy.CurrentHp;
        sim.EffectExecutor.ExecuteEffectRef(
            new EffectRefDto { EffectId = effectId }, sim, Player(sourceIndex), [Enemy(0)]);
        return before - enemy.CurrentHp;
    }

    [Test]
    public void CardDamageDealtScale_applies_to_explicit_card_category_outside_card_context_on_direct_and_gas_paths()
    {
        using var sim = BuildCardCategorySim(out var cardSkill);
        var chars = sim.PlayerTeam.Characters;
        chars[0].Asc.SetBaseValue(AttributeIds.CardDamageDealtScale, 0.5f);
        chars[1].Asc.SetBaseValue(AttributeIds.CardDamageDealtScale, 0.5f);

        Assert.That(sim.CurrentCardType, Is.Null);
        Assert.That(sim.IsInCSkillContext, Is.False);
        Assert.That(ExecuteDamageEffect(sim, "effect.plain_damage"), Is.EqualTo(10f).Within(0.001f), "未声明 Card 不吃卡伤");
        Assert.That(ExecuteDamageEffect(sim, "effect.card_category"), Is.EqualTo(15f).Within(0.001f),
            "非卡牌主动技显式 category: Card 生效");
        Assert.That(ExecuteDamageEffect(sim, "effect.extra_card"), Is.EqualTo(15f).Within(0.001f),
            "extraCategories: [Card] 生效");
        Assert.That(ExecuteDamageEffect(sim, "effect.gas_card_category"), Is.EqualTo(15f).Within(0.001f),
            "GAS 通道同样应用 CardDamageDealtScale");

        // 预览与执行同口径（active skill 无 card 上下文，但显式 Card 类别仍计入）。
        var entry = SkillPayloadInspector.CollectEntries(sim.Definitions.Store, cardSkill).Single();
        Assert.That(CombatSkillValuePreview.PreviewDamage(sim, 0, card: null, cardSkill, entry), Is.EqualTo(15));
    }

    [Test]
    public void CardDamageDealtScale_is_blocked_for_non_caster_during_another_ally_card()
    {
        using var sim = BuildCardCategorySim(out _);
        var chars = sim.PlayerTeam.Characters;
        chars[0].Asc.SetBaseValue(AttributeIds.CardDamageDealtScale, 0.5f);
        chars[1].Asc.SetBaseValue(AttributeIds.CardDamageDealtScale, 0.5f);

        using (sim.EnterCardContext(ECardType.Physics, 1, (int)EElement.Yellow, 0f))
        {
            Assert.That(ExecuteDamageEffect(sim, "effect.card_category", sourceIndex: 0), Is.EqualTo(10f).Within(0.001f),
                "队友卡牌结算期间的被动触发不得偷取出牌者的卡牌增伤");
            Assert.That(ExecuteDamageEffect(sim, "effect.card_category", sourceIndex: 1), Is.EqualTo(15f).Within(0.001f),
                "当前出牌者本人仍吃 CardDamageDealtScale");
        }
    }

    #endregion

    #region 8. [跃迁] kw.leap play-on-discard

    private const string LeapCardId = "card.leap";
    private const string LeapDraw1CardId = "card.leap_loop";
    private const string FillerCardId = "card.filler";
    private const string LeapSkillId = "skill.leap_draw3";
    private const string LeapDraw1SkillId = "skill.leap_draw1";
    private const string SettledProbeBuffId = "buff.settled_probe";
    private const string SettledMarkBuffId = "buff.settled_mark";
    private const string LoopProbeBuffId = "buff.loop_settled_probe";

    private static Dictionary<string, CardDto> LeapCards() => new()
    {
        [LeapCardId] = new()
        {
            Id = LeapCardId,
            Cost = 4,
            CardType = ECardType.Support,
            TargetSide = ETargetSide.Self,
            TargetScope = ETargetScope.Self,
            TargetCount = 1,
            Tags = ["kw.leap"],
            SkillRefs = [new SkillRefDto { SkillId = LeapSkillId }],
        },
        [LeapDraw1CardId] = new()
        {
            Id = LeapDraw1CardId,
            Cost = 2,
            CardType = ECardType.Support,
            TargetSide = ETargetSide.Self,
            TargetScope = ETargetScope.Self,
            TargetCount = 1,
            Tags = ["kw.leap"],
            SkillRefs = [new SkillRefDto { SkillId = LeapDraw1SkillId }],
        },
        [FillerCardId] = new()
        {
            Id = FillerCardId,
            Cost = 1,
            CardType = ECardType.Support,
            TargetSide = ETargetSide.Self,
            TargetScope = ETargetScope.Self,
            TargetCount = 1,
        },
    };

    private static Dictionary<string, SkillDto> LeapSkills() => new()
    {
        [LeapSkillId] = new()
        {
            Id = LeapSkillId,
            EffectRefs = [new EffectRefDto { EffectId = "effect.leap_draw3" }],
        },
        [LeapDraw1SkillId] = new()
        {
            Id = LeapDraw1SkillId,
            EffectRefs = [new EffectRefDto { EffectId = "effect.leap_draw1" }],
        },
    };

    private static Dictionary<string, EffectDto> LeapEffects(bool includeLoop = false)
    {
        var effects = new Dictionary<string, EffectDto>
        {
            ["effect.leap_draw3"] = new()
            {
                Id = "effect.leap_draw3",
                Kind = EEffectKind.Draw,
                Params = new Dictionary<string, object> { ["count"] = 3 },
            },
            ["effect.leap_draw1"] = new()
            {
                Id = "effect.leap_draw1",
                Kind = EEffectKind.Draw,
                Params = new Dictionary<string, object> { ["count"] = 1 },
            },
            ["effect.settled_mark"] = new()
            {
                Id = "effect.settled_mark",
                Kind = EEffectKind.ApplyBuff,
                Params = new Dictionary<string, object> { ["buffId"] = SettledMarkBuffId },
            },
        };
        if (includeLoop)
        {
            effects["effect.loop_discard"] = new()
            {
                Id = "effect.loop_discard",
                Kind = EEffectKind.Discard,
                Params = new Dictionary<string, object> { ["count"] = 1, ["random"] = true },
            };
        }

        return effects;
    }

    private static Dictionary<string, SkillActionDto> LeapActions() => new()
    {
        ["action.discard_record"] = new()
        {
            Id = "action.discard_record",
            Kind = ESkillActionKind.DiscardAndRecord,
            Params = new Dictionary<string, object> { ["count"] = 1 },
        },
        ["action.discard_record_random"] = new()
        {
            Id = "action.discard_record_random",
            Kind = ESkillActionKind.DiscardAndRecord,
            Params = new Dictionary<string, object> { ["count"] = 1, ["random"] = true },
        },
    };

    private static Dictionary<string, BuffDto> LeapBuffs(bool includeLoop = false)
    {
        var buffs = new Dictionary<string, BuffDto>
        {
            [SettledMarkBuffId] = new()
            {
                Id = SettledMarkBuffId,
                DurationType = EBuffDurationType.Permanent,
            },
            [SettledProbeBuffId] = new()
            {
                Id = SettledProbeBuffId,
                DurationType = EBuffDurationType.Permanent,
                Hooks = new BuffEffectHooksDto
                {
                    OnCardSettled = [new EffectRefDto { EffectId = "effect.settled_mark" }],
                },
            },
        };
        if (includeLoop)
        {
            buffs[LoopProbeBuffId] = new()
            {
                Id = LoopProbeBuffId,
                DurationType = EBuffDurationType.Permanent,
                Hooks = new BuffEffectHooksDto
                {
                    OnCardSettled = [new EffectRefDto { EffectId = "effect.loop_discard" }],
                },
            };
        }

        return buffs;
    }

    private static CombatSimulation BuildLeapSim(string handCardId, string deckCardId, int deckSize, bool applySettledProbe = true)
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            cards: LeapCards(),
            skills: LeapSkills(),
            effects: LeapEffects(),
            skillActions: LeapActions(),
            buffs: LeapBuffs());
        var attrs = new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = 10f,
            [AttributeIds.MaxEnergy] = 5f,
            [AttributeIds.InitialEnergy] = 5f,
        };
        var character = CharacterBattleInstance.CreateForTests(
            "c0",
            attrs,
            Enumerable.Range(0, deckSize).Select(i => new CardRuntimeEntry(deckCardId, $"deck-{i}")));
        character.HandSlots[0].PlaceCard(handCardId, "rt-leap");
        character.RefillAvailableEnergy();
        var sim = new CombatSimulation(
            new PlayerTeamState([character], sharedMaxHp: 10),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 100)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 1);
        if (applySettledProbe)
            sim.Buffs.Apply(sim, Player(0), SettledProbeBuffId);
        return sim;
    }

    [Test]
    public void Leap_card_auto_plays_for_free_on_targeted_discard_and_counts_as_discarded()
    {
        using var sim = BuildLeapSim(LeapCardId, FillerCardId, deckSize: 6);
        var character = sim.PlayerTeam.Characters[0];
        var energyBefore = character.AvailableEnergy;
        sim.SetCurrentCardPaidCost(2);
        sim.SetDiscardChannel(EDiscardChannel.ActiveSkill);
        sim.SelectedDiscardCards = [new HandCardChoice(0, "rt-leap")];
        sim.Presentation.Drain();

        sim.EffectExecutor.ExecuteSkillActionRef(
            new SkillActionRefDto { ActionId = "action.discard_record" },
            sim,
            Player(0),
            [Player(0)]);

        Assert.That(character.Graveyard.Any(c => c.CardId == LeapCardId && c.RuntimeInstanceId == "rt-leap"), Is.True);
        Assert.That(sim.DiscardedCountThisTurn, Is.EqualTo(1));
        Assert.That(sim.LastDiscardCount, Is.EqualTo(1));
        Assert.That(sim.PlayedThisTurn.Any(p => p.CardId == LeapCardId && p.CharacterIndex == 0), Is.True);
        Assert.That(character.AvailableEnergy, Is.EqualTo(energyBefore), "跃迁免费打出不消耗能量");
        Assert.That(character.HandSlots.Count(s => !s.IsEmpty), Is.EqualTo(3), "抽 3 张牌");
        Assert.That(character.Buffs.Find(SettledMarkBuffId), Is.Not.Null, "触发 onCardSettled");
        Assert.That(sim.CurrentCardPaidCost, Is.EqualTo(2), "外层 CurrentCardPaidCost 恢复");
        Assert.That(sim.CurrentDiscardChannel, Is.EqualTo(EDiscardChannel.ActiveSkill), "外层 CurrentDiscardChannel 恢复");

        var events = sim.Presentation.Drain();
        Assert.That(events.OfType<CardDiscardedEvent>().Any(e => e.CardId == LeapCardId && e.Channel == EDiscardChannel.ActiveSkill), Is.True);
        Assert.That(events.OfType<CardSettleStartedEvent>().Any(e => e.CardId == LeapCardId && e.CharacterIndex == 0), Is.True);
        Assert.That(events.OfType<CardSettleEndedEvent>().Any(e => e.CardId == LeapCardId && e.CharacterIndex == 0), Is.True);
    }

    [Test]
    public void Leap_card_auto_plays_on_random_discard_and_via_DiscardRandomCards()
    {
        using (var sim = BuildLeapSim(LeapCardId, FillerCardId, deckSize: 6))
        {
            var character = sim.PlayerTeam.Characters[0];
            sim.SetDiscardChannel(EDiscardChannel.Other);
            sim.SetCurrentCardPaidCost(3);

            sim.EffectExecutor.ExecuteSkillActionRef(
                new SkillActionRefDto { ActionId = "action.discard_record_random" },
                sim,
                Player(0),
                [Player(0)]);

            Assert.That(sim.DiscardedCountThisTurn, Is.EqualTo(1));
            Assert.That(sim.LastDiscardCount, Is.EqualTo(1));
            Assert.That(character.Graveyard.Any(c => c.CardId == LeapCardId), Is.True);
            Assert.That(sim.PlayedThisTurn.Any(p => p.CardId == LeapCardId), Is.True);
            Assert.That(character.HandSlots.Count(s => !s.IsEmpty), Is.EqualTo(3));
            Assert.That(sim.CurrentCardPaidCost, Is.EqualTo(3));
            Assert.That(sim.CurrentDiscardChannel, Is.EqualTo(EDiscardChannel.Other));
        }

        using (var sim = BuildLeapSim(LeapCardId, FillerCardId, deckSize: 6))
        {
            var character = sim.PlayerTeam.Characters[0];
            var rng = new HostRng(7, "test.discard");
            var discarded = character.DiscardRandomCards(1, rng, sim);

            Assert.That(discarded, Is.EqualTo(1));
            Assert.That(character.Graveyard.Any(c => c.CardId == LeapCardId), Is.True);
            Assert.That(sim.PlayedThisTurn.Any(p => p.CardId == LeapCardId), Is.True);
            Assert.That(character.HandSlots.Count(s => !s.IsEmpty), Is.EqualTo(3), "DiscardRandomCards 同样触发跃迁抽 3");
        }
    }

    [Test]
    public void Leap_card_recursion_is_bounded_by_effect_execution_budget()
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            cards: LeapCards(),
            skills: LeapSkills(),
            effects: LeapEffects(includeLoop: true),
            skillActions: LeapActions(),
            buffs: LeapBuffs(includeLoop: true));
        var attrs = new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = 10f,
            [AttributeIds.MaxEnergy] = 5f,
            [AttributeIds.InitialEnergy] = 5f,
        };
        var character = CharacterBattleInstance.CreateForTests(
            "c0",
            attrs,
            Enumerable.Range(0, 12).Select(i => new CardRuntimeEntry(LeapDraw1CardId, $"loop-{i}")));
        character.HandSlots[0].PlaceCard(LeapDraw1CardId, "rt-loop");
        using var sim = new CombatSimulation(
            new PlayerTeamState([character], sharedMaxHp: 10),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 100)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 1);
        sim.Buffs.Apply(sim, Player(0), LoopProbeBuffId);

        var rng = new HostRng(3, "test.loop");
        Assert.DoesNotThrow(() => character.DiscardRandomCards(1, rng, sim));
        Assert.That(sim.RejectedEffectExecutionCount, Is.GreaterThan(0),
            "跃迁 + onCardSettled 弃牌 + 抽牌形成环时必须由 EffectExecutionBudget 终止");
        Assert.That(sim.PlayedThisTurn.Count, Is.LessThan(2000));
    }

    #endregion

    #region 9. RedPegScoreScale / RedPegScoreBonus / convertpegstoeffect / Chain

    [Test]
    public void RedPegScoreScale_attribute_exists_and_owner_slot_syncs_without_team_sum()
    {
        Assert.That(AttributeIds.RedPegScoreScale, Is.EqualTo("RedPegScoreScale"));
        Assert.That(BaseGameContent.ReadOnlyRegistry.Store.TryGetAttribute("RedPegScoreScale", out var attr), Is.True);
        Assert.That(attr.DefaultBase, Is.EqualTo(0f));

        using var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(2, maxHp: 100, healPower: 0)
            .WithEnemies(1, maxHp: 1000)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
        var chars = sim.PlayerTeam.Characters;
        chars[0].Asc.SetBaseValue(AttributeIds.RedPegScoreScale, 0.5f);
        chars[1].Asc.SetBaseValue(AttributeIds.RedPegScoreScale, 1.25f);

        Assert.That(sim.Marble.OwnerSlotIndex, Is.EqualTo(0));
        sim.SyncMarbleThresholds();
        Assert.That(sim.Marble.RedPegScoreBonus, Is.EqualTo(0.5d).Within(1e-6), "只读轮值角色自己的属性，不按人数相加");

        sim.Marble.BeginTurn(2, 2);
        Assert.That(sim.Marble.OwnerSlotIndex, Is.EqualTo(1));
        sim.SyncMarbleThresholds();
        Assert.That(sim.Marble.RedPegScoreBonus, Is.EqualTo(1.25d).Within(1e-6), "轮值切换后读取新轮值角色");

        // BeginMarblePhase 也会同步红钉加成。
        using var phaseSim = CombatSimulationTestBuilder.Create()
            .WithCharacters(2, maxHp: 100, healPower: 0)
            .WithEnemies(1, maxHp: 1000)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
        phaseSim.PlayerTeam.Characters[1].Asc.SetBaseValue(AttributeIds.RedPegScoreScale, 0.75f);
        phaseSim.Marble.BeginTurn(2, 2);
        phaseSim.BeginMarblePhase();
        Assert.That(phaseSim.Marble.RedPegScoreBonus, Is.EqualTo(0.75d).Within(1e-6));
    }

    [Test]
    public void RedPegScoreBonus_multiplies_red_peg_scoring_on_hit_and_score_paths_only()
    {
        using var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(1, maxHp: 100, healPower: 0)
            .WithEnemies(1, maxHp: 1000)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
        sim.Marble.ResetBoard(
        [
            new MarblePegDefinition("red", new MarbleVec(100f, 200f), 12f, 2, color: MarbleColor.Red),
            new MarblePegDefinition("blue", new MarbleVec(300f, 200f), 12f, 2, color: MarbleColor.Blue),
            new MarblePegDefinition("yellow", new MarbleVec(420f, 300f), 12f, 2, color: MarbleColor.Yellow),
        ]);
        sim.Marble.BeginTurn(1, 1);

        Assert.That(sim.Marble.TryTriggerPegHit("red", MarblePegHitSourceKind.Projectile, 1), Is.True);
        Assert.That(sim.Marble.Count, Is.EqualTo(2d).Within(1e-6), "无加成时红钉基础 2 点");

        sim.Marble.BeginTurn(1, 1);
        sim.Marble.RedPegScoreBonus = 0.5d;
        Assert.That(sim.Marble.TryTriggerPegHit("red", MarblePegHitSourceKind.Projectile, 1), Is.True);
        Assert.That(sim.Marble.Count, Is.EqualTo(3d).Within(1e-6), "红钉 ×(1 + 0.5) = 3");
        Assert.That(sim.Marble.TryTriggerPegHit("blue", MarblePegHitSourceKind.Projectile, 1), Is.True);
        Assert.That(sim.Marble.Count, Is.EqualTo(5d).Within(1e-6), "非红钉不受红钉强化影响");
        Assert.That(sim.Marble.TryTriggerPegScore("red", 1), Is.True);
        Assert.That(sim.Marble.Count, Is.EqualTo(8d).Within(1e-6), "记分（Score）路径同样乘红钉强化");
    }

    [Test]
    public void ConvertPegsToEffect_with_color_overrides_peg_color()
    {
        using var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(1, maxHp: 100, healPower: 0)
            .WithEnemies(1, maxHp: 1000)
            .WithSkillAction(new SkillActionDto
            {
                Id = "action.convert_red_charge",
                Kind = ESkillActionKind.ModifyMarbleBoard,
                Params = new Dictionary<string, object>
                {
                    ["op"] = "convertpegstoeffect",
                    ["count"] = 1,
                    ["color"] = "Red",
                    ["pegEffectKind"] = "Charge",
                    ["effectId"] = "peg.test_charge",
                    ["remainingTurns"] = 3,
                },
            })
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
        sim.Marble.ResetBoard([new MarblePegDefinition("p0", new MarbleVec(120f, 240f), 12f, 1, color: MarbleColor.Yellow)]);

        sim.EffectExecutor.ExecuteSkillActionRef(
            new SkillActionRefDto { ActionId = "action.convert_red_charge" }, sim, Player(0), [Player(0)]);

        var peg = sim.Marble.Pegs.Single();
        Assert.That(peg.Color, Is.EqualTo(MarbleColor.Red), "convertpegstoeffect 的 color 参数覆盖撞钉颜色");
        Assert.That(peg.AttachedEffect?.Kind, Is.EqualTo(EMarblePegEffectKind.Charge));
        Assert.That(sim.Marble.CountPegsByColor(MarbleColor.Red), Is.EqualTo(1));
    }

    [Test]
    public void Chain_peg_with_chainFilter_Color_and_chainColor_Red_targets_only_red_pegs()
    {
        using var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(1, maxHp: 100, healPower: 0)
            .WithEnemies(1, maxHp: 1000)
            .WithSkillAction(new SkillActionDto
            {
                Id = "action.convert_red_chain",
                Kind = ESkillActionKind.ModifyMarbleBoard,
                Params = new Dictionary<string, object>
                {
                    ["op"] = "convertpegstoeffect",
                    ["count"] = 1,
                    ["pegEffectKind"] = "Chain",
                    ["chainCharges"] = 1,
                    ["chainTargets"] = 5,
                    ["chainFilter"] = "Color",
                    ["chainColor"] = "Red",
                },
            })
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
        sim.Marble.ResetBoard([new MarblePegDefinition("src", new MarbleVec(100f, 200f), 12f, 1, color: MarbleColor.Yellow)]);

        sim.EffectExecutor.ExecuteSkillActionRef(
            new SkillActionRefDto { ActionId = "action.convert_red_chain" }, sim, Player(0), [Player(0)]);

        var src = sim.Marble.Pegs.Single();
        Assert.That(src.AttachedEffect?.Kind, Is.EqualTo(EMarblePegEffectKind.Chain));
        Assert.That(src.AttachedEffect!.ChainSpec!.Filter, Is.EqualTo(EMarbleChainTargetFilter.Color));
        Assert.That(src.AttachedEffect!.ChainSpec!.RequiredColor, Is.EqualTo(MarbleColor.Red));
        Assert.That(src.AttachedEffect!.ChainSpec!.TargetCount, Is.EqualTo(5));

        Assert.That(sim.Marble.TryAddPeg(new MarblePegDefinition("red1", new MarbleVec(200f, 300f), 12f, 1, color: MarbleColor.Red)), Is.True);
        Assert.That(sim.Marble.TryAddPeg(new MarblePegDefinition("red2", new MarbleVec(380f, 300f), 12f, 1, color: MarbleColor.Red)), Is.True);
        Assert.That(sim.Marble.TryAddPeg(new MarblePegDefinition("yellow1", new MarbleVec(260f, 480f), 12f, 1, color: MarbleColor.Yellow)), Is.True);

        var events = new List<MarbleEvent>();
        Assert.That(sim.Marble.TryTriggerPegHit("src", MarblePegHitSourceKind.Projectile, 1, events: events), Is.True);

        var chainEvent = events.OfType<MarbleChainTriggeredEvent>().SingleOrDefault();
        Assert.That(chainEvent, Is.Not.Null, "链参数应由 TryReadPegEffect 正确解析并触发");
        Assert.That(chainEvent!.TargetPegIds, Is.EquivalentTo(new[] { "red1", "red2" }), "只连锁红元素撞钉，排除黄色撞钉与来源钉");
        Assert.That(sim.Marble.Pegs.Single(p => p.Id == "src").AttachedEffect, Is.Null, "chainCharges 1 消耗后效果移除");
    }

    #endregion

    #region 10. Peg-color-scaled C-skill attack coefficient

    [Test]
    public void Peg_color_scaled_C_skill_attack_matches_between_execution_and_preview()
    {
        const string geId = "ge.c_peg_scale";
        const string effectId = "effect.c_peg_scale";
        var ge = new GameplayEffectDefDto
        {
            Id = geId,
            Executions =
            [
                new ExecutionDefDto { Kind = "Damage", DamageType = "Physical", Element = "Red", AttackScale = 1f },
            ],
        };
        var effect = new EffectDto
        {
            Id = effectId,
            Kind = EEffectKind.Damage,
            Params = new Dictionary<string, object>
            {
                ["damageGameplayEffectId"] = geId,
                ["amount"] = 0f,
                ["attackScale"] = 0f,
                ["perCCountAttackScale"] = 0.10f,
                ["scalePegColor"] = "Red",
                ["scalePegGroupSize"] = 2,
                ["perCCountPerPegGroupAttackScale"] = 0.01f,
            },
        };
        var skill = new SkillDto
        {
            Id = "skill.c_peg_scale",
            EffectRefs = [new EffectRefDto { EffectId = effectId }],
        };
        using var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(1, maxHp: 100, attack: 20, healPower: 0)
            .WithEnemies(1, maxHp: 100000)
            .WithGameplayEffect(ge)
            .WithEffect(effect)
            .WithSkill(skill)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
        var enemy = sim.EnemyTeam.Enemies[0];
        var entry = SkillPayloadInspector.CollectEntries(sim.Definitions.Store, skill).Single();

        // C=10, attackScale = 0 + 10×0.10 + 10×floor(redPegs/2)×0.01；attack=20。
        (int RedPegs, int Expected)[] cases = [(5, 24), (3, 22), (1, 20), (0, 20), (4, 24), (7, 26)];
        foreach (var (redPegs, expected) in cases)
        {
            SetRedPegs(sim, redPegs);
            using var scope = sim.EnterCSkillContext(10, 1f);

            var preview = CombatSkillValuePreview.PreviewDamage(sim, 0, card: null, skill, entry);
            enemy.WriteHealth(1000f);
            sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = effectId }, sim, Player(0), [Enemy(0)]);
            var actual = 1000f - enemy.CurrentHp;

            Assert.That(preview, Is.EqualTo(expected), $"红钉 {redPegs} 枚时预览");
            Assert.That(actual, Is.EqualTo(expected).Within(0.001f), $"红钉 {redPegs} 枚时执行（整数除法分组）");
        }
    }

    private static void SetRedPegs(CombatSimulation sim, int count)
    {
        var pegs = Enumerable.Range(0, count)
            .Select(i => new MarblePegDefinition(
                $"red-{i}",
                new MarbleVec(60f + (i % 5) * 80f, 150f + (i / 5) * 60f),
                12f,
                1,
                color: MarbleColor.Red))
            .ToArray();
        sim.Marble.ResetBoard(pegs);
    }

    #endregion
}
