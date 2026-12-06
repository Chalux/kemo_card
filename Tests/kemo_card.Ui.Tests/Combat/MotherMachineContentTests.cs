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
public sealed class MotherMachineContentTests
{
    private static CombatTargetRef Player(int i = 0) => new(ECombatSide.Player, i);

    [Test]
    public void Content_and_healing_targets_validate_with_the_requested_identity_and_card_budget()
    {
        var registry = BaseGameContent.BuildRegistry(out var report);
        var errors = report.RemovedValidationErrors.Where(e => e.DefinitionId.StartsWith("mother_machine", StringComparison.Ordinal) || e.DefinitionId.StartsWith("mm_", StringComparison.Ordinal)).Select(e => $"{e.Category}/{e.DefinitionId}: {e.Message}").ToArray();
        Assert.That(errors, Is.Empty, string.Join("\n", errors));

        var def = BaseGameContent.Load().Characters["mother_machine"];
        Assert.That(def.Element, Is.EqualTo(EElement.Yellow));
        Assert.That(def.Role, Is.EqualTo(ERole.Support));
        Assert.That(def.Race, Is.EqualTo(ERace.Machine | ERace.Academic));
        Assert.That(def.CSkillId, Is.EqualTo("mother_machine_c_skill"));
        Assert.That(def.ActiveSkillChain.Single().Cooldown, Is.EqualTo(8));
        Assert.That(def.Cards, Has.Count.EqualTo(4));
        foreach (var id in def.Cards)
        {
            Assert.That(registry.Store.TryGetCard(id, out var card), Is.True);
            Assert.That(card!.Element, Is.EqualTo((int)EElement.Yellow));
            Assert.That(card.Role, Is.EqualTo(ERole.Support));
            Assert.That(card.IsExclusive, Is.True);
            Assert.That(card.Rarity, Is.EqualTo(ERarity.Exclusive));
            Assert.That(card.Stats!.Attributes.Sum(p => p.Key == AttributeIds.MaxHealth ? p.Value : 10 * p.Value), Is.EqualTo(40));
        }
    }

    [Test]
    public void Charge_pegs_shield_network_and_active_work_without_shield_loop()
    {
        var cards = BaseGameContent.Load().Characters["mother_machine"].Cards.ToArray();
        using var sim = Build(cards: cards);
        foreach (var p in BaseGameContent.Load().Characters["mother_machine"].Passives)
            sim.Buffs.Apply(sim, Player(), p.BuffId);

        var mm = sim.PlayerTeam.Characters[0];
        var ally = sim.PlayerTeam.Characters[1];
        sim.EffectExecutor.ApplyFixedDamage(sim, new CombatTargetRef(ECombatSide.Enemy, 0), [Player()], 150f);

        // P4 常驻全队基础球+1
        Assert.That(mm.Asc.GetCurrentValue(AttributeIds.TeamBaseBallsBonus), Is.EqualTo(1f));

        // 算力预载：生成充能撞钉，回复量+4，进度+2
        var cpSlot = mm.HandSlots.First(s => s.CardId == "mother_machine_compute_preload");
        Assert.That(sim.TryApply(new PlayCardCommand(0, cpSlot.SlotIndex, [], cpSlot.RuntimeInstanceId)).Success, Is.True);
        Assert.That(sim.Marble.HasChargePeg(), Is.True);
        Assert.That(mm.SkillCounter, Is.EqualTo(2));

        // 缓存修复：在场存在充能钉时全队额外+10盾，触发 P4 全队获得反击增伤+25%、防+4 且无盾循环
        var crSlot = mm.HandSlots.First(s => s.CardId == "mother_machine_cache_repair");
        Assert.That(sim.TryApply(new PlayCardCommand(0, crSlot.SlotIndex, [], crSlot.RuntimeInstanceId)).Success, Is.True);
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(10f));
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(4f));
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.CounterDamageDealtScale), Is.EqualTo(0.25f).Within(0.001f));

        // 主动技 CD 8 释放：回血、+20全队盾、3算子充能钉、追加2黄球
        mm.GainSkillCounter(6);
        var queueBefore = sim.Marble.Queue.Count;
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(30f));
        Assert.That(sim.Marble.Queue.Count, Is.EqualTo(queueBefore + 2));
    }

    private static CombatSimulation Build(string[]? cards = null)
    {
        var def = BaseGameContent.Load().Characters["mother_machine"];
        var chars = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? "mother_machine" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.MaxEnergy] = 10, [AttributeIds.InitialEnergy] = 10,
                [AttributeIds.HealPower] = 6, [AttributeIds.Attack] = 20,
            },
            drawPile: i == 0 ? cards?.Reverse().Select((id, idx) => new CardRuntimeEntry(id, $"c{idx}")) : null,
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? def.ActiveSkillChain : null,
            element: EElement.Yellow,
            race: i == 0 ? ERace.Machine | ERace.Academic : ERace.Human,
            cSkillId: i == 0 ? "mother_machine_c_skill" : null)).ToArray();

        var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 1000)]),
            new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20261014);
        chars[0].RefillAvailableEnergy();
        chars[0].DrawCards(cards?.Length ?? 0);
        return sim;
    }
}
