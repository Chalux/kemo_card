namespace KemoCard.Frame.Audio;

public readonly record struct AudioBusSettingEntry(
    int BusIndex, string Name, string SettingKey, string MuteLabelKey = "", string VolumeLabelKey = "");

/// <summary>不可变布局。逻辑索引对应静音位掩码，与 Godot 内部总线顺序无关。</summary>
public sealed class AudioBusRegistry
{
    public static AudioBusRegistry Default { get; } = new(
        [new(SoundBus.Master, SoundBus.MasterName, AudioSettingKeys.MasterVolume),
         new(SoundBus.Sound, SoundBus.SoundName, AudioSettingKeys.SoundVolume),
         new(SoundBus.Sfx, SoundBus.SfxName, AudioSettingKeys.SfxVolume)], SoundBus.Sound, SoundBus.Sfx);

    public IReadOnlyList<AudioBusSettingEntry> All { get; }
    public int Music { get; }
    public int Effects { get; }
    public int MuteMask => All.Count == 32 ? -1 : (1 << All.Count) - 1;

    public AudioBusRegistry(IEnumerable<AudioBusSettingEntry> entries, int music, int effects)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var buses = entries.OrderBy(e => e.BusIndex).ToArray();
        if (buses.Length is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(entries));
        if ((uint)music >= buses.Length) throw new ArgumentOutOfRangeException(nameof(music));
        if ((uint)effects >= buses.Length) throw new ArgumentOutOfRangeException(nameof(effects));
        var names = new HashSet<string>(StringComparer.Ordinal);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < buses.Length; i++)
        {
            var entry = buses[i];
            ArgumentException.ThrowIfNullOrWhiteSpace(entry.Name);
            ArgumentException.ThrowIfNullOrWhiteSpace(entry.SettingKey);
            if (entry.BusIndex != i || !names.Add(entry.Name) || !keys.Add(entry.SettingKey))
                throw new ArgumentException("总线索引须从零连续，名称和设置键须唯一。", nameof(entries));
        }
        All = Array.AsReadOnly(buses);
        Music = music;
        Effects = effects;
    }
}