using Godot;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 弹珠玩法的程序化音效合成器（无需外部音频资产）：
/// 启动时懒生成一次极轻量 16-bit PCM <see cref="AudioStreamWav"/> 缓存，
/// 提供五声音阶递增连击“砰砰”清脆钟鸣（参考《超级卷心菜轰炸》节奏解压感）、
/// 发射破空、撞墙脆响、撞钉合并和弦与离盘/困球提示音。
/// 经场景内单个 <see cref="AudioStreamPlayer"/> 以 <see cref="AudioStreamPolyphonic"/> 混音播放，
/// 多枚弹珠同时命中时各自保留独立声部；并自带限流防止多球爆音。
/// </summary>
public sealed class MarbleAudioSynth
{
    private const int SampleRate = 22050;
    private const int MaxPolyphony = 8;
    private const double PegHitCooldownSeconds = 0.038;
    private const double WallHitCooldownSeconds = 0.048;

    // 亮丽 C 大调五声音阶（C5 -> A6），随连击节节攀升。
    private static readonly float[] PentatonicHz =
    [
        523.25f, 587.33f, 659.25f, 783.99f, 880.00f,
        1046.50f, 1174.66f, 1318.51f, 1567.98f, 1760.00f,
    ];

    private static AudioStreamWav[]? _pegChimes;
    private static AudioStreamWav? _launchSfx;
    private static AudioStreamWav? _wallSfx;
    private static AudioStreamWav? _mergeSfx;
    private static AudioStreamWav? _exitSfx;
    private static AudioStreamWav? _stuckSfx;
    private static AudioStreamWav? _bombSfx;
    private static AudioStreamWav? _laserSfx;
    private static AudioStreamWav? _chainSfx;
    private static AudioStreamWav? _chargeSfx;
    private static AudioStreamWav? _ccountSfx;
    private static AudioStreamWav? _settleChipSfx;
    private static AudioStreamWav? _settleMultSfx;
    private static AudioStreamWav? _settleResultSfx;

    private double _lastPegSoundTime = -1d;
    private double _lastWallSoundTime = -1d;

    public void PlayLaunch(AudioStreamPlayer? player)
    {
        if (!CanPlay(player))
            return;

        EnsureInitialized();
        PlayStream(player!, _launchSfx!, volumeDb: -6f);
    }

    public void PlayPegHit(AudioStreamPlayer? player, int comboCount, double gained)
    {
        if (!CanPlay(player))
            return;

        var now = Time.GetTicksMsec() * 0.001d;
        if (now - _lastPegSoundTime < PegHitCooldownSeconds)
            return;
        _lastPegSoundTime = now;

        EnsureInitialized();
        var noteIndex = Math.Clamp(Math.Max(0, comboCount - 1), 0, PentatonicHz.Length - 1);
        var boost = gained >= 6d ? 1.5f : 0f;
        PlayStream(player!, _pegChimes![noteIndex], volumeDb: -7.5f + boost);
    }

    public void PlayWallHit(AudioStreamPlayer? player, float impactSpeed)
    {
        if (!CanPlay(player))
            return;

        var now = Time.GetTicksMsec() * 0.001d;
        if (now - _lastWallSoundTime < WallHitCooldownSeconds)
            return;
        _lastWallSoundTime = now;

        EnsureInitialized();
        var ratio = Math.Clamp(impactSpeed / 700f, 0.25f, 1f);
        var volumeDb = Mathf.Lerp(-18f, -11f, ratio);
        PlayStream(player!, _wallSfx!, volumeDb);
    }

    public void PlayPegMerge(AudioStreamPlayer? player)
    {
        if (!CanPlay(player))
            return;

        EnsureInitialized();
        PlayStream(player!, _mergeSfx!, volumeDb: -5f);
    }

    public void PlayBallExit(AudioStreamPlayer? player)
    {
        if (!CanPlay(player))
            return;

        EnsureInitialized();
        PlayStream(player!, _exitSfx!, volumeDb: -12f);
    }

    public void PlayBallStuck(AudioStreamPlayer? player)
    {
        if (!CanPlay(player))
            return;

        EnsureInitialized();
        PlayStream(player!, _stuckSfx!, volumeDb: -10f);
    }

    /// <summary>爆弹：低频轰鸣 + 短促冲击。</summary>
    public void PlayBomb(AudioStreamPlayer? player)
    {
        if (!CanPlay(player))
            return;

        EnsureInitialized();
        PlayStream(player!, _bombSfx!, volumeDb: -4.5f);
    }

    /// <summary>镭射：高频掠过声。</summary>
    public void PlayLaser(AudioStreamPlayer? player)
    {
        if (!CanPlay(player))
            return;

        EnsureInitialized();
        PlayStream(player!, _laserSfx!, volumeDb: -6.5f);
    }

