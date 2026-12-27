using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class VonNeumannContentTests
{
    private static CombatTargetRef Player(int i = 0) => CombatTestHelper.Player(i);
    private static CombatTargetRef Enemy(int i = 0) => CombatTestHelper.Enemy(i);

    [Test]
    public void P4_machine_double_bonus_and_active_domain_work()
    {
        var def = BaseGameContent.Load().Characters["von_neumann"];

        using var simWithMachine = Build(hasMachineAlly: true);
        foreach (var p in def.Passives)
            simWithMachine.Buffs.Apply(simWithMachine, Player(), p.BuffId);
        // 含机械族队友：红/人/学术友方 攻+6, 回复+6, MaxHealth+40
        var vn = simWithMachine.PlayerTeam.Characters[0];
        Assert.That(vn.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(26f));
        Assert.That(vn.Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(16f));

        // 释放主动技 (CD 8) 展开 命结推算 领域：红/人/学术受伤-20%，卡牌伤+30%
        vn.GainSkillCounter(8);
        Assert.That(simWithMachine.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(vn.Asc.GetCurrentValue(AttributeIds.DamageTakenScale), Is.EqualTo(-0.2f).Within(0.001f));
        Assert.That(vn.Asc.GetCurrentValue(AttributeIds.CardDamageDealtScale), Is.EqualTo(0.3f).Within(0.001f));
    }

    [Test]
    public void Exclusive_cards_enforce_lifesteal_cap_35_and_merge_charge_pegs()
    {
        var registry = BaseGameContent.ReadOnlyRegistry;
        var def = BaseGameContent.Load().Characters["von_neumann"];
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
        sim.EffectExecutor.ApplyFixedDamage(sim, Enemy(), [Player(0)], 200f);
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

    private static CombatSimulation Build(bool hasMachineAlly)
    {
        var def = BaseGameContent.Load().Characters["von_neumann"];
        var chars = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? "von_neumann" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 20, [AttributeIds.HealPower] = 10,
                [AttributeIds.MaxEnergy] = 10, [AttributeIds.InitialEnergy] = 10,
            },
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? def.ActiveSkillChain : null,
            element: i == 0 ? EElement.Red : EElement.Blue,
            race: i == 0 ? ERace.Human | ERace.Academic : (i == 1 && hasMachineAlly ? ERace.Machine : ERace.Human),
            cSkillId: i == 0 ? "von_neumann_c_skill" : null)).ToArray();

        return CombatSimulationTestBuilder.Create()
            .WithBaseGameContent()
            .WithCharacters(chars)
            .WithSharedMaxHp(1000)
            .WithEnemies(1, maxHp: 2000)
            .WithInitialPhase(ECombatPhase.Player)
            .WithSeed(20261019)
            .Build();
    }
}
