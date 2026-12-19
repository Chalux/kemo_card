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
            BaseGameContent.ReadOnlyRegistry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261001);
        chars[0].RefillAvailableEnergy();
        chars[0].DrawCards(cards?.Length ?? 0);
        return sim;
    }
}
