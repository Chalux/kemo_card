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
using KemoCard.Mod.Combat.Orbs;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Combat;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// 充能球（元素球）运行时：队列语义、手动/满员触发、逐球伤害公式（产球者 100% 攻击加算、
/// 无防御、无连携）、特殊球触发效果、回合结束产出规则。
/// </summary>
[TestFixture]
public sealed class ChargeOrbTests
{
    private const string Blue = BuiltinOrbTypes.Blue;
    private const string Special = "special";
    private const string SparkBuffId = "buff.spark";

    #region 队列与触发门槛

    [Test]
    public void Grant_fills_queue_and_reaching_capacity_triggers_immediately()
    {
        using var sim = BuildSim(orbTypes: BuiltinOrbs());
        var enemy = sim.EnemyTeam.Enemies[0];
        var before = enemy.Asc.GetCurrentValue(AttributeIds.Health);

        Assert.That(sim.Orbs.Grant(sim, Blue, producerIndex: 0, count: 6), Is.True);
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(6), "未满员不入触发");

        Assert.That(sim.Orbs.Grant(sim, Blue, producerIndex: 0), Is.True);

        Assert.That(sim.Orbs.Queue.Count, Is.Zero, "第 7 个球入队即触发并清空");
        // 单球 = 6 + 100%×物攻 10 = 16，7 球共 112。
        Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(before - 112f).Within(0.001f));
    }

    [Test]
    public void Manual_trigger_needs_threshold_and_keeps_queue_when_rejected()
    {
        using var sim = BuildSim(orbTypes: BuiltinOrbs());
        sim.Orbs.Grant(sim, Blue, producerIndex: 0, count: 3);

        var rejected = sim.Orbs.TriggerManual(sim);

        Assert.That(rejected.Triggered, Is.False);
        Assert.That(rejected.Error, Does.Contain("不足"));
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(3), "不足门槛时不动队列");

        sim.Orbs.Grant(sim, Blue, producerIndex: 0);
        var triggered = sim.Orbs.TriggerManual(sim);

        Assert.That(triggered.Triggered, Is.True);
        Assert.That(triggered.ClearedByType[Blue], Is.EqualTo(4));
        Assert.That(sim.Orbs.Queue.Count, Is.Zero);
    }

    [Test]
    public void Manual_trigger_is_repeatable_within_the_same_phase()
    {
        using var sim = BuildSim(orbTypes: BuiltinOrbs(), enemyHp: 500);
        var enemy = sim.EnemyTeam.Enemies[0];
        var before = enemy.Asc.GetCurrentValue(AttributeIds.Health);

        sim.Orbs.Grant(sim, Blue, producerIndex: 0, count: 4);
        Assert.That(sim.Orbs.TriggerManual(sim).Triggered, Is.True);
        sim.Orbs.Grant(sim, Blue, producerIndex: 0, count: 4);
        Assert.That(sim.Orbs.TriggerManual(sim).Triggered, Is.True);

        Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(before - 128f).Within(0.001f), "两次各 4 球");
    }

    [Test]
    public void Unknown_orb_type_is_soft_failure()
    {
        using var sim = BuildSim(orbTypes: BuiltinOrbs());

        Assert.That(sim.Orbs.Grant(sim, "orb.missing", producerIndex: 0), Is.False);
        Assert.That(sim.Orbs.Queue.Count, Is.Zero);
    }

    #endregion

    #region 伤害公式

    [Test]
    public void Element_orb_uses_higher_attack_and_applies_dealt_and_taken_scales()
    {
        // 产球者：攻击 10 / 全伤害增加 25%；目标受伤倍率 50%。
        using var sim = BuildSim(
            orbTypes: BuiltinOrbs(),
            producerAttrs: new Dictionary<string, float>(StringComparer.Ordinal)
            {
                [AttributeIds.Attack] = 10f,
                [AttributeIds.DamageDealtScale] = 0.25f,
            });
        var enemy = sim.EnemyTeam.Enemies[0];
        enemy.Asc.SetBaseValue(AttributeIds.DamageTakenScale, 0.5f);
        var before = enemy.Asc.GetCurrentValue(AttributeIds.Health);

        sim.Orbs.Grant(sim, Blue, producerIndex: 0, count: 4);
        sim.Orbs.TriggerManual(sim);

        // 单球 = (6 + 1.0×10) × (1 + 0.25 增伤 + 0.5 受伤增加) = 28；4 球 = 112。
        Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(before - 112f).Within(0.001f));
    }

    [Test]
    public void Special_physical_damage_orb_uses_unified_attack_without_defense()
    {
        var customPhysicalOrb = "custom_physical";
        var orbTypes = BuiltinOrbs();
        orbTypes[customPhysicalOrb] = new OrbTypeDto
        {
            Id = customPhysicalOrb,
            DisplayNameId = "orb.custom_physical.name",
            DamageKind = EDamageKind.Physical,
            PerOrbAmount = 6f,
            AttackBonusScale = 1f,
        };
        using var sim = BuildSim(
            orbTypes: orbTypes,
            enemyHp: 500,
            producerAttrs: new Dictionary<string, float>(StringComparer.Ordinal)
            {
                [AttributeIds.Attack] = 20f,
            });
        var enemy = sim.EnemyTeam.Enemies[0];
        // 目标防御必须被忽略（元素/特殊物理球都不吃防御）。
        enemy.Asc.SetBaseValue(AttributeIds.Defense, 99f);

        sim.Orbs.Grant(sim, customPhysicalOrb, producerIndex: 0, count: 4);
        sim.Orbs.TriggerManual(sim);
        Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(500f - 104f).Within(0.001f), "4×(6+20)");
    }

    [Test]
    public void Producer_is_captured_at_grant_time()
    {
        // 球在获得时记录产球者：由弱角色产的球只吃弱角色的攻击。
        using var sim = BuildSim(
            orbTypes: BuiltinOrbs(),
            enemyHp: 500,
            producerAttrs: new Dictionary<string, float>(StringComparer.Ordinal)
            {
                [AttributeIds.Attack] = 30f,
            },
            secondAttrs: new Dictionary<string, float>(StringComparer.Ordinal)
            {
                [AttributeIds.Attack] = 2f,
            });
        var enemy = sim.EnemyTeam.Enemies[0];

        sim.Orbs.Grant(sim, Blue, producerIndex: 1, count: 4);
        sim.Orbs.TriggerManual(sim);

        Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(500f - 32f).Within(0.001f), "4×(6+2)");
    }

    [Test]
    public void Trigger_damages_every_alive_enemy_and_skips_dead_ones()
    {
        using var sim = BuildSim(orbTypes: BuiltinOrbs(), enemyCount: 2, enemyHp: 200);
        var alive = sim.EnemyTeam.Enemies[0];
        var dead = sim.EnemyTeam.Enemies[1];
        dead.ApplyDamage(dead.MaxHp);
        var aliveBefore = alive.Asc.GetCurrentValue(AttributeIds.Health);

        sim.Orbs.Grant(sim, Blue, producerIndex: 0, count: 4);
        var result = sim.Orbs.TriggerManual(sim);

        Assert.That(result.Triggered, Is.True);
        Assert.That(alive.Asc.GetCurrentValue(AttributeIds.Health), Is.EqualTo(aliveBefore - 64f).Within(0.001f));
        Assert.That(dead.Asc.GetCurrentValue(AttributeIds.Health), Is.Zero, "已阵亡敌人不结算");
    }

    [Test]
    public void Trigger_without_alive_target_clears_queue_without_damage()
    {
        using var sim = BuildSim(orbTypes: BuiltinOrbs());
        var enemy = sim.EnemyTeam.Enemies[0];
        enemy.ApplyDamage(enemy.MaxHp);

        sim.Orbs.Grant(sim, Blue, producerIndex: 0, count: 4);
        var result = sim.Orbs.TriggerManual(sim);

        Assert.That(result.Triggered, Is.True, "无目标也照常触发（避免满员卡死队列）");
        Assert.That(sim.Orbs.Queue.Count, Is.Zero);
        Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.Health), Is.Zero);
    }

    [Test]
    public void Special_orb_runs_its_trigger_effects_once_per_orb_with_producer_as_source()
    {
        var orbTypes = BuiltinOrbs();
        orbTypes[Special] = new OrbTypeDto
        {
            Id = Special,
            DisplayNameId = "orb.special.name",
            DealsDamage = false,
            TriggerEffects = [new EffectRefDto { EffectId = "effect.spark" }],
        };
        var spark = new BuffDto
        {
            Id = SparkBuffId,
            MaxStacks = 5,
            StackRule = EBuffStackRule.Add,
            DurationType = EBuffDurationType.Permanent,
        };
        using var sim = BuildSim(
            orbTypes: orbTypes,
            buffs: new Dictionary<string, BuffDto> { [SparkBuffId] = spark },
            effects: new Dictionary<string, EffectDto>
            {
                ["effect.spark"] = new()
                {
                    Id = "effect.spark",
                    Kind = EEffectKind.ApplyBuff,
                    Params = new Dictionary<string, object> { ["buffId"] = SparkBuffId },
                },
            });

        sim.Orbs.Grant(sim, Special, producerIndex: 1, count: 4);
        var result = sim.Orbs.TriggerManual(sim);

        Assert.That(result.Triggered, Is.True);
        var holder = sim.PlayerTeam.Characters[1].Buffs.Find(SparkBuffId);
        Assert.That(holder, Is.Not.Null, "特殊球效果以产球者为源");
        Assert.That(holder!.Stacks, Is.EqualTo(4), "每球执行一次效果");
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(SparkBuffId), Is.Null, "不落到其他角色");
    }

    [Test]
    public void Eternal_orbs_stay_in_queue_after_trigger_and_cap_at_three()
    {
        var orbTypes = BuiltinOrbs();
        orbTypes["eternal_special"] = new OrbTypeDto
        {
            Id = "eternal_special",
            DisplayNameId = "orb.eternal_special.name",
            DealsDamage = false,
            IsEternal = true,
            TriggerEffects = [new EffectRefDto { EffectId = "effect.spark" }],
        };
        var spark = new BuffDto
        {
            Id = SparkBuffId,
            MaxStacks = 20,
            StackRule = EBuffStackRule.Add,
            DurationType = EBuffDurationType.Permanent,
        };
        using var sim = BuildSim(
            orbTypes: orbTypes,
            enemyHp: 500,
            buffs: new Dictionary<string, BuffDto> { [SparkBuffId] = spark },
            effects: new Dictionary<string, EffectDto>
            {
                ["effect.spark"] = new()
                {
                    Id = "effect.spark",
                    Kind = EEffectKind.ApplyBuff,
                    Params = new Dictionary<string, object> { ["buffId"] = SparkBuffId },
                },
            });

        // 1. 最多容纳 3 颗永恒充能球，第 4 次授予被直接忽略。
        Assert.That(sim.Orbs.Grant(sim, "eternal_special", producerIndex: 0, count: 4), Is.True);
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(3));
        Assert.That(sim.Orbs.Queue.EternalCount, Is.EqualTo(3));
        Assert.That(sim.Orbs.Grant(sim, "eternal_special", producerIndex: 0, count: 1), Is.False);

        // 2. 只有 3 颗永恒球时不能满足 4 颗主动触发门槛，避免无限空刷。
        Assert.That(sim.Orbs.TriggerManual(sim).Triggered, Is.False);

        // 3. 补 1 颗普通蓝球达 4 颗后可主动触发：结算后仅清空蓝球，3 颗永恒球保持原相对顺序。
        sim.Presentation.Clear();
        Assert.That(sim.Orbs.Grant(sim, Blue, producerIndex: 1, count: 1), Is.True);
        var gained = sim.Presentation.Drain().OfType<OrbGainedEvent>().Single();
        Assert.That(gained.IsEternal, Is.False);

        var manual = sim.Orbs.TriggerManual(sim);
        Assert.That(manual.Triggered, Is.True);
        Assert.That(manual.ClearedByType["eternal_special"], Is.EqualTo(3));
        Assert.That(manual.ClearedByType[Blue], Is.EqualTo(1));
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(3));
        Assert.That(sim.Orbs.Queue.Orbs.All(o => o.OrbTypeId == "eternal_special" && o.IsEternal), Is.True);
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(SparkBuffId)?.Stacks, Is.EqualTo(3));

        var triggeredEvt = sim.Presentation.Drain().OfType<OrbsTriggeredEvent>().Single();
        Assert.That(triggeredEvt.RetainedOrbs, Is.Not.Null);
        Assert.That(triggeredEvt.RetainedOrbs!.Count, Is.EqualTo(3));

        // 4. 补 4 颗普通球达 7 颗满员自动触发：永恒球照常结算并继续保留。
        Assert.That(sim.Orbs.Grant(sim, Blue, producerIndex: 1, count: 4), Is.True);
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(3));
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(SparkBuffId)?.Stacks, Is.EqualTo(6));
    }

    #endregion

    #region 回合结束产出

    [Test]
    public void Turn_end_produces_one_most_played_element_orb_with_highest_attack_producer()
    {
        // c0：攻击 30；c1：攻击 20（产球者取全队攻击最高者）。
        using var sim = BuildSim(
            orbTypes: BuiltinOrbs(),
            cards: new Dictionary<string, CardDto>
            {
                ["card.blue_phys"] = new() { Id = "card.blue_phys", Element = (int)EElement.Blue, CardType = ECardType.Physics },
                ["card.red_magic"] = new() { Id = "card.red_magic", Element = (int)EElement.Red, CardType = ECardType.Magical },
            },
            producerAttrs: new Dictionary<string, float>(StringComparer.Ordinal)
            {
                [AttributeIds.Attack] = 30f,
            },
            secondAttrs: new Dictionary<string, float>(StringComparer.Ordinal)
            {
                [AttributeIds.Attack] = 20f,
            });

        sim.Orbs.GrantTurnEndOrbs(sim,
        [
            new PlayedCardRecord("card.blue_phys", 0),
            new PlayedCardRecord("card.blue_phys", 0),
            new PlayedCardRecord("card.red_magic", 1),
        ]);

        var orbs = sim.Orbs.Queue.Orbs;
        Assert.That(orbs, Has.Count.EqualTo(1), "每回合结束固定产出 1 颗四色元素球");
        Assert.That(orbs[0].OrbTypeId, Is.EqualTo(Blue), "蓝卡出现最多 → 蓝球");
        Assert.That(orbs[0].ProducerIndex, Is.EqualTo(0), "四属性球取全队攻击最高者");
    }

    [Test]
    public void Turn_end_without_played_cards_produces_one_random_element_orb()
    {
        using var sim = BuildSim(orbTypes: BuiltinOrbs());

        sim.Orbs.GrantTurnEndOrbs(sim, []);

        var orbs = sim.Orbs.Queue.Orbs;
        Assert.That(orbs, Has.Count.EqualTo(1));
        Assert.That(
            BuiltinOrbTypes.ElementOrbs.Select(entry => entry.OrbTypeId),
            Does.Contain(orbs[0].OrbTypeId));
    }

    [Test]
    public void Turn_end_production_is_deterministic_for_the_same_seed()
    {
        static string Describe(int seed)
        {
            using var sim = BuildSim(orbTypes: BuiltinOrbs(), runSeed: seed);
            sim.Orbs.GrantTurnEndOrbs(sim, []);
            return string.Join("|", sim.Orbs.Queue.Orbs.Select(orb => $"{orb.OrbTypeId}:{orb.ProducerIndex}"));
        }

        Assert.That(Describe(20260919), Is.EqualTo(Describe(20260919)), "同种子必须可复现");
    }

    /// <summary>
    /// 回合内球数（<c>CountOrbsTriggeredThisTurn</c>）的账期与<b>回合边界</b>对齐：
    /// 清账发生在回合开始，而不是"回合结束产球"——产球会即时触发并再次记账，
    /// 若在取走出牌记录时清账，上一回合结束产出的球就会被算进下一回合
    /// （「本回合每触发 1 个绿球 +100% 魔攻」凭空多算）。
    /// </summary>
    [Test]
    public void Orb_trigger_count_is_cleared_at_turn_start_not_when_played_cards_are_taken()
    {
        using var sim = BuildSim(orbTypes: BuiltinOrbs());

        sim.RecordOrbsTriggered(new Dictionary<string, int>(StringComparer.Ordinal) { [Blue] = 2 });
        Assert.That(sim.CountOrbsTriggeredThisTurn(0), Is.EqualTo(2));

        // 回合结束产球：取走出牌记录。此时**不得**清球数账。
        sim.TakePlayedThisTurn();
        Assert.That(
            sim.CountOrbsTriggeredThisTurn(0),
            Is.EqualTo(2),
            "取走出牌记录不得清球数账，否则同一时点产出的球会被算进下一回合");

        // 回合开始：清账，本回合只统计本回合触发的球。
        sim.ResetOrbsTriggeredThisTurn();
        Assert.That(sim.CountOrbsTriggeredThisTurn(0), Is.Zero, "回合开始必须清账");

        // 元素掩码筛选不受清账影响。
        sim.RecordOrbsTriggered(new Dictionary<string, int>(StringComparer.Ordinal) { [Blue] = 1 });
        Assert.That(sim.CountOrbsTriggeredThisTurn((int)EElement.Blue), Is.EqualTo(1));
        Assert.That(sim.CountOrbsTriggeredThisTurn((int)EElement.Green), Is.Zero);
    }

    #endregion

    #region 内容授予（效果 / 技能动作）

    [Test]
    public void GainOrb_effect_grants_orbs_with_source_as_producer()
    {
        using var sim = BuildSim(
            orbTypes: BuiltinOrbs(),
            effects: new Dictionary<string, EffectDto>
            {
                ["effect.gain"] = new()
                {
                    Id = "effect.gain",
                    Kind = EEffectKind.GainOrb,
                    Params = new Dictionary<string, object> { ["orbTypeId"] = Blue, ["count"] = 2 },
                },
            });

        sim.EffectExecutor.ExecuteEffectRef(
            new EffectRefDto { EffectId = "effect.gain" },
            sim,
            new CombatTargetRef(ECombatSide.Player, 1),
            [new CombatTargetRef(ECombatSide.Player, 1)]);

        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(2));
        Assert.That(sim.Orbs.Queue.Orbs.Select(orb => orb.ProducerIndex), Is.All.EqualTo(1));
    }

    [Test]
    public void GainOrb_skill_action_grants_orbs_with_source_as_producer()
    {
        using var sim = BuildSim(
            orbTypes: BuiltinOrbs(),
            skillActions: new Dictionary<string, SkillActionDto>
            {
                ["action.gain"] = new()
                {
                    Id = "action.gain",
                    Kind = ESkillActionKind.GainOrb,
                    Params = new Dictionary<string, object> { ["orbTypeId"] = Blue, ["count"] = 2 },
                },
            });

        sim.EffectExecutor.ExecuteSkillActionRef(
            new SkillActionRefDto { ActionId = "action.gain" },
            sim,
            new CombatTargetRef(ECombatSide.Player, 2),
            [new CombatTargetRef(ECombatSide.Player, 2)]);

        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(2));
        Assert.That(sim.Orbs.Queue.Orbs.Select(orb => orb.ProducerIndex), Is.All.EqualTo(2));
    }

    [Test]
    public void Validator_rejects_unknown_orb_type_and_empty_orb_definition()
    {
        var store = new GameDefinitionStore();
        store.EffectsMutable["effect.bad"] = new()
        {
            Id = "effect.bad",
            Kind = EEffectKind.GainOrb,
            Params = new Dictionary<string, object> { ["orbTypeId"] = "orb.missing" },
        };
        store.SkillActionsMutable["action.bad"] = new()
        {
            Id = "action.bad",
            Kind = ESkillActionKind.GainOrb,
        };
        store.OrbTypesMutable["orb.empty"] = new() { Id = "orb.empty" };

        var errors = new ContentDefinitionValidator().Validate(store);

        Assert.That(errors.Any(e => e.Message.Contains("Unknown orbTypeId 'orb.missing'")), Is.True);
        Assert.That(errors.Any(e => e.DefinitionId == "action.bad" && e.Message.Contains("orbTypeId")), Is.True);
        Assert.That(errors.Any(e => e.DefinitionId == "orb.empty"), Is.True, "空球（无伤害也无触发效果）必须被拒绝");
    }

    #endregion

    #region 装配

    private static Dictionary<string, OrbTypeDto> BuiltinOrbs() => new(StringComparer.Ordinal)
    {
        [Blue] = new()
        {
            Id = Blue,
            DisplayNameId = "orb.blue.name",
            DamageKind = EDamageKind.Elemental,
            Element = EElement.Blue,
            PerOrbAmount = 6f,
            AttackBonusScale = 1f,
        },
        [BuiltinOrbTypes.Red] = new()
        {
            Id = BuiltinOrbTypes.Red,
            DisplayNameId = "orb.red.name",
            DamageKind = EDamageKind.Elemental,
            Element = EElement.Red,
            PerOrbAmount = 6f,
            AttackBonusScale = 1f,
        },
        [BuiltinOrbTypes.Green] = new()
        {
            Id = BuiltinOrbTypes.Green,
            DisplayNameId = "orb.green.name",
            DamageKind = EDamageKind.Elemental,
            Element = EElement.Green,
            PerOrbAmount = 6f,
            AttackBonusScale = 1f,
        },
        [BuiltinOrbTypes.Yellow] = new()
        {
            Id = BuiltinOrbTypes.Yellow,
            DisplayNameId = "orb.yellow.name",
            DamageKind = EDamageKind.Elemental,
            Element = EElement.Yellow,
            PerOrbAmount = 6f,
            AttackBonusScale = 1f,
        },
    };

    private static IReadOnlyDictionary<string, float> DefaultAttrs(float attack = 10f) =>
        new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = 50f,
            [AttributeIds.Attack] = attack,
            [AttributeIds.MaxEnergy] = 10f,
            [AttributeIds.InitialEnergy] = 10f,
        };

    private static CombatSimulation BuildSim(
        IReadOnlyDictionary<string, OrbTypeDto> orbTypes,
        int enemyHp = 200,
        int enemyCount = 1,
        int runSeed = 20260919,
        IReadOnlyDictionary<string, CardDto>? cards = null,
        IReadOnlyDictionary<string, EffectDto>? effects = null,
        IReadOnlyDictionary<string, BuffDto>? buffs = null,
        IReadOnlyDictionary<string, SkillActionDto>? skillActions = null,
        IReadOnlyDictionary<string, float>? producerAttrs = null,
        IReadOnlyDictionary<string, float>? secondAttrs = null)
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            cards: cards,
            effects: effects,
            buffs: buffs,
            skillActions: skillActions,
            orbs: orbTypes);

        var characters = new List<CharacterBattleInstance>
        {
            CharacterBattleInstance.CreateForTests("c0", producerAttrs ?? DefaultAttrs()),
            CharacterBattleInstance.CreateForTests("c1", secondAttrs ?? DefaultAttrs(attack: 1f)),
            CharacterBattleInstance.CreateForTests("c2", DefaultAttrs(attack: 1f)),
            CharacterBattleInstance.CreateForTests("c3", DefaultAttrs(attack: 1f)),
        };
        var enemies = Enumerable.Range(0, enemyCount)
            .Select(i => new EnemyUnit($"e{i}", "slime", maxHp: enemyHp))
            .ToArray();

        return new CombatSimulation(
            new PlayerTeamState(characters, sharedMaxHp: 100),
            new EnemyTeamState(enemies),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: runSeed);
    }

    #endregion

    [Test]
    public void Chain_bonus_scale_in_content_params_cannot_spoof_damage_and_blocked_ge_does_not_fallback()
    {
        var geDamage = new GameplayEffectDefDto
        {
            Id = "ge.dmg",
            DurationPolicy = EDurationPolicy.Instant,
            ApplicationBlockedTags = ["state.block_dmg"],
            Executions = [new ExecutionDefDto { Kind = DamageExecution.DamageKind, AttackScale = 0f }],
        };
        var effDamage = new EffectDto
        {
            Id = "eff.dmg",
            Kind = EEffectKind.Damage,
            Params = new()
            {
                ["amount"] = 10f,
                ["damageGameplayEffectId"] = geDamage.Id,
                [DamageExecution.SetByCallerChainBonusScale] = 9f,
            },
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto>(StringComparer.Ordinal) { [effDamage.Id] = effDamage },
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto>(StringComparer.Ordinal) { [geDamage.Id] = geDamage });
        using var sim = NewOrbAlignSim(registry, enemyMaxHp: 200f);

        sim.EffectExecutor.ExecuteEffectRef(
            new EffectRefDto { EffectId = effDamage.Id },
            sim,
            new CombatTargetRef(ECombatSide.Player, 0),
            [new CombatTargetRef(ECombatSide.Enemy, 0)]);

        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(190f).Within(1e-3f),
            "内容参数中的 ChainBonusScale=9 不得放大伤害，应按宿主 CurrentChainBonus=0 结算 10 点");

        // 给目标挂阻断标签：GAS 阻断后不得回落直伤。
        sim.EnemyTeam.Enemies[0].Asc.Tags.AddTag("state.block_dmg");
        sim.EffectExecutor.ExecuteEffectRef(
            new EffectRefDto { EffectId = effDamage.Id },
            sim,
            new CombatTargetRef(ECombatSide.Player, 0),
            [new CombatTargetRef(ECombatSide.Enemy, 0)]);

        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(190f).Within(1e-3f),
            "配置了合法 GE 但被 ApplicationBlockedTags 阻断时，绝不得回落到无标签直伤");
    }


    [Test]
    public void Orb_uses_general_taken_scale_and_all_negative_attack_resolves_producer()
    {
        var magicOrb = new OrbTypeDto
        {
            Id = "orb.magic_test",
            DisplayNameId = "orb.magic_test",
            Element = EElement.Blue,
            DamageKind = EDamageKind.Physical,
            DealsDamage = true,
            PerOrbAmount = 20f,
            AttackBonusScale = 0f,
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            orbs: new Dictionary<string, OrbTypeDto>(StringComparer.Ordinal) { [magicOrb.Id] = magicOrb });
        using var sim = NewOrbAlignSim(registry, playerCount: 2, enemyMaxHp: 200f);
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.Attack, -10f);
        sim.PlayerTeam.Characters[1].Asc.SetBaseValue(AttributeIds.Attack, -3f);
        sim.PlayerTeam.Characters[1].Asc.SetBaseValue(AttributeIds.DamageDealtScale, 0.5f);
        sim.EnemyTeam.Enemies[0].Asc.SetBaseValue(AttributeIds.DamageTakenScale, 0.5f);

        // 传入 producerIndex = -1 强制走 ResolveHighestAttackCharacter：全员负攻下应选中 -3 的 1 号（带 +50% 增伤）。
        sim.Orbs.Grant(sim, magicOrb.Id, producerIndex: -1, count: 4);
        var result = sim.Orbs.TriggerManual(sim);

        Assert.That(result.Triggered, Is.True);
        // 每球 20 × (1 + 0.5 增伤 + 0.5 受伤倍率) = 40，共 4 球 = 160 伤害。
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(40f).Within(1e-3f),
            "全员负攻下正确选出攻击最高者（槽位 1），并正确叠乘增伤与受伤倍率");
    }


    private static CombatSimulation NewOrbAlignSim(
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

    [TestCase(false)]
    [TestCase(true)]
    public void Nonmatching_orb_batch_does_not_consume_the_hook_once_gate(bool perWave)
    {
        BaseGameContent.RegisterBuiltinConditions();
        var effect = new EffectDto
        {
            Id = "shield", Kind = EEffectKind.GainShield, Params = new() { ["amount"] = 1 },
            Conditions = [new() { Kind = "OrbTriggered", Params = new() { ["orbTypeId"] = "yellow" } }]
        };
        var buff = new BuffDto
        {
            Id = "conditional", DurationType = EBuffDurationType.Permanent,
            Hooks = new() { OnOrbTriggered = [new() { EffectId = effect.Id, Params = new() { [perWave ? "oncePerWave" : "oncePerTurn"] = true } }] }
        };
        using var sim = BuildAuditOrbSim(CombatTestHelper.CreateFullRegistry(effects: new Dictionary<string, EffectDto> { [effect.Id] = effect },
            buffs: new Dictionary<string, BuffDto> { [buff.Id] = buff }, orbs: new Dictionary<string, OrbTypeDto>
            { ["green"] = new() { Id = "green", Element = EElement.Green }, ["yellow"] = new() { Id = "yellow", Element = EElement.Yellow } }));
        sim.Buffs.Apply(sim, CombatTestHelper.Player(), buff.Id);
        sim.Orbs.Grant(sim, "green", 0, 7);
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Shield), Is.Zero);
        sim.Orbs.Grant(sim, "yellow", 0, 7);
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(1));
        sim.Orbs.Grant(sim, "yellow", 0, 7);
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(1));
    }

    [Test]
    public void Already_fired_once_hook_does_not_advance_random_target_selection()
    {
        var effect = new EffectDto { Id = "hit", Kind = EEffectKind.Damage, Params = new() { ["amount"] = 1 } };
        var buff = new BuffDto
        {
            Id = "once", DurationType = EBuffDurationType.Permanent,
            Hooks = new() { OnOrbTriggered = [new() { EffectId = effect.Id, Params = new() { ["oncePerTurn"] = true, ["hookTargets"] = "randomEnemy" } }] }
        };
        var registry = CombatTestHelper.CreateFullRegistry(effects: new Dictionary<string, EffectDto> { [effect.Id] = effect },
            buffs: new Dictionary<string, BuffDto> { [buff.Id] = buff }, orbs: new Dictionary<string, OrbTypeDto>
            { ["yellow"] = new() { Id = "yellow", Element = EElement.Yellow } });
        using var control = BuildAuditOrbSim(registry, enemyCount: 3);
        using var repeated = BuildAuditOrbSim(registry, enemyCount: 3);
        foreach (var sim in new[] { control, repeated })
        {
            sim.Buffs.Apply(sim, CombatTestHelper.Player(), buff.Id);
            sim.Orbs.Grant(sim, "yellow", 0, 7);
        }
        repeated.Orbs.Grant(repeated, "yellow", 0, 7);
        Assert.That(repeated.EnemyTeam.Enemies.Sum(enemy => enemy.CurrentHp), Is.EqualTo(299));
        Assert.That(repeated.RetargetRng.NextInt(0, 1000000), Is.EqualTo(control.RetargetRng.NextInt(0, 1000000)));
    }

    [Test]
    public void Inner_orb_trigger_masks_outer_batch_until_its_hooks_and_restores_it_on_exit()
    {
        using var sim = BuildAuditOrbSim(CombatTestHelper.CreateFullRegistry(orbs: new Dictionary<string, OrbTypeDto>
        { ["yellow"] = new() { Id = "yellow", Element = EElement.Yellow }, ["green"] = new() { Id = "green", Element = EElement.Green } }));
        sim.BeginOrbTriggeredBatch(["yellow"]);
        using (sim.EnterOrbTriggerScope())
        {
            Assert.That(sim.OrbBatchMatches((int)EElement.Yellow, null), Is.False);
            sim.BeginOrbTriggeredBatch(["green"]);
            Assert.That(sim.OrbBatchMatches((int)EElement.Green, null), Is.True);
            sim.EndOrbTriggeredBatch();
        }
        Assert.That(sim.OrbBatchMatches((int)EElement.Yellow, null), Is.True);
        sim.EndOrbTriggeredBatch();
        Assert.That(sim.OrbBatchMatches(0, null), Is.False);
    }

    [Test]
    public void nested_orb_batch_should_restore_outer_context()
    {
        BaseGameContent.RegisterBuiltinConditions();
        var grant = new EffectDto
        {
            Id = "grant", Kind = EEffectKind.GainOrb,
            Params = new() { ["orbTypeId"] = "green", ["count"] = 7 }
        };
        var shield = new EffectDto
        {
            Id = "shield", Kind = EEffectKind.GainShield, Params = new() { ["amount"] = 1 },
            Conditions = [new() { Kind = "OrbTriggered", Params = new() { ["orbTypeId"] = "yellow" } }]
        };
        var buff = new BuffDto
        {
            Id = "nested", DurationType = EBuffDurationType.Permanent,
            Hooks = new() { OnOrbTriggered = [new() { EffectId = grant.Id, Params = new() { ["oncePerTurn"] = true } }, new() { EffectId = shield.Id }] }
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto> { [grant.Id] = grant, [shield.Id] = shield },
            buffs: new Dictionary<string, BuffDto> { [buff.Id] = buff },
            orbs: new Dictionary<string, OrbTypeDto>
            {
                ["yellow"] = new() { Id = "yellow", Element = EElement.Yellow, DamageKind = EDamageKind.Elemental },
                ["green"] = new() { Id = "green", Element = EElement.Green, DamageKind = EDamageKind.Elemental }
            });
        using var sim = BuildAuditOrbSim(registry);
        sim.Buffs.Apply(sim, CombatTestHelper.Player(), buff.Id);
        sim.Orbs.Grant(sim, "yellow", 0, 7);
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(1),
            "Remaining outer onOrbTriggered hooks must retain the outer batch");
    }



    [Test]
    public void Full_queue_auto_trigger_before_onOrbGranted_lets_hook_granted_orb_enqueue()
    {
        var grant = new EffectDto
        {
            Id = "grant_green",
            Kind = EEffectKind.GainOrb,
            Params = new() { ["orbTypeId"] = "green", ["count"] = 1 },
        };
        var buff = new BuffDto
        {
            Id = "orb_granted_green",
            DurationType = EBuffDurationType.Permanent,
            Hooks = new()
            {
                OnOrbGranted =
                [
                    new()
                    {
                        EffectId = grant.Id,
                        Params = new() { ["oncePerTurn"] = true },
                    },
                ],
            },
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto> { [grant.Id] = grant },
            buffs: new Dictionary<string, BuffDto> { [buff.Id] = buff },
            orbs: new Dictionary<string, OrbTypeDto>
            {
                ["blue"] = new() { Id = "blue", Element = EElement.Blue, DamageKind = EDamageKind.Elemental },
                ["green"] = new() { Id = "green", Element = EElement.Green, DamageKind = EDamageKind.Elemental },
            });
        using var sim = BuildAuditOrbSim(registry);

        // 先填到 6/7，再挂上 onOrbGranted；第 7 颗入队即满员自动触发并清空队列，
        // 随后派发钩子赠送的绿球必须成功入队（旧顺序在满员时先派发钩子会吞球）。
        Assert.That(sim.Orbs.Grant(sim, "blue", 0, 6), Is.True);
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(6));
        sim.Buffs.Apply(sim, CombatTestHelper.Player(), buff.Id);
        sim.Presentation.Clear();

        Assert.That(sim.Orbs.Grant(sim, "blue", 0, 1), Is.True);

        Assert.That(sim.Orbs.Queue.Orbs.Select(orb => orb.OrbTypeId), Is.EqualTo(new[] { "green" }),
            "满员自动触发后，onOrbGranted 钩子赠送的充能球应正常进入队列");
        Assert.That(sim.Presentation.Drain().OfType<OrbsTriggeredEvent>().Count(), Is.EqualTo(1));
    }


    private static CombatSimulation BuildAuditOrbSim(GameDefinitionRegistry registry, int enemyCount = 1,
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
