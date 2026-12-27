using System;
using System.Collections.Generic;
using System.Globalization;

namespace KemoCard.Frame.Audio;

public static class AudioSettingsLoader
{
    public static void Apply(ISoundService sound, IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(sound);
        ArgumentNullException.ThrowIfNull(settings);

        var buses = sound.Buses;
        foreach (var bus in buses.All)
            sound.SetBusVolumePercent(bus.BusIndex, ReadInt(settings, bus.SettingKey, AudioSettingKeys.DefaultVolumePercent));
        sound.SetMuteFlag(ReadInt(settings, AudioSettingKeys.MuteFlag, AudioSettingKeys.DefaultMuteFlag));
    }

    private static int ReadInt(IReadOnlyDictionary<string, string> settings, string key, int defaultValue)
    {
        if (!settings.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return defaultValue;
        }

        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : defaultValue;
    }
}
