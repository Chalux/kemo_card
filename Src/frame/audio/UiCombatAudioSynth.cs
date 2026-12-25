using System;
using System.Collections.Generic;
using Godot;

namespace KemoCard.Frame.Audio;

/// <summary>
/// 全局 UI、卡牌、战斗与 Run 的轻量程序化音效合成器（无需外部音频资产）：
/// 懒生成 16-bit mono PCM <see cref="AudioStreamWav"/> 并缓存在内存，经单个
/// <see cref="AudioStreamPlayer"/> 的 <see cref="AudioStreamPolyphonic"/> 多声部混音播放。
/// 无头 / Dummy 音频驱动下自动静默跳过。
/// </summary>
public sealed class UiCombatAudioSynth
{
    private const int SampleRate = 22050;
    private const int MaxPolyphony = 12;
    private const double HoverCooldownSeconds = 0.035;

    private readonly Dictionary<string, AudioStreamWav> _streams = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _lastPlayTime = new(StringComparer.Ordinal);
    private bool _initialized;

    public void Play(AudioStreamPlayer? player, string cueId, float pitchScale = 1f, float volumeDb = 0f)
    {
        if (string.IsNullOrWhiteSpace(cueId) || !CanPlay(player))
            return;

        if (NeedsCooldown(cueId))
        {
            var now = Time.GetTicksMsec() * 0.001d;
            if (_lastPlayTime.TryGetValue(cueId, out var prev) && now - prev < HoverCooldownSeconds)
                return;
            _lastPlayTime[cueId] = now;
        }

        EnsureInitialized();
        if (!_streams.TryGetValue(cueId, out var stream))
            return;

        var baseDb = DefaultVolumeDb(cueId);
        PlayStream(player!, stream, baseDb + volumeDb, Math.Clamp(pitchScale, 0.5f, 2.2f));
    }

    private static bool NeedsCooldown(string cueId) =>
        cueId is SoundCues.UiHover or SoundCues.CardHover or SoundCues.AimLock;

    private static float DefaultVolumeDb(string cueId) => cueId switch
    {
        SoundCues.UiHover => -16f,
        SoundCues.CardHover => -15f,
        SoundCues.UiClick => -10.5f,
        SoundCues.AimLock => -11f,
        SoundCues.UiCancel => -11f,
        SoundCues.DialogOpen => -12f,
        SoundCues.DialogClose => -12f,
        SoundCues.CardDraw => -11f,
        SoundCues.CardDiscard => -12f,
        SoundCues.CardDragStart => -11f,
        SoundCues.CardPlay => -9.5f,
        SoundCues.HitLight => -8f,
        SoundCues.HitHeavy => -5.5f,
        SoundCues.HitMagic => -7.5f,
        SoundCues.HitAlly => -7f,
        SoundCues.Heal => -9f,
        SoundCues.Shield => -8.5f,
        SoundCues.BuffGain => -10f,
        SoundCues.BuffLose => -11f,
        SoundCues.EnemyDefeat => -6.5f,
        SoundCues.LifeBarBreak => -5.5f,
        SoundCues.OrbGain => -9.5f,
        SoundCues.OrbTrigger => -7.5f,
        SoundCues.CSkill => -6f,
        SoundCues.Crescendo => -10f,
        SoundCues.TurnPlayer => -9f,
        SoundCues.TurnEnemy => -9f,
        SoundCues.Victory => -7f,
        SoundCues.Defeat => -7.5f,
        SoundCues.MapStep => -10.5f,
        SoundCues.GoldGain => -9f,
        SoundCues.RewardOpen => -8.5f,
        _ => -10f,
    };

    private static bool CanPlay(AudioStreamPlayer? player)
    {
        if (player is null || !GodotObject.IsInstanceValid(player) || !player.IsInsideTree())
            return false;

        return !string.Equals(AudioServer.GetDriverName(), "Dummy", StringComparison.OrdinalIgnoreCase);
    }

