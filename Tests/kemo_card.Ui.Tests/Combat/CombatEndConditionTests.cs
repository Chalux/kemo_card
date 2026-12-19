using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Effects;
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

[TestFixture]
public sealed class CombatEndConditionTests
{
    [Test]
    public void Shared_hp_zero_triggers_defeat()
    {
        var sim = CombatSimulationTestBuilder.Standard();
        sim.PlayerTeam.ApplySharedDamage(sim.PlayerTeam.MaxHp);
        sim.CheckEndConditions();
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Defeat));
    }

    [Test]
    public void All_enemies_dead_triggers_victory_when_no_more_waves()
    {
        var sim = CombatSimulationTestBuilder.Standard();
        foreach (var enemy in sim.EnemyTeam.Enemies)
            enemy.ApplyDamage(enemy.MaxHp);
        sim.CheckEndConditions();
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Victory));
    }

    /// <summary>
    /// 同归于尽必须判负：胜利规则 Priority(900) 低于判负规则(1000)，
    /// 此前它无条件写 Victory，会把先跑出来的判负改写成胜利。
    /// </summary>
    [Test]
    public void Simultaneous_death_resolves_to_defeat_not_victory()
    {
        var sim = CombatSimulationTestBuilder.Standard();
        sim.PlayerTeam.ApplySharedDamage(sim.PlayerTeam.MaxHp);
        foreach (var enemy in sim.EnemyTeam.Enemies)
            enemy.ApplyDamage(enemy.MaxHp);

        sim.CheckEndConditions();

        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Defeat));
    }

    [TestCase(EEndDecisionKind.Defeat, EEndDecisionKind.Defeat)]
    [TestCase(EEndDecisionKind.None, EEndDecisionKind.Victory)]
    public void Victory_rule_only_fills_an_undecided_result(EEndDecisionKind initial, EEndDecisionKind expected)
    {
        var sim = CombatSimulationTestBuilder.Standard();
        foreach (var enemy in sim.EnemyTeam.Enemies)
            enemy.ApplyDamage(enemy.MaxHp);

        var decision = new EndDecision { Kind = initial };
        new AllEnemiesDefeatedVictoryRule().OnCheckEndCondition(new CombatContext(sim, 1), ref decision);

        Assert.That(decision.Kind, Is.EqualTo(expected));
    }

    [Test]
    public void Defeat_rule_marks_defeat_when_ledger_is_empty()
    {
        var sim = CombatSimulationTestBuilder.Standard();
        sim.PlayerTeam.ApplySharedDamage(sim.PlayerTeam.MaxHp);

        var decision = new EndDecision { Kind = EEndDecisionKind.None };
        new SharedHpDefeatRule().OnCheckEndCondition(new CombatContext(sim, 1), ref decision);

        Assert.That(decision.Kind, Is.EqualTo(EEndDecisionKind.Defeat));
    }

    #region 全灭即结算（2026-09-26）

    /// <summary>
    /// 卡牌打死最后一名敌人：卡牌结算完立即判定胜利，不再空放普攻（普攻已无目标）。
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public void Last_enemy_kill_settles_immediately(bool useOrbs)
    {
        using var sim = useOrbs
            ? OrbPlayerPhaseSim(enemyHp: 30)
            : CombatSimulationTestBuilder.PlayerPhaseWithHand();

        bool success;
        if (useOrbs)
        {
            Assert.That(sim.Orbs.Grant(sim, BuiltinOrbTypes.Blue, producerIndex: 0, count: 4), Is.True);
            success = sim.TryApply(new TriggerOrbsCommand()).Success;
        }
        else
        {
            sim.EnemyTeam.Enemies[0].ApplyDamage(99);
            success = sim.TryApply(new PlayCardCommand(0, 0, [new(ECombatSide.Enemy, 0)])).Success;
        }

        Assert.That(success, Is.True);
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Victory), "最后一名敌人死亡即结算");
        Assert.That(sim.NormalAttacks.ExecutionCount, Is.Zero, "全灭后不再空放普攻");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Wave_entry_kill_settles_before_returning_control(bool hasSurvivingWave)
    {
        const string buffId = "buff.wave_strike";
        var strike = new BuffDto
        {
            Id = buffId, DurationType = EBuffDurationType.Permanent,
            Hooks = new()
            {
                OnWaveStart = [new() { EffectId = "effect.turn_end_strike",
                Params = new() { ["hookTargets"] = "allEnemies", ["oncePerTurn"] = true } }]
            }
        };
        using var sim = TwoWaveBattle(1, false, true, ECombatPhase.Player, new Dictionary<string, BuffDto> { [buffId] = strike });
        if (hasSurvivingWave)
            sim.Battle!.Waves.Add(sim.Battle.Waves[1]);
        sim.Buffs.Apply(sim, new(ECombatSide.Player, 0), buffId);
        var turn = sim.TurnNumber;

        var result = sim.TryApply(new PlayCardCommand(0, 0, [new(ECombatSide.Enemy, 0)]));

        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(sim.CurrentWaveIndex, Is.EqualTo(hasSurvivingWave ? 2 : 1));
        Assert.That(sim.Phase, Is.EqualTo(hasSurvivingWave ? ECombatPhase.Player : ECombatPhase.Victory));
        Assert.That(sim.EnemyTeam.AllDefeated, Is.EqualTo(!hasSurvivingWave));
        Assert.That(sim.TurnNumber, Is.EqualTo(turn));
        Assert.That(sim.NormalAttacks.ExecutionCount, Is.Zero);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Wave_clear_keeps_the_current_turn(bool useOrbs)
    {
        using var sim = useOrbs
            ? TwoWaveBattle(enemyHp: 15, withOrbs: true, withLethalCard: false, initialPhase: ECombatPhase.Player)
            : TwoWaveBattle(enemyHp: 10, withOrbs: false, withLethalCard: true, initialPhase: ECombatPhase.Player);
        var turnBefore = sim.TurnNumber;

        bool success;
        if (useOrbs)
        {
            Assert.That(sim.Orbs.Grant(sim, BuiltinOrbTypes.Blue, producerIndex: 0, count: 4), Is.True);
            success = sim.TryApply(new TriggerOrbsCommand()).Success;
        }
        else
        {
            sim.EnemyTeam.Enemies[0].ApplyDamage(9); // 第一波 10 → 1
            success = sim.TryApply(new PlayCardCommand(0, 0, [new(ECombatSide.Enemy, 0)])).Success;
        }

        Assert.That(success, Is.True);
        Assert.That(sim.CurrentWaveIndex, Is.EqualTo(1), "换波已发生");
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Player));
        Assert.That(sim.TurnNumber, Is.EqualTo(turnBefore), "玩家行动中换波保留回合");
        Assert.That(sim.EnemyTeam.Enemies, Has.Count.EqualTo(1));
        Assert.That(sim.EnemyTeam.Enemies[0].IsAlive, Is.True, "新波敌人已登场");
        Assert.That(sim.NormalAttacks.ExecutionCount, Is.Zero, "被切掉的回合不空放普攻");
    }

    #region 换波补跑回合结束（2026-09-26）

    /// <summary>
    /// 卡牌清波：本回合的回合结束管线必须在换波前补跑一次（buff 时长 tick 一次、不重复结算）。
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public void Wave_clear_does_not_resolve_turn_end(bool useOrbs)
    {
        using var sim = useOrbs
            ? TwoWaveBattle(enemyHp: 15, withOrbs: true, withLethalCard: false, initialPhase: ECombatPhase.Player, buffs: WaveTurnEndBuffs())
            : TwoWaveBattle(enemyHp: 10, withOrbs: false, withLethalCard: true, initialPhase: ECombatPhase.Player, buffs: WaveTurnEndBuffs());
        var ticking = ApplyTickingBuff(sim);
        var turnBefore = sim.TurnNumber;

        bool success;
        if (useOrbs)
        {
            Assert.That(sim.Orbs.Grant(sim, BuiltinOrbTypes.Blue, producerIndex: 0, count: 4), Is.True);
            success = sim.TryApply(new TriggerOrbsCommand()).Success;
        }
        else
        {
            sim.EnemyTeam.Enemies[0].ApplyDamage(9); // 第一波 10 → 1
            success = sim.TryApply(new PlayCardCommand(0, 0, [new(ECombatSide.Enemy, 0)])).Success;
        }

        Assert.That(success, Is.True);
        Assert.That(sim.CurrentWaveIndex, Is.EqualTo(1), "换波已发生");
        Assert.That(sim.TurnNumber, Is.EqualTo(turnBefore), "玩家行动中换波保留回合");
        Assert.That(ticking.RemainingTurns, Is.EqualTo(2), "当前回合尚未结束");
    }

    /// <summary>
    /// 敌方阶段清波：回合结束管线已在敌方阶段末尾跑过，换波时不得再跑一次（时长 2 → 1，而非 0）。
    /// </summary>
    [Test]
    public void Enemy_phase_wave_clear_does_not_double_resolve_turn_end()
    {
        using var sim = TwoWaveBattle(
            enemyHp: 10,
            withOrbs: false,
            withLethalCard: false,
            initialPhase: ECombatPhase.CardExecution,
            buffs: WaveTurnEndBuffs());
        var ticking = ApplyTickingBuff(sim);
        // 回合结束钩子击杀木桩：让"换波"发生在敌方阶段的回合结束管线之后。
        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), "buff.turn_end_strike");

        sim.AdvancePhase(); // CardExecution：空队列 + 普攻（0 攻）→ 木桩存活 → 敌方阶段
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Enemy));
        var turnBefore = sim.TurnNumber;

        sim.AdvancePhase(); // Enemy：回合结束钩子击杀木桩 → 换波

        Assert.That(sim.CurrentWaveIndex, Is.EqualTo(1), "换波已发生");
        Assert.That(sim.TurnNumber, Is.EqualTo(turnBefore + 1));
        Assert.That(ticking.RemainingTurns, Is.EqualTo(1), "回合结束不因换波重复结算（时长 2 → 1）");
    }

    private const string TickingBuffId = "buff.ticking_two_turns";

    /// <summary>时长 2 的 Turns buff（观察回合结束是否只 tick 一次）+ 回合结束击杀木桩的钩子。</summary>
    private static Dictionary<string, BuffDto> WaveTurnEndBuffs() => new(StringComparer.Ordinal)
    {
        [TickingBuffId] = new()
        {
            Id = TickingBuffId,
            DurationType = EBuffDurationType.Turns,
            Duration = 2,
        },
        ["buff.turn_end_strike"] = new()
        {
            Id = "buff.turn_end_strike",
            DurationType = EBuffDurationType.Permanent,
            Hooks = new BuffEffectHooksDto
            {
                OnTurnEnd =
                [
                    new EffectRefDto
                    {
                        EffectId = "effect.turn_end_strike",
                        Params = new Dictionary<string, object> { ["hookTargets"] = "allEnemies" },
                    },
                ],
            },
        },
    };

    private static BuffInstance ApplyTickingBuff(CombatSimulation sim)
    {
        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), TickingBuffId);
        return sim.PlayerTeam.Characters[0].Buffs.Find(TickingBuffId)!;
    }

    #endregion

    /// <summary>玩家阶段 + 蓝球内容（单球 6 + 100%×物攻 10 = 16）的最小战场。</summary>
    private static CombatSimulation OrbPlayerPhaseSim(int enemyHp)
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            orbs: new Dictionary<string, OrbTypeDto>(StringComparer.Ordinal)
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
            });

        var attrs = new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = 50f,
            [AttributeIds.Attack] = 10f,
            [AttributeIds.MaxEnergy] = 10f,
            [AttributeIds.InitialEnergy] = 10f,
        };
        var characters = Enumerable.Range(0, CombatConstants.SlotCount)
            .Select(i => CharacterBattleInstance.CreateForTests($"c{i}", attrs))
            .ToArray();

        return new CombatSimulation(
            new PlayerTeamState(characters, sharedMaxHp: 100),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: enemyHp)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player);
    }

    /// <summary>
    /// 两波各 1 只史莱姆的战场：可选带蓝球内容、可选队列里预置一张 1 点伤害卡；
    /// 相位直接摆到指定相位（跳过开战管线），供"击杀 → 换波 / 结算"用例使用。
    /// <paramref name="buffs"/> 供"换波补跑回合结束"用例注入时长 / 钩子 buff。
    /// </summary>
    private static CombatSimulation TwoWaveBattle(
        int enemyHp,
        bool withOrbs,
        bool withLethalCard,
        ECombatPhase initialPhase,
        IReadOnlyDictionary<string, BuffDto>? buffs = null)
    {
        var card = new CardDto
        {
            Id = "card.hit",
            DisplayNameId = "card.hit",
            TargetSide = ETargetSide.Enemy,
            TargetScope = ETargetScope.Single,
            TargetCount = 1,
            SkillRefs = [new SkillRefDto { SkillId = "skill.hit" }],
        };
        var skill = new SkillDto
        {
            Id = "skill.hit",
            DisplayNameId = "skill.hit",
            EffectRefs = [new EffectRefDto { EffectId = "effect.hit" }],
        };
        var effect = new EffectDto
        {
            Id = "effect.hit",
            Kind = EEffectKind.Damage,
            Params = new Dictionary<string, object> { ["amount"] = 1 },
        };
        // 回合结束击杀木桩的钩子载荷：供"敌方阶段清波不重复结算回合结束"用例使用。
        var turnEndStrike = new EffectDto
        {
            Id = "effect.turn_end_strike",
            Kind = EEffectKind.Damage,
            Params = new Dictionary<string, object> { ["amount"] = 10000 },
        };
        var battle = new BattleDto
        {
            Id = "test_two_waves",
            CombatRuleIds = [SharedHpDefeatRule.RuleId, AllEnemiesDefeatedVictoryRule.RuleId],
            Waves =
            [
                new BattleWaveDto { EnemySpawns = [new EnemySpawnDto { EnemyId = "slime", Count = 1 }] },
                new BattleWaveDto { EnemySpawns = [new EnemySpawnDto { EnemyId = "slime", Count = 1 }] },
            ],
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            cards: new Dictionary<string, CardDto>
            {
                [CombatSimulationTestBuilder.PartyHpCardId] = new()
                {
                    Id = CombatSimulationTestBuilder.PartyHpCardId,
                    Stats = new CardStatBlockDto { HpCap = 10 },
                },
                [card.Id] = card,
            },
            skills: new Dictionary<string, SkillDto> { [skill.Id] = skill },
            effects: new Dictionary<string, EffectDto>
            {
                [effect.Id] = effect,
                [turnEndStrike.Id] = turnEndStrike,
            },
            buffs: buffs,
            enemies: new Dictionary<string, EnemyDto> { ["slime"] = new() { Id = "slime", MaxHp = enemyHp } },
            battles: new Dictionary<string, BattleDto> { [battle.Id] = battle },
            orbs: withOrbs ? BuiltinBlueOrb() : null);

        var sim = CombatSimulationFactory.TryCreate(
            battle,
            [.. CombatSimulationTestBuilder.CreateParty(CombatConstants.SlotCount, registry)],
            registry,
            new HostRng(7, "combat"),
            runSeed: 7,
            runRuleIds: null,
            scriptHost: null,
            modId: "test.mod",
            CombatRuleCatalog.CreateDefault(),
            out var error);
        if (sim is null)
            throw new InvalidOperationException(error ?? "两波战斗模拟创建失败。");

        sim.TransitionTo(initialPhase);
        if (withLethalCard)
            sim.PlayerTeam.Characters[0].HandSlots[0].PlaceCard(card.Id, "rt-card-hit");

        return sim;
    }

    private static Dictionary<string, OrbTypeDto> BuiltinBlueOrb() => new(StringComparer.Ordinal)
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

    #endregion

    [Test]
    public void Wave_two_turn_start_mechanism_counts_from_wave_two_turn_one_after_end_turn_clear()
    {
        var noopSkill = new SkillDto { Id = "skill.noop" };
        var wave1EnemyDef = new EnemyDto { Id = "w1", MaxHp = 10 };
        var wave2BossDef = new EnemyDto
        {
            Id = "w2_boss",
            MaxHp = 100,
            SkillRefs = [new SkillRefDto { SkillId = noopSkill.Id }],
            LifeBars =
            [
                new EnemyLifeBarDto
                {
                    MaxHp = 100,
                    ActionSequence = [new EnemyActionDto { SkillId = noopSkill.Id, ActionCount = 1 }],
                    TurnStartMechanisms =
                    [
                        new TeamHpMechanismDto { Id = "mech.turn2", Turn = 2, MaxHpDamagePercent = 50f },
                    ],
                },
            ],
        };
        var battle = new BattleDto
        {
            Id = "b.wave2_mech",
            Waves =
            [
                new BattleWaveDto { EnemySpawns = [new EnemySpawnDto { EnemyId = wave1EnemyDef.Id, Count = 1 }] },
                new BattleWaveDto { EnemySpawns = [new EnemySpawnDto { EnemyId = wave2BossDef.Id, Count = 1 }] },
            ],
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            skills: new Dictionary<string, SkillDto> { [noopSkill.Id] = noopSkill },
            enemies: new Dictionary<string, EnemyDto>
            {
                [wave1EnemyDef.Id] = wave1EnemyDef,
                [wave2BossDef.Id] = wave2BossDef,
            },
            battles: new Dictionary<string, BattleDto> { [battle.Id] = battle });
        var w1 = new EnemyUnit("e0", wave1EnemyDef.Id, 10);
        using var sim = CreateCoreEndSim(registry, [w1], battle: battle, initialPhase: ECombatPhase.CardExecution);

        // 模拟点击结束回合后（CardExecution 阶段）清波进入 Wave 2。
        DamagePipeline.Settle(sim, new CombatTargetRef(ECombatSide.Player, 0), new CombatTargetRef(ECombatSide.Enemy, 0), 10f);
        sim.CheckEndConditions();

        Assert.That(sim.CurrentWaveIndex, Is.EqualTo(1));
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Player));
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(sim.PlayerTeam.MaxHp), "Wave 2 第 1 回合不得提前触发 turn: 2 机制");

        // 推进到 Wave 2 第 2 回合，应准确触发 50% 机制扣血。
        sim.BeginNextTurn(incrementTurnsIntoWave: true);
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(sim.PlayerTeam.MaxHp / 2));
    }

    [Test]
    public void Enemy_phase_stops_immediately_after_player_defeat()
    {
        var lethalEffect = new EffectDto
        {
            Id = "eff.lethal",
            Kind = EEffectKind.Damage,
            Params = new Dictionary<string, object> { ["amount"] = 999f },
        };
        var lethalSkill = new SkillDto
        {
            Id = "skill.lethal",
            TargetOverride = new TargetSpecDto { Side = ETargetSide.Enemy, Scope = ETargetScope.Single, TargetCount = 1 },
            EffectRefs = [new EffectRefDto { EffectId = lethalEffect.Id }],
        };
        var enemyDef = new EnemyDto
        {
            Id = "killer",
            MaxHp = 100,
            SkillRefs = [new SkillRefDto { SkillId = lethalSkill.Id }],
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto> { [lethalEffect.Id] = lethalEffect },
            skills: new Dictionary<string, SkillDto> { [lethalSkill.Id] = lethalSkill },
            enemies: new Dictionary<string, EnemyDto> { [enemyDef.Id] = enemyDef });
        var e0 = new EnemyUnit("e0", enemyDef.Id, 100);
        var e1 = new EnemyUnit("e1", enemyDef.Id, 100);
        using var sim = CreateCoreEndSim(registry, [e0, e1], initialPhase: ECombatPhase.Enemy);

        sim.AdvancePhase();

        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Defeat));
        var actions = sim.Presentation.Drain().OfType<EnemyActionStartedEvent>().ToArray();
        Assert.That(actions, Has.Length.EqualTo(1), "0 号击杀队伍后，1 号敌人不得继续出手");
        Assert.That(actions[0].EnemyIndex, Is.EqualTo(0));
        Assert.That(sim.Orbs.Queue.Count, Is.Zero, "战败后不得继续执行回合末产球");
    }

    private static CombatSimulation CreateCoreEndSim(
        KemoCard.Frame.Content.GameDefinitionRegistry registry,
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
}
