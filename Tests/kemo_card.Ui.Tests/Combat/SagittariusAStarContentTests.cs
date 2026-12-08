using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Orbs;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class SagittariusAStarContentTests
{
    private const string CharacterId = "sagittarius_a_star";
    private const string BlackHoleOrbId = "black_hole";
    private const string FinaleBuffId = "sagittarius_finale";
    private const string CardBoost = "sagittarius_a_accretion_boost";
    private const string CardJet = "sagittarius_a_relativistic_jet";
    private const string CardHorizon = "sagittarius_a_event_horizon";
    private const string CardCollapse = "sagittarius_a_singularity_collapse";

    [Test]
    public void Character_orb_and_four_exclusive_cards_pass_validation_and_budget()
    {
        var registry = BaseGameContent.BuildRegistry(out var report);
        Assert.That(report.HasIssues, Is.False,
            string.Join("\n", report.RemovedValidationErrors.Select(e => $"{e.Category}/{e.DefinitionId}: {e.Message}")));

        var definitions = BaseGameContent.Load();
        var character = definitions.Characters[CharacterId];
        Assert.That(character.Element, Is.EqualTo(EElement.Yellow));
        Assert.That(character.Role, Is.EqualTo(ERole.Attack));
        Assert.That(character.Race, Is.EqualTo(ERace.Astronomy | ERace.Fantasy));
        Assert.That(character.CSkillId, Is.EqualTo("sagittarius_a_c_skill"));
        Assert.That(character.ActiveSkillChain.Select(t => (t.SkillId, t.Cooldown)), Is.EqualTo(new[]
        {
            ("sagittarius_a_active_t1", 3),
            ("sagittarius_a_active_t2", 3),
            ("sagittarius_a_active_t3", 3),
            ("sagittarius_a_active_t4", 3),
        }));
        Assert.That(character.Passives.Select(p => (p.BuffId, p.RequiredStars)), Is.EqualTo(new[]
        {
            ("sagittarius_a_passive_p1", 1),
            ("sagittarius_a_passive_p3", 1),
            ("sagittarius_a_passive_p2", 2),
            ("sagittarius_a_passive_p4", 2),
        }));

        var blackHole = definitions.OrbTypes[BlackHoleOrbId];
        Assert.That(blackHole.DealsDamage, Is.False);
        Assert.That(blackHole.IsEternal, Is.True);
        Assert.That(blackHole.DescId, Is.EqualTo("orb.black_hole.desc"));

        foreach (var id in new[] { CardBoost, CardJet, CardHorizon, CardCollapse })
        {
            var card = definitions.Cards[id];
            Assert.That(card.Element, Is.EqualTo((int)EElement.Yellow));
            Assert.That(card.Role, Is.EqualTo(ERole.Attack));
            Assert.That(card.IsExclusive, Is.True);
            Assert.That(card.Rarity, Is.EqualTo(ERarity.Exclusive));

            Assert.That(card.Stats, Is.Not.Null);
            var attrs = card.Stats!.Attributes;
            var budget = attrs.GetValueOrDefault(AttributeIds.MaxHealth, 0f) +
                (attrs.GetValueOrDefault(AttributeIds.Attack, 0f) * 10f);
            Assert.That(budget, Is.EqualTo(40f).Within(0.01f), $"{id} 属性预算应严格等价 40 MaxHealth");
        }
    }

    [Test]
    public void Four_tier_active_chain_grants_eternal_black_hole_at_tier4_and_caps_at_three()
    {
        using var sim = BuildSim();
        var sgr = sim.PlayerTeam.Characters[0];
        var enemy = sim.EnemyTeam.Enemies[0];

        // 第 1 段（技能 3）：产 1 黄球 + 随机敌方 1 层【终结】
        sgr.GainSkillCounter(3);
        Assert.That(sgr.ResolveCastableTier(), Is.EqualTo(0));
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(1));
        Assert.That(sim.Orbs.Queue.Orbs[0].OrbTypeId, Is.EqualTo(BuiltinOrbTypes.Yellow));
        Assert.That(enemy.Buffs.Find(FinaleBuffId)?.Stacks, Is.EqualTo(1));

        // 连续 4 次第 4 段完全充能（技能 12）：前 3 次产永恒黑洞球，第 4 次超过 3 颗上限直接忽略且其他效果照常生效。
        for (var i = 0; i < 4; i++)
        {
            sgr.GainSkillCounter(12);
            Assert.That(sgr.ResolveCastableTier(), Is.EqualTo(3));
            var hpBefore = enemy.CurrentHpExact;
            Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
            Assert.That(enemy.CurrentHpExact, Is.LessThan(hpBefore), "第 4 段主动技伤害应照常结算");
        }

        Assert.That(sim.Orbs.Queue.CountOf(BlackHoleOrbId), Is.EqualTo(3), "永恒黑洞球上限为 3");
        Assert.That(sim.Orbs.Queue.EternalCount, Is.EqualTo(3));
        // 已有 3 颗黑洞球时只需再加 1 颗普通球（总计 4 颗）即可手动触发。
        Assert.That(sim.Orbs.Queue.Count, Is.GreaterThanOrEqualTo(4));
        Assert.That(sim.Orbs.TriggerManual(sim).Triggered, Is.True);
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(3), "触发后普通黄球清空，3 颗黑洞球保留");
        Assert.That(sim.Orbs.Queue.Orbs.All(o => o.OrbTypeId == BlackHoleOrbId && o.IsEternal), Is.True);
        Assert.That(enemy.Buffs.Find(FinaleBuffId)?.Stacks, Is.EqualTo(10), "叠层上限 10 层");
    }

    [Test]
    public void Finale_dot_deals_formula_damage_refreshes_on_stack_and_scales_with_dot_modifiers()
    {
        using var sim = BuildSim();
        var sgr = new CombatTargetRef(ECombatSide.Player, 0);
        var enemy = sim.EnemyTeam.Enemies[0];
        var enemyRef = new CombatTargetRef(ECombatSide.Enemy, 0);
        // 设定敌方高防御以验证【终结】无视防御。
        enemy.Asc.SetBaseValue(AttributeIds.Defense, 99f);

        // 触发 1 颗黑洞球：施加 1 层【终结】（源 = 槽位 0 攻击力 20）
        sim.Orbs.Grant(sim, BlackHoleOrbId, producerIndex: 0, count: 1);
        sim.Orbs.Grant(sim, BuiltinOrbTypes.Yellow, producerIndex: 0, count: 3);
        Assert.That(sim.Orbs.TriggerManual(sim).Triggered, Is.True);

        var finale = enemy.Buffs.Find(FinaleBuffId);
        Assert.That(finale, Is.Not.Null);
        Assert.That(finale!.Stacks, Is.EqualTo(1));
        Assert.That(finale.RemainingTurns, Is.EqualTo(3));

        // 1 层回合末结算：15 + (1.0 + 0.5 * 1) * 20 = 45
        var hp0 = enemy.CurrentHpExact;
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(hp0 - enemy.CurrentHpExact, Is.EqualTo(45f).Within(0.05f));
        Assert.That(finale.RemainingTurns, Is.EqualTo(2));

        // 叠第 2 层：层数变 2 且全部层数刷新回 3 回合（不会先掉第 1 层）
        sim.Buffs.Apply(sim, enemyRef, FinaleBuffId, source: sgr);
        Assert.That(finale.Stacks, Is.EqualTo(2));
        Assert.That(finale.RemainingTurns, Is.EqualTo(3));

        // 2 层回合末结算：15 + (1.0 + 0.5 * 2) * 20 = 55
        var hp1 = enemy.CurrentHpExact;
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(hp1 - enemy.CurrentHpExact, Is.EqualTo(55f).Within(0.05f));
        Assert.That(finale.Stacks, Is.EqualTo(2), "叠层刷新后两层均剩余 2 回合，不脱落");
        Assert.That(finale.RemainingTurns, Is.EqualTo(2));

        // 叠满 10 层 + DotDamageDealtScale +0.25 + DotDamageTakenScale +0.20（加算 1.45）
        for (var i = 0; i < 12; i++)
            sim.Buffs.Apply(sim, enemyRef, FinaleBuffId, source: sgr);
        Assert.That(finale.Stacks, Is.EqualTo(10));
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.DotDamageDealtScale, 0.25f);
        enemy.Asc.SetBaseValue(AttributeIds.DotDamageTakenScale, 0.20f);

        // 10 层基础 = 15 + (1.0 + 0.5 * 10) * 20 = 135；× 1.45 = 195.75
        var hp2 = enemy.CurrentHpExact;
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(hp2 - enemy.CurrentHpExact, Is.EqualTo(195.75f).Within(0.05f));
    }

    [Test]
    public void Four_exclusive_cards_and_c_skill_interact_with_cost_inflation_and_finale()
    {
        using var sim = BuildSim([CardBoost, CardJet, CardHorizon, CardCollapse]);
        var sgr = sim.PlayerTeam.Characters[0];
        var enemy = sim.EnemyTeam.Enemies[0];

        // 1. 吸积流增压（1 费）：+1 黄球、+2 技能进度、下一张牌费用 +1
        Assert.That(sim.TryApply(new PlayCardCommand(0, 0, [])).Success, Is.True);
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(1));
        Assert.That(sgr.SkillCounter, Is.EqualTo(2));

        // 2. 相对论喷流（原 2 费 -> 临时增费至 3 费）：超出 2 费 1 点（+25% 伤、+1 层终结共 2 层）且支付 >= 3 费额外 +1 黄球
        var hpBeforeJet = enemy.CurrentHpExact;
        var energyBeforeJet = sgr.AvailableEnergy;
        Assert.That(sim.TryApply(new PlayCardCommand(0, 1, [new CombatTargetRef(ECombatSide.Enemy, 0)])).Success, Is.True);
        Assert.That(energyBeforeJet - sgr.AvailableEnergy, Is.EqualTo(3), "临时增费应实际扣除 3 点能量");
        // 伤害 = (28 + 1.5 * 20) * (1 + 0.25) = 58 * 1.25 = 72.5
        Assert.That(hpBeforeJet - enemy.CurrentHpExact, Is.EqualTo(72.5f).Within(0.05f));
        Assert.That(enemy.Buffs.Find(FinaleBuffId)?.Stacks, Is.EqualTo(2));
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(2));

        // 3. 事件视界（3 费）：+2 层终结（共 4 层）+ 引力深井 + 2 黄球（累计 4 球）
        Assert.That(sim.TryApply(new PlayCardCommand(0, 2, [])).Success, Is.True);
        Assert.That(enemy.Buffs.Find(FinaleBuffId)?.Stacks, Is.EqualTo(4));
        Assert.That(enemy.Buffs.Find("sagittarius_gravity_well"), Is.Not.Null);
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(4));

        // 4. 奇点坍缩（4 费，超出 3 费 1 点 -> +25% 伤）：造成全体黄伤 + 额外结算 1 次终结（不消耗层数）+ 技能进度 +2
        var hpBeforeCollapse = enemy.CurrentHpExact;
        Assert.That(sim.TryApply(new PlayCardCommand(0, 3, [])).Success, Is.True);
        // 卡伤 = (60 + 2.2 * 20) * 1.25 = 104 * 1.25 = 130
        // 终结额外结算（4 层，敌人带引力深井 DotTaken +0.20） = (15 + (1 + 0.5*4)*20) * 1.20 = 75 * 1.20 = 90
        Assert.That(hpBeforeCollapse - enemy.CurrentHpExact, Is.EqualTo(220f).Within(0.05f));
        Assert.That(enemy.Buffs.Find(FinaleBuffId)?.Stacks, Is.EqualTo(4), "额外结算不消耗层数");
        Assert.That(sgr.SkillCounter, Is.EqualTo(4));

        // 5. 专属 C 技（C-Count >= 12）：造成 10% 攻击 × C-Count 伤害，且获得 1 黄球 + 全敌 1 层终结
        sim.BeginMarblePhase();
        sim.Marble.AddCCount(15);
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        var hpBeforeC = enemy.CurrentHpExact;
        sim.AdvancePhase();
        // C 伤 = 0.1 * 20 * 15 = 30；终结 4 -> 5 层；黄球 4 -> 5 颗
        Assert.That(hpBeforeC - enemy.CurrentHpExact, Is.EqualTo(30f).Within(0.05f));
        Assert.That(enemy.Buffs.Find(FinaleBuffId)?.Stacks, Is.EqualTo(5));
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(5));
    }

    [Test]
    public void Passives_wire_high_cost_orb_black_hole_detonate_progress_and_all_allies_aura()
    {
        using var sim = BuildSim([CardHorizon]);
        var sgr = sim.PlayerTeam.Characters[0];
        var yellowAlly = sim.PlayerTeam.Characters[1];
        var astronomyAlly = sim.PlayerTeam.Characters[2];
        var offFactionAlly = sim.PlayerTeam.Characters[3];
        var enemy = sim.EnemyTeam.Enemies[0];

        sim.Buffs.Apply(sim, new(ECombatSide.Player, 0), "sagittarius_a_passive_p1");
        sim.Buffs.Apply(sim, new(ECombatSide.Player, 0), "sagittarius_a_passive_p3");
        sim.Buffs.Apply(sim, new(ECombatSide.Player, 0), "sagittarius_a_passive_p2");
        sim.Buffs.Apply(sim, new(ECombatSide.Player, 0), "sagittarius_a_passive_p4");

        // P4 光环：自身 +4 攻 / +0.20 球伤 / +0.20 持续伤（叠加 P1 +0.25 持续伤 = +0.45）
        Assert.That(sgr.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(24f));
        Assert.That(sgr.Asc.GetCurrentValue(AttributeIds.OrbDamageScale), Is.EqualTo(0.20f).Within(0.001f));
        Assert.That(sgr.Asc.GetCurrentValue(AttributeIds.DotDamageDealtScale), Is.EqualTo(0.45f).Within(0.001f));
        Assert.That(yellowAlly.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(24f));
        Assert.That(astronomyAlly.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(24f));
        Assert.That(offFactionAlly.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f), "非黄/非天文/非幻想队友不吃 P4");

        // P3 波次开始：自身 +2；黄属性+天文+幻想队友可叠加
        sim.Buffs.FireWaveStart(sim);
        Assert.That(sgr.SkillCounter, Is.EqualTo(2));
        Assert.That(yellowAlly.SkillCounter, Is.EqualTo(1));
        Assert.That(astronomyAlly.SkillCounter, Is.EqualTo(1));
        Assert.That(offFactionAlly.SkillCounter, Is.Zero);

        // P1 打出 3 费卡：额外产 1 黄球并使自身技能进度 +1（CardHorizon 本身再产 2 黄球 -> 共 3 黄球）
        Assert.That(sim.TryApply(new PlayCardCommand(0, 0, [])).Success, Is.True);
        Assert.That(sgr.SkillCounter, Is.EqualTo(3));
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(3));

        // P2 触发包含自身产出的黑洞充能球批次：自身技能进度 +1 且额外结算 1 次【终结】DOT（不消耗层数）
        sim.Orbs.Grant(sim, BlackHoleOrbId, producerIndex: 0, count: 1);
        var hpBeforeTrigger = enemy.CurrentHpExact;
        Assert.That(sim.Orbs.TriggerManual(sim).Triggered, Is.True);
        Assert.That(sgr.SkillCounter, Is.EqualTo(4), "P2 触发自己产的球进度 +1");
        Assert.That(enemy.Buffs.Find(FinaleBuffId)?.Stacks, Is.EqualTo(3), "CardHorizon 2层 + 黑洞球 1层");
        Assert.That(hpBeforeTrigger - enemy.CurrentHpExact, Is.GreaterThan(0f), "P2 应额外结算 1 次黑洞终结 DOT");
    }

    private static CombatSimulation BuildSim(string[]? cards = null)
    {
        var def = BaseGameContent.Load().Characters[CharacterId];
        var identities = new[]
        {
            (EElement.Yellow, ERace.Astronomy | ERace.Fantasy),
            (EElement.Yellow, ERace.Human),
            (EElement.Blue, ERace.Astronomy),
            (EElement.Red, ERace.Animal),
        };
        var characters = identities.Select((identity, index) => CharacterBattleInstance.CreateForTests(
            index == 0 ? CharacterId : $"ally{index}",
            new Dictionary<string, float>(StringComparer.Ordinal)
            {
                [AttributeIds.MaxHealth] = 250f,
                [AttributeIds.MaxEnergy] = 20f,
                [AttributeIds.InitialEnergy] = 20f,
                [AttributeIds.Attack] = 20f,
                [AttributeIds.HealPower] = 10f,
                [AttributeIds.NormalAttackDamageDealtScale] = -1f,
            },
            drawPile: index == 0 ? cards?.Reverse().Select((id, i) => new CardRuntimeEntry(id, $"c{i}")) : null,
            skillCounterCap: 12,
            activeSkillChain: index == 0 ? def.ActiveSkillChain : null,
            element: identity.Item1,
            race: identity.Item2,
            cSkillId: index == 0 ? def.CSkillId : "")).ToArray();
        characters[0].DrawCards(cards?.Length ?? 0);
        foreach (var ch in characters)
            ch.RefillAvailableEnergy();

        return new CombatSimulation(
            new PlayerTeamState(characters, sharedMaxHp: 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: 10000)]),
            new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20261208);
    }
}