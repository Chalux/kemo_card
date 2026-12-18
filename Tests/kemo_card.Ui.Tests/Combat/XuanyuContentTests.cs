using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class XuanyuContentTests
{
    private static CombatTargetRef Player(int i = 0) => new(ECombatSide.Player, i);
    private static CombatTargetRef Enemy(int i = 0) => new(ECombatSide.Enemy, i);

    [Test]
    public void Content_validates_green_support_machine_animal_and_four_budget_cards()
    {
        var registry = BaseGameContent.BuildRegistry(out var report);
        var errors = report.RemovedValidationErrors.Where(e => e.DefinitionId.StartsWith("xuanyu", StringComparison.Ordinal)).Select(e => e.ToString()).ToArray();
        Assert.That(errors, Is.Empty, string.Join("\n", errors));

        var def = BaseGameContent.Load().Characters["xuanyu"];
        Assert.That(def.Element, Is.EqualTo(EElement.Green));
        Assert.That(def.Role, Is.EqualTo(ERole.Support));
        Assert.That(def.Race, Is.EqualTo(ERace.Machine | ERace.Animal));
        Assert.That(def.CSkillId, Is.EqualTo("xuanyu_c_skill"));
        Assert.That(def.ActiveSkillChain.Single().Cooldown, Is.EqualTo(8));
        Assert.That(def.Cards, Has.Count.EqualTo(4));
        foreach (var id in def.Cards)
        {
            Assert.That(registry.Store.TryGetCard(id, out var card), Is.True);
            Assert.That(card!.Element, Is.EqualTo((int)EElement.Red));
            Assert.That(card.Role, Is.EqualTo(ERole.Attack));
            Assert.That(card.Rarity, Is.EqualTo(ERarity.Exclusive));
            Assert.That(card.IsExclusive, Is.True);
            Assert.That(card.Stats!.Attributes.Sum(p => p.Key == AttributeIds.MaxHealth ? p.Value : 10 * p.Value), Is.EqualTo(40));
        }
    }

    [Test]
    public void Counter_barrage_marble_milestone_and_active_salvo_work_end_to_end()
    {
        using var sim = Build(cards: ["xuanyu_feather_shed", "xuanyu_thunder_raid"]);
        foreach (var p in BaseGameContent.Load().Characters["xuanyu"].Passives)
            sim.Buffs.Apply(sim, Player(), p.BuffId);

        var xuanyu = sim.PlayerTeam.Characters[0];
        var enemy = sim.EnemyTeam.Enemies[0];

        // P1 挂载常驻乌翎武装 + P4 监听己方反击：触发一次 Counter 伤害后应追加乌翎弹幕、普攻+15%且下轮首球点数+1
        sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = "xuanyu_p1_counter" }, sim, Player(), [Enemy()]);
        var hpAfterCounter = enemy.CurrentHp;
        Assert.That(hpAfterCounter, Is.LessThan(1000));
        Assert.That(xuanyu.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.GreaterThanOrEqualTo(0.15f));
        Assert.That(sim.NextTurnFirstBallPointsBonus, Is.GreaterThanOrEqualTo(1));

        // 雷光侦袭：上回合未反击只追加 1 颗红弹珠；P2 弹珠达到 15 Count 自动触发乌翎齐射
        var tr = xuanyu.HandSlots.First(s => s.CardId == "xuanyu_thunder_raid");
        var queueBefore = sim.Marble.Queue.Count;
        Assert.That(sim.TryApply(new PlayCardCommand(0, tr.SlotIndex, [Enemy()], tr.RuntimeInstanceId)).Success, Is.True);
        Assert.That(sim.Marble.Queue.Count, Is.EqualTo(queueBefore + 1));

        sim.Marble.AddDestructionCount(15);
        Assert.That(enemy.CurrentHp, Is.LessThan(hpAfterCounter));

        // 主动技 CD 8 释放并追加 2 颗红弹珠
        xuanyu.GainSkillCounter(8);
        var queueBeforeActive = sim.Marble.Queue.Count;
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(sim.Marble.Queue.Count, Is.EqualTo(queueBeforeActive + 2));
    }

    private static CombatSimulation Build(string[]? cards = null)
    {
        var def = BaseGameContent.Load().Characters["xuanyu"];
        var chars = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? "xuanyu" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 20, [AttributeIds.MaxEnergy] = 10, [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: i == 0 ? cards?.Reverse().Select((id, idx) => new CardRuntimeEntry(id, $"c{idx}")) : null,
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? def.ActiveSkillChain : null,
            element: EElement.Red,
            race: i == 0 ? ERace.Machine | ERace.Animal : ERace.Human,
            cSkillId: i == 0 ? "xuanyu_c_skill" : null)).ToArray();

        var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 1000)]),
            new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20261012);
        chars[0].RefillAvailableEnergy();
        chars[0].DrawCards(cards?.Length ?? 0);
        return sim;
    }
}
