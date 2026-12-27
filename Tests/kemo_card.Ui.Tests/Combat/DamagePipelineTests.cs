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
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Orbs;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules.Builtin;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Run.Ui.CombatUi;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// 伤害包管线统一（2026-09-19）：GAS 公式通道、直伤定值通道、充能球通道
/// 一律 先 <c>OnBeforeDamage</c>（可改数额 / 可完全抵消）→ 写入 → 后 <c>OnAfterDamage</c>（只读观测），
/// 且三条通道的目标受伤倍率口径一致。
/// </summary>
[TestFixture]
public sealed class DamagePipelineTests
{
    private const int SharedMaxHp = 100;
    private const string GeHitEffect = "effect.ge_hit";
    private const string RawHitEffect = "effect.raw_hit";

    #region GAS 通道

    [Test]
    public void Gas_damage_on_enemy_goes_through_before_and_after_hooks()
    {
        var rule = new RecordingRule { OverrideAmount = 1f };
        using var sim = Build(rule);
        var enemy = sim.EnemyTeam.Enemies[0];

        Execute(sim, GeHitEffect, [new CombatTargetRef(ECombatSide.Enemy, 0)]);

        // GAS 公式：Amount 10 + 100% 源物攻 10 − 目标物防 0 = 20；规则压到 1 后写入不得回到 20。
        Assert.That(rule.BeforeAmounts, Is.EqualTo(new[] { 20f }), "GAS 伤害必须进 OnBeforeDamage");
        Assert.That(rule.AfterAmounts, Is.EqualTo(new[] { 1f }), "OnAfterDamage 观测到的是最终写入数额");
        Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(99f), "规则修正后的数额才写进血量");
    }

    [Test]
    public void Gas_damage_on_player_slot_obeys_slot_reduction_rules()
    {
        // 归档计划（2026-07-28 战斗规格对齐）L422 的契约：玩家槽位伤害跑 DispatchBeforeDamage，
        // 槽位护盾/减伤在此参与，之后结果扣共享账本。
        var rule = new RecordingRule { OverrideAmount = 4f };
        using var sim = Build(rule, sharedMaxHp: SharedMaxHp);

        Execute(sim, GeHitEffect, [new CombatTargetRef(ECombatSide.Player, 1)]);

        Assert.That(rule.BeforeAmounts, Is.EqualTo(new[] { 20f }), "GAS 公式进入规则的是含 100% 物攻的数额");
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(SharedMaxHp - 4), "账本扣的是规则修正后的数额");
    }

    #endregion

    #region 直伤通道

    [Test]
    public void Direct_damage_multiplies_target_taken_scale_per_target()
    {
        using var sim = Build(rule: null, enemyCount: 2);
        var plain = sim.EnemyTeam.Enemies[0];
        var vulnerable = sim.EnemyTeam.Enemies[1];
        vulnerable.Asc.SetBaseValue(AttributeIds.DamageTakenScale, 1f);

        Execute(sim, RawHitEffect, [new CombatTargetRef(ECombatSide.Enemy, 0), new CombatTargetRef(ECombatSide.Enemy, 1)]);

        Assert.That(plain.Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(90f), "无受伤倍率 → 10");
        Assert.That(vulnerable.Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(80f), "受伤倍率 +100% → 20（逐目标算）");
    }

    [Test]
    public void Ledger_direct_damage_uses_team_asc_taken_scale()
    {
        using var sim = Build(rule: null);
        sim.PlayerTeam.Asc.SetBaseValue(AttributeIds.DamageTakenScale, 1f);

        Execute(sim, RawHitEffect, [CombatTargetRef.PlayerTeam]);

        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(SharedMaxHp - 20), "账本目标取队伍 ASC 的受伤倍率");
    }

    [Test]
    public void Direct_damage_broadcasts_after_damage()
    {
        var rule = new RecordingRule();
        using var sim = Build(rule);

        Execute(sim, RawHitEffect, [new CombatTargetRef(ECombatSide.Enemy, 0)]);

        Assert.That(rule.BeforeAmounts, Is.EqualTo(new[] { 10f }));
        Assert.That(rule.AfterAmounts, Is.EqualTo(new[] { 10f }));
    }

    #endregion

    #region 充能球通道

    [Test]
    public void Orb_damage_goes_through_the_pipeline_per_orb()
    {
        var rule = new RecordingRule();
        using var sim = Build(rule, orbTypes: BlueOrb());
        var enemy = sim.EnemyTeam.Enemies[0];

        sim.Orbs.Grant(sim, BuiltinOrbTypes.Blue, producerIndex: 0, count: 4);
        sim.Orbs.TriggerManual(sim);

        // 单球 = 6 + 100%×物攻 10 = 16；四球逐个结算 → 四次包。
        Assert.That(rule.BeforeAmounts, Is.EqualTo(new[] { 16f, 16f, 16f, 16f }));
        Assert.That(rule.AfterAmounts, Is.EqualTo(new[] { 16f, 16f, 16f, 16f }));
        Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(100f - 64f));
    }

    [Test]
    public void Fully_cancelled_damage_writes_nothing_and_does_not_broadcast_after()
    {
        var rule = new RecordingRule { OverrideAmount = 0f };
        using var sim = Build(rule, orbTypes: BlueOrb());
        var enemy = sim.EnemyTeam.Enemies[0];

        sim.Orbs.Grant(sim, BuiltinOrbTypes.Blue, producerIndex: 0, count: 4);
        sim.Orbs.TriggerManual(sim);

        Assert.That(rule.BeforeAmounts, Has.Count.EqualTo(4), "规则看得到每次球的伤害包");
        Assert.That(rule.AfterAmounts, Is.Empty, "完全抵消不产生伤害事件");
        Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(100f), "血量不变");
    }

    #endregion

    #region 装配

    private sealed class RecordingRule : ICombatRule
    {
        public string Id => "test.recording";

        public int Priority => 0;

        public List<float> BeforeAmounts { get; } = [];

        public List<float> AfterAmounts { get; } = [];

        /// <summary>非 null 时把每次伤害压成该数额（0 = 完全抵消）。</summary>
        public float? OverrideAmount { get; init; }

        public void OnBeforeDamage(CombatContext ctx, ref DamagePacket packet)
        {
            BeforeAmounts.Add(packet.Amount);
            if (OverrideAmount is { } amount)
                packet.Amount = amount;
        }

        public void OnAfterDamage(CombatContext ctx, in DamagePacket packet) => AfterAmounts.Add(packet.Amount);
    }

    private static Dictionary<string, OrbTypeDto> BlueOrb() => new(StringComparer.Ordinal)
    {
        [BuiltinOrbTypes.Blue] = new()
        {
            Id = BuiltinOrbTypes.Blue,
            DisplayNameId = "orb.blue.name",
            DamageKind = EDamageKind.Elemental,
            Element = EElement.Blue,
            PerOrbAmount = 6f,
            AttackBonusScale = 1f,
        },
    };

    private static CombatSimulation Build(
        ICombatRule? rule,
        int sharedMaxHp = SharedMaxHp,
        int enemyCount = 1,
        IReadOnlyDictionary<string, OrbTypeDto>? orbTypes = null)
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto>
            {
                [GeHitEffect] = new()
                {
                    Id = GeHitEffect,
                    Kind = EEffectKind.Damage,
                    Params = new Dictionary<string, object>
                    {
                        ["amount"] = 10,
                        ["damageGameplayEffectId"] = "ge.hit",
                    },
                },
                [RawHitEffect] = new()
                {
                    Id = RawHitEffect,
                    Kind = EEffectKind.Damage,
                    Params = new Dictionary<string, object> { ["amount"] = 10 },
                },
            },
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto>
            {
                ["ge.hit"] = new()
                {
                    Id = "ge.hit",
                    DurationPolicy = EDurationPolicy.Instant,
                    Executions = [new ExecutionDefDto { Kind = "Damage", DamageType = "Physical" }],
                },
            },
            orbs: orbTypes);

        var attrs = new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = 50f,
            [AttributeIds.Attack] = 10f,
            [AttributeIds.MaxEnergy] = 10f,
            [AttributeIds.InitialEnergy] = 10f,
        };
        var characters = Enumerable.Range(0, CombatConstants.SlotCount)
            .Select(index => CharacterBattleInstance.CreateForTests($"c{index}", attrs))
            .ToArray();
        var enemies = Enumerable.Range(0, enemyCount)
            .Select(index => new EnemyUnit($"e{index}", "slime", maxHp: 100))
            .ToArray();

        return new CombatSimulation(
            new PlayerTeamState(characters, sharedMaxHp),
            new EnemyTeamState(enemies),
            new CombatRuleEngine(rule is null ? [] : [rule]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20260919);
    }

    private static void Execute(CombatSimulation simulation, string effectId, IReadOnlyList<CombatTargetRef> targets) =>
        simulation.EffectExecutor.ExecuteEffectRef(
            new EffectRefDto { EffectId = effectId },
            simulation,
            new CombatTargetRef(ECombatSide.Player, 0),
            targets);

    #endregion

    [Test]
    public void Enemy_health_keeps_base_value_in_sync_for_instant_health_ge_and_recalculate()
    {
        var damageGe = new GameplayEffectDefDto
        {
            Id = "ge.instant_hp_dmg",
            DurationPolicy = EDurationPolicy.Instant,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.Health,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = -10f },
                },
            ],
        };
        var healGe = new GameplayEffectDefDto
        {
            Id = "ge.instant_hp_heal",
            DurationPolicy = EDurationPolicy.Instant,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.Health,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 25f },
                },
            ],
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            attributes: new Dictionary<string, AttributeDefDto>
            {
                [AttributeIds.Health] = new() { Id = AttributeIds.Health },
                [AttributeIds.MaxHealth] = new() { Id = AttributeIds.MaxHealth },
            },
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto>
            {
                [damageGe.Id] = damageGe,
                [healGe.Id] = healGe,
            });
        var enemy = new EnemyUnit("e0", "dummy", 100);
        using var sim = CreateCoreSim(registry, [enemy]);
        var applicator = new GameplayEffectApplicator(registry);
        var source = new CombatTargetRef(ECombatSide.Player, 0);
        var target = new CombatTargetRef(ECombatSide.Enemy, 0);

        Assert.That(enemy.Asc.GetBaseValue(AttributeIds.Health), Is.EqualTo(100f));
        Assert.That(applicator.ApplyToTargets(sim, source, [target], damageGe.Id), Is.True);
        Assert.That(enemy.CurrentHp, Is.EqualTo(90));
        Assert.That(enemy.Asc.GetBaseValue(AttributeIds.Health), Is.EqualTo(90f));

        // 治疗不得反伤，且夹紧在 MaxHealth 内。
        Assert.That(applicator.ApplyToTargets(sim, source, [target], healGe.Id), Is.True);
        Assert.That(enemy.CurrentHp, Is.EqualTo(100));
        Assert.That(enemy.Asc.GetBaseValue(AttributeIds.Health), Is.EqualTo(100f));

        // 造成部分伤害后重算聚合器不得回血或归零。
        DamagePipeline.Settle(sim, source, target, 35f);
        Assert.That(enemy.CurrentHp, Is.EqualTo(65));
        enemy.Asc.Aggregator.RecalculateAll();
        Assert.That(enemy.CurrentHp, Is.EqualTo(65));
    }

    [Test]
    public void Dead_enemy_stops_running_turn_buff_hooks_and_cannot_be_resurrected_by_heal()
    {
        var regenEffect = new EffectDto
        {
            Id = "eff.dummy_regen",
            Kind = EEffectKind.Heal,
            Params = new Dictionary<string, object> { ["amount"] = 10000f, ["healPowerScale"] = 0f },
        };
        var regenBuff = new BuffDto
        {
            Id = "buff.dummy_regen",
            DurationType = EBuffDurationType.Permanent,
            Hooks = new BuffEffectHooksDto
            {
                OnTurnStart = [new EffectRefDto { EffectId = regenEffect.Id }],
            },
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto> { [regenEffect.Id] = regenEffect },
            buffs: new Dictionary<string, BuffDto> { [regenBuff.Id] = regenBuff });

        var dummy0 = new EnemyUnit("e0", "dummy", 100);
        var dummy1 = new EnemyUnit("e1", "dummy", 100);
        using var sim = CreateCoreSim(registry, [dummy0, dummy1]);
        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Enemy, 0), regenBuff.Id);
        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Enemy, 1), regenBuff.Id);

        // 击杀 0 号木桩，打伤 1 号木桩。
        DamagePipeline.Settle(sim, new CombatTargetRef(ECombatSide.Player, 0), new CombatTargetRef(ECombatSide.Enemy, 0), 100f);
        DamagePipeline.Settle(sim, new CombatTargetRef(ECombatSide.Player, 0), new CombatTargetRef(ECombatSide.Enemy, 1), 40f);
        Assert.That(dummy0.IsAlive, Is.False);
        sim.Presentation.Clear();

        sim.Buffs.FireTurnStart(sim);
        var heals = sim.Presentation.Drain().OfType<HealedEvent>().ToArray();

        Assert.That(dummy0.IsAlive, Is.False, "死敌不得被再生 Buff 复活");
        Assert.That(dummy0.CurrentHp, Is.Zero);
        Assert.That(dummy1.CurrentHp, Is.EqualTo(100), "存活木桩照常回血");
        Assert.That(heals.Any(e => e.Target == new CombatTargetRef(ECombatSide.Enemy, 0)), Is.False);

        // 直接对死敌执行治疗效果同样被拒绝。
        sim.EffectExecutor.ExecuteEffectRef(
            new EffectRefDto { EffectId = regenEffect.Id },
            sim,
            new CombatTargetRef(ECombatSide.Enemy, 1),
            [new CombatTargetRef(ECombatSide.Enemy, 0)]);
        Assert.That(dummy0.IsAlive, Is.False);
    }

    private static CombatSimulation CreateCoreSim(
        KemoCard.Domain.Content.GameDefinitionRegistry registry,
        IReadOnlyList<EnemyUnit> enemies,
        BattleDto? battle = null,
        int characterCount = 1,
        ECombatPhase initialPhase = ECombatPhase.Player)
    {
        var characters = Enumerable.Range(0, characterCount)
            .Select(i => CharacterBattleInstance.CreateForTests(
                $"hero-{i}",
                new Dictionary<string, float>(StringComparer.Ordinal)
                {
                    [AttributeIds.MaxHealth] = 100f,
                    [AttributeIds.MaxEnergy] = 5f,
                    [AttributeIds.InitialEnergy] = 3f,
                },
                Enumerable.Range(0, 6).Select(c => new CardRuntimeEntry("card.basic", $"rt-{i}-{c}"))))
            .ToArray();
        var team = new PlayerTeamState(characters, 100 * characterCount);
        var enemyTeam = new EnemyTeamState(enemies);
        var rules = new CombatRuleEngine([new SharedHpDefeatRule(), new AllEnemiesDefeatedVictoryRule()]);
        return new CombatSimulation(team, enemyTeam, rules, registry, initialPhase: initialPhase, battle: battle);
    }

    [Test]
    public void Lifesteal_bypasses_healing_dealt_scale()
    {
        var lifestealGe = new GameplayEffectDefDto
        {
            Id = "ge.lifesteal_attack",
            DurationPolicy = EDurationPolicy.Instant,
            LifestealScale = 0.2f,
            Executions =
            [
                new ExecutionDefDto
                {
                    Kind = DamageExecution.DamageKind,
                    DamageType = "Physical",
                    AttackScale = 0f,
                },
            ],
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            attributes: new Dictionary<string, AttributeDefDto>
            {
                [AttributeIds.Health] = new() { Id = AttributeIds.Health },
                [AttributeIds.MaxHealth] = new() { Id = AttributeIds.MaxHealth },
                [AttributeIds.Attack] = new() { Id = AttributeIds.Attack },
                [AttributeIds.Defense] = new() { Id = AttributeIds.Defense },
                [AttributeIds.HealingDealtScale] = new() { Id = AttributeIds.HealingDealtScale },
            },
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto>
            {
                [lifestealGe.Id] = lifestealGe,
            });
        var players = Enumerable.Range(0, CombatConstants.SlotCount)
            .Select(i => CharacterBattleInstance.CreateForTests($"p{i}", new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 100f,
                [AttributeIds.Health] = 100f,
                [AttributeIds.Attack] = 0f,
                [AttributeIds.HealingDealtScale] = i == 0 ? 1.0f : 0f,
            }))
            .ToArray();
        var enemy = new EnemyUnit("enemy-0", "dummy", new Dictionary<string, float>
        {
            [AttributeIds.MaxHealth] = 200f,
            [AttributeIds.Health] = 200f,
            [AttributeIds.Defense] = 0f,
        });
        using var sim = new CombatSimulation(
            new PlayerTeamState(players, sharedMaxHp: 300),
            new EnemyTeamState([enemy]),
            new CombatRuleEngine([]),
            registry,
            runSeed: 42);
        sim.PlayerTeam.ApplySharedDamage(80f);
        var before = sim.PlayerTeam.SharedHpExact;

        var applicator = new GameplayEffectApplicator(registry);
        applicator.ApplyToTargets(
            sim,
            new CombatTargetRef(ECombatSide.Player, 0),
            [new CombatTargetRef(ECombatSide.Enemy, 0)],
            lifestealGe.Id,
            new Dictionary<string, object> { ["Amount"] = 100f });

        Assert.That(sim.PlayerTeam.SharedHpExact - before, Is.EqualTo(20f).Within(0.001f),
            "吸血应按实际生命损失的 20% 结算（20 点），绕过施法者的 HealingDealtScale（+100%）。");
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
            .Select(i => CharacterBattleInstance.CreateForTests($"c{i}", MechAttrs(attack: 0f)))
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
            .Select(i => CharacterBattleInstance.CreateForTests($"c{i}", MechAttrs(attack: 0f)))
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
    public void Zero_damage_counterattack_still_counts_as_triggered()
    {
        var registry = CombatTestHelper.CreateFullRegistry();
        var chars = Enumerable.Range(0, 4)
            .Select(i => CharacterBattleInstance.CreateForTests($"c{i}", MechAttrs(attack: 0f)))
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


    private static Dictionary<string, float> MechAttrs(float attack = 10f, float energy = 10f) => new(StringComparer.Ordinal)
    {
        [AttributeIds.MaxHealth] = 100f,
        [AttributeIds.Attack] = attack,
        [AttributeIds.Defense] = 0f,
        [AttributeIds.MaxEnergy] = energy,
        [AttributeIds.InitialEnergy] = energy,
    };

    private static Dictionary<string, object> MechJson(string raw) =>
        JsonSerializer.Deserialize<Dictionary<string, object>>(raw)!;

    #region 普攻受伤倍率

    [TestCase(40, 0, 0, 960)]
    [TestCase(10, 0, 0, 990)]
    [TestCase(40, -0.1f, -0.2f, 972)]
    public void Normal_attack_must_combine_general_and_normal_taken_scales(
        float attack, float generalTaken, float normalTaken, float expectedHp)
    {
        using var sim = BuildNormalTakenReviewSim();
        var attacker = sim.PlayerTeam.Characters[0].Asc;
        attacker.SetBaseValue(AttributeIds.Attack, attack);
        var target = sim.EnemyTeam.Enemies[0].Asc;
        target.SetBaseValue(AttributeIds.DamageTakenScale, generalTaken);
        target.SetBaseValue(AttributeIds.NormalAttackDamageTakenScale, normalTaken);

        LegacyNormalAttackTestHelper.Execute(sim.NormalAttacks, sim);

        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHp, Is.EqualTo(expectedHp).Within(0.001f));
    }

    #endregion

    private static CombatSimulation BuildNormalTakenReviewSim()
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

    [Test]
    public void Fixed_damage_result_should_report_actual_hp_loss()
    {
        using var sim = BuildAuditDamageSim(CombatTestHelper.CreateFullRegistry());
        var result = sim.EffectExecutor.ApplyFixedDamage(sim, CombatTestHelper.Player(), [CombatTestHelper.Enemy()], 1000);
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHp, Is.Zero);
        Assert.That(result, Is.EqualTo(100));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Overkill_channels_have_the_same_rule_shield_and_actual_loss_contract(bool gas)
    {
        var def = new GameplayEffectDefDto
        {
            Id = "hit", DurationPolicy = EDurationPolicy.Instant,
            Executions = [new() { Kind = "Damage", AttackScale = 0 }]
        };
        var rule = new ObserveDamageRule();
        using var sim = BuildAuditDamageSim(CombatTestHelper.CreateFullRegistry(gameplayEffects: new Dictionary<string, GameplayEffectDefDto> { [def.Id] = def }), rules: [rule]);
        sim.PlayerTeam.ApplySharedDamage(80);
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.Shield, 50);
        if (gas)
            new GameplayEffectApplicator(sim.Definitions).ApplyToTargets(sim, CombatTestHelper.Enemy(), [CombatTestHelper.Player()], def.Id, new Dictionary<string, object> { ["Amount"] = 100 });
        else
            sim.EffectExecutor.ApplyFixedDamage(sim, CombatTestHelper.Enemy(), [CombatTestHelper.Player()], 100);
        Assert.Multiple(() =>
        {
            Assert.That(rule.Before, Is.EqualTo(100));
            Assert.That(rule.After, Is.EqualTo(20));
            Assert.That(sim.PlayerTeam.SharedHpExact, Is.Zero);
            Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Shield), Is.Zero);
            Assert.That(sim.Presentation.Pending.OfType<DamageDealtEvent>().Single().Amount, Is.EqualTo(20));
        });
    }

    private sealed class ObserveDamageRule : ICombatRule
    {
        public string Id => "observe";
        public int Priority => 0;
        public float Before { get; private set; }
        public float After { get; private set; }
        public void OnBeforeDamage(CombatContext ctx, ref DamagePacket packet) => Before = packet.Amount;
        public void OnAfterDamage(CombatContext ctx, in DamagePacket packet) => After = packet.Amount;
    }

    [Test]
    public void Instant_ge_apply_hook_damage_is_not_transferred_twice()
    {
        var hit = new GameplayEffectDefDto
        {
            Id = "hit", DurationPolicy = EDurationPolicy.Instant,
            Executions = [new() { Kind = "Damage", AttackScale = 0 }]
        };
        var action = new SkillActionDto
        {
            Id = "apply_hit", Kind = ESkillActionKind.ApplyGameplayEffect,
            Params = new() { ["gameplayEffectId"] = hit.Id, ["Amount"] = 7 }
        };
        var parent = new GameplayEffectDefDto
        {
            Id = "parent", DurationPolicy = EDurationPolicy.Instant,
            Hooks = new() { OnApply = [new() { ActionId = action.Id }] }
        };
        using var sim = BuildAuditDamageSim(CombatTestHelper.CreateFullRegistry(
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto> { [hit.Id] = hit, [parent.Id] = parent },
            skillActions: new Dictionary<string, SkillActionDto> { [action.Id] = action }));
        new GameplayEffectApplicator(sim.Definitions).ApplyToTargets(sim, CombatTestHelper.Player(), [CombatTestHelper.Enemy()], parent.Id);
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHp, Is.EqualTo(93));
        Assert.That(sim.Presentation.Pending.OfType<DamageDealtEvent>().Count(), Is.EqualTo(1));
    }


    [Test]
    public void Periodic_enemy_ge_uses_the_same_shared_hp_damage_settlement()
    {
        var ge = new GameplayEffectDefDto
        {
            Id = "periodic", DurationPolicy = EDurationPolicy.HasDuration,
            DurationTurns = 2, PeriodTurns = 1, Executions = [new() { Kind = "Damage", AttackScale = 0 }]
        };
        using var sim = BuildAuditDamageSim(CombatTestHelper.CreateFullRegistry(gameplayEffects: new Dictionary<string, GameplayEffectDefDto> { [ge.Id] = ge }));
        new GameplayEffectApplicator(sim.Definitions).ApplyToTargets(sim, CombatTestHelper.Enemy(), [CombatTestHelper.Player()], ge.Id, new Dictionary<string, object> { ["Amount"] = 10 });
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.Shield, 6);
        sim.DomainManager.FireTurnStartHooks();
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(96));
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Health), Is.Zero);
    }


    [Test]
    public void Sibling_damage_actions_share_the_hit_budget_and_next_payload_gets_a_fresh_budget()
    {
        var ge = new GameplayEffectDefDto
        {
            Id = "hit", DurationPolicy = EDurationPolicy.Instant,
            Executions = [new() { Kind = "Damage", AttackScale = 0 }]
        };
        var action = new SkillActionDto
        {
            Id = "hit", Kind = ESkillActionKind.ApplyGameplayEffect,
            Params = new() { ["gameplayEffectId"] = ge.Id, ["Amount"] = 1, ["AttackCount"] = 999 }
        };
        using var sim = BuildAuditDamageSim(CombatTestHelper.CreateFullRegistry(gameplayEffects: new Dictionary<string, GameplayEffectDefDto> { [ge.Id] = ge },
            skillActions: new Dictionary<string, SkillActionDto> { [action.Id] = action }));
        sim.EnemyTeam.Enemies[0].Asc.Attributes.SetCurrentValue(AttributeIds.Health, 10000);
        var skill = new SkillDto { Id = "burst", ActionRefs = Enumerable.Range(0, 6).Select(_ => new SkillActionRefDto { ActionId = action.Id }).ToList() };
        SkillPayloadExecutor.Execute(sim, skill, CombatTestHelper.Player(), [CombatTestHelper.Enemy()]);
        var afterBurst = sim.EnemyTeam.Enemies[0].CurrentHp;
        Assert.That(afterBurst, Is.GreaterThanOrEqualTo(10000 - 4096));
        Assert.That(afterBurst, Is.LessThan(10000 - 3000));
        Assert.That(sim.RejectedEffectExecutionCount, Is.GreaterThan(0));
        SkillPayloadExecutor.Execute(sim, new SkillDto { Id = "one", ActionRefs = [new() { ActionId = action.Id, Params = new() { ["AttackCount"] = 1 } }] }, CombatTestHelper.Player(), [CombatTestHelper.Enemy()]);
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHp, Is.EqualTo(afterBurst - 1));
    }

    [TestCase(1000)]
    [TestCase(int.MaxValue)]
    public void Content_validation_rejects_attack_count_above_runtime_limit(int count)
    {
        var effect = new EffectDto { Id = "unbounded", Kind = EEffectKind.Damage, Params = new() { ["amount"] = 1, ["AttackCount"] = count } };
        var registry = CombatTestHelper.CreateFullRegistry(effects: new Dictionary<string, EffectDto> { [effect.Id] = effect });
        Assert.That(registry.Store.Effects.ContainsKey(effect.Id), Is.False);
    }

    [Test]
    public void lifesteal_should_count_only_this_ge_damage()
    {
        var child = new GameplayEffectDefDto
        {
            Id = "child", DurationPolicy = EDurationPolicy.Instant,
            Executions = [new() { Kind = "Damage", AttackScale = 0 }]
        };
        var parent = new GameplayEffectDefDto
        {
            Id = "parent", DurationPolicy = EDurationPolicy.Instant, LifestealScale = 1,
            Executions = [new() { Kind = "Damage", AttackScale = 0 }],
            Hooks = new() { OnApply = [new() { ActionId = "child_hit" }] }
        };
        var action = new SkillActionDto
        {
            Id = "child_hit", Kind = ESkillActionKind.ApplyGameplayEffect,
            Params = new() { ["gameplayEffectId"] = child.Id, ["Amount"] = 20 }
        };
        using var sim = BuildAuditDamageSim(CombatTestHelper.CreateFullRegistry(
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto> { [parent.Id] = parent, [child.Id] = child },
            skillActions: new Dictionary<string, SkillActionDto> { [action.Id] = action }));
        sim.PlayerTeam.ApplySharedDamage(50);
        new GameplayEffectApplicator(sim.Definitions).ApplyToTargets(sim, CombatTestHelper.Player(), [CombatTestHelper.Enemy()], parent.Id,
            new Dictionary<string, object> { ["Amount"] = 10 });
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHp, Is.EqualTo(70));
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(60), "Only the parent 10-point hit has lifesteal");
    }

    [TestCase(false, 1000)]
    [TestCase(true, int.MaxValue)]
    public void attack_count_is_clamped_in_direct_and_gas_channels(bool gas, int attackCount)
    {
        var effect = new EffectDto
        {
            Id = "many", Kind = EEffectKind.Damage,
            Params = new Dictionary<string, object> { ["amount"] = 1 }
        };
        var ge = new GameplayEffectDefDto
        {
            Id = "large_count", DurationPolicy = EDurationPolicy.Instant,
            Executions = [new() { Kind = "Damage", AttackScale = 0 }]
        };
        using var sim = BuildAuditDamageSim(CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto> { [effect.Id] = effect },
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto> { [ge.Id] = ge }));
        sim.EnemyTeam.Enemies[0].Asc.Attributes.SetCurrentValue(AttributeIds.Health, 2000);
        if (gas)
        {
            new GameplayEffectApplicator(sim.Definitions).ApplyToTargets(sim, CombatTestHelper.Player(), [CombatTestHelper.Enemy()], ge.Id,
                new Dictionary<string, object> { ["Amount"] = 1, ["AttackCount"] = attackCount });
        }
        else
        {
            sim.EffectExecutor.ExecuteEffectRef(
                new() { EffectId = effect.Id, Params = new() { ["AttackCount"] = attackCount } },
                sim, CombatTestHelper.Player(), [CombatTestHelper.Enemy()]);
        }
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHp, Is.EqualTo(1001), "两条通道都必须在 999 次封顶");
    }

    [Test]
    public void fallback_damage_still_records_the_taken_ledger()
    {
        var ge = new GameplayEffectDefDto
        {
            Id = "physical", DurationPolicy = EDurationPolicy.Instant,
            ApplicationRequiredTags = ["required"],
            Executions = [new() { Kind = "Damage", DamageType = "Physical", AttackScale = 0 }]
        };
        var effect = new EffectDto
        {
            Id = "fallback", Kind = EEffectKind.Damage,
            Params = new() { ["amount"] = 10, ["damageGameplayEffectId"] = ge.Id }
        };
        using var sim = BuildAuditDamageSim(CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto> { [effect.Id] = effect },
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto> { [ge.Id] = ge },
            gameplayTags: new Dictionary<string, GameplayTagDefDto> { ["required"] = new() { Id = "required" } }));
        sim.EffectExecutor.ExecuteEffectRef(new() { EffectId = effect.Id }, sim, CombatTestHelper.Enemy(), [CombatTestHelper.Player()]);
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(90));
        sim.RollDamageTurnLedger();
        Assert.That(sim.TookDamageLastTurn(0), Is.True, "Fallback damage must also emit a damage packet");
    }



    private static CombatSimulation BuildAuditDamageSim(GameDefinitionRegistry registry, int enemyCount = 1,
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
