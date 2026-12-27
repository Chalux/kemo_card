using System;
using System.Threading;

namespace KemoCard.Frame.Audio;

public static class Sound
{
    private static ISoundService _implementation = NullSoundService.Instance;

    public static void Configure(ISoundService implementation)
    {
        ArgumentNullException.ThrowIfNull(implementation);
        Volatile.Write(ref _implementation, implementation);
    }

    /// <summary>仅当当前服务正是 <paramref name="implementation"/> 时原子重置为空实现，避免离场误清后来者。</summary>
    public static void ResetIfCurrent(ISoundService implementation)
    {
        ArgumentNullException.ThrowIfNull(implementation);
        Interlocked.CompareExchange(ref _implementation, NullSoundService.Instance, implementation);
    }

    public static void PlayBgm(string resourcePath) => Volatile.Read(ref _implementation).PlayBgm(resourcePath);
    public static void StopBgm() => Volatile.Read(ref _implementation).StopBgm();
    public static void PlayAmbient(string resourcePath) => Volatile.Read(ref _implementation).PlayAmbient(resourcePath);
    public static void StopAmbient() => Volatile.Read(ref _implementation).StopAmbient();
    public static void PlaySfx(string resourcePath) => Volatile.Read(ref _implementation).PlaySfx(resourcePath);
    public static void PlayCue(string cueId, float pitchScale = 1f, float volumeDb = 0f) =>
        Volatile.Read(ref _implementation).PlayCue(cueId, pitchScale, volumeDb);

    public static void SetBusVolumePercent(int busIndex, int volumePercent) =>
        Volatile.Read(ref _implementation).SetBusVolumePercent(busIndex, volumePercent);

    public static int GetBusVolumePercent(int busIndex) =>
        Volatile.Read(ref _implementation).GetBusVolumePercent(busIndex);

    public static void SetMuteFlag(int muteFlag) => Volatile.Read(ref _implementation).SetMuteFlag(muteFlag);

    public static int GetMuteFlag() => Volatile.Read(ref _implementation).GetMuteFlag();

    public static void ClearCache() => Volatile.Read(ref _implementation).ClearCache();
}