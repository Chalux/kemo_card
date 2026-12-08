using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class FantasyHighCostDotTests
{
    [Test]
    public void Base_game_content_includes_fantasy_dot_definitions_without_validation_errors()
    {
        var registry = Combat.BaseGameContent.BuildRegistry(out var report);

        Assert.That(report.HasIssues, Is.False,
            string.Join("\n", report.RemovedValidationErrors.Select(e => $"{e.Category}/{e.DefinitionId}: {e.Message}")));
        Assert.That(registry.Store.TryGetAttribute(AttributeIds.DotDamageDealtScale, out _), Is.True);
        Assert.That(registry.Store.TryGetAttribute(AttributeIds.DotDamageTakenScale, out _), Is.True);
        Assert.That(registry.Store.TryGetBuff("fantasy_arcana_burn", out var burn), Is.True);
        Assert.That(burn!.EffectiveTags, Does.Contain(CombatConstants.DotTag));
        Assert.That(registry.Store.TryGetBuff("fantasy_race_resonance", out _), Is.True);
        Assert.That(registry.Store.TryGetEffect("fantasy_detonate_dot", out _), Is.True);
    }

    [Test]
    public void Dot_ticks_at_turn_end_and_scales_additively_with_dealt_and_taken_scales()
    {
        var registry = Combat.BaseGameContent.BuildRegistry(out _);
        using var sim = CreateSimulation(registry, ERace.Fantasy, [], initialBuffs: []);

        // 施加 2 层秘焰灼蚀（基础每层 12 点，2 层 = 24；每层提供 +5% DotDamageTakenScale => +10%）
        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Enemy, 0), "fantasy_arcana_burn");
        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Enemy, 0), "fantasy_arcana_burn");

        var enemy = sim.EnemyTeam.Enemies[0];
        // 额外给敌方挂 +20% DotDamageTakenScale，总计 DotDamageTakenScale = 0.10 + 0.20 = 0.30
        enemy.Asc.SetBaseValue(AttributeIds.DotDamageTakenScale, 0.20f);
        // 回合结束时，BuffRuntime.FireTurnEnd 以目标自身为 source 触发 onTurnEnd；
        // 给目标（或来源）自身加上 +0.10 DotDamageDealtScale 测试加算桶：24 * (1 + 0.10 + 0.30) = 33.6
        enemy.Asc.SetBaseValue(AttributeIds.DotDamageDealtScale, 0.10f);

        var hpBefore = enemy.CurrentHpExact;
        sim.Buffs.FireTurnEnd(sim);
        var hpAfter = enemy.CurrentHpExact;

        Assert.That(hpBefore - hpAfter, Is.EqualTo(33.6f).Within(0.05f));
        Assert.That(enemy.Buffs.Find("fantasy_arcana_burn")?.Stacks, Is.EqualTo(2));
    }

    [Test]
    public void Turn_end_dot_uses_applier_dot_dealt_scale_instead_of_holder()
    {
        var registry = Combat.BaseGameContent.BuildRegistry(out _);
        using var sim = CreateSimulation(
            registry,
            ERace.Fantasy,
            [],
            initialBuffs: [new BattleStartBuffEntry(0, "fantasy_race_resonance")]);

        var enemyTarget = new CombatTargetRef(ECombatSide.Enemy, 0);
        var fantasy = new CombatTargetRef(ECombatSide.Player, 0);
        // 两层秘焰灼蚀由幻想角色施加：目标 DotDamageTakenScale +0.10，施加者 DotDamageDealtScale +0.25。
        sim.Buffs.Apply(sim, enemyTarget, "fantasy_arcana_burn", source: fantasy);
        sim.Buffs.Apply(sim, enemyTarget, "fantasy_arcana_burn", source: fantasy);

        var enemy = sim.EnemyTeam.Enemies[0];
        var hpBefore = enemy.CurrentHpExact;
        sim.Buffs.FireTurnEnd(sim);

        // 24 × (1 + 0.25 施加者增伤 + 0.10 目标受伤增加) = 32.4；
        // 若回退成以持有者为来源，只能吃到 0.10（26.4）。
        Assert.That(hpBefore - enemy.CurrentHpExact, Is.EqualTo(32.4f).Within(0.05f));
    }

    [Test]
    public void Fantasy_resonance_applies_dot_with_excess_cost_stacks_and_dormants_on_non_fantasy()
    {
        var registry = BuildRegistryWithTestContent(
            cards:
            [
                new CardDto
                {
                    Id = "test_fantasy_high_cost_card",
                    DisplayNameId = "card.strike.name",
                    CardType = ECardType.Physics,
                    Cost = 4,
                    CostType = ECostType.Energy,
                    Element = (int)EElement.Blue,
                    Role = ERole.Attack,
                    Rarity = ERarity.Common,
                    SkillRefs = [],
                },
            ]);

        // 1) 幻想种族：resonance 激活，DotDamageDealtScale +0.25，打出 4 费卡（超 3 费 1 点）施加 2 + 1 = 3 层 DOT
        using (var sim = CreateSimulation(
            registry,
            ERace.Fantasy,
            ["test_fantasy_high_cost_card"],
            initialBuffs: [new BattleStartBuffEntry(0, "fantasy_race_resonance")]))
        {
            Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.DotDamageDealtScale), Is.EqualTo(0.25f).Within(0.001f));
            var play = sim.TryApply(new PlayCardCommand(0, 0, []));
            Assert.That(play.Success, Is.True, play.Error);

            var burn = sim.EnemyTeam.Enemies[0].Buffs.Find("fantasy_arcana_burn");
            Assert.That(burn, Is.Not.Null);
            Assert.That(burn!.Stacks, Is.EqualTo(3), "基础 2 层 + (4 - 3) × 1 = 3 层");
        }

        // 2) 非幻想种族：resonance 休眠，不提供增伤也不施加 DOT
        using (var sim = CreateSimulation(
            registry,
            ERace.Human,
            ["test_fantasy_high_cost_card"],
            initialBuffs: [new BattleStartBuffEntry(0, "fantasy_race_resonance")]))
        {
            Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.DotDamageDealtScale), Is.EqualTo(0f).Within(0.001f));
            var play = sim.TryApply(new PlayCardCommand(0, 0, []));
            Assert.That(play.Success, Is.True, play.Error);
            Assert.That(sim.EnemyTeam.Enemies[0].Buffs.Find("fantasy_arcana_burn"), Is.Null);
        }
    }

    [Test]
    public void Detonate_buff_by_dot_tag_settles_with_dot_scales_and_respects_consume_flag()
    {
        var skillNonConsume = new SkillDto
        {
            Id = "test_detonate_dot_keep",
            DisplayNameId = "skill.strike_hit.name",
            TargetOverride = new TargetSpecDto { Side = ETargetSide.Enemy, Scope = ETargetScope.Single },
            ActionRefs =
            [
                new SkillActionRefDto
                {
                    ActionId = "test_detonate_keep_action",
                },
            ],
        };
        var actionKeep = new SkillActionDto
        {
            Id = "test_detonate_keep_action",
            Kind = ESkillActionKind.DetonateBuff,
            Params = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["buffTag"] = CombatConstants.DotTag,
                ["damagePerStack"] = 10,
                ["damageKind"] = "Elemental",
                ["element"] = "Blue",
                ["consume"] = false,
            },
        };
        var actionConsume = new SkillActionDto
        {
            Id = "test_detonate_consume_action",
            Kind = ESkillActionKind.DetonateBuff,
            Params = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["buffTag"] = CombatConstants.DotTag,
                ["damagePerStack"] = 10,
                ["damageKind"] = "Elemental",
                ["element"] = "Blue",
                ["consume"] = true,
            },
        };
        var cardKeep = new CardDto
        {
            Id = "test_detonate_keep_card",
            DisplayNameId = "card.strike.name",
            CardType = ECardType.Support,
            Cost = 1,
            CostType = ECostType.Energy,
            Element = (int)EElement.Blue,
            Role = ERole.Attack,
            Rarity = ERarity.Common,
            TargetSide = ETargetSide.Enemy,
            TargetScope = ETargetScope.Single,
            SkillRefs = [new SkillRefDto { SkillId = "test_detonate_dot_keep" }],
        };
        var skillConsume = new SkillDto
        {
            Id = "test_detonate_dot_consume",
            DisplayNameId = "skill.strike_hit.name",
            TargetOverride = new TargetSpecDto { Side = ETargetSide.Enemy, Scope = ETargetScope.Single },
            ActionRefs =
            [
                new SkillActionRefDto
                {
                    ActionId = "test_detonate_consume_action",
                },
            ],
        };
        var cardConsume = new CardDto
        {
            Id = "test_detonate_consume_card",
            DisplayNameId = "card.strike.name",
            CardType = ECardType.Support,
            Cost = 1,
            CostType = ECostType.Energy,
            Element = (int)EElement.Blue,
            Role = ERole.Attack,
            Rarity = ERarity.Common,
            TargetSide = ETargetSide.Enemy,
            TargetScope = ETargetScope.Single,
            SkillRefs = [new SkillRefDto { SkillId = "test_detonate_dot_consume" }],
        };

        var registry = BuildRegistryWithTestContent(
            [cardKeep, cardConsume],
            [skillNonConsume, skillConsume],
            [actionKeep, actionConsume]);

        using var sim = CreateSimulation(
            registry,
            ERace.Fantasy,
            ["test_detonate_keep_card", "test_detonate_consume_card"],
            initialBuffs: [new BattleStartBuffEntry(0, "fantasy_race_resonance")]);

        var enemyTarget = new CombatTargetRef(ECombatSide.Enemy, 0);
        // 挂 2 层 fantasy_arcana_burn：DotDamageTakenScale +0.10；玩家有 resonance 的 DotDamageDealtScale +0.25
        sim.Buffs.Apply(sim, enemyTarget, "fantasy_arcana_burn");
        sim.Buffs.Apply(sim, enemyTarget, "fantasy_arcana_burn");

        var enemy = sim.EnemyTeam.Enemies[0];
        var hp0 = enemy.CurrentHpExact;
        var resKeep = sim.TryApply(new PlayCardCommand(0, 0, [enemyTarget]));
        Assert.That(resKeep.Success, Is.True, resKeep.Error);
        // base = 2 * 10 = 20; 乘 (1 + 0.25 + 0.10) = 27
        Assert.That(hp0 - enemy.CurrentHpExact, Is.EqualTo(27f).Within(0.05f));
        Assert.That(enemy.Buffs.Find("fantasy_arcana_burn")?.Stacks, Is.EqualTo(2));

        var hp1 = enemy.CurrentHpExact;
        var resConsume = sim.TryApply(new PlayCardCommand(0, 1, [enemyTarget]));
        Assert.That(resConsume.Success, Is.True, resConsume.Error);
        Assert.That(hp1 - enemy.CurrentHpExact, Is.EqualTo(27f).Within(0.05f));
        Assert.That(enemy.Buffs.Find("fantasy_arcana_burn"), Is.Null);
    }

    private static CombatSimulation CreateSimulation(
        GameDefinitionRegistry registry,
        ERace race,
        IReadOnlyList<string> handCards,
        IReadOnlyList<BattleStartBuffEntry> initialBuffs)
    {
        var character = CharacterBattleInstance.CreateForTests(
            "fantasy_tester",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 300,
                [AttributeIds.Attack] = 20,
                [AttributeIds.MaxEnergy] = 10,
                [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: handCards.Reverse().Select((id, i) => new CardRuntimeEntry(id, $"c-{i}")),
            element: EElement.Blue,
            race: race);
        character.DrawCards(handCards.Count);
        character.RefillAvailableEnergy();

        var enemy = new EnemyUnit("e0", "dummy", new Dictionary<string, float>
        {
            [AttributeIds.MaxHealth] = 500,
            [AttributeIds.Attack] = 0,
            [AttributeIds.Defense] = 0,
        });

        var sim = new CombatSimulation(
            new PlayerTeamState([character], 300),
            new EnemyTeamState([enemy]),
            new CombatRuleEngine([]),
            registry,
            initialBuffs: initialBuffs,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261208);
        sim.RunBattleStart();
        return sim;
    }

    private static GameDefinitionRegistry BuildRegistryWithTestContent(
        IEnumerable<CardDto> cards,
        IEnumerable<SkillDto>? skills = null,
        IEnumerable<SkillActionDto>? actions = null)
    {
        Combat.BaseGameContent.RegisterBuiltinConditions();
        var testBundle = ModDefinitionsBundle.Empty with
        {
            Cards = cards.ToDictionary(c => c.Id, StringComparer.Ordinal),
            Skills = (skills ?? []).ToDictionary(s => s.Id, StringComparer.Ordinal),
            SkillActions = (actions ?? []).ToDictionary(a => a.Id, StringComparer.Ordinal),
        };
        var registry = new GameDefinitionRegistry();
        registry.Rebuild(
            [
                new ModContentBundle("base.game", Combat.BaseGameContent.Load()),
                new ModContentBundle("test.fantasy", testBundle),
            ],
            out var report);
        Assert.That(report.HasIssues, Is.False,
            string.Join("\n", report.RemovedValidationErrors.Select(e => $"{e.Category}/{e.DefinitionId}: {e.Message}")));
        return registry;
    }
}