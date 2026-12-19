using KemoCard.Mod.Run.Ui.CombatUi;
using KemoCard.Ui.Tests.Combat;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class CombatStageFormationTests
{
    [Test]
    public void BuildVisualOrder_places_front_slot_at_rightmost_and_rotates_front_to_back()
    {
        Assert.That(CombatStageFormation.BuildVisualOrder(3, 0), Is.EqualTo(new[] { 2, 1, 0 }));
        Assert.That(CombatStageFormation.BuildVisualOrder(3, 1), Is.EqualTo(new[] { 0, 2, 1 }));
        Assert.That(CombatStageFormation.BuildVisualOrder(3, 2), Is.EqualTo(new[] { 1, 0, 2 }));
        Assert.That(CombatStageFormation.BuildVisualOrder(3, 3), Is.EqualTo(new[] { 2, 1, 0 }));
    }

    [Test]
    public void BuildVisualOrder_handles_small_and_empty_parties()
    {
        Assert.That(CombatStageFormation.BuildVisualOrder(0, 0), Is.Empty);
        Assert.That(CombatStageFormation.BuildVisualOrder(1, 0), Is.EqualTo(new[] { 0 }));
        Assert.That(CombatStageFormation.BuildVisualOrder(2, 0), Is.EqualTo(new[] { 1, 0 }));
        Assert.That(CombatStageFormation.BuildVisualOrder(2, 1), Is.EqualTo(new[] { 0, 1 }));
    }

    [Test]
    public void CombatActionMarks_does_not_show_normal_attack_mark_for_front_slot()
    {
        using var sim = CombatSimulationTestBuilder.Standard();
        var frontSlot = sim.NormalAttacks.ResolveSlotIndex(sim);

        Assert.That(frontSlot, Is.GreaterThanOrEqualTo(0));
        Assert.That(CombatActionMarks.Resolve(sim, frontSlot), Is.EqualTo(ECombatActionMark.None));
    }
}
