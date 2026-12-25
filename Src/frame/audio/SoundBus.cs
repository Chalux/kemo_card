namespace KemoCard.Frame.Audio;

public static class SoundBus
{
    public const int Master = 0;
    public const int Sound = 1;
    public const int Sfx = 2;
    public const int Count = 3;

    public const string MasterName = "Master";
    public const string SoundName = "Sound";
    public const string SfxName = "SFX";

    /// <summary>逻辑总线索引 → 引擎总线名（播放器与本类统一按名解析，不硬编码引擎索引）。</summary>
    public static string NameOf(int busIndex) => busIndex switch
    {
        Master => MasterName,
        Sound => SoundName,
        Sfx => SfxName,
        _ => throw new ArgumentOutOfRangeException(nameof(busIndex), busIndex, "非法总线索引。"),
    };
}
