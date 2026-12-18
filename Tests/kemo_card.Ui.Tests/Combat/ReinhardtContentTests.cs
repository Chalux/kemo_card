using KemoCard.Frame.Content;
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
public sealed class ReinhardtContentTests
{
    [TestCase("reinhardt_radiant_blade", 1, "Physics", 30, 1)]
    [TestCase("reinhardt_black_ship_treasure", 2, "Support", 20, 2)]
    [TestCase("reinhardt_howling_onslaught", 2, "Weak", 30, 1)]
    [TestCase("reinhardt_azure_voyage", 3, "Support", 40, 0)]
    public void Exclusive_cards_match_the_design(string cardId, int cost, string cardType, int maxHealth, int attack)
    {
        var definitions = BaseGameContent.Load();
        var card = definitions.Cards[cardId];
        Assert.That(card.Element, Is.EqualTo((int)EElement.Yellow));
        Assert.That(card.CostType, Is.EqualTo(ECostType.Energy));
        Assert.That(card.Cost, Is.EqualTo(cost));
        Assert.That(card.CardType.ToString(), Is.EqualTo(cardType));
        Assert.That(card.Role, Is.EqualTo(ERole.Attack));
        Assert.That(card.IsExclusive, Is.True);
        Assert.That(card.Stats?.Attributes.GetValueOrDefault("MaxHealth"), Is.EqualTo(maxHealth));
        Assert.That(card.Stats?.Attributes.GetValueOrDefault("Attack"), Is.EqualTo(attack));
    }

    [Test]
    public void Character_and_cards_work_end_to_end()
    {
        var defs = BaseGameContent.Load();
        var reinhardt = defs.Characters["reinhardt"];
        Assert.That(reinhardt.Element, Is.EqualTo(EElement.Yellow));
        Assert.That(reinhardt.Role, Is.EqualTo(ERole.Defense));
        Assert.That(reinhardt.Race, Is.EqualTo(ERace.Animal | ERace.Hero));
        Assert.That(reinhardt.CSkillId, Is.EqualTo("reinhardt_c_skill"));
        Assert.That(reinhardt.ActiveSkillChain.Single().Cooldown, Is.EqualTo(8));
        Assert.That(reinhardt.Passives, Has.Count.EqualTo(4));

        using var sim = Build(["reinhardt_radiant_blade", "reinhardt_black_ship_treasure"]);
        foreach (var p in reinhardt.Passives)
            sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), p.BuffId);

        // P4：队伍1名黄/动物（自身） -> 生命+30 攻+3；P1 免疫封印
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.HasTag(BuiltinBuffTags.TraitImmuneSeal), Is.True);
        var baseBalls = sim.Marble.Queue.Count;

        // 打出两张黄/动物牌触发 P2 攻击+10 & +1黄球，且 Radiant Blade 给 1 回合追打 & +1黄球
        var c0 = sim.PlayerTeam.Characters[0];
        var s0 = c0.HandSlots.First(s => s.CardId == "reinhardt_radiant_blade");
        Assert.That(sim.TryApply(new PlayCardCommand(0, s0.SlotIndex, [new CombatTargetRef(ECombatSide.Enemy, 0)], s0.RuntimeInstanceId)).Success, Is.True);
        var s1 = c0.HandSlots.First(s => s.CardId == "reinhardt_black_ship_treasure");
        Assert.That(sim.TryApply(new PlayCardCommand(0, s1.SlotIndex, [], s1.RuntimeInstanceId)).Success, Is.True);

        Assert.That(c0.Buffs.HasTag(BuiltinBuffTags.TraitFollowUp), Is.True);
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(33f)); // 20 + 3(P4) + 10(P2)
        Assert.That(sim.Marble.Queue.Count, Is.EqualTo(baseBalls + 2)); // +1 blade +1 P2
    }

    private static CombatSimulation Build(string[] cards)
    {
        var chars = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? "reinhardt" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 20, [AttributeIds.MaxEnergy] = 10, [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: i == 0 ? cards.Reverse().Select((id, idx) => new CardRuntimeEntry(id, $"c{idx}")) : null,
            element: i == 0 ? EElement.Yellow : EElement.Red,
            race: i == 0 ? ERace.Animal : ERace.Human,
            cSkillId: i == 0 ? "reinhardt_c_skill" : null)).ToArray();
        var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 1000)]),
            new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20260921);
        sim.BeginNextTurn(incrementTurnsIntoWave: true);
        chars[0].DrawCards(cards.Length);
        return sim;
    }
}