    private static void PlayStream(AudioStreamPlayer player, AudioStreamWav stream, float volumeDb, float pitchScale)
    {
        if (player.Stream is not AudioStreamPolyphonic)
        {
            player.Stream = new AudioStreamPolyphonic { Polyphony = MaxPolyphony };
            player.Play();
        }
        else if (!player.Playing)
        {
            player.Play();
        }

        if (player.GetStreamPlayback() is AudioStreamPlaybackPolyphonic playback)
            playback.PlayStream(stream, fromOffset: 0f, volumeDb: volumeDb, pitchScale: pitchScale);
    }

    #region 波形合成

    private void EnsureInitialized()
    {
        if (_initialized)
            return;

        _initialized = true;

        _streams[SoundCues.UiHover] = BuildTone(1120f, 1280f, 0.032f, 0.22f, decay: 18f);
        _streams[SoundCues.UiClick] = BuildClick(620f, 0.05f, 0.34f);
        _streams[SoundCues.UiCancel] = BuildTone(420f, 240f, 0.075f, 0.28f, decay: 12f);
        _streams[SoundCues.DialogOpen] = BuildSequence([523.25f, 659.25f], 0.045f, 0.06f, 0.26f);
        _streams[SoundCues.DialogClose] = BuildSequence([587.33f, 440f], 0.04f, 0.055f, 0.24f);

        _streams[SoundCues.CardHover] = BuildTone(880f, 1080f, 0.034f, 0.22f, decay: 20f);
        _streams[SoundCues.CardDraw] = BuildSwoosh(0.085f, 0.30f, rising: true, seed: 11);
        _streams[SoundCues.CardDiscard] = BuildSwoosh(0.09f, 0.26f, rising: false, seed: 23);
        _streams[SoundCues.CardDragStart] = BuildTone(360f, 760f, 0.075f, 0.28f, decay: 14f);
        _streams[SoundCues.CardPlay] = BuildLayered(
            BuildSwoosh(0.11f, 0.32f, rising: true, seed: 37),
            BuildTone(440f, 880f, 0.095f, 0.24f, decay: 13f));
        _streams[SoundCues.AimLock] = BuildTone(980f, 1320f, 0.048f, 0.28f, decay: 17f);

        _streams[SoundCues.HitLight] = BuildImpact(290f, 95f, 0.10f, 0.42f, noiseMix: 0.28f, seed: 41);
        _streams[SoundCues.HitHeavy] = BuildImpact(210f, 48f, 0.22f, 0.62f, noiseMix: 0.38f, seed: 53);
        _streams[SoundCues.HitMagic] = BuildLayered(
            BuildImpact(420f, 150f, 0.14f, 0.32f, noiseMix: 0.15f, seed: 67),
            BuildChord([659.25f, 987.77f, 1318.51f], 0.18f, 0.22f, decay: 10f));
        _streams[SoundCues.HitAlly] = BuildImpact(165f, 62f, 0.15f, 0.50f, noiseMix: 0.25f, seed: 79);

        _streams[SoundCues.Heal] = BuildSequence([523.25f, 659.25f, 783.99f], 0.05f, 0.14f, 0.28f);
        _streams[SoundCues.Shield] = BuildChord([587.33f, 880f, 1480f], 0.18f, 0.30f, decay: 11f);
        _streams[SoundCues.BuffGain] = BuildSequence([440f, 659.25f, 880f], 0.042f, 0.09f, 0.26f);
        _streams[SoundCues.BuffLose] = BuildSequence([587.33f, 392f], 0.055f, 0.09f, 0.25f);
        _streams[SoundCues.EnemyDefeat] = BuildLayered(
            BuildImpact(260f, 60f, 0.24f, 0.45f, noiseMix: 0.35f, seed: 97),
            BuildSequence([783.99f, 1046.5f], 0.06f, 0.16f, 0.22f));
        _streams[SoundCues.LifeBarBreak] = BuildLayered(
            BuildImpact(220f, 55f, 0.24f, 0.50f, noiseMix: 0.42f, seed: 109),
            BuildChord([1046.5f, 1318.51f, 1760f], 0.26f, 0.24f, decay: 7f));

        _streams[SoundCues.OrbGain] = BuildTone(660f, 1320f, 0.12f, 0.30f, decay: 10f);
        _streams[SoundCues.OrbTrigger] = BuildSequence([659.25f, 880f, 1174.66f, 1567.98f], 0.036f, 0.12f, 0.28f);
        _streams[SoundCues.CSkill] = BuildLayered(
            BuildImpact(300f, 95f, 0.18f, 0.42f, noiseMix: 0.18f, seed: 127),
            BuildChord([523.25f, 783.99f, 1046.5f, 1318.51f], 0.28f, 0.30f, decay: 6f));
        _streams[SoundCues.Crescendo] = BuildTone(523.25f, 523.25f * 1.03f, 0.14f, 0.30f, decay: 9f);

        _streams[SoundCues.TurnPlayer] = BuildSequence([523.25f, 783.99f], 0.08f, 0.16f, 0.30f);
        _streams[SoundCues.TurnEnemy] = BuildSequence([329.63f, 246.94f], 0.09f, 0.18f, 0.30f);
        _streams[SoundCues.Victory] = BuildSequence([523.25f, 659.25f, 783.99f, 1046.5f], 0.075f, 0.28f, 0.32f);
        _streams[SoundCues.Defeat] = BuildSequence([392f, 349.23f, 311.13f, 261.63f], 0.11f, 0.28f, 0.30f);

        _streams[SoundCues.MapStep] = BuildClick(340f, 0.075f, 0.36f);
        _streams[SoundCues.GoldGain] = BuildSequence([987.77f, 1318.51f], 0.055f, 0.16f, 0.28f);
        _streams[SoundCues.RewardOpen] = BuildChord([523.25f, 659.25f, 783.99f, 1046.5f], 0.32f, 0.28f, decay: 6f);
    }

