using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules.Builtin;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Run.Ui.CombatUi;
using KemoCard.Mod.Run;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// 嘲讽 Crosshair 的判定：全 0 不标；否则标出所有等于最大嘲讽值的槽位
/// （并列最高全部显示；最高为 0 而有人为负时标 0 的那些）。
/// </summary>
[TestFixture]
public sealed class CombatTauntMarkTests
{
    [Test]
    public void Resolve_marks_every_slot_at_the_highest_value()
    {
        Assert.That(CombatTauntMarks.Resolve([0f, 0f, 0f, 0f]),
            Is.EqualTo(new[] { false, false, false, false }), "全 0 不标");
        // 最高为 0 而有人为负时，标 0 的那些。
        Assert.That(CombatTauntMarks.Resolve([0f, -2f, 0f, 0f]),
            Is.EqualTo(new[] { true, false, true, true }));
        // 并列最高全部标出。
        Assert.That(CombatTauntMarks.Resolve([0f, 2f, 0f, 2f]),
            Is.EqualTo(new[] { false, true, false, true }));
        Assert.That(CombatTauntMarks.Resolve([5f, 5f, 0f, 5f]),
            Is.EqualTo(new[] { true, true, false, true }));
        // 唯一最高只标那一个。
        Assert.That(CombatTauntMarks.Resolve([0f, 2f, 0f, 0f]),
            Is.EqualTo(new[] { false, true, false, false }));
    }

    [Test]
    public void Empty_input_is_empty_output()
    {
        Assert.That(CombatTauntMarks.Resolve([]), Is.Empty);
    }

    #region 与模拟器接线（读 AttributeIds.Taunt）

    [Test]
    public void Simulation_without_taunt_marks_nobody()
    {
        using var sim = BuildSim();

        Assert.That(
            CombatTauntMarks.Resolve(sim),
            Is.EqualTo(new[] { false, false, false }),
            "没人有嘲讽 → 谁都不标");
    }

    [Test]
    public void Simulation_marks_the_single_taunter()
    {
        using var sim = BuildSim();
        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 2), "betelgeuse_passive_p1");

        Assert.That(
            CombatTauntMarks.Resolve(sim),
            Is.EqualTo(new[] { false, false, true }),
            "P1 的嘲讽 +5 只落在 2 号槽");
    }

    [Test]
    public void Simulation_marks_all_tied_taunters()
    {
        using var sim = BuildSim();
        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 1), "betelgeuse_passive_p1");
        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 2), "betelgeuse_passive_p1");

        Assert.That(
            CombatTauntMarks.Resolve(sim),
            Is.EqualTo(new[] { false, true, true }),
            "并列最高 → 1/2 号都标");
    }

    [Test]
    public void Simulation_resolve_throws_on_null()
    {
        Assert.That(() => CombatTauntMarks.Resolve((CombatSimulation)null!), Throws.ArgumentNullException);
    }

    #endregion

    private static CombatSimulation BuildSim()
    {
        var registry = BaseGameContent.BuildRegistry();
        var characters = Enumerable.Range(0, CombatConstants.SlotCount)
            .Select(index => CharacterBattleInstance.CreateForTests(
                "betelgeuse",
                new Dictionary<string, float>(StringComparer.Ordinal)
                {
                    [AttributeIds.MaxHealth] = 100f,
                    [AttributeIds.Attack] = 10f,
                    [AttributeIds.MaxEnergy] = 10f,
                    [AttributeIds.InitialEnergy] = 10f,
                },
                element: EElement.Red,
                race: ERace.Astronomy | ERace.Unknown))
            .ToArray();

        return new CombatSimulation(
            new PlayerTeamState(characters, sharedMaxHp: 100),
            new EnemyTeamState([]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20260926);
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
        using var sim = CreateCoreTauntSim(registry, [e0, e1, e2], characterCount: 3);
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

    private static CombatSimulation CreateCoreTauntSim(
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
    public void Enemy_taunt_marks_follow_negative_taunt_policy_and_skip_dead_enemies()
    {
        var registry = CombatTestHelper.CreateFullRegistry();
        var player = CharacterBattleInstance.CreateForTests("c0", new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = 100f,
        });
        var e0 = new EnemyUnit("e0", "slime", 50);
        var e1 = new EnemyUnit("e1", "slime", 50);
        var e2 = new EnemyUnit("e2", "slime", 50);
        e1.Asc.SetBaseValue(AttributeIds.Taunt, -2f);
        e2.ApplyDamage(50);

        using var sim = new CombatSimulation(
            new PlayerTeamState([player], 100),
            new EnemyTeamState([e0, e1, e2]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player);

        var marks = CombatTauntMarks.ResolveEnemies(sim);
        Assert.That(marks, Is.EqualTo(new[] { true, false, false }),
            "存活敌人嘲讽为 [0, -2] 且 2 号已阵亡时，仅 0 号亮起敌方嘲讽准星");
    }
}
