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
public sealed class EinsteinContentTests
{
    private static CombatTargetRef Player(int i = 0) => new(ECombatSide.Player, i);
    private static CombatTargetRef Enemy(int i = 0) => new(ECombatSide.Enemy, i);

    [Test]
    public void Content_validates_yellow_attack_human_academic_and_four_budget_cards()
    {
        var registry = BaseGameContent.BuildRegistry(out var report);
        var errors = report.RemovedValidationErrors.Where(e => e.DefinitionId.StartsWith("einstein", StringComparison.Ordinal)).Select(e => e.ToString()).ToArray();
        Assert.That(errors, Is.Empty, string.Join("\n", errors));

        var def = BaseGameContent.Load().Characters["einstein"];
        Assert.That(def.Element, Is.EqualTo(EElement.Yellow));
        Assert.That(def.Role, Is.EqualTo(ERole.Attack));
        Assert.That(def.Race, Is.EqualTo(ERace.Human | ERace.Academic));
        Assert.That(def.CSkillId, Is.EqualTo("einstein_c_skill"));
        Assert.That(def.ActiveSkillChain.Select(t => t.Cooldown), Is.EqualTo(new[] { 6, 4 }));
        Assert.That(def.Cards, Has.Count.EqualTo(4));
        foreach (var id in def.Cards)
        {
            Assert.That(registry.Store.TryGetCard(id, out var card), Is.True);
            Assert.That(card!.Element, Is.EqualTo((int)EElement.Yellow));
            Assert.That(card.Role, Is.EqualTo(ERole.Attack));
            Assert.That(card.Rarity, Is.EqualTo(ERarity.Exclusive));
            Assert.That(card.IsExclusive, Is.True);
            Assert.That(card.Stats!.Attributes.Sum(p => p.Key == AttributeIds.MaxHealth ? p.Value : 10 * p.Value), Is.EqualTo(40));
        }
    }

    [Test]
    public void Active_t2_discard_draw_min2_hits_photoelectric_pegs_and_p4_stack_work()
    {
        var cards = BaseGameContent.Load().Characters["einstein"].Cards.ToArray();
        using var sim = Build(cards: cards);
        foreach (var p in BaseGameContent.Load().Characters["einstein"].Passives)
            sim.Buffs.Apply(sim, Player(), p.BuffId);

        var einstein = sim.PlayerTeam.Characters[0];
        var enemy = sim.EnemyTeam.Enemies[0];

        // 释放 10 进度 T2 主动技：弃3张(4-3=1 -> 按AttackCountMin:2 打出2段!) + 2光电充能钉 + P4 弃牌叠3层Atk+9
        einstein.GainSkillCounter(10);
        var discardChoices = einstein.HandSlots.Where(s => !s.IsEmpty).Take(3)
            .Select(s => new HandCardChoice(0, s.RuntimeInstanceId!)).ToArray();
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [], DiscardCards: discardChoices)).Success, Is.True);
        Assert.That(enemy.CurrentHp, Is.LessThan(2000));
        Assert.That(sim.Marble.HasChargePeg(), Is.True);
        Assert.That(einstein.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f + 4f + 9f)); // base 20 + P4 aura 4 + 3*3 discard

        // 玻色-爱因斯坦凝聚 (1费): 再转换2枚光电充能钉
        var cond = einstein.HandSlots.First(s => s.CardId == "einstein_condensate");
        Assert.That(sim.TryApply(new PlayCardCommand(0, cond.SlotIndex, [], cond.RuntimeInstanceId)).Success, Is.True);
        Assert.That(sim.Marble.HasChargePeg(), Is.True);
    }

    private static CombatSimulation Build(string[]? cards = null)
    {
        var def = BaseGameContent.Load().Characters["einstein"];
        var fullDeck = (cards ?? []).Concat(cards ?? []).ToArray();
        var chars = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? "einstein" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 20, [AttributeIds.MaxEnergy] = 10, [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: i == 0 ? fullDeck.Reverse().Select((id, idx) => new CardRuntimeEntry(id, $"c{idx}")) : null,
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? def.ActiveSkillChain : null,
            element: EElement.Yellow,
            race: ERace.Human | ERace.Academic,
            cSkillId: i == 0 ? "einstein_c_skill" : null)).ToArray();

        var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 2000)]),
            new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20261017);
        chars[0].RefillAvailableEnergy();
        chars[0].DrawCards(cards?.Length ?? 0);
        return sim;
    }
}
