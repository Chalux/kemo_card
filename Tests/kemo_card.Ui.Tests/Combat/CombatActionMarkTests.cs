using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Run.Ui.CombatUi;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// 本回合追打参与标识：当回合普攻轮值改由战场最前方站位体现，不再显示「普攻」文字标记；
/// 非归属者的追打持有者显示「追打」，其余 None；归属者自己持有追打时不重复出手，同样显示 None。
/// </summary>
[TestFixture]
public sealed class CombatActionMarkTests
{
    private const string FollowUpBuffId = "test.follow_up";

    [Test]
    public void Owner_slot_does_not_show_normal_attack_mark()
    {
        using var sim = BuildPlayerPhase();

        Assert.That(sim.NormalAttacks.ResolveSlotIndex(sim), Is.EqualTo(0), "第 1 回合归属槽位 = 0");
        Assert.That(CombatActionMarks.Resolve(sim, 0), Is.EqualTo(ECombatActionMark.None));
        Assert.That(CombatActionMarks.Resolve(sim, 1), Is.EqualTo(ECombatActionMark.None));
    }

    [Test]
    public void Follow_up_holder_shows_follow_up_mark()
    {
        using var sim = BuildPlayerPhase();
        ApplyFollowUp(sim, 2);

        Assert.That(CombatActionMarks.Resolve(sim, 2), Is.EqualTo(ECombatActionMark.FollowUp));
    }

    [Test]
    public void Owner_holding_follow_up_keeps_no_mark()
    {
        using var sim = BuildPlayerPhase();
        ApplyFollowUp(sim, 0);

        Assert.That(
            CombatActionMarks.Resolve(sim, 0),
            Is.EqualTo(ECombatActionMark.None),
            "归属者持有追打也不会补打，不显示追打或普攻标记");
    }

    [Test]
    public void Turn_number_rotates_the_owner()
    {
        using var sim = BuildPlayerPhase();
        ApplyFollowUp(sim, 0);
        ApplyFollowUp(sim, 1);
        sim.IncrementTurnNumber();

        Assert.That(sim.NormalAttacks.ResolveSlotIndex(sim), Is.EqualTo(1));
        Assert.That(CombatActionMarks.Resolve(sim, 1), Is.EqualTo(ECombatActionMark.None));
        Assert.That(CombatActionMarks.Resolve(sim, 0), Is.EqualTo(ECombatActionMark.FollowUp));
    }

    [TestCase(-1)]
    [TestCase(4)]
    public void Out_of_range_slot_is_none(int slotIndex)
    {
        using var sim = BuildPlayerPhase();

        Assert.That(CombatActionMarks.Resolve(sim, slotIndex), Is.EqualTo(ECombatActionMark.None));
    }

    private static void ApplyFollowUp(CombatSimulation simulation, int index) =>
        simulation.Buffs.Apply(
            simulation,
            new CombatTargetRef(ECombatSide.Player, index),
            FollowUpBuffId,
            parameters: null);

    private static CombatSimulation BuildPlayerPhase()
    {
        var attributes = new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = 100f,
        };
        var registry = CombatTestHelper.CreateFullRegistry(buffs: new Dictionary<string, BuffDto>
        {
            [FollowUpBuffId] = new()
            {
                Id = FollowUpBuffId,
                DurationType = EBuffDurationType.Permanent,
                Tags = [BuiltinBuffTags.TraitFollowUp],
            },
        });
        var characters = Enumerable.Range(0, 4)
            .Select(index => CharacterBattleInstance.CreateForTests($"c{index}", attributes))
            .ToArray();
        return new CombatSimulation(
            new PlayerTeamState(characters, sharedMaxHp: 400),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: 100)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20260925);
    }
}
