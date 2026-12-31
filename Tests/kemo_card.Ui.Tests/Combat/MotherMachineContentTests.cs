using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class MotherMachineContentTests
{
    private static CombatTargetRef Player(int i = 0) => new(ECombatSide.Player, i);

    [Test]
    public void Active_cards_and_synergy_work_pure_support()
    {
        var cards = new[]
        {
            "mother_machine_cache_repair",       // 重索引: 2费 抽4弃2
            "mother_machine_redundant_backup",   // 应急供电协议: 3费 恢复16+150% + 其他友方+1临时能量
            "mother_machine_parallel_schedule",  // 超频: 2费 单体4回合+4攻
            "mother_machine_compute_preload",    // 守护进程: 1费 自身3回合+4回复量 + 团队3回合缓回4+50%回复量
        };
        using var sim = Build(cards: cards);
        foreach (var p in BaseGameContent.Load().Characters["mother_machine"].Passives)
            sim.Buffs.Apply(sim, Player(0), p.BuffId);

        var mm = sim.PlayerTeam.Characters[0];
        var ally1 = sim.PlayerTeam.Characters[1];
        var ally2 = sim.PlayerTeam.Characters[2];

        // P4: 常驻 +1 黄元素弹珠 & 黄→红 弹珠协同 (1.5x Count)
        Assert.That(mm.Asc.GetCurrentValue(AttributeIds.ExtraYellowBalls), Is.EqualTo(1f));
        sim.SyncMarbleThresholds();
        Assert.That(sim.Marble.ColorSynergies, Has.Count.EqualTo(1));
        Assert.That(MarbleColorRules.GetScoreMultiplier(MarbleColor.Yellow, MarbleColor.Red, sim.Marble.ColorSynergies), Is.EqualTo(1.5d).Within(0.001d));
        Assert.That(MarbleColorRules.GetScoreMultiplier(MarbleColor.Yellow, MarbleColor.Blue, sim.Marble.ColorSynergies), Is.EqualTo(1d).Within(0.001d));

        // 守护进程 (1费): 自身+4回复量 (6 -> 10), 3回合缓回 4 + 10*0.5 = 9
        var cp = mm.HandSlots.First(s => s.CardId == "mother_machine_compute_preload");
        Assert.That(sim.TryApply(new PlayCardCommand(0, cp.SlotIndex, [], cp.RuntimeInstanceId)).Success, Is.True);
        Assert.That(mm.Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(10f));

        // 超频 (2费): 友方单体 4回合+4攻
        var ps = mm.HandSlots.First(s => s.CardId == "mother_machine_parallel_schedule");
        Assert.That(sim.TryApply(new PlayCardCommand(0, ps.SlotIndex, [Player(1)], ps.RuntimeInstanceId)).Success, Is.True);
        Assert.That(ally1.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(24f));
        Assert.That(ally1.Buffs.Find("mm_ps_atk_buff")?.RemainingTurns, Is.EqualTo(4));

        // 应急供电协议 (3费): 恢复 16+150%*10=31，自身以外友方各+1临时能量
        sim.PlayerTeam.ApplySharedDamage(300f);
        var hpBefore = sim.PlayerTeam.SharedHpExact;
        var eSelfBefore = mm.AvailableEnergy;
        var eAlly1Before = ally1.AvailableEnergy;
        var eAlly2Before = ally2.AvailableEnergy;
        var rb = mm.HandSlots.First(s => s.CardId == "mother_machine_redundant_backup");
        Assert.That(sim.TryApply(new PlayCardCommand(0, rb.SlotIndex, [], rb.RuntimeInstanceId)).Success, Is.True);
        Assert.That(sim.PlayerTeam.SharedHpExact - hpBefore, Is.EqualTo(31f).Within(0.01f));
        Assert.That(mm.AvailableEnergy, Is.EqualTo(eSelfBefore - 3), "自身不获得临时能量");
        Assert.That(ally1.AvailableEnergy, Is.EqualTo(eAlly1Before + 1));
        Assert.That(ally2.AvailableEnergy, Is.EqualTo(eAlly2Before + 1));

        // 主动技 CD 8: 无护盾，恢复16+200%*10=36，左上/右上生成或替换2颗充能撞钉Ⅳ
        mm.GainSkillCounter(8);
        var hpBeforeAct = sim.PlayerTeam.SharedHpExact;
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(sim.PlayerTeam.SharedHpExact - hpBeforeAct, Is.EqualTo(36f).Within(0.01f));
        Assert.That(ally1.Asc.GetCurrentValue(AttributeIds.Shield), Is.Zero, "主动技不再给予护盾");
        var operatorPegs = sim.Marble.Pegs.Where(p => p.AttachedEffect?.CombatEffectId == "mm_so_peg_trigger").ToList();
        Assert.That(operatorPegs, Has.Count.EqualTo(2));
        Assert.That(operatorPegs.All(p => p.Points == 4), Is.True);
    }

    [Test]
    public void P1_branches_strictly_by_50_percent_hp_and_p2_discards_any_then_draws_double()
    {
        using var sim = Build(
            cards:
            [
                "mother_machine_cache_repair",
                "mother_machine_parallel_schedule",
                "mother_machine_compute_preload",
                "mother_machine_cache_repair",
                "mother_machine_compute_preload",
            ],
            initialDraw: 3);
        sim.Buffs.Apply(sim, Player(0), "mother_machine_passive_p1");
        sim.Buffs.Apply(sim, Player(0), "mother_machine_passive_p2");

        var mm = sim.PlayerTeam.Characters[0];
        var ally1 = sim.PlayerTeam.Characters[1];

        // 血量 > 50% (750/750)：献祭 50% (=375)，全队 1回合+16攻，不触发低血分支
        sim.Buffs.FireTurnStart(sim);
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(375f).Within(0.01f));
        Assert.That(ally1.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(36f));
        Assert.That(mm.Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(6f));

        // 血量 <= 50% (375/750)：自身 1回合+16回复量
        sim.ClearPendingTurnStartDiscard();
        sim.Buffs.FireTurnEnd(sim);
        sim.Buffs.FireTurnStart(sim);
        Assert.That(mm.Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(22f));

        // P2 回合开始可选弃最多 2 张牌并抽 2 倍数量的牌
        sim.ActivateNextTurnStartDiscard();
        Assert.That(sim.PendingTurnStartDiscard, Is.Not.Null);
        Assert.That(sim.PendingTurnStartDiscard!.MaxCount, Is.EqualTo(2));
        var occupied = mm.HandSlots.Where(s => !s.IsEmpty).ToList();
        Assert.That(occupied.Count, Is.GreaterThanOrEqualTo(3));
        var rejectRes = sim.TryApply(new ResolveTurnStartDiscardCommand(
            occupied.Take(3).Select(s => new HandCardChoice(0, s.RuntimeInstanceId!)).ToArray()));
        Assert.That(rejectRes.Success, Is.False, "超过上限 2 张应被拒绝");
        var slot0 = occupied[0];
        var handBefore = sim.PlayerTeam.Characters.Sum(c => c.HandSlots.Count(s => !s.IsEmpty));
        var res = sim.TryApply(new ResolveTurnStartDiscardCommand([new HandCardChoice(0, slot0.RuntimeInstanceId!)]));
        Assert.That(res.Success, Is.True, res.Error);
        Assert.That(sim.PendingTurnStartDiscard, Is.Null);
        var handAfter = sim.PlayerTeam.Characters.Sum(c => c.HandSlots.Count(s => !s.IsEmpty));
        Assert.That(handAfter, Is.EqualTo(handBefore + 1), "弃 1 张抽 2 张");
    }

    [Test]
    public void Cache_repair_draws_4_then_discards_2_for_net_plus_2()
    {
        var cards = new[]
        {
            "mother_machine_cache_repair",
            "mother_machine_parallel_schedule",
            "mother_machine_compute_preload",
            "mother_machine_parallel_schedule",
            "mother_machine_compute_preload",
            "mother_machine_parallel_schedule",
        };
        using var sim = Build(cards: cards, initialDraw: 1);
        var mm = sim.PlayerTeam.Characters[0];
        var cr = mm.HandSlots.First(s => s.CardId == "mother_machine_cache_repair");
        var drawBefore = sim.PlayerTeam.CardPiles.DrawPile.Count;
        Assert.That(sim.TryApply(new PlayCardCommand(0, cr.SlotIndex, [], cr.RuntimeInstanceId)).Success, Is.True);
        // 打出 1 张 (-1) → 抽 4 (+4, 抽牌堆少 4) → 弃 2 (-2) = 手牌 2
        Assert.That(drawBefore - sim.PlayerTeam.CardPiles.DrawPile.Count, Is.EqualTo(4));
        Assert.That(sim.PlayerTeam.CardPiles.HandCount, Is.EqualTo(2));
        Assert.That(sim.DiscardedCountThisTurn, Is.EqualTo(2));
    }

    [Test]
    public void Discarding_entire_hand_records_count_and_next_request_uses_refilled_hand()
    {
        using var sim = Build(["mother_machine_cache_repair", "mother_machine_parallel_schedule"], initialDraw: 1);
        sim.QueueTurnStartDiscard(0, 0, 10, 2);
        sim.QueueTurnStartDiscard(1, 0, 10, 2);
        sim.ActivateNextTurnStartDiscard();
        var card = sim.PlayerTeam.Characters[0].HandSlots.First(s => !s.IsEmpty);
        var choice = new HandCardChoice(0, card.RuntimeInstanceId!);
        Assert.That(sim.TryApply(new ResolveTurnStartDiscardCommand([choice, new(1, "missing")])).Success, Is.False);
        Assert.That(sim.PlayerTeam.CardPiles.HandCount, Is.EqualTo(1));
        Assert.That(sim.TryApply(new ResolveTurnStartDiscardCommand([choice])).Success, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(sim.DiscardedCountThisTurn, Is.EqualTo(1));
            Assert.That(sim.PlayerTeam.CardPiles.HandCount, Is.EqualTo(2));
            Assert.That(sim.PendingTurnStartDiscard?.CharacterIndex, Is.EqualTo(1));
        });
        Assert.That(sim.TryApply(new EndTurnCommand()).Success, Is.False);
        Assert.That(sim.TryApply(new ResolveTurnStartDiscardCommand([])).Success, Is.True);
        Assert.That(sim.LastDiscardCount, Is.Zero);
        Assert.That(sim.DiscardedCountThisTurn, Is.EqualTo(1));
        Assert.That(sim.PendingTurnStartDiscard, Is.Null);
    }

    private static CombatSimulation Build(string[]? cards = null, int? initialDraw = null)
    {
        var def = BaseGameContent.Load().Characters["mother_machine"];
        var chars = Enumerable.Range(0, 3).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? "mother_machine" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.MaxEnergy] = 10, [AttributeIds.InitialEnergy] = 10,
                [AttributeIds.HealPower] = 6, [AttributeIds.Attack] = 20,
            },
            drawPile: i == 0 ? cards?.Reverse().Select((id, idx) => new CardRuntimeEntry(id, $"c{idx}")) : null,
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? def.ActiveSkillChain : null,
            element: EElement.Yellow,
            race: i == 0 ? ERace.Machine | ERace.Academic : ERace.Human,
            cSkillId: i == 0 ? "mother_machine_c_skill" : null)).ToArray();

        var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 1000)]),
            new CombatRuleEngine([]),
            BaseGameContent.ReadOnlyRegistry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261014);
        foreach (var ch in chars)
            ch.RefillAvailableEnergy();
        chars[0].DrawCards(initialDraw ?? cards?.Length ?? 0);
        return sim;
    }
}
