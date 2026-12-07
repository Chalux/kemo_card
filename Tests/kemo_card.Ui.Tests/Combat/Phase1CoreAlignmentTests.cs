using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Rules.Builtin;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Run.Ui.CombatUi;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>Phase 1（T1–T3）核心回归：敌方 HP 持久同步、死敌防复活、首回合抽牌、四端嘲讽统一、多生命条/换波/敌方阶段短路。</summary>
[TestFixture]
public sealed class Phase1CoreAlignmentTests
{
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
        using var sim = CreateSimulation(registry, [enemy]);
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
        using var sim = CreateSimulation(registry, [dummy0, dummy1]);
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

    [Test]
    public void Negative_taunt_aligns_ui_enemy_ai_player_targeting_and_marble_marks()
    {
        var singleToPlayer = new SkillDto
        {
            Id = "skill.enemy_poke",
            TargetOverride = new TargetSpecDto { Side = ETargetSide.Enemy, Scope = ETargetScope.Single, TargetCount = 1 },
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            skills: new Dictionary<string, SkillDto> { [singleToPlayer.Id] = singleToPlayer });
        var e0 = new EnemyUnit("e0", "e", 100);
        var e1 = new EnemyUnit("e1", "e", 100);
        var e2 = new EnemyUnit("e2", "e", 100);
        e0.Asc.SetBaseValue(AttributeIds.Taunt, -2f);
        using var sim = CreateSimulation(registry, [e0, e1, e2], characterCount: 3);
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.Taunt, -2f);

        // 1. UI 准星（玩家与敌方）均标出 1、2 号（0 嘲讽），排除 0 号（-2 嘲讽）。
        Assert.That(CombatTauntMarks.Resolve(sim), Is.EqualTo(new[] { false, true, true }));
        Assert.That(CombatTauntMarks.ResolveEnemies(sim), Is.EqualTo(new[] { false, true, true }));

        // 2. 敌方 AI 点名避开 -2 嘲讽的 0 号玩家，落在 1 号玩家。
        var aiTargets = CombatTargetResolver.ResolveEnemySkillTargets(sim, singleToPlayer, 0);
        Assert.That(aiTargets, Is.EqualTo(new[] { new CombatTargetRef(ECombatSide.Player, 1) }));

        // 3. 玩家单体合法池避开 -2 嘲讽的 0 号敌人。
        var playerLegal = CombatTargeting.CollectLegalTargetsForScope(sim, ETargetSide.Enemy, ETargetScope.Single, 0);
        Assert.That(playerLegal, Is.EqualTo(new[]
        {
            new CombatTargetRef(ECombatSide.Enemy, 1),
            new CombatTargetRef(ECombatSide.Enemy, 2),
        }));

        // 4. 弹珠标记合法池避开 -2 嘲讽的 0 号敌人。
        Assert.That(sim.LegalMarbleFocusTargets(), Is.EqualTo(new[] { 1, 2 }));
    }

    [Test]
    public void Refresh_priority_action_preserves_external_action_delay()
    {
        var prioritySkill = new SkillDto { Id = "skill.priority" };
        var normalSkill = new SkillDto { Id = "skill.normal" };
        var minionDef = new EnemyDto { Id = "minion", MaxHp = 50, Tags = ["bear.minion"] };
        var bossDef = new EnemyDto
        {
            Id = "boss",
            MaxHp = 100,
            LifeBars =
            [
                new EnemyLifeBarDto
                {
                    MaxHp = 100,
                    PrioritySkillId = prioritySkill.Id,
                    RequiredAliveEnemyTag = "bear.minion",
                    ActionSequence = [new EnemyActionDto { SkillId = normalSkill.Id, ActionCount = 1 }],
                },
            ],
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            skills: new Dictionary<string, SkillDto>
            {
                [prioritySkill.Id] = prioritySkill,
                [normalSkill.Id] = normalSkill,
            },
            enemies: new Dictionary<string, EnemyDto>
            {
                [minionDef.Id] = minionDef,
                [bossDef.Id] = bossDef,
            });
        var boss = new EnemyUnit("boss-0", bossDef.Id, 100);
        boss.ConfigureLifeBars(bossDef.LifeBars, 1.0);
        var minion = new EnemyUnit("minion-0", minionDef.Id, 50);
        using var sim = CreateSimulation(registry, [boss, minion]);

        boss.RefreshPriorityAction(sim);
        Assert.That(boss.NextAction?.SkillId, Is.EqualTo(prioritySkill.Id));

        // 玩家延迟 Boss 行动到下回合，随后击杀同伴触发优先动作切换。
        boss.ApplyActionDelay(2);
        minion.ApplyDamage(50);
        boss.RefreshPriorityAction(sim);

        Assert.That(boss.NextAction?.SkillId, Is.EqualTo(normalSkill.Id));
        Assert.That(boss.ActionCount, Is.EqualTo(2), "优先动作切换不得抹除玩家施加的行动延迟");
    }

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
        using var sim = CreateSimulation(registry, [w1], battle: battle, initialPhase: ECombatPhase.CardExecution);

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
        using var sim = CreateSimulation(registry, [e0, e1], initialPhase: ECombatPhase.Enemy);

        sim.AdvancePhase();

        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Defeat));
        var actions = sim.Presentation.Drain().OfType<EnemyActionStartedEvent>().ToArray();
        Assert.That(actions, Has.Length.EqualTo(1), "0 号击杀队伍后，1 号敌人不得继续出手");
        Assert.That(actions[0].EnemyIndex, Is.EqualTo(0));
        Assert.That(sim.Orbs.Queue.Count, Is.Zero, "战败后不得继续执行回合末产球");
    }

    [Test]
    public void Life_bar_break_at_turn_end_advances_immediately_without_lingering_immunity()
    {
        var bossDef = new EnemyDto
        {
            Id = "multi_boss",
            MaxHp = 50,
            LifeBars =
            [
                new EnemyLifeBarDto { MaxHp = 50, ActionSequence = [] },
                new EnemyLifeBarDto { MaxHp = 80, ActionSequence = [] },
            ],
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            enemies: new Dictionary<string, EnemyDto> { [bossDef.Id] = bossDef });
        var e0 = new EnemyUnit("e0", "other", 100);
        var boss = new EnemyUnit("e1", bossDef.Id, 50);
        boss.ConfigureLifeBars(bossDef.LifeBars, 1.0);
        using var sim = CreateSimulation(registry, [e0, boss], initialPhase: ECombatPhase.Enemy);

        // 模拟敌方行动循环结束后（EnemyActionIndex 已置为 int.MaxValue），在 ResolveTurnEnd 由伤害破掉 1 号 Boss 第一条血。
        sim.EnemyActionIndex = int.MaxValue;
        sim.IsInEnemyActionLoop = false;
        DamagePipeline.Settle(sim, new CombatTargetRef(ECombatSide.Player, 0), new CombatTargetRef(ECombatSide.Enemy, 1), 50f);

        Assert.That(boss.LifeBarIndex, Is.EqualTo(1), "非敌方行动循环内破条应立即换条");
        Assert.That(boss.IsAwaitingLifeBar, Is.False);
        Assert.That(boss.CurrentHp, Is.EqualTo(80));
    }

    private static CombatSimulation CreateSimulation(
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