    /// <summary>连锁：亮色星珠式上行三音。</summary>
    public void PlayChain(AudioStreamPlayer? player)
    {
        if (!CanPlay(player))
            return;

        EnsureInitialized();
        PlayStream(player!, _chainSfx!, volumeDb: -7f);
    }

    /// <summary>充能撞钉触发：短促上扬充能音。</summary>
    public void PlayCharge(AudioStreamPlayer? player)
    {
        if (!CanPlay(player))
            return;

        EnsureInitialized();
        PlayStream(player!, _chargeSfx!, volumeDb: -8f);
    }

    /// <summary>C-Count 增长：轻量计数滴答。</summary>
    public void PlayCCount(AudioStreamPlayer? player)
    {
        if (!CanPlay(player))
            return;

        EnsureInitialized();
        PlayStream(player!, _ccountSfx!, volumeDb: -9.5f);
    }

    /// <summary>Balatro 风格结算：Count 落位脆响。</summary>
    public void PlaySettlementChip(AudioStreamPlayer? player)
    {
        if (!CanPlay(player))
            return;

        EnsureInitialized();
        PlayStream(player!, _settleChipSfx!, volumeDb: -5.5f);
    }

    /// <summary>Balatro 风格结算：× 攻击力高音脆响。</summary>
    public void PlaySettlementMult(AudioStreamPlayer? player)
    {
        if (!CanPlay(player))
            return;

        EnsureInitialized();
        PlayStream(player!, _settleMultSfx!, volumeDb: -5.0f);
    }

    /// <summary>Balatro 风格结算：最终总伤害合算爆发和弦。</summary>
    public void PlaySettlementResult(AudioStreamPlayer? player)
    {
        if (!CanPlay(player))
            return;

        EnsureInitialized();
        PlayStream(player!, _settleResultSfx!, volumeDb: -3.5f);
    }

    private static bool CanPlay(AudioStreamPlayer? player)
    {
        if (player is null || !GodotObject.IsInstanceValid(player) || !player.IsInsideTree())
            return false;

        // 无头 / Dummy 音频驱动下直接静默跳过，避免无意义的缓冲生成。
        return !string.Equals(AudioServer.GetDriverName(), "Dummy", StringComparison.OrdinalIgnoreCase);
    }

    private static void PlayStream(AudioStreamPlayer player, AudioStreamWav stream, float volumeDb)
    {
        // AudioStreamPlayer 重新赋值 Stream 会停掉所有正在播放的声音，max_polyphony 只在同一条
        // 流上生效；因此统一在播放器上常驻一条 AudioStreamPolyphonic，再把每个音效作为独立声部
        // 交给它混音，避免连击 / 结算音效互相截断（同 SoundManager 的多声部意图）。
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
            playback.PlayStream(stream, volumeDb: volumeDb);
    }

    private static void EnsureInitialized()
    {
        if (_pegChimes is not null)
            return;

        _pegChimes = new AudioStreamWav[PentatonicHz.Length];
        for (var i = 0; i < PentatonicHz.Length; i++)
            _pegChimes[i] = BuildPegChime(PentatonicHz[i], harmonicGain: 0.26f + i * 0.02f);

        _launchSfx = BuildSweep(startHz: 240f, endHz: 680f, durationSec: 0.11f, amplitude: 0.42f);
        _wallSfx = BuildWallTap();
        _mergeSfx = BuildMergeChord();
        _exitSfx = BuildSweep(startHz: 460f, endHz: 210f, durationSec: 0.12f, amplitude: 0.28f);
        _stuckSfx = BuildSweep(startHz: 640f, endHz: 320f, durationSec: 0.16f, amplitude: 0.30f);
        _bombSfx = BuildSweep(startHz: 180f, endHz: 48f, durationSec: 0.30f, amplitude: 0.62f);
        _laserSfx = BuildSweep(startHz: 1600f, endHz: 320f, durationSec: 0.14f, amplitude: 0.36f);
        _chainSfx = BuildSweep(startHz: 720f, endHz: 1660f, durationSec: 0.18f, amplitude: 0.34f);
        _chargeSfx = BuildSweep(startHz: 380f, endHz: 980f, durationSec: 0.13f, amplitude: 0.34f);
        _ccountSfx = BuildPegChime(1318.51f, harmonicGain: 0.22f);
        _settleChipSfx = BuildPegChime(659.25f, harmonicGain: 0.34f);
        _settleMultSfx = BuildPegChime(987.77f, harmonicGain: 0.40f);
        _settleResultSfx = BuildSettlementChord();
    }

