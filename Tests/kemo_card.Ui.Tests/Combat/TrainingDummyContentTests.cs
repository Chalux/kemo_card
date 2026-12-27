using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// 出货内容里的木桩：静默回血沙包「木桩练习」，以及两只**会还手**的流程验证木桩——
/// 必杀木桩（10000 血 / 随机单体 10000 物理，验证失败流程）与轻击木桩（100 血 / 随机单体 50 物理）。
/// </summary>
[TestFixture]
public sealed class TrainingDummyContentTests
{
    private const string BattleId = "training_dummy";
    private const string RegenerationBuffId = "training_dummy_regeneration";
    private const int MaxHp = 100_000_000;

    [Test]
    public void Shipped_battle_heals_dummies_and_never_hurts_the_party()
    {
        var registry = BaseGameContent.ReadOnlyRegistry;
        using var sim = StartBattle(registry);
        var dummies = sim.EnemyTeam.Enemies;

        Assert.That(dummies, Has.Count.EqualTo(2));
        foreach (var dummy in dummies)
        {
            Assert.That(
                dummy.Buffs.Find(RegenerationBuffId),
                Is.Not.Null,
                "开战即挂上回血 buff（EnemyDto.buffRefs 接线）");
        }

        // 1 亿附近 float 无法表示 1 点血量差，连续小额伤害仍需实际扣血并产生事件。
        for (var i = 1; i <= 10; i++)
        {
            var hit = DamagePipeline.Settle(sim, new(ECombatSide.Player, 0), new(ECombatSide.Enemy, 0), 1f);
            Assert.That(hit.HealthLoss, Is.EqualTo(1f));
            Assert.That(dummies[0].CurrentHp, Is.EqualTo(MaxHp - i));
        }

        foreach (var dummy in dummies)
            dummy.ApplyDamage(90_000_000);
        var sharedHpBefore = sim.PlayerTeam.SharedHp;

        sim.TransitionTo(ECombatPhase.CardExecution);
        sim.AdvancePhase(); // 卡牌执行（空队列）+ 普通攻击
        sim.AdvancePhase(); // 敌方阶段（木桩无技能 → 无行动）

        foreach (var dummy in dummies)
        {
            Assert.That(dummy.CurrentHp, Is.EqualTo(MaxHp));
            Assert.That(
                dummy.Asc.GetCurrentValue(AttributeIds.Health),
                Is.EqualTo((float)MaxHp).Within(0.001f),
                "回合开始回满");
            Assert.That(dummy.IntentSkillId, Is.Null, "木桩没有行动意图");
        }

        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(sharedHpBefore), "木桩不还手");
    }

    #region 会还手的流程木桩

    [Test]
    public void Fatal_dummy_defeats_the_party_on_the_first_enemy_phase()
    {
        var registry = BaseGameContent.ReadOnlyRegistry;
        using var sim = StartBattle(registry, "training_dummy_fatal");

        sim.TransitionTo(ECombatPhase.CardExecution);
        sim.AdvancePhase(); // 卡牌执行（空队列）+ 普通攻击
        sim.AdvancePhase(); // 敌方阶段：随机单体 10000 点物理 → 共享血量账本归零

        Assert.That(sim.PlayerTeam.IsDefeated, Is.True, "10000 点伤害必定击穿队伍共享血量");
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Defeat), "失败流程：相位进入 Defeat");
    }

    [Test]
    public void Light_dummy_strikes_one_random_character_each_turn()
    {
        var registry = BaseGameContent.ReadOnlyRegistry;
        using var sim = StartBattle(registry, "training_dummy_light");
        var hpBefore = sim.PlayerTeam.SharedHp;

        sim.Presentation.Clear();
        sim.TransitionTo(ECombatPhase.CardExecution);
        sim.AdvancePhase(); // 卡牌执行 + 普通攻击（打掉木桩若干血，不致命）
        sim.AdvancePhase(); // 敌方阶段：随机单体 50 点物理

        var hits = sim.Presentation.Drain()
            .OfType<DamageDealtEvent>()
            .Where(evt => evt.Source.Side == ECombatSide.Enemy && evt.Target.Side == ECombatSide.Player)
            .ToArray();
        Assert.That(hits, Has.Length.EqualTo(1), "每回合只打随机单体一击");
        Assert.That(hits[0].Target.Index, Is.InRange(0, CombatConstants.SlotCount - 1), "命中一个玩家槽位");
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(hpBefore - 50), "50 点物理（队伍物防 0）");
    }

    #endregion

    private static CombatSimulation StartBattle(GameDefinitionRegistry registry, string battleId = BattleId)
    {
        var battle = registry.Store.Battles[battleId];
        // 用出货内容里的角色与卡牌组队（ch只做数值占位：木桩不还手，队伍强度不影响断言）。
        // 卡牌必须真实存在于内容里：牌面 stats 决定队伍共享 HP 上限，牌 id 悬空会让战斗直接建不起来
        // （占位卡 strike / strike_plus 已于 2026-09-21 删除，这里改用 chalux 的专属卡）。
        var party = Enumerable.Range(0, CombatConstants.SlotCount)
            .Select(index => new CharacterInstance(
                new CharacterDto { Id = "chalux", Cards = ["chalux_orca_ice_rush"] },
                $"inst-{index}"))
            .ToArray();
        var sim = CombatSimulationFactory.TryCreate(
            battle,
            party,
            registry,
            new HostRng(20260920, "combat"),
            runSeed: 20260920,
            runRuleIds: null,
            scriptHost: null,
            modId: "base.game",
            CombatRuleCatalog.CreateDefault(),
            out var error);
        Assert.That(sim, Is.Not.Null, $"战斗创建失败：{error}");

        sim!.AdvancePhase(); // BattleStart → 首个玩家阶段
        return sim;
    }
}
