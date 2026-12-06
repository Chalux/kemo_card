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
public sealed class VonNeumannExclusiveCardContentTests
{
    private static CombatTargetRef Enemy(int i = 0) => new(ECombatSide.Enemy, i);

    [Test]
    public void Four_cards_have_standard_budget_lifesteal_cap_35_and_merge_charge_pegs()
    {
        var registry = BaseGameContent.BuildRegistry(out var report);
        var def = BaseGameContent.Load().Characters["von_neumann"];
        Assert.That(def.Cards, Has.Count.EqualTo(4));
        foreach (var id in def.Cards)
        {
            Assert.That(registry.Store.TryGetCard(id, out var card), Is.True);
            Assert.That(card!.Element, Is.EqualTo((int)EElement.Red));
            Assert.That(card.Role, Is.EqualTo(ERole.Support));
            Assert.That(card.IsExclusive, Is.True);
            Assert.That(card.Stats!.Attributes.Sum(p => p.Key == AttributeIds.MaxHealth ? p.Value : 10 * p.Value), Is.EqualTo(40));
        }

        var cards = def.Cards.ToArray();
        var chars = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? "von_neumann" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 20, [AttributeIds.HealPower] = 100,
                [AttributeIds.MaxEnergy] = 10, [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: i == 0 ? cards.Reverse().Select((id, idx) => new CardRuntimeEntry(id, $"c{idx}")) : null,
            element: EElement.Red,
            race: ERace.Human | ERace.Academic,
            cSkillId: i == 0 ? "von_neumann_c_skill" : null)).ToArray();

        using var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 2000)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261020);
        chars[0].RefillAvailableEnergy();
        chars[0].DrawCards(4);

        // 先扣血 200；打出 和谐的步进融合 (30 + 250%*100 = 280伤害)，吸血30%原应84但被上限35夹紧
        sim.EffectExecutor.ApplyFixedDamage(sim, Enemy(), [new(ECombatSide.Player, 0)], 200f);
        var mf = chars[0].HandSlots.First(s => s.CardId == "von_neumann_merge_fusion");
        Assert.That(sim.TryApply(new PlayCardCommand(0, mf.SlotIndex, [Enemy()], mf.RuntimeInstanceId)).Success, Is.True);
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(835), "吸血受 lifestealCap=35 上限约束");

        // 概率坍缩：转换2枚归并充能钉；直辑结命：本回合已出牌>=2张，全队+12盾
        var pc = chars[0].HandSlots.First(s => s.CardId == "von_neumann_probability_collapse");
        Assert.That(sim.TryApply(new PlayCardCommand(0, pc.SlotIndex, [], pc.RuntimeInstanceId)).Success, Is.True);
        Assert.That(sim.Marble.HasChargePeg(), Is.True);

        var dd = chars[0].HandSlots.First(s => s.CardId == "von_neumann_direct_deduction");
        Assert.That(sim.TryApply(new PlayCardCommand(0, dd.SlotIndex, [], dd.RuntimeInstanceId)).Success, Is.True);
        Assert.That(chars[1].Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(12f));
    }
}
