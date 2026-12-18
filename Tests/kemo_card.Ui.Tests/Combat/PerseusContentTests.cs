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
public sealed class PerseusContentTests
{
    private static CombatTargetRef Player(int i = 0) => new(ECombatSide.Player, i);
    private static CombatTargetRef Enemy(int i = 0) => new(ECombatSide.Enemy, i);

    [Test]
    public void Content_validates_green_support_human_god_and_four_budget_cards()
    {
        var registry = BaseGameContent.BuildRegistry(out var report);
        var errors = report.RemovedValidationErrors.Where(e => e.DefinitionId.StartsWith("perseus", StringComparison.Ordinal)).Select(e => e.ToString()).ToArray();
        Assert.That(errors, Is.Empty, string.Join("\n", errors));

        var def = BaseGameContent.Load().Characters["perseus"];
        Assert.That(def.Element, Is.EqualTo(EElement.Green));
        Assert.That(def.Role, Is.EqualTo(ERole.Support));
        Assert.That(def.Race, Is.EqualTo(ERace.Human | ERace.God));
        Assert.That(def.CSkillId, Is.EqualTo("perseus_c_skill"));
        Assert.That(def.ActiveSkillChain.Single().Cooldown, Is.EqualTo(8));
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
    public void Highest_hp_wave_cannon_delay_debuff_scaling_and_energy_refund_work()
    {
        var cards = BaseGameContent.Load().Characters["perseus"].Cards.ToArray();
        using var sim = Build(cards: cards);
        foreach (var p in BaseGameContent.Load().Characters["perseus"].Passives)
            sim.Buffs.Apply(sim, Player(), p.BuffId);

        // P2 阶层炮应只打中血量最高的 e1 (2000 HP)，不打 e0 (1000 HP)
        sim.Buffs.FireWaveStart(sim);
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHp, Is.EqualTo(1000));
        Assert.That(sim.EnemyTeam.Enemies[1].CurrentHp, Is.LessThan(2000));
        Assert.That(sim.EnemyTeam.Enemies[1].Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(-8f));

        // 镜盾凝视：对 e1 推迟行动 +1 且防-10、受卡伤+25%
        var perseus = sim.PlayerTeam.Characters[0];
        var mg = perseus.HandSlots.First(s => s.CardId == "perseus_mirror_gaze");
        Assert.That(sim.TryApply(new PlayCardCommand(0, mg.SlotIndex, [Enemy(1)], mg.RuntimeInstanceId)).Success, Is.True);
        Assert.That(sim.EnemyTeam.Enemies[1].ActionCount, Is.EqualTo(2));

        // 英雄之刃 (1费)：命中带负面目标返还 1 点能量（净消耗0）
        var eBefore = perseus.AvailableEnergy;
        var hb = perseus.HandSlots.First(s => s.CardId == "perseus_hero_blade");
        Assert.That(sim.TryApply(new PlayCardCommand(0, hb.SlotIndex, [Enemy(1)], hb.RuntimeInstanceId)).Success, Is.True);
        Assert.That(perseus.AvailableEnergy, Is.EqualTo(eBefore));

        // 斩蛇之锋：2段重伤 + 负面加成；主动技释放后 P4 抽牌+2
        perseus.GainSkillCounter(8);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [Enemy(1)])).Success, Is.True);
        Assert.That(perseus.ComputeDrawCount(), Is.EqualTo(3));
    }

    private static CombatSimulation Build(string[]? cards = null)
    {
        var def = BaseGameContent.Load().Characters["perseus"];
        var chars = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? "perseus" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 20, [AttributeIds.MaxEnergy] = 10, [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: i == 0 ? cards?.Reverse().Select((id, idx) => new CardRuntimeEntry(id, $"c{idx}")) : null,
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? def.ActiveSkillChain : null,
            element: EElement.Green,
            race: ERace.Human | ERace.God,
            cSkillId: i == 0 ? "perseus_c_skill" : null)).ToArray();

        var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 1000), new EnemyUnit("e1", "slime", 2000)]),
            new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20261016);
        chars[0].RefillAvailableEnergy();
        chars[0].DrawCards(cards?.Length ?? 0);
        return sim;
    }
}