    private static AudioStreamWav BuildTone(float startHz, float endHz, float durationSec, float amplitude, float decay)
    {
        var count = Math.Max(1, (int)(SampleRate * durationSec));
        var pcm = new float[count];
        var phase = 0f;
        for (var i = 0; i < count; i++)
        {
            var t = i / (float)count;
            var freq = Mathf.Lerp(startHz, endHz, t);
            phase += MathF.Tau * freq / SampleRate;
            var env = MathF.Min(1f, t * 28f) * MathF.Exp(-t * decay);
            pcm[i] = (MathF.Sin(phase) + 0.18f * MathF.Sin(phase * 2f)) * amplitude * env;
        }

        return ToWav(pcm);
    }

    private static AudioStreamWav BuildClick(float baseHz, float durationSec, float amplitude)
    {
        var count = Math.Max(1, (int)(SampleRate * durationSec));
        var pcm = new float[count];
        var rng = new Random(7);
        var phase = 0f;
        for (var i = 0; i < count; i++)
        {
            var t = i / (float)count;
            var freq = Mathf.Lerp(baseHz * 1.4f, baseHz * 0.65f, t);
            phase += MathF.Tau * freq / SampleRate;
            var env = MathF.Exp(-t * 22f);
            var noise = (float)(rng.NextDouble() * 2.0 - 1.0) * MathF.Exp(-t * 48f) * 0.35f;
            pcm[i] = (MathF.Sin(phase) + noise) * amplitude * env;
        }

        return ToWav(pcm);
    }

    private static AudioStreamWav BuildSwoosh(float durationSec, float amplitude, bool rising, int seed)
    {
        var count = Math.Max(1, (int)(SampleRate * durationSec));
        var pcm = new float[count];
        var rng = new Random(seed);
        var lp = 0f;
        var prevLp = 0f;
        for (var i = 0; i < count; i++)
        {
            var t = i / (float)count;
            var white = (float)(rng.NextDouble() * 2.0 - 1.0);
            var cutoff = rising ? Mathf.Lerp(0.08f, 0.38f, t) : Mathf.Lerp(0.36f, 0.08f, t);
            lp += (white - lp) * cutoff;
            var band = lp - prevLp;
            prevLp = lp;
            var env = MathF.Sin(t * MathF.PI);
            pcm[i] = (band * 2.2f + lp * 0.35f) * amplitude * env;
        }

        return ToWav(pcm);
    }

