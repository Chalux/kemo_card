using KemoCard.Frame.Logging;

namespace KemoCard.Frame.Audio;

public readonly record struct AudioBusSettingEntry(
    int BusIndex,
    string SettingKey,
    string MuteLabelKey,
    string VolumeLabelKey);

/// <summary>
/// 音频总线设置注册表：设置页按 <see cref="SoundBus"/> 的总线定义驱动行创建，
/// 不再在 UI 脚本里写死选项表（UI 与运行时规格 §18.2）。
/// </summary>
public static class AudioBusRegistry
{
    private static readonly AudioBusSettingEntry[] Builtins =
    [
        new(SoundBus.Master, AudioSettingKeys.MasterVolume, "UI_SETTING_MASTER_MUTE", "UI_SETTING_MASTER_VOLUME"),
        new(SoundBus.Sound, AudioSettingKeys.SoundVolume, "UI_SETTING_MUSIC_MUTE", "UI_SETTING_MUSIC_VOLUME"),
        new(SoundBus.Sfx, AudioSettingKeys.SfxVolume, "UI_SETTING_SFX_MUTE", "UI_SETTING_SFX_VOLUME"),
    ];

    static AudioBusRegistry()
    {
        if (Builtins.Length != SoundBus.Count)
        {
            AppLog.Warning(
                $"AudioBusRegistry 注册了 {Builtins.Length} 条总线，但 SoundBus.Count={SoundBus.Count}；新增总线时请同步注册表。",
                nameof(AudioBusRegistry));
        }
    }

    public static IReadOnlyList<AudioBusSettingEntry> All => Builtins;
}
