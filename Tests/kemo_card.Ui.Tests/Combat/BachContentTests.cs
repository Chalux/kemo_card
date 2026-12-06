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
public sealed class BachContentTests
{
    private static CombatTargetRef Player(int i = 0) => new(ECombatSide.Player, i);
    private static CombatTargetRef Enemy(int i = 0) => new(ECombatSide.Enemy, i);

    [Test]
    public void Content_validates_green_attack_human_god_and_four_budget_cards()
    {
        var registry = BaseGameContent.BuildRegistry(out var report);
        var errors = report.RemovedValidationErrors.Where(e => e.DefinitionId.StartsWith("bach", StringComparison.Ordinal)).Select(e => e.ToString()).ToArray();
        Assert.That(errors, Is.Empty, string.Join("\n", errors));

        var def = BaseGameContent.Load().Characters["bach"];
        Assert.That(def.Element, Is.EqualTo(EElement.Green));
        Assert.That(def.Role, Is.EqualTo(ERole.Attack));
        Assert.That(def.Race, Is.EqualTo(ERace.Human | ERace.God));
        Assert.That(def.CSkillId, Is.EqualTo("bach_c_skill"));
        Assert.That(def.ActiveSkillChain.Select(t => t.Cooldown), Is.EqualTo(new[] { 6, 4 }));
        Assert.That(def.Cards, Has.Count.EqualTo(4));
        foreach (var id in def.Cards)
        {
            Assert.That(registry.Store.TryGetCard(id, out var card), Is.True);
            Assert.That(card!.Element, Is.EqualTo((int)EElement.Green));
            Assert.That(card.Role, Is.EqualTo(ERole.Attack));
            Assert.That(card.Rarity, Is.EqualTo(ERarity.Exclusive));
            Assert.That(card.IsExclusive, Is.True);
            Assert.That(card.Stats!.Attributes.Sum(p => p.Key == AttributeIds.MaxHealth ? p.Value : 10 * p.Value), Is.EqualTo(40));
        }
    }

    [Test]
    public void Settled_card_p1_shared_limit_p2_party_p4_and_tier2_work_end_to_end()
    {
        var cards = BaseGameContent.Load().Characters["bach"].Cards.ToArray();
        using var sim = Build(cards: cards);
        foreach (var p in BaseGameContent.Load().Characters["bach"].Passives)
            sim.Buffs.Apply(sim, Player(), p.BuffId);

        var bach = sim.PlayerTeam.Characters[0];
        var enemy = sim.EnemyTeam.Enemies[0];

        // P4: 队内有>=2名绿或人类角色（bach + ally1），全队卡伤+20%、技伤+20%
        Assert.That(bach.Asc.GetCurrentValue(AttributeIds.CardDamageDealtScale), Is.EqualTo(0.2f).Within(0.001f));
        Assert.That(bach.Asc.GetCurrentValue(AttributeIds.SkillDamageDealtScale), Is.EqualTo(0.2f).Within(0.001f));

        // 打出 赞歌 (1费): atk+8, skillDmg+25%, progress+1, P1(绿/人卡) +10%卡伤
        var hymn = bach.HandSlots.First(s => s.CardId == "bach_hymn");
        Assert.That(sim.TryApply(new PlayCardCommand(0, hymn.SlotIndex, [Player()], hymn.RuntimeInstanceId)).Success, Is.True);
        Assert.That(bach.SkillCounter, Is.EqualTo(1));
        Assert.That(bach.Asc.GetCurrentValue(AttributeIds.CardDamageDealtScale), Is.EqualTo(0.3f).Within(0.001f));

        // 打出 康塔塔 (2费): 本回合已打2张 -> 进度再+2 -> 总3
        var cantata = bach.HandSlots.First(s => s.CardId == "bach_cantata");
        Assert.That(sim.TryApply(new PlayCardCommand(0, cantata.SlotIndex, [Enemy()], cantata.RuntimeInstanceId)).Success, Is.True);
        Assert.That(bach.SkillCounter, Is.EqualTo(3));

        // 充能至10并释放 T2 主动技：P2 共享限1次炮触发一次；下2张牌减费1，且 三重奏 吃主动技变成4段
        bach.GainSkillCounter(7);
        var hpBeforeActive = enemy.CurrentHp;
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        var hpAfterActive = enemy.CurrentHp;
        Assert.That(hpAfterActive, Is.LessThan(hpBeforeActive));

        // 再打出第3张牌 三重奏 (原2费->1费): 由于 limitKey 与主动技共享每回合限1次，P2炮不会再额外开炮
        var trio = bach.HandSlots.First(s => s.CardId == "bach_trio");
        var energyBeforeTrio = bach.AvailableEnergy;
        Assert.That(sim.TryApply(new PlayCardCommand(0, trio.SlotIndex, [Enemy()], trio.RuntimeInstanceId)).Success, Is.True);
        Assert.That(bach.AvailableEnergy, Is.EqualTo(energyBeforeTrio - 1));
    }

    private static CombatSimulation Build(string[]? cards = null)
    {
        var def = BaseGameContent.Load().Characters["bach"];
        var chars = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? "bach" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 20, [AttributeIds.MaxEnergy] = 10, [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: i == 0 ? cards?.Reverse().Select((id, idx) => new CardRuntimeEntry(id, $"c{idx}")) : null,
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? def.ActiveSkillChain : null,
            element: i == 0 ? EElement.Green : EElement.Red,
            race: i <= 1 ? (i == 0 ? ERace.Human | ERace.God : ERace.Human) : ERace.Machine,
            cSkillId: i == 0 ? "bach_c_skill" : null)).ToArray();

        var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 2000)]),
            new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20261015);
        chars[0].RefillAvailableEnergy();
        chars[0].DrawCards(cards?.Length ?? 0);
        return sim;
    }
}