    private static AudioStreamWav BuildImpact(float startHz, float endHz, float durationSec, float amplitude, float noiseMix, int seed)
    {
        var count = Math.Max(1, (int)(SampleRate * durationSec));
        var pcm = new float[count];
        var rng = new Random(seed);
        var phase = 0f;
        for (var i = 0; i < count; i++)
        {
            var t = i / (float)count;
            var freq = Mathf.Lerp(startHz, endHz, MathF.Pow(t, 0.55f));
            phase += MathF.Tau * freq / SampleRate;
            var body = MathF.Sin(phase) * MathF.Exp(-t * 8f);
            var crack = (float)(rng.NextDouble() * 2.0 - 1.0) * MathF.Exp(-t * 28f) * noiseMix;
            pcm[i] = (body + crack) * amplitude;
        }

        return ToWav(pcm);
    }

    private static AudioStreamWav BuildChord(float[] freqs, float durationSec, float amplitude, float decay)
    {
        var count = Math.Max(1, (int)(SampleRate * durationSec));
        var pcm = new float[count];
        var inv = 1f / Math.Max(1, freqs.Length);
        for (var i = 0; i < count; i++)
        {
            var t = i / (float)count;
            var sec = i / (float)SampleRate;
            var env = MathF.Min(1f, t * 24f) * MathF.Exp(-t * decay);
            var sum = 0f;
            for (var n = 0; n < freqs.Length; n++)
                sum += MathF.Sin(MathF.Tau * freqs[n] * sec);
            pcm[i] = sum * inv * amplitude * env;
        }

        return ToWav(pcm);
    }

    private static AudioStreamWav BuildSequence(float[] freqs, float stepSec, float tailSec, float amplitude)
    {
        var totalSec = stepSec * Math.Max(1, freqs.Length - 1) + tailSec;
        var count = Math.Max(1, (int)(SampleRate * totalSec));
        var pcm = new float[count];
        for (var n = 0; n < freqs.Length; n++)
        {
            var start = (int)(SampleRate * (n * stepSec));
            var len = Math.Max(1, (int)(SampleRate * tailSec));
            var freq = freqs[n];
            for (var j = 0; j < len && start + j < count; j++)
            {
                var t = j / (float)len;
                var sec = j / (float)SampleRate;
                var env = MathF.Min(1f, t * 30f) * MathF.Exp(-t * 6.5f);
                var sample = (MathF.Sin(MathF.Tau * freq * sec) + 0.16f * MathF.Sin(MathF.Tau * freq * 2f * sec))
                    * amplitude * env;
                pcm[start + j] += sample;
            }
        }

        return ToWav(pcm);
    }

    private static AudioStreamWav BuildLayered(AudioStreamWav a, AudioStreamWav b)
    {
        var bytesA = a.Data;
        var bytesB = b.Data;
        var len = Math.Max(bytesA.Length, bytesB.Length) / 2;
        var pcm = new float[len];
        for (var i = 0; i < len; i++)
        {
            float sa = i * 2 + 1 < bytesA.Length ? BitConverter.ToInt16(bytesA, i * 2) / 32767f : 0f;
            float sb = i * 2 + 1 < bytesB.Length ? BitConverter.ToInt16(bytesB, i * 2) / 32767f : 0f;
            pcm[i] = sa + sb;
        }

        return ToWav(pcm);
    }

    private static AudioStreamWav ToWav(float[] samples)
    {
        var data = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            var s = (short)(Math.Clamp(samples[i], -0.95f, 0.95f) * 32767f);
            data[i * 2] = (byte)(s & 0xFF);
            data[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
        }

        return new AudioStreamWav
        {
            Data = data,
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = SampleRate,
            Stereo = false,
            LoopMode = AudioStreamWav.LoopModeEnum.Disabled,
        };
    }

    #endregion
}
