using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class VonNeumannContentTests
{
    private static CombatTargetRef Player(int i = 0) => CombatTestHelper.Player(i);

    [Test]
    public void Character_is_enabled_and_active_domain_and_cards_work()
    {
        var content = BaseGameContent.Load();
        var def = content.Characters["von_neumann"];
        Assert.That(def.Disabled, Is.False);
        Assert.That(content.Cards["von_neumann_merge_sort"].Cost, Is.EqualTo(3));

        var cards = new[]
        {
            "von_neumann_direct_deduction",     // 1费 直辑结命: 4+50%治疗 + 本回合>=2牌时全队16盾
            "von_neumann_probability_collapse", // 1费 概率坍缩: 自身2回合+6回复量 + 抽1
            "von_neumann_merge_sort",           // 3费 确定的归并排序: 全队2回合+8攻,+50%卡伤（无治疗）
            "von_neumann_merge_fusion",         // 2费 和谐的步进融合: 12+150%治疗（无伤害）
        };
        using var sim = Build(cards, extraDrawCount: 2);
        var vn = sim.PlayerTeam.Characters[0];
        var ally1 = sim.PlayerTeam.Characters[1];
        var e0 = sim.EnemyTeam.Enemies[0];

        sim.PlayerTeam.ApplySharedDamage(300f);

        // 主动技 CD 8: 2回合领域「命结推算」(红/人/学术 受伤-25%, 卡伤+50%), 恢复 24+200%*10=44, 无护盾
        var hpBefore = sim.PlayerTeam.SharedHpExact;
        vn.GainSkillCounter(8);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(sim.PlayerTeam.SharedHpExact - hpBefore, Is.EqualTo(44f).Within(0.01f));
        Assert.That(vn.Asc.GetCurrentValue(AttributeIds.DamageTakenScale), Is.EqualTo(-0.25f).Within(0.001f));
        Assert.That(vn.Asc.GetCurrentValue(AttributeIds.CardDamageDealtScale), Is.EqualTo(0.50f).Within(0.001f));
        Assert.That(ally1.Asc.GetCurrentValue(AttributeIds.Shield), Is.Zero, "主动技已移除护盾");

        // 概率坍缩 (1费): +6回复量 (10->16) + 抽1张
        var handBefore = vn.HandSlots.Count(s => !s.IsEmpty);
        var pc = vn.HandSlots.First(s => s.CardId == "von_neumann_probability_collapse");
        Assert.That(sim.TryApply(new PlayCardCommand(0, pc.SlotIndex, [], pc.RuntimeInstanceId)).Success, Is.True);
        Assert.That(vn.Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(16f));
        Assert.That(vn.HandSlots.Count(s => !s.IsEmpty), Is.EqualTo(handBefore - 1 + 1), "概率坍缩抽1张");

        // 直辑结命 (1费, 本回合第2张牌): 恢复 4+50%*16=12 + 全队16盾
        hpBefore = sim.PlayerTeam.SharedHpExact;
        var dd = vn.HandSlots.First(s => s.CardId == "von_neumann_direct_deduction");
        Assert.That(sim.TryApply(new PlayCardCommand(0, dd.SlotIndex, [], dd.RuntimeInstanceId)).Success, Is.True);
        Assert.That(sim.PlayerTeam.SharedHpExact - hpBefore, Is.EqualTo(12f).Within(0.01f));
        Assert.That(ally1.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(16f));

        // 确定的归并排序 (3费): 全队+8攻, 卡伤+50% (0.5+0.5=1.0), 无治疗
        hpBefore = sim.PlayerTeam.SharedHpExact;
        var ms = vn.HandSlots.First(s => s.CardId == "von_neumann_merge_sort");
        Assert.That(sim.TryApply(new PlayCardCommand(0, ms.SlotIndex, [], ms.RuntimeInstanceId)).Success, Is.True);
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(hpBefore).Within(0.01f), "确定的归并排序已移除恢复");
        Assert.That(ally1.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(28f));
        Assert.That(vn.Asc.GetCurrentValue(AttributeIds.CardDamageDealtScale), Is.EqualTo(1.0f).Within(0.001f));

        // 和谐的步进融合 (2费): 恢复 12+150%*16=36, 无伤害
        hpBefore = sim.PlayerTeam.SharedHpExact;
        var e0Before = e0.CurrentHp;
        var mf = vn.HandSlots.First(s => s.CardId == "von_neumann_merge_fusion");
        Assert.That(sim.TryApply(new PlayCardCommand(0, mf.SlotIndex, [], mf.RuntimeInstanceId)).Success, Is.True);
        Assert.That(sim.PlayerTeam.SharedHpExact - hpBefore, Is.EqualTo(36f).Within(0.01f));
        Assert.That(e0.CurrentHp, Is.EqualTo(e0Before), "和谐的步进融合已移除伤害");
    }

    [Test]
    public void Passives_p1_every_3_cards_p2_permanent_aura_and_p4_next_turn_total_count_card_damage()
    {
        var cards = new[]
        {
            "von_neumann_probability_collapse",
            "von_neumann_direct_deduction",
            "von_neumann_merge_fusion",
        };
        using var sim = Build(cards, extraDrawCount: 4);
        foreach (var p in BaseGameContent.Load().Characters["von_neumann"].Passives)
            sim.Buffs.Apply(sim, Player(0), p.BuffId);

        var vn = sim.PlayerTeam.Characters[0];
        var ally1 = sim.PlayerTeam.Characters[1];

        // p2: 常驻全队 +6攻 +6回复量 +1额外无元素弹珠
        Assert.That(ally1.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(26f));
        Assert.That(ally1.Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(16f));
        Assert.That(vn.Asc.GetCurrentValue(AttributeIds.TeamBaseBallsBonus), Is.EqualTo(1f));

        // p1: 本回合打出第 1、2 张牌不触发；第 3 张牌触发全队 1回合卡牌伤害+25%
        var pc = vn.HandSlots.First(s => s.CardId == "von_neumann_probability_collapse");
        Assert.That(sim.TryApply(new PlayCardCommand(0, pc.SlotIndex, [], pc.RuntimeInstanceId)).Success, Is.True);
        var dd = vn.HandSlots.First(s => s.CardId == "von_neumann_direct_deduction");
        Assert.That(sim.TryApply(new PlayCardCommand(0, dd.SlotIndex, [], dd.RuntimeInstanceId)).Success, Is.True);
        Assert.That(ally1.Asc.GetCurrentValue(AttributeIds.CardDamageDealtScale), Is.EqualTo(0f).Within(0.001f));
        var mf = vn.HandSlots.First(s => s.CardId == "von_neumann_merge_fusion");
        Assert.That(sim.TryApply(new PlayCardCommand(0, mf.SlotIndex, [], mf.RuntimeInstanceId)).Success, Is.True);
        Assert.That(ally1.Asc.GetCurrentValue(AttributeIds.CardDamageDealtScale), Is.EqualTo(0.25f).Within(0.001f));

        // p4: 记录本回合总 Count（攻击 40 + 治疗 25 = 65），下回合开始全队 1回合卡牌伤害 +65%
        sim.Marble.AddDestructionCount(40);
        sim.Marble.AddDestructionHealCount(25);
        sim.RollTurnLedgers();
        sim.Buffs.FireTurnEnd(sim);
        sim.Buffs.FireTurnStart(sim);
        Assert.That(ally1.Asc.GetCurrentValue(AttributeIds.CardDamageDealtScale), Is.EqualTo(0.65f).Within(0.001f));

        // 超过 75 时封顶 75%
        sim.Marble.AddDestructionCount(100);
        sim.RollTurnLedgers();
        sim.Buffs.FireTurnEnd(sim);
        sim.Buffs.FireTurnStart(sim);
        Assert.That(ally1.Asc.GetCurrentValue(AttributeIds.CardDamageDealtScale), Is.EqualTo(0.75f).Within(0.001f));
    }

    private static CombatSimulation Build(string[]? cards = null, int extraDrawCount = 0)
    {
        var def = BaseGameContent.Load().Characters["von_neumann"];
        var allCards = (cards ?? []).Concat(Enumerable.Repeat("von_neumann_direct_deduction", extraDrawCount)).ToArray();
        var chars = Enumerable.Range(0, 3).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? "von_neumann" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 20, [AttributeIds.HealPower] = 10,
                [AttributeIds.MaxEnergy] = 20, [AttributeIds.InitialEnergy] = 20,
            },
            drawPile: i == 0 && allCards.Length > 0 ? allCards.Reverse().Select((id, idx) => new CardRuntimeEntry(id, $"c{idx}")) : null,
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? def.ActiveSkillChain : null,
            element: i == 0 ? EElement.Red : EElement.Blue,
            race: i == 0 ? ERace.Human | ERace.Academic : ERace.Human,
            cSkillId: i == 0 ? def.CSkillId : null)).ToArray();

        var sim = new CombatSimulation(
            new PlayerTeamState(chars, 750),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 2000)]),
            new CombatRuleEngine([]),
            BaseGameContent.ReadOnlyRegistry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261231);
        foreach (var ch in chars)
            ch.RefillAvailableEnergy();
        chars[0].DrawCards(cards?.Length ?? 0);
        return sim;
    }
}