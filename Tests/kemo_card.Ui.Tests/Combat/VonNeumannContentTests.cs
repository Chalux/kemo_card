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
public sealed class VonNeumannContentTests
{
    private static CombatTargetRef Player(int i = 0) => new(ECombatSide.Player, i);
    private static CombatTargetRef Enemy(int i = 0) => new(ECombatSide.Enemy, i);

    [Test]
    public void Content_validates_red_support_human_academic_and_p4_machine_double_bonus()
    {
        var registry = BaseGameContent.BuildRegistry(out var report);
        var errors = report.RemovedValidationErrors.Where(e => e.DefinitionId.StartsWith("von_neumann", StringComparison.Ordinal) || e.DefinitionId.StartsWith("vn_", StringComparison.Ordinal)).Select(e => e.ToString()).ToArray();
        Assert.That(errors, Is.Empty, string.Join("\n", errors));

        var def = BaseGameContent.Load().Characters["von_neumann"];
        Assert.That(def.Element, Is.EqualTo(EElement.Red));
        Assert.That(def.Role, Is.EqualTo(ERole.Support));
        Assert.That(def.Race, Is.EqualTo(ERace.Human | ERace.Academic));
        Assert.That(def.CSkillId, Is.EqualTo("von_neumann_c_skill"));
        Assert.That(def.ActiveSkillChain.Single().Cooldown, Is.EqualTo(8));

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

        return new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 2000)]),
            new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20261019);
    }
}
