namespace KemoCard.Frame.Audio;

public interface ISoundService
{
    AudioBusRegistry Buses => AudioBusRegistry.Default;
    void PlayBgm(string resourcePath);
    void StopBgm();
    void PlayAmbient(string resourcePath);
    void StopAmbient();
    void PlaySfx(string resourcePath);
    void PlayCue(string cueId, float pitchScale = 1f, float volumeDb = 0f) { }

    void SetBusVolumePercent(int busIndex, int volumePercent);
    int GetBusVolumePercent(int busIndex);
    void SetMuteFlag(int muteFlag);
    int GetMuteFlag();

    void ClearCache();
}