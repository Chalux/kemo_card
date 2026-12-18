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
public sealed class TuringExclusiveCardContentTests
{
    private static CombatTargetRef Player(int i = 0) => new(ECombatSide.Player, i);
    private static CombatTargetRef Enemy(int i = 0) => new(ECombatSide.Enemy, i);

    [Test]
    public void Content_validates_blue_defense_human_academic_and_four_budget_cards()
    {
        var registry = BaseGameContent.BuildRegistry(out var report);
        var errors = report.RemovedValidationErrors.Where(e => e.DefinitionId.StartsWith("turing", StringComparison.Ordinal)).Select(e => e.ToString()).ToArray();
        Assert.That(errors, Is.Empty, string.Join("\n", errors));

        var def = BaseGameContent.Load().Characters["turing"];
        Assert.That(def.Element, Is.EqualTo(EElement.Blue));
        Assert.That(def.Role, Is.EqualTo(ERole.Defense));
        Assert.That(def.Race, Is.EqualTo(ERace.Human | ERace.Academic));
        Assert.That(def.CSkillId, Is.EqualTo("turing_c_skill"));
        Assert.That(def.ActiveSkillChain.Single().Cooldown, Is.EqualTo(7));
        Assert.That(def.Cards, Has.Count.EqualTo(4));
        foreach (var id in def.Cards)
        {
            Assert.That(registry.Store.TryGetCard(id, out var card), Is.True);
            Assert.That(card!.Element, Is.EqualTo((int)EElement.Blue));
            Assert.That(card.Role, Is.EqualTo(ERole.Attack));
            Assert.That(card.Rarity, Is.EqualTo(ERarity.Exclusive));
            Assert.That(card.IsExclusive, Is.True);
            Assert.That(card.Stats!.Attributes.Sum(p => p.Key == AttributeIds.MaxHealth ? p.Value : 10 * p.Value), Is.EqualTo(40));
        }
    }

    [Test]
    public void Debuff_scaling_time_stop_charge_pegs_and_c_skill_work()
    {
        var cards = BaseGameContent.Load().Characters["turing"].Cards.ToArray();
        using var sim = Build(cards: cards);
        foreach (var p in BaseGameContent.Load().Characters["turing"].Passives)
            sim.Buffs.Apply(sim, Player(), p.BuffId);

        var turing = sim.PlayerTeam.Characters[0];
        var enemy = sim.EnemyTeam.Enemies[0];

        // P4 常驻基础弹珠+1
        Assert.That(turing.Asc.GetCurrentValue(AttributeIds.TeamBaseBallsBonus), Is.EqualTo(1f));

        // 释放主动技 (CD 7): 敌全伤+25% + P2全屏时停 +1(ActionCount=2) + P4挂负面叠卡伤 + 算解充能钉
        turing.GainSkillCounter(7);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(enemy.ActionCount, Is.EqualTo(2));
        Assert.That(sim.Marble.HasChargePeg(), Is.True);
        Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.DamageTakenScale), Is.EqualTo(0.25f).Within(0.001f));

        // 械想的起始 + 限能算解 + 新机换转 (吃负面增伤)
        var ms = turing.HandSlots.First(s => s.CardId == "turing_machine_shift");
        var hpBefore = enemy.CurrentHp;
        Assert.That(sim.TryApply(new PlayCardCommand(0, ms.SlotIndex, [Enemy()], ms.RuntimeInstanceId)).Success, Is.True);
        Assert.That(enemy.CurrentHp, Is.LessThan(hpBefore));

        // C 技：10 C-Count -> C伤 + 1t +10% DamageTakenScale
        sim.BeginMarblePhase();
        sim.Marble.AddCCount(10);
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        sim.AdvancePhase();
        Assert.That(enemy.Buffs.Find("turing_c_vuln")?.Stacks, Is.EqualTo(10));
    }

    private static CombatSimulation Build(string[]? cards = null)
    {
        var def = BaseGameContent.Load().Characters["turing"];
        var chars = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? "turing" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 20, [AttributeIds.MaxEnergy] = 10, [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: i == 0 ? cards?.Reverse().Select((id, idx) => new CardRuntimeEntry(id, $"c{idx}")) : null,
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? def.ActiveSkillChain : null,
            element: EElement.Blue,
            race: ERace.Human | ERace.Academic,
            cSkillId: i == 0 ? "turing_c_skill" : null)).ToArray();

        var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 2000)]),
            new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20261018);
        chars[0].RefillAvailableEnergy();
        chars[0].DrawCards(cards?.Length ?? 0);
        return sim;
    }
}
