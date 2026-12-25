using KemoCard.Mod.Run.Ui.CombatUi;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Run;

[TestFixture]
public sealed class EnergyBarPreviewMathTests
{
    [Test]
    public void Without_preview_keeps_available_energy_and_formats_plain()
    {
        var state = EnergyBarPreviewMath.Compute(available: 3, max: 5, previewCost: 0);

        Assert.That(state.Available, Is.EqualTo(3));
        Assert.That(state.Max, Is.EqualTo(5));
        Assert.That(state.RemainingAfter, Is.EqualTo(3));
        Assert.That(state.Insufficient, Is.False);
        Assert.That(EnergyBarPreviewMath.FormatLabel(state), Is.EqualTo("3/5"));
    }

    [Test]
    public void Affordable_preview_subtracts_cost_and_formats_arrow()
    {
        var state = EnergyBarPreviewMath.Compute(available: 4, max: 5, previewCost: 2);

        Assert.That(state.RemainingAfter, Is.EqualTo(2));
        Assert.That(state.Insufficient, Is.False);
        Assert.That(EnergyBarPreviewMath.FormatLabel(state), Is.EqualTo("4→2/5"));

        var exact = EnergyBarPreviewMath.Compute(available: 2, max: 5, previewCost: 2);
        Assert.That(exact.RemainingAfter, Is.EqualTo(0));
        Assert.That(exact.Insufficient, Is.False);
        Assert.That(EnergyBarPreviewMath.FormatLabel(exact), Is.EqualTo("2→0/5"));
    }

    [Test]
    public void Unaffordable_preview_flags_insufficient_and_clamps_values()
    {
        var state = EnergyBarPreviewMath.Compute(available: 1, max: 5, previewCost: 3);

        Assert.That(state.RemainingAfter, Is.EqualTo(0));
        Assert.That(state.Insufficient, Is.True);
        Assert.That(EnergyBarPreviewMath.FormatLabel(state), Is.EqualTo("1→0/5"));

        var clamped = EnergyBarPreviewMath.Compute(available: -2, max: 0, previewCost: -1);
        Assert.That(clamped.Available, Is.EqualTo(0));
        Assert.That(clamped.Max, Is.EqualTo(1));
        Assert.That(clamped.PreviewCost, Is.EqualTo(0));
        Assert.That(clamped.Insufficient, Is.False);
    }
}
