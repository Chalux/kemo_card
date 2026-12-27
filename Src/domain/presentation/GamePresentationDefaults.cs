using KemoCard.Frame.Audio;
using KemoCard.Frame.Display;
using KemoCard.Frame.Locale;

namespace KemoCard.Domain.Presentation;

public static class GamePresentationDefaults
{
    public const string Language = "zh_CN";
    public const string DefaultResolutionId = "1920x1080";
    public const int DefaultMaxFps = 60;

    public static void ConfigureLocales() => LocaleRegistry.Configure(
        new(Language, "UI_LOCALE_ZH_CN"), new("en", "UI_LOCALE_EN"));

    public static void ConfigureDisplay()
    {
        ResolutionRegistry.Configure(
            [
                new("1280x720", 1280, 720),
                new("1920x1080", 1920, 1080),
                new("2560x1440", 2560, 1440),
                new("3840x2160", 3840, 2160),
            ],
            DefaultResolutionId);

        MaxFpsRegistry.Configure(
            [
                new("30", 30, null),
                new("60", 60, null),
                new("120", 120, null),
                new("144", 144, null),
                new("165", 165, null),
                new("240", 240, null),
                new("0", 0, null),
            ],
            DefaultMaxFps);
    }

    public static AudioBusRegistry Audio { get; } = new(
        [
            new(SoundBus.Master, "Master", AudioSettingKeys.MasterVolume, "UI_SETTING_MASTER_MUTE", "UI_SETTING_MASTER_VOLUME"),
            new(SoundBus.Sound, "Sound", AudioSettingKeys.SoundVolume, "UI_SETTING_MUSIC_MUTE", "UI_SETTING_MUSIC_VOLUME"),
            new(SoundBus.Sfx, "SFX", AudioSettingKeys.SfxVolume, "UI_SETTING_SFX_MUTE", "UI_SETTING_SFX_VOLUME"),
        ], SoundBus.Sound, SoundBus.Sfx);
}