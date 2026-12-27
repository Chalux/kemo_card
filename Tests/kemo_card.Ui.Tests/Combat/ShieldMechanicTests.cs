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
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// 护盾机制（2026-09-26）：<b>1 点护盾抵 1 点伤害</b>，只抵扣「敌方来源 + 点名自己槽位」的伤害；
/// 队伍账本（<c>scope: Team</c>）与自身结算的伤害（中毒 / 手牌槽伤害）不抵扣——与受击钩子同口径。
/// 护盾是可消耗资源，存在属性 base 值上，可叠加、无上限、战斗内永久。
/// </summary>
/// <remarks>
/// 用合成效果驱动，不依赖任何出货卡面；护盾在真实内容里的两个消费方（「热血阶梯」授予、
/// 卡特被动 4 受击授予）见 <see cref="CarterContentTests"/>。
/// </remarks>
[TestFixture]
public sealed class ShieldMechanicTests
{
    private const string GrantEffect = "test.grant_shield";
    private const string DamageEffect = "test.slot_damage";
    private const int ShieldGrant = 10;
    private const int DamageAmount = 30;
    private const int TeamMaxHp = 200;

    [Test]
    public void Gain_shield_effect_stacks_without_a_cap()
    {
        using var sim = BuildSim();

        Execute(sim, GrantEffect, Player(0), [Player(0)]);
        Execute(sim, GrantEffect, Player(0), [Player(0)]);

        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(20f));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Enemy_damage_is_absorbed_by_shield_then_the_overflow_reaches_the_ledger(bool granted)
    {
        using var sim = BuildSim();
        if (granted)
            Execute(sim, GrantEffect, Player(0), [Player(0)]);

        Execute(sim, DamageEffect, Enemy(0), [Player(0)]);

        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Shield), Is.Zero);
        Assert.That(
            sim.PlayerTeam.SharedHp,
            Is.EqualTo(granted ? TeamMaxHp - (DamageAmount - ShieldGrant) : TeamMaxHp - DamageAmount),
            granted ? "超出护盾的部分落到共享账本" : "无盾时全额落到共享账本");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Non_slot_damage_is_not_absorbed(bool teamLedger)
    {
        using var sim = BuildSim();
        Execute(sim, GrantEffect, Player(0), [Player(0)]);

        if (teamLedger)
            Execute(sim, DamageEffect, Enemy(0), [CombatTargetRef.PlayerTeam]);
        else
            Execute(sim, DamageEffect, Player(0), [Player(0)]);

        Assert.That(
            sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Shield),
            Is.EqualTo((float)ShieldGrant),
            teamLedger ? "账本目标没有具体受击角色，不吃分槽护盾" : "自身结算的来源不吃护盾");
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(TeamMaxHp - DamageAmount));
    }

    [Test]
    public void Shield_only_protects_the_character_that_holds_it()
    {
        using var sim = BuildSim();
        Execute(sim, GrantEffect, Player(1), [Player(1)]);

        Execute(sim, DamageEffect, Enemy(0), [Player(0)]);

        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Shield), Is.Zero);
        Assert.That(sim.PlayerTeam.Characters[1].Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo((float)ShieldGrant));
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(TeamMaxHp - DamageAmount), "没护盾的槽位照常扣账本");
    }

    #region 装配

    private static CombatTargetRef Player(int index) => new(ECombatSide.Player, index);

    private static CombatTargetRef Enemy(int index) => new(ECombatSide.Enemy, index);

    /// <summary>真实内容（含 <c>Shield</c> 属性定义）+ 两个只用于驱动的合成效果。</summary>
    private static GameDefinitionRegistry BuildRegistry()
    {
        var definitions = BaseGameContent.Load();
        var effects = new Dictionary<string, EffectDto>(definitions.Effects, StringComparer.Ordinal)
        {
            [GrantEffect] = new()
            {
                Id = GrantEffect,
                Kind = EEffectKind.GainShield,
                Params = new Dictionary<string, object>(StringComparer.Ordinal) { ["amount"] = ShieldGrant },
            },
            [DamageEffect] = new()
            {
                Id = DamageEffect,
                Kind = EEffectKind.Damage,
                Params = new Dictionary<string, object>(StringComparer.Ordinal) { ["amount"] = DamageAmount },
            },
        };

        var registry = new GameDefinitionRegistry();
        registry.Rebuild([new ModContentBundle("base.game", definitions with { Effects = effects })], out _);
        return registry;
    }

    private static CombatSimulation BuildSim()
    {
        var characters = Enumerable.Range(0, 4)
            .Select(index => CharacterBattleInstance.CreateForTests(
                $"c{index}",
                new Dictionary<string, float>(StringComparer.Ordinal)
                {
                    [AttributeIds.MaxHealth] = 50f,
                    [AttributeIds.Attack] = 10f,
                }))
            .ToArray();

        return new CombatSimulation(
            new PlayerTeamState(characters, sharedMaxHp: TeamMaxHp),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: 500)]),
            new CombatRuleEngine([]),
            BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20260926);
    }

    private static void Execute(
        CombatSimulation simulation,
        string effectId,
        CombatTargetRef source,
        CombatTargetRef[] targets) =>
        simulation.EffectExecutor.ExecuteEffectRef(
            new EffectRefDto { EffectId = effectId },
            simulation,
            source,
            targets);

    #endregion

    [Test]
    public void Shield_break_emits_hit_and_damage_before_on_shield_depleted_and_reports_exact_absorbed()
    {
        var reShield = new EffectDto { Id = "eff.reshield", Kind = EEffectKind.GainShield, Params = new() { ["amount"] = 50 } };
        var markerBuff = new BuffDto { Id = "test.depleted_marker", DurationType = EBuffDurationType.Permanent };
        var applyMarker = new EffectDto { Id = "eff.apply_marker", Kind = EEffectKind.ApplyBuff, Params = new() { ["buffId"] = markerBuff.Id } };
        var shieldReactor = new BuffDto
        {
            Id = "test.shield_reactor",
            DurationType = EBuffDurationType.Permanent,
            Hooks = new BuffEffectHooksDto
            {
                OnShieldDepleted =
                [
                    new EffectRefDto { EffectId = reShield.Id },
                    new EffectRefDto { EffectId = applyMarker.Id },
                ],
            },
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto>(StringComparer.Ordinal) { [reShield.Id] = reShield, [applyMarker.Id] = applyMarker },
            buffs: new Dictionary<string, BuffDto>(StringComparer.Ordinal) { [markerBuff.Id] = markerBuff, [shieldReactor.Id] = shieldReactor });
        using var sim = NewShieldAlignSim(registry, playerMaxHp: 100f);

        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), shieldReactor.Id);
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.Shield, 30f);
        sim.Presentation.Drain();

        var settlement = DamagePipeline.Settle(sim, new CombatTargetRef(ECombatSide.Enemy, 0), new CombatTargetRef(ECombatSide.Player, 0), 50f);

        Assert.That(settlement.ShieldAbsorbed, Is.EqualTo(30f).Within(1e-3f), "即使破盾钩子立刻补了 50 新盾，ShieldAbsorbed 仍须精确回报本次吸收的 30");
        Assert.That(settlement.HealthLoss, Is.EqualTo(20f).Within(1e-3f));
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(50f).Within(1e-3f));

        var events = sim.Presentation.Drain().ToList();
        var hitIndex = events.FindIndex(e => e is EnemyAttackHitEvent);
        var dmgIndex = events.FindIndex(e => e is DamageDealtEvent);
        var markerIndex = events.FindIndex(e => e is BuffAppliedEvent a && a.BuffId == markerBuff.Id);
        Assert.That(hitIndex, Is.GreaterThanOrEqualTo(0));
        Assert.That(dmgIndex, Is.GreaterThan(hitIndex));
        Assert.That(markerIndex, Is.GreaterThan(dmgIndex), "破盾钩子事件必须排在 EnemyAttackHitEvent 与 DamageDealtEvent 之后");
    }

    private static CombatSimulation NewShieldAlignSim(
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

    [Test]
    public void Shielded_direct_hit_should_still_fire_on_damaged()
    {
        var hit = new EffectDto { Id = "hit", Kind = EEffectKind.Damage, Params = new() { ["amount"] = 10 } };
        var heal = new EffectDto { Id = "heal", Kind = EEffectKind.Heal, Params = new() { ["amount"] = 5, ["healPowerScale"] = 0 } };
        var passive = new BuffDto
        {
            Id = "passive", DurationType = EBuffDurationType.Permanent,
            Hooks = new() { OnDamaged = [new() { EffectId = "heal", Params = new() { ["hookTargets"] = "team" } }] }
        };
        using var sim = BuildAuditShieldSim(CombatTestHelper.CreateFullRegistry(effects: new Dictionary<string, EffectDto> { [hit.Id] = hit, [heal.Id] = heal },
            buffs: new Dictionary<string, BuffDto> { [passive.Id] = passive }));
        sim.PlayerTeam.ApplySharedDamage(10);
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.Shield, 20);
        sim.Buffs.Apply(sim, CombatTestHelper.Player(), passive.Id);
        sim.EffectExecutor.ExecuteEffectRef(new() { EffectId = hit.Id }, sim, CombatTestHelper.Enemy(), [CombatTestHelper.Player()]);
        sim.FlushOnDamagedHits();
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(95));
    }

    [TestCase(EAttributeModifierOp.Add, 40f)]
    [TestCase(EAttributeModifierOp.Multiply, 5f)]
    [TestCase(EAttributeModifierOp.Override, 50f)]
    public void Shield_consumption_survives_all_modifier_operations_and_recalculation(EAttributeModifierOp operation, float magnitude)
    {
        var asc = new AbilitySystemComponent();
        asc.SetBaseValue(AttributeIds.Shield, 10);
        asc.Aggregator.SetModifiers(AttributeIds.Shield, [new AttributeModifier(operation, magnitude)]);
        Assert.That(asc.Aggregator.ConsumeCurrentValue(AttributeIds.Shield, 10), Is.EqualTo(10));
        asc.Aggregator.RecalculateAll();
        Assert.That(asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(40));
        Assert.That(asc.Aggregator.ConsumeCurrentValue(AttributeIds.Shield, 100), Is.EqualTo(40));
        asc.Aggregator.RecalculateAll();
        Assert.That(asc.GetCurrentValue(AttributeIds.Shield), Is.Zero);
    }

    [Test]
    public void Shield_stack_update_keeps_consumption_and_removed_capacity_does_not_create_future_debt()
    {
        var buff = new BuffDto
        {
            Id = "shield", DurationType = EBuffDurationType.Permanent, StackRule = EBuffStackRule.Add,
            MaxStacks = 2, Modifiers = [Add(AttributeIds.Shield, 50)]
        };
        var gain = new SkillActionDto { Id = "gain", Kind = ESkillActionKind.GainShield, Params = new() { ["amount"] = 10 } };
        using var sim = BuildAuditShieldSim(CombatTestHelper.CreateFullRegistry(buffs: new Dictionary<string, BuffDto> { [buff.Id] = buff },
            skillActions: new Dictionary<string, SkillActionDto> { [gain.Id] = gain }));
        var asc = sim.PlayerTeam.Characters[0].Asc;
        Assert.That(sim.Buffs.Apply(sim, CombatTestHelper.Player(), buff.Id).Success, Is.True);
        sim.EffectExecutor.ApplyFixedDamage(sim, CombatTestHelper.Enemy(), [CombatTestHelper.Player()], 10);
        Assert.That(sim.Buffs.Apply(sim, CombatTestHelper.Player(), buff.Id).Instance!.Stacks, Is.EqualTo(2));
        Assert.That(asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(90));
        Assert.That(sim.Buffs.Dispel(sim, CombatTestHelper.Player(), buff.Id), Is.EqualTo(1));
        sim.EffectExecutor.ExecuteSkillActionRef(new() { ActionId = gain.Id }, sim, CombatTestHelper.Player(), [CombatTestHelper.Player()]);
        Assert.That(asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(10));
    }

    [Test]
    public void GainShield_does_not_copy_active_modifiers_into_base_value()
    {
        var buff = new BuffDto { Id = "shield", DurationType = EBuffDurationType.Permanent, Modifiers = [Add(AttributeIds.Shield, 50)] };
        var gain = new SkillActionDto { Id = "gain", Kind = ESkillActionKind.GainShield, Params = new() { ["amount"] = 10 } };
        using var sim = BuildAuditShieldSim(CombatTestHelper.CreateFullRegistry(buffs: new Dictionary<string, BuffDto> { [buff.Id] = buff },
            skillActions: new Dictionary<string, SkillActionDto> { [gain.Id] = gain }));
        var asc = sim.PlayerTeam.Characters[0].Asc;
        sim.Buffs.Apply(sim, CombatTestHelper.Player(), buff.Id);
        sim.EffectExecutor.ApplyFixedDamage(sim, CombatTestHelper.Enemy(), [CombatTestHelper.Player()], 10);
        sim.EffectExecutor.ExecuteSkillActionRef(new() { ActionId = gain.Id }, sim, CombatTestHelper.Player(), [CombatTestHelper.Player()]);
        Assert.That(asc.GetBaseValue(AttributeIds.Shield), Is.EqualTo(10));
        Assert.That(asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(50));
        asc.Aggregator.RecalculateAll();
        Assert.That(asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(50));
    }


    private static CombatSimulation BuildAuditShieldSim(GameDefinitionRegistry registry, int enemyCount = 1,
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
