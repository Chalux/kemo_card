using Godot;
using KemoCard.Mod.Run.Ui.CombatUi.Presentation;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class AttackVfxPixelMathTests
{
    [Test]
    public void ComputeBufferSize_returns_expected_pixel_grid_dimensions()
    {
        Assert.That(AttackVfxPixelMath.ComputeBufferSize(new Vector2(1280, 720), 1), Is.EqualTo(new Vector2I(1280, 720)));
        Assert.That(AttackVfxPixelMath.ComputeBufferSize(new Vector2(1280, 720), 3), Is.EqualTo(new Vector2I(427, 240)));
        Assert.That(AttackVfxPixelMath.ComputeBufferSize(new Vector2(1280, 720), 4), Is.EqualTo(new Vector2I(320, 180)));
    }

    [Test]
    public void ComputeBufferSize_ceils_non_divisible_and_clamps_tiny_sizes()
    {
        Assert.That(AttackVfxPixelMath.ComputeBufferSize(new Vector2(1000, 500), 3), Is.EqualTo(new Vector2I(334, 167)));
        Assert.That(AttackVfxPixelMath.ComputeBufferSize(new Vector2(1, 1), 4), Is.EqualTo(new Vector2I(2, 2)));
        Assert.That(AttackVfxPixelMath.ComputeBufferSize(new Vector2(0, -10), 1), Is.EqualTo(new Vector2I(2, 2)));
    }

    [Test]
    public void QuantizeTime_passes_through_when_step_fps_is_zero()
    {
        var result = AttackVfxPixelMath.QuantizeTime(0.314f, 0.298f, 0.32f, 1.05f, 0);
        Assert.That(result, Is.EqualTo(0.314f).Within(0.0001f));
    }

    [Test]
    public void QuantizeTime_steps_to_discrete_15fps_frames()
    {
        var t0 = AttackVfxPixelMath.QuantizeTime(0.05f, 0.03f, 0.4f, 1.0f, 15);
        var t1 = AttackVfxPixelMath.QuantizeTime(0.07f, 0.05f, 0.4f, 1.0f, 15);
        var t2 = AttackVfxPixelMath.QuantizeTime(0.14f, 0.12f, 0.4f, 1.0f, 15);

        Assert.That(t0, Is.EqualTo(0f).Within(0.0001f));
        Assert.That(t1, Is.EqualTo(1f / 15f).Within(0.0001f));
        Assert.That(t2, Is.EqualTo(2f / 15f).Within(0.0001f));
    }

    [Test]
    public void QuantizeTime_preserves_contact_flash_frame_when_crossing_contact()
    {
        // At 15 FPS, floor(0.325 * 15) / 15 = floor(0.33 * 15) / 15 = 4/15 = 0.2667, which would miss the 0.32..0.358 flash.
        var crossed = AttackVfxPixelMath.QuantizeTime(0.325f, 0.305f, 0.32f, 1.05f, 15);
        var insideWindow = AttackVfxPixelMath.QuantizeTime(0.33f, 0.325f, 0.32f, 1.05f, 15);
        var nextDiscreteFlash = AttackVfxPixelMath.QuantizeTime(0.34f, 0.33f, 0.32f, 1.05f, 15);
        var afterWindow = AttackVfxPixelMath.QuantizeTime(0.38f, 0.36f, 0.32f, 1.05f, 15);

        Assert.That(crossed, Is.EqualTo(0.321f).Within(0.0001f));
        Assert.That(insideWindow, Is.EqualTo(0.321f).Within(0.0001f));
        Assert.That(nextDiscreteFlash, Is.EqualTo(5f / 15f).Within(0.0001f));
        Assert.That(afterWindow, Is.EqualTo(5f / 15f).Within(0.0001f));
    }

    [Test]
    public void Preset_pixel_settings_use_continuous_frame_rate()
    {
        Assert.That(AttackVfxPixelSettings.Native.StepFps, Is.Zero);
        Assert.That(AttackVfxPixelSettings.Crisp3x.PixelScale, Is.EqualTo(3));
        Assert.That(AttackVfxPixelSettings.Crisp3x.StepFps, Is.Zero);
        Assert.That(AttackVfxPixelSettings.Crisp4x.PixelScale, Is.EqualTo(4));
        Assert.That(AttackVfxPixelSettings.Crisp4x.StepFps, Is.Zero);
    }

    [Test]
    public void QuantizeTime_clamps_to_duration_bounds()
    {
        Assert.That(AttackVfxPixelMath.QuantizeTime(-0.5f, -0.6f, 0.3f, 1.0f, 15), Is.EqualTo(0f));
        Assert.That(AttackVfxPixelMath.QuantizeTime(1.5f, 1.4f, 0.3f, 1.0f, 15), Is.EqualTo(1.0f));
    }
}
