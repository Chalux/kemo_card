using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Run.Ui.CombatUi;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// 嘲讽 Crosshair 的判定：全 0 不标；否则标出所有等于最大嘲讽值的槽位
/// （并列最高全部显示；最高为 0 而有人为负时标 0 的那些）。
/// </summary>
[TestFixture]
public sealed class CombatTauntMarkTests
{
    [Test]
    public void Resolve_marks_every_slot_at_the_highest_value()
    {
        Assert.That(CombatTauntMarks.Resolve([0f, 0f, 0f, 0f]),
            Is.EqualTo(new[] { false, false, false, false }), "全 0 不标");
        // 最高为 0 而有人为负时，标 0 的那些。
        Assert.That(CombatTauntMarks.Resolve([0f, -2f, 0f, 0f]),
            Is.EqualTo(new[] { true, false, true, true }));
        // 并列最高全部标出。
        Assert.That(CombatTauntMarks.Resolve([0f, 2f, 0f, 2f]),
            Is.EqualTo(new[] { false, true, false, true }));
        Assert.That(CombatTauntMarks.Resolve([5f, 5f, 0f, 5f]),
            Is.EqualTo(new[] { true, true, false, true }));
        // 唯一最高只标那一个。
        Assert.That(CombatTauntMarks.Resolve([0f, 2f, 0f, 0f]),
            Is.EqualTo(new[] { false, true, false, false }));
    }

    [Test]
    public void Empty_input_is_empty_output()
    {
        Assert.That(CombatTauntMarks.Resolve([]), Is.Empty);
    }

    #region 与模拟器接线（读 AttributeIds.Taunt）

    [Test]
    public void Simulation_without_taunt_marks_nobody()
    {
        using var sim = BuildSim();

        Assert.That(
            CombatTauntMarks.Resolve(sim),
            Is.EqualTo(new[] { false, false, false }),
            "没人有嘲讽 → 谁都不标");
    }

    [Test]
    public void Simulation_marks_the_single_taunter()
    {
        using var sim = BuildSim();
        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 2), "betelgeuse_passive_p1");

        Assert.That(
            CombatTauntMarks.Resolve(sim),
            Is.EqualTo(new[] { false, false, true }),
            "P1 的嘲讽 +5 只落在 2 号槽");
    }

    [Test]
    public void Simulation_marks_all_tied_taunters()
    {
        using var sim = BuildSim();
        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 1), "betelgeuse_passive_p1");
        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 2), "betelgeuse_passive_p1");

        Assert.That(
            CombatTauntMarks.Resolve(sim),
            Is.EqualTo(new[] { false, true, true }),
            "并列最高 → 1/2 号都标");
    }

    [Test]
    public void Simulation_resolve_throws_on_null()
    {
        Assert.That(() => CombatTauntMarks.Resolve((CombatSimulation)null!), Throws.ArgumentNullException);
    }

    #endregion

    private static CombatSimulation BuildSim()
    {
        var registry = BaseGameContent.BuildRegistry();
        var characters = Enumerable.Range(0, CombatConstants.SlotCount)
            .Select(index => CharacterBattleInstance.CreateForTests(
                "betelgeuse",
                new Dictionary<string, float>(StringComparer.Ordinal)
                {
                    [AttributeIds.MaxHealth] = 100f,
                    [AttributeIds.Attack] = 10f,
                    [AttributeIds.MaxEnergy] = 10f,
                    [AttributeIds.InitialEnergy] = 10f,
                },
                element: EElement.Red,
                race: ERace.Astronomy | ERace.Unknown))
            .ToArray();

        return new CombatSimulation(
            new PlayerTeamState(characters, sharedMaxHp: 100),
            new EnemyTeamState([]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20260926);
    }
}
