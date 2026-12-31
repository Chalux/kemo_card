using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class HualingContentTests
{
    private static CombatTargetRef Player(int i = 0) => new(ECombatSide.Player, i);
    private static CombatTargetRef Enemy(int i = 0) => new(ECombatSide.Enemy, i);

    [Test]
    public void Reworked_cards_passives_magazine_and_20x_counter_work()
    {
        using var sim = Build(cards:
        [
            "hualing_silent_prelude",   // 静场: 1费单体 -6攻 +25%卡伤 + 下张蓝牌-1费
            "hualing_prism_dance",      // 折光圆舞: 2费群伤 8+100% (随负面增伤)
            "hualing_final_freeze",     // 幕间曲: 2费 +8攻 + 抽1
            "hualing_light_curtain",    // 谢幕的聚光灯: 4费单体 32+300% (本回合队伍≥3蓝牌则+1段)
        ]);
        var def = BaseGameContent.Load().Characters["hualing"];
        foreach (var p in def.Passives)
            sim.Buffs.Apply(sim, Player(), p.BuffId);
        sim.Buffs.FireEnemyEntered(sim, 0);

        var hualing = sim.PlayerTeam.Characters[0];
        var e0 = sim.EnemyTeam.Enemies[0];
        var e1 = sim.EnemyTeam.Enemies[1];

        // P1: 入场永久 [-4攻, -4防]
        Assert.That(e0.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(16f));
        Assert.That(e0.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(6f));

        // P4: 回合开始获得 2 层 [机匣] (+50% 卡牌伤害)
        sim.Buffs.FireTurnStart(sim);
        Assert.That(hualing.Buffs.Find("hualing_magazine")?.Stacks, Is.EqualTo(2));
        Assert.That(hualing.Asc.GetCurrentValue(AttributeIds.CardDamageDealtScale), Is.EqualTo(0.5f).Within(0.001f));

        // 打出 静场 (Weak，非攻击牌)：仅 e0 吃减益（+25%卡牌易伤，不再降攻），[机匣] 不扣除
        var sp = hualing.HandSlots.First(s => s.CardId == "hualing_silent_prelude");
        Assert.That(sim.TryApply(new PlayCardCommand(0, sp.SlotIndex, [Enemy(0)], sp.RuntimeInstanceId)).Success, Is.True);
        Assert.That(e0.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(16f), "静场已移除降攻，维持 P1 -4");
        Assert.That(e0.Asc.GetCurrentValue(AttributeIds.CardDamageTakenScale), Is.EqualTo(0.25f).Within(0.001f));
        Assert.That(e1.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f), "静场改为单体");
        Assert.That(hualing.Buffs.Find("hualing_magazine")?.Stacks, Is.EqualTo(2));

        // 打出 折光圆舞 (Physics 攻击牌，因减费实际耗 1 费)：扣除 1 层 [机匣] -> 剩 1 层
        var pd = hualing.HandSlots.First(s => s.CardId == "hualing_prism_dance");
        Assert.That(sim.TryApply(new PlayCardCommand(0, pd.SlotIndex, [], pd.RuntimeInstanceId)).Success, Is.True);
        Assert.That(hualing.AvailableEnergy, Is.EqualTo(18));
        Assert.That(hualing.Buffs.Find("hualing_magazine")?.Stacks, Is.EqualTo(1));

        // 打出 幕间曲 (Support，非攻击牌)：+8 攻 + 抽 1 张，[机匣] 不扣除
        var ff = hualing.HandSlots.First(s => s.CardId == "hualing_final_freeze");
        Assert.That(sim.TryApply(new PlayCardCommand(0, ff.SlotIndex, [], ff.RuntimeInstanceId)).Success, Is.True);
        Assert.That(hualing.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(28f));
        Assert.That(hualing.Buffs.Find("hualing_magazine")?.Stacks, Is.EqualTo(1));

        // 此时队伍本回合已打出 3 张蓝元素牌（静场/折光圆舞/幕间曲）
        // 打出 谢幕的聚光灯 (4费 Physics)：应打 2 段（基础1 + 条件+1），并耗尽最后 1 层 [机匣]
        var e0Before = e0.CurrentHp;
        var lc = hualing.HandSlots.First(s => s.CardId == "hualing_light_curtain");
        Assert.That(sim.TryApply(new PlayCardCommand(0, lc.SlotIndex, [Enemy(0)], lc.RuntimeInstanceId)).Success, Is.True);
        Assert.That(hualing.Buffs.Find("hualing_magazine"), Is.Null, "攻击牌结算后扣除最后一层[机匣]");
        // 单段基础: 32 + 28*3 = 116 - 6防 = 110; 加算桶: +25%(静场) +25%(1层机匣) = 1.5 -> 165/段, 2段 = 330
        Assert.That(e0Before - e0.CurrentHp, Is.EqualTo(330).Within(2), "队伍打出3张蓝牌后谢幕的聚光灯触发2段高额伤害");

        // 主动技释放：P2「虚幻剧场」施加两回合友方增益（蓝/机械/人受击-25%，受击反击 5 倍攻蓝元素反伤）
        hualing.GainSkillCounter(6);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(hualing.Asc.GetCurrentValue(AttributeIds.DamageTakenScale), Is.EqualTo(-0.25f).Within(0.001f));

        // 模拟敌人击中花伶：e1 带全息舞艺 +25% 反击易伤，反伤 5 * 28 * 1.25 = 175，同时 P4 受击获得 1 层 [机匣]
        var e1Before = e1.CurrentHp;
        sim.EffectExecutor.ApplyFixedDamage(sim, Enemy(1), [Player(0)], 10f);
        sim.FlushOnDamagedHits();
        Assert.That(hualing.Buffs.Find("hualing_magazine")?.Stacks, Is.EqualTo(1));
        Assert.That(e1Before - e1.CurrentHp, Is.EqualTo(175f).Within(0.01f), "虚幻剧场反伤按 5 倍攻击力并吃反击易伤结算");
    }

    [Test]
    public void Virtual_stage_only_buffs_matching_allies_for_two_turns_and_preserves_domains()
    {
        using var sim = Build();
        var party = sim.PlayerTeam.Characters;
        sim.Buffs.Apply(sim, Player(), "hualing_passive_p2");
        Assert.That(sim.DomainManager.TrySetPlayerDomain("von_neumann_reckoning_domain"), Is.True);
        var domain = sim.PlayerTeam.ActiveDomain;
        var before = party.Select(ch => ch.Asc.GetCurrentValue(AttributeIds.DamageTakenScale)).ToArray();
        var enemy = sim.EnemyTeam.Enemies[0];
        var enemyBefore = enemy.Asc.GetCurrentValue(AttributeIds.DamageTakenScale);
        sim.Presentation.Clear();

        party[0].GainSkillCounter(6);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(sim.PlayerTeam.ActiveDomain, Is.SameAs(domain));
        Assert.That(sim.Presentation.Drain().OfType<DomainChangedEvent>(), Is.Empty);
        Assert.That(enemy.Buffs.Find("hualing_virtual_world_ally_aura"), Is.Null);
        Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.DamageTakenScale), Is.EqualTo(enemyBefore));
        for (var turn = 0; turn < 3; turn++)
        {
            for (var i = 0; i < party.Count; i++)
            {
                var bonus = turn < 2 && i != 3 ? -0.25f : 0f;
                Assert.That(party[i].Asc.GetCurrentValue(AttributeIds.DamageTakenScale),
                    Is.EqualTo(before[i] + bonus).Within(0.001f), $"turn={turn}, ally={i}");
            }
            if (turn < 2)
                sim.Buffs.FireTurnEnd(sim);
        }
    }

    private static CombatSimulation Build(string[]? cards = null)
    {
        var def = BaseGameContent.Load().Characters["hualing"];
        var registry = BaseGameContent.ReadOnlyRegistry;
        var chars = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? "hualing" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 20, [AttributeIds.MaxEnergy] = 20, [AttributeIds.InitialEnergy] = 20,
            },
            drawPile: i == 0 ? cards?.Reverse().Select((id, idx) => new CardRuntimeEntry(id, $"c{idx}")) : null,
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? def.ActiveSkillChain : null,
            element: i is 0 or 1 ? EElement.Blue : EElement.Green,
            race: i switch { 0 => ERace.Machine | ERace.Human, 2 => ERace.Machine, _ => ERace.Dragon },
            cSkillId: i == 0 ? "hualing_c_skill" : null)).ToArray();

        var e0 = new EnemyUnit("e0", "slime", new Dictionary<string, float>
        {
            [AttributeIds.MaxHealth] = 2000,
        }, EElement.Blue, ERace.Machine);
        e0.Asc.SetBaseValue(AttributeIds.Attack, 20f);
        e0.Asc.SetBaseValue(AttributeIds.Defense, 10f);
        var e1 = new EnemyUnit("e1", "slime", 2000);
        e1.Asc.SetBaseValue(AttributeIds.Attack, 20f);
        e1.Asc.SetBaseValue(AttributeIds.Defense, 0f);
        var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState([e0, e1]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261013);
        chars[0].RefillAvailableEnergy();
        chars[0].DrawCards(cards?.Length ?? 0);
        return sim;
    }
}