using KemoCard.Domain.Presentation;
using KemoCard.Frame.UI;
using KemoCard.Mod.Global.Def;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Core;

[TestFixture]
public sealed class PresentationSettingsTests
{
    [TearDown]
    public void TearDown() => PresentationSettings.ResetDefaults();

    [Test]
    public void Defaults_scale_durations_unchanged_and_enable_shake()
    {
        PresentationSettings.ResetDefaults();

        Assert.That(PresentationSettings.CombatSpeedScale, Is.EqualTo(1.0f));
        Assert.That(PresentationSettings.ScreenShakeEnabled, Is.True);
        Assert.That(PresentationSettings.HighVisualEffectsEnabled, Is.True);
        Assert.That(PresentationSettings.ScaleDuration(0.4f), Is.EqualTo(0.4f).Within(1e-5f));
        Assert.That(PresentationSettings.ScaleDuration(0f), Is.EqualTo(0f));
        Assert.That(PresentationSettings.ScaleDuration(-1f), Is.EqualTo(0f));
    }

    [Test]
    public void Apply_parses_speed_and_shake_and_clamps_bounds()
    {
        var settings = new Dictionary<string, string>
        {
            [GameSettingKeys.CombatSpeed] = "2",
            [GameSettingKeys.ScreenShake] = "0",
            [GameSettingKeys.HighVisualEffects] = "0",
        };

        GameSettingsApplier.Apply(settings);

        Assert.That(PresentationSettings.CombatSpeedScale, Is.EqualTo(2.0f));
        Assert.That(PresentationSettings.ScreenShakeEnabled, Is.False);
        Assert.That(PresentationSettings.HighVisualEffectsEnabled, Is.False);
        Assert.That(PresentationSettings.ScaleDuration(0.5f), Is.EqualTo(0.25f).Within(1e-5f));
        Assert.That(GameSettingsApplier.ParseCombatSpeedId(settings), Is.EqualTo("2"));

        PresentationSettings.CombatSpeedScale = 99f;
        Assert.That(PresentationSettings.CombatSpeedScale, Is.EqualTo(PresentationSettings.MaxCombatSpeed));

        PresentationSettings.CombatSpeedScale = 0.01f;
        Assert.That(PresentationSettings.CombatSpeedScale, Is.EqualTo(PresentationSettings.MinCombatSpeed));
    }

    [Test]
    public void Invalid_settings_fall_back_to_defaults()
    {
        var settings = new Dictionary<string, string>
        {
            [GameSettingKeys.CombatSpeed] = "not-a-number",
            [GameSettingKeys.ScreenShake] = "",
            [GameSettingKeys.HighVisualEffects] = "",
        };

        GameSettingsApplier.Apply(settings);

        Assert.That(PresentationSettings.CombatSpeedScale, Is.EqualTo(1.0f));
        Assert.That(PresentationSettings.ScreenShakeEnabled, Is.True);
        Assert.That(PresentationSettings.HighVisualEffectsEnabled, Is.True);
        Assert.That(GameSettingsApplier.ParseCombatSpeedId(settings), Is.EqualTo("1"));
    }

    [Test]
    public void Boolean_settings_accept_false_spelling()
    {
        var settings = new Dictionary<string, string>
        {
            [GameSettingKeys.ScreenShake] = "false",
            [GameSettingKeys.HighVisualEffects] = " false ",
        };

        Assert.That(GameSettingsApplier.ParseScreenShake(settings), Is.False);
        Assert.That(GameSettingsApplier.ParseHighVisualEffects(settings), Is.False);

        settings[GameSettingKeys.ScreenShake] = "true";
        settings[GameSettingKeys.HighVisualEffects] = "1";
        Assert.That(GameSettingsApplier.ParseScreenShake(settings), Is.True);
        Assert.That(GameSettingsApplier.ParseHighVisualEffects(settings), Is.True);
    }

    [Test]
    public void High_visual_effects_toggle_fires_event_only_on_change()
    {
        PresentationSettings.ResetDefaults();
        var notifications = 0;
        void Handler() => notifications++;
        PresentationSettings.HighVisualEffectsChanged += Handler;
        try
        {
            PresentationSettings.HighVisualEffectsEnabled = true;
            Assert.That(notifications, Is.EqualTo(0));

            PresentationSettings.HighVisualEffectsEnabled = false;
            Assert.That(notifications, Is.EqualTo(1));

            PresentationSettings.HighVisualEffectsEnabled = false;
            Assert.That(notifications, Is.EqualTo(1));

            PresentationSettings.ResetDefaults();
            Assert.That(PresentationSettings.HighVisualEffectsEnabled, Is.True);
            Assert.That(notifications, Is.EqualTo(2));
        }
        finally
        {
            PresentationSettings.HighVisualEffectsChanged -= Handler;
        }
    }
}
