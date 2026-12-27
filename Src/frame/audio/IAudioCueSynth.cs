using Godot;

namespace KemoCard.Frame.Audio;

public interface IAudioCueSynth
{
    void Play(AudioStreamPlayer player, string cueId, float pitchScale = 1f, float volumeDb = 0f);

    void Clear();
}