    private static AudioStreamWav BuildPegChime(float freqHz, float harmonicGain)
    {
        const float duration = 0.15f;
        var count = (int)(SampleRate * duration);
        var pcm = new byte[count * 2];
        for (var i = 0; i < count; i++)
        {
            var t = i / (float)SampleRate;
            // 极快起音 + 清脆弹性衰减（像敲击饱满卷心菜/木琴弹珠钉）。
            var attack = MathF.Min(1f, t / 0.003f);
            var env = attack * MathF.Exp(-t * 24f);
            var punchEnv = MathF.Exp(-t * 140f);
            var freq = freqHz * (1f + 0.09f * punchEnv);
            var sample =
                MathF.Sin(MathF.Tau * freq * t) * 0.72f +
                MathF.Sin(MathF.Tau * freq * 2.0f * t) * harmonicGain +
                MathF.Sin(MathF.Tau * freq * 3.0f * t) * 0.10f * punchEnv;
            WriteSample(pcm, i, sample * env * 0.52f);
        }

        return CreateWav(pcm);
    }

    private static AudioStreamWav BuildSweep(float startHz, float endHz, float durationSec, float amplitude)
    {
        var count = (int)(SampleRate * durationSec);
        var pcm = new byte[count * 2];
        var phase = 0f;
        for (var i = 0; i < count; i++)
        {
            var t = i / (float)SampleRate;
            var progress = t / durationSec;
            var freq = Mathf.Lerp(startHz, endHz, 1f - (1f - progress) * (1f - progress));
            phase += MathF.Tau * freq / SampleRate;
            var env = MathF.Min(1f, t / 0.004f) * MathF.Exp(-progress * 3.6f);
            var sample = MathF.Sin(phase) * 0.8f + MathF.Sin(phase * 2f) * 0.2f;
            WriteSample(pcm, i, sample * env * amplitude);
        }

        return CreateWav(pcm);
    }

    private static AudioStreamWav BuildWallTap()
    {
        const float duration = 0.055f;
        var count = (int)(SampleRate * duration);
        var pcm = new byte[count * 2];
        for (var i = 0; i < count; i++)
        {
            var t = i / (float)SampleRate;
            var env = MathF.Exp(-t * 85f);
            var sample = MathF.Sin(MathF.Tau * 320f * t) * 0.65f + MathF.Sin(MathF.Tau * 890f * t) * 0.35f;
            WriteSample(pcm, i, sample * env * 0.45f);
        }

        return CreateWav(pcm);
    }

    private static AudioStreamWav BuildMergeChord()
    {
        const float duration = 0.32f;
        var count = (int)(SampleRate * duration);
        var pcm = new byte[count * 2];
        ReadOnlySpan<float> notes = [523.25f, 659.25f, 783.99f, 1046.50f];
        for (var i = 0; i < count; i++)
        {
            var t = i / (float)SampleRate;
            var sum = 0f;
            for (var n = 0; n < notes.Length; n++)
            {
                var delay = n * 0.032f;
                if (t < delay)
                    continue;
                var lt = t - delay;
                var env = MathF.Min(1f, lt / 0.004f) * MathF.Exp(-lt * 11f);
                sum += MathF.Sin(MathF.Tau * notes[n] * lt) * env * 0.24f;
            }

            WriteSample(pcm, i, sum);
        }

        return CreateWav(pcm);
    }

    private static AudioStreamWav BuildSettlementChord()
    {
        const float duration = 0.46f;
        var count = (int)(SampleRate * duration);
        var pcm = new byte[count * 2];
        ReadOnlySpan<float> notes = [523.25f, 659.25f, 783.99f, 1046.50f, 1318.51f];
        for (var i = 0; i < count; i++)
        {
            var t = i / (float)SampleRate;
            // 低频砸落脉冲 + 亮丽大三和弦琶音，营造 Balatro 结算定格感。
            var punchEnv = MathF.Exp(-t * 36f);
            var punch = MathF.Sin(MathF.Tau * Mathf.Lerp(170f, 72f, MathF.Min(1f, t * 14f)) * t) * punchEnv * 0.36f;
            var sum = punch;
            for (var n = 0; n < notes.Length; n++)
            {
                var delay = n * 0.022f;
                if (t < delay)
                    continue;
                var lt = t - delay;
                var env = MathF.Min(1f, lt / 0.004f) * MathF.Exp(-lt * 7.8f);
                sum += (MathF.Sin(MathF.Tau * notes[n] * lt) * 0.78f +
                    MathF.Sin(MathF.Tau * notes[n] * 2f * lt) * 0.22f) * env * 0.20f;
            }

            WriteSample(pcm, i, sum);
        }

        return CreateWav(pcm);
    }

    private static void WriteSample(byte[] pcm, int index, float value)
    {
        var clamped = Math.Clamp(value, -1f, 1f);
        var sample = (short)(clamped * 32767f);
        var offset = index * 2;
        pcm[offset] = (byte)(sample & 0xFF);
        pcm[offset + 1] = (byte)((sample >> 8) & 0xFF);
    }

    private static AudioStreamWav CreateWav(byte[] pcm) => new()
    {
        Format = AudioStreamWav.FormatEnum.Format16Bits,
        MixRate = SampleRate,
        Stereo = false,
        Data = pcm,
    };
}