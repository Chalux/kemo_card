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
public sealed class CarterContentTests
{
    private const string CharacterId = "carter";

    [TestCase("carter_heaven_gate_knock", 1, 40, "", 0)]
    [TestCase("carter_blood_ladder", 2, 20, "Defense", 2)]
    [TestCase("carter_radio_crackle", 3, 20, "Defense", 2)]
    [TestCase("carter_aishi_rescue", 4, 20, "Defense", 2)]
    public void Exclusive_cards_match_the_design(string cardId, int cost, int maxHealth, string extraAttr, int extraVal)
    {
        var definitions = BaseGameContent.Load();
        Assert.That(definitions.Cards.TryGetValue(cardId, out var card), Is.True);
        Assert.That(card!.Element, Is.EqualTo((int)EElement.Red));
        Assert.That(card.CostType, Is.EqualTo(ECostType.Energy));
        Assert.That(card.Cost, Is.EqualTo(cost));
        Assert.That(card.Role, Is.EqualTo(ERole.Defense));
        Assert.That(card.CardType, Is.EqualTo(ECardType.Guard));
        Assert.That(card.Rarity, Is.EqualTo(ERarity.Exclusive));
        Assert.That(card.IsExclusive, Is.True);
        Assert.That(card.Stats?.Attributes.GetValueOrDefault("MaxHealth"), Is.EqualTo(maxHealth));
        if (extraAttr.Length > 0)
            Assert.That(card.Stats?.Attributes.GetValueOrDefault(extraAttr), Is.EqualTo(extraVal));
    }

    [Test]
    public void Character_metadata_matches_the_design()
    {
        var definitions = BaseGameContent.Load();
        var carter = definitions.Characters[CharacterId];
        Assert.That(carter.Element, Is.EqualTo(EElement.Red));
        Assert.That(carter.Role, Is.EqualTo(ERole.Defense));
        Assert.That(carter.Race, Is.EqualTo(ERace.Animal | ERace.Melody));
        Assert.That(carter.CSkillId, Is.EqualTo("carter_c_skill"));
        Assert.That(carter.ActiveSkillChain.Single().Cooldown, Is.EqualTo(6));
        Assert.That(carter.Cards, Has.Count.EqualTo(4));
        Assert.That(carter.Passives, Has.Count.EqualTo(4));
        Assert.That(definitions.Skills.ContainsKey("carter_c_skill"), Is.True);
    }

    [Test]
    public void Crescendo_cards_and_passives_and_c_skill_work_end_to_end()
    {
        using var sim = Build(cards: ["carter_heaven_gate_knock", "carter_blood_ladder", "carter_radio_crackle", "carter_aishi_rescue"]);
        foreach (var p in BaseGameContent.Load().Characters[CharacterId].Passives)
            sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), p.BuffId);

        var carter = sim.PlayerTeam.Characters[0];
        var enemy = sim.EnemyTeam.Enemies[0];

        // 打出 1费 -> 2费：渐强达到 2 触发 P1(1★) 给15护盾+破坏6
        var s1 = carter.HandSlots.First(s => s.CardId == "carter_heaven_gate_knock");
        Assert.That(sim.TryApply(new PlayCardCommand(0, s1.SlotIndex, [], s1.RuntimeInstanceId)).Success, Is.True);
        var s2 = carter.HandSlots.First(s => s.CardId == "carter_blood_ladder");
        Assert.That(sim.TryApply(new PlayCardCommand(0, s2.SlotIndex, [new CombatTargetRef(ECombatSide.Player, 1)], s2.RuntimeInstanceId)).Success, Is.True);
        Assert.That(sim.CrescendoLevel, Is.EqualTo(2));
        Assert.That(sim.Marble.Count, Is.EqualTo(6));
        Assert.That(carter.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(35f)); // 20 + 15

        // C技结算：C-Count = 10 -> 100% 攻击红C伤(20) + 全队10护盾 + Melody/Animal防御+5
        sim.BeginMarblePhase();
        sim.Marble.AddCCount(10);
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        sim.AdvancePhase();

        Assert.That(enemy.CurrentHp, Is.LessThan(1000));
        Assert.That(sim.PlayerTeam.Characters[1].Asc.GetCurrentValue(AttributeIds.Shield), Is.GreaterThanOrEqualTo(35f)); // 25 + 10
        Assert.That(carter.Asc.GetCurrentValue(AttributeIds.Defense), Is.GreaterThanOrEqualTo(5f));
    }

    private static CombatSimulation Build(string[]? cards = null)
    {
        var chars = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? CharacterId : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 20, [AttributeIds.MaxEnergy] = 10, [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: i == 0 ? cards?.Reverse().Select((id, idx) => new CardRuntimeEntry(id, $"c{idx}")) : null,
            activeSkillChain: i == 0 ? BaseGameContent.Load().Characters[CharacterId].ActiveSkillChain : null,
            element: EElement.Red,
            race: i == 0 ? ERace.Animal | ERace.Melody : ERace.Human,
            cSkillId: i == 0 ? "carter_c_skill" : null)).ToArray();
        var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 1000)]),
            new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20261001);
        chars[0].RefillAvailableEnergy();
        chars[0].DrawCards(cards?.Length ?? 0);
        return sim;
    }
}
