using System;
using System.Collections.Generic;
using Godot;
using KemoCard.Frame.Audio;
using KemoCard.Domain.Audio;

namespace KemoCard.Domain.Audio;

/// <summary>
/// 全局 UI、卡牌、战斗与 Run 的轻量程序化音效合成器（无需外部音频资产）：
/// 按 cue 首次播放时懒生成 16-bit mono PCM <see cref="AudioStreamWav"/> 并缓存在内存，
/// 经单个 <see cref="AudioStreamPlayer"/> 的 <see cref="AudioStreamPolyphonic"/> 多声部混音播放。
/// 无头 / Dummy 音频驱动下自动静默跳过。
/// </summary>
public sealed class UiCombatAudioSynth : IAudioCueSynth
{
    private const int SampleRate = 22050;
    private const int MaxPolyphony = 12;
    private const double HoverCooldownSeconds = 0.035;

    private readonly Dictionary<string, AudioStreamWav> _streams = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _lastPlayTime = new(StringComparer.Ordinal);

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

        if (!float.IsFinite(pitchScale))
            pitchScale = 1f;
        if (!float.IsFinite(volumeDb))
            volumeDb = 0f;

        var stream = GetOrCreateStream(cueId);
        if (stream is null)
            return;

        var baseDb = DefaultVolumeDb(cueId);
        PlayStream(player!, stream, baseDb + volumeDb, Math.Clamp(pitchScale, 0.5f, 2.2f));
    }

    public void Clear()
    {
        _streams.Clear();
        _lastPlayTime.Clear();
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

    private AudioStreamWav? GetOrCreateStream(string cueId)
    {
        if (_streams.TryGetValue(cueId, out var cached))
            return cached;

        var pcm = BuildPcm(cueId);
        if (pcm is null)
            return null;

        var stream = ToWav(pcm);
        _streams[cueId] = stream;
        return stream;
    }

    #region 波形合成

    /// <summary>按 cue 懒合成浮点 PCM；未收录的 cue 返回 null（不缓存静音/空波形）。</summary>
    private static float[]? BuildPcm(string cueId) => cueId switch
    {
        SoundCues.UiHover => SynthesizeTone(1120f, 1280f, 0.032f, 0.22f, decay: 18f),
        SoundCues.UiClick => SynthesizeClick(620f, 0.05f, 0.34f),
        SoundCues.UiCancel => SynthesizeTone(420f, 240f, 0.075f, 0.28f, decay: 12f),
        SoundCues.DialogOpen => SynthesizeSequence([523.25f, 659.25f], 0.045f, 0.06f, 0.26f),
        SoundCues.DialogClose => SynthesizeSequence([587.33f, 440f], 0.04f, 0.055f, 0.24f),

        SoundCues.CardHover => SynthesizeTone(880f, 1080f, 0.034f, 0.22f, decay: 20f),
        SoundCues.CardDraw => SynthesizeSwoosh(0.085f, 0.30f, rising: true, seed: 11),
        SoundCues.CardDiscard => SynthesizeSwoosh(0.09f, 0.26f, rising: false, seed: 23),
        SoundCues.CardDragStart => SynthesizeTone(360f, 760f, 0.075f, 0.28f, decay: 14f),
        SoundCues.CardPlay => SynthesizeLayered(
            SynthesizeSwoosh(0.11f, 0.32f, rising: true, seed: 37),
            SynthesizeTone(440f, 880f, 0.095f, 0.24f, decay: 13f)),
        SoundCues.AimLock => SynthesizeTone(980f, 1320f, 0.048f, 0.28f, decay: 17f),

        SoundCues.HitLight => SynthesizeImpact(290f, 95f, 0.10f, 0.42f, noiseMix: 0.28f, seed: 41),
        SoundCues.HitHeavy => SynthesizeImpact(210f, 48f, 0.22f, 0.62f, noiseMix: 0.38f, seed: 53),
        SoundCues.HitMagic => SynthesizeLayered(
            SynthesizeImpact(420f, 150f, 0.14f, 0.32f, noiseMix: 0.15f, seed: 67),
            SynthesizeChord([659.25f, 987.77f, 1318.51f], 0.18f, 0.22f, decay: 10f)),
        SoundCues.HitAlly => SynthesizeImpact(165f, 62f, 0.15f, 0.50f, noiseMix: 0.25f, seed: 79),

        SoundCues.Heal => SynthesizeSequence([523.25f, 659.25f, 783.99f], 0.05f, 0.14f, 0.28f),
        SoundCues.Shield => SynthesizeChord([587.33f, 880f, 1480f], 0.18f, 0.30f, decay: 11f),
        SoundCues.BuffGain => SynthesizeSequence([440f, 659.25f, 880f], 0.042f, 0.09f, 0.26f),
        SoundCues.BuffLose => SynthesizeSequence([587.33f, 392f], 0.055f, 0.09f, 0.25f),
        SoundCues.EnemyDefeat => SynthesizeLayered(
            SynthesizeImpact(260f, 60f, 0.24f, 0.45f, noiseMix: 0.35f, seed: 97),
            SynthesizeSequence([783.99f, 1046.5f], 0.06f, 0.16f, 0.22f)),
        SoundCues.LifeBarBreak => SynthesizeLayered(
            SynthesizeImpact(220f, 55f, 0.24f, 0.50f, noiseMix: 0.42f, seed: 109),
            SynthesizeChord([1046.5f, 1318.51f, 1760f], 0.26f, 0.24f, decay: 7f)),

        SoundCues.OrbGain => SynthesizeTone(660f, 1320f, 0.12f, 0.30f, decay: 10f),
        SoundCues.OrbTrigger => SynthesizeSequence([659.25f, 880f, 1174.66f, 1567.98f], 0.036f, 0.12f, 0.28f),
        SoundCues.CSkill => SynthesizeLayered(
            SynthesizeImpact(300f, 95f, 0.18f, 0.42f, noiseMix: 0.18f, seed: 127),
            SynthesizeChord([523.25f, 783.99f, 1046.5f, 1318.51f], 0.28f, 0.30f, decay: 6f)),
        SoundCues.Crescendo => SynthesizeTone(523.25f, 523.25f * 1.03f, 0.14f, 0.30f, decay: 9f),

        SoundCues.TurnPlayer => SynthesizeSequence([523.25f, 783.99f], 0.08f, 0.16f, 0.30f),
        SoundCues.TurnEnemy => SynthesizeSequence([329.63f, 246.94f], 0.09f, 0.18f, 0.30f),
        SoundCues.Victory => SynthesizeSequence([523.25f, 659.25f, 783.99f, 1046.5f], 0.075f, 0.28f, 0.32f),
        SoundCues.Defeat => SynthesizeSequence([392f, 349.23f, 311.13f, 261.63f], 0.11f, 0.28f, 0.30f),

        SoundCues.MapStep => SynthesizeClick(340f, 0.075f, 0.36f),
        SoundCues.GoldGain => SynthesizeSequence([987.77f, 1318.51f], 0.055f, 0.16f, 0.28f),
        SoundCues.RewardOpen => SynthesizeChord([523.25f, 659.25f, 783.99f, 1046.5f], 0.32f, 0.28f, decay: 6f),
        _ => null,
    };

    private static float[] SynthesizeTone(float startHz, float endHz, float durationSec, float amplitude, float decay)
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

        return pcm;
    }

    private static float[] SynthesizeClick(float baseHz, float durationSec, float amplitude)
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

        return pcm;
    }

    private static float[] SynthesizeSwoosh(float durationSec, float amplitude, bool rising, int seed)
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

        return pcm;
    }

    private static float[] SynthesizeImpact(float startHz, float endHz, float durationSec, float amplitude, float noiseMix, int seed)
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

        return pcm;
    }

    private static float[] SynthesizeChord(float[] freqs, float durationSec, float amplitude, float decay)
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

        return pcm;
    }

    private static float[] SynthesizeSequence(float[] freqs, float stepSec, float tailSec, float amplitude)
    {
        // 单元素序列不应额外多出一个 stepSec 的静音尾巴。
        var totalSec = stepSec * Math.Max(0, freqs.Length - 1) + tailSec;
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

        return pcm;
    }

    /// <summary>直接在浮点 PCM 域叠加，避免先编码 WAV 再解码的二次量化与临时原生资源。</summary>
    private static float[] SynthesizeLayered(float[] a, float[] b)
    {
        var len = Math.Max(a.Length, b.Length);
        var pcm = new float[len];
        for (var i = 0; i < len; i++)
        {
            var sa = i < a.Length ? a[i] : 0f;
            var sb = i < b.Length ? b[i] : 0f;
            pcm[i] = sa + sb;
        }

        return pcm;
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
