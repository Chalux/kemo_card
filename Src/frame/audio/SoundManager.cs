using System;
using System.Collections.Generic;
using Godot;
using KemoCard.Frame.Logging;

namespace KemoCard.Frame.Audio;

public partial class SoundManager : Node, ISoundService
{
    public const int SfxPoolSize = 8;
    public const int MaxCacheSize = 50;
    public const float MuteFadeSeconds = 0.5f;

    private readonly string _busLayoutHint;
    private readonly AudioStreamPlayer _bgm;
    private readonly AudioStreamPlayer _ambient;
    private readonly AudioStreamPlayer _cuePlayer;
    private IAudioCueSynth? _cueSynth;
    private readonly List<AudioStreamPlayer> _sfxPool = new();
    private readonly Dictionary<string, AudioStream> _cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LinkedListNode<string>> _cacheNodes = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _cacheOrder = new();
    private readonly Dictionary<int, Tween> _busFadeTweens = new();
    private readonly int[] _volumePercent;
    public AudioBusRegistry Buses { get; }
    private int _muteFlag;
    private bool _muteInitialized;

    public SoundManager() : this(null)
    {
    }

    public SoundManager(IAudioCueSynth? cueSynth, AudioBusRegistry? buses = null, string? busLayoutHint = null)
    {
        Buses = buses ?? AudioBusRegistry.Default;
        _busLayoutHint = string.IsNullOrWhiteSpace(busLayoutHint) ? "项目音频总线布局" : busLayoutHint;
        _volumePercent = new int[Buses.All.Count];
        Array.Fill(_volumePercent, AudioSettingKeys.DefaultVolumePercent);
        _cueSynth = cueSynth;
        // 暂停菜单里也允许完成静音淡入淡出，避免被 SceneTree 暂停冻结。
        ProcessMode = ProcessModeEnum.Always;

        // 在进树前创建子播放器，避免 AddChild 后立刻 Apply Settings 时 _Ready 尚未执行
        _bgm = CreatePlayer("BgmPlayer", Buses.All[Buses.Music].Name);
        _ambient = CreatePlayer("AmbientPlayer", Buses.All[Buses.Music].Name);
        _cuePlayer = CreatePlayer("CuePlayer", Buses.All[Buses.Effects].Name);
        for (var i = 0; i < SfxPoolSize; i++)
        {
            _sfxPool.Add(CreatePlayer($"SfxPlayer_{i}", Buses.All[Buses.Effects].Name));
        }
    }

    #region Playback

    public void PlayBgm(string resourcePath) => PlayOn(_bgm, resourcePath);

    public void StopBgm() => _bgm.Stop();

    public void PlayAmbient(string resourcePath) => PlayOn(_ambient, resourcePath);

    public void StopAmbient() => _ambient.Stop();

    public void PlaySfx(string resourcePath)
    {
        if (string.IsNullOrWhiteSpace(resourcePath))
        {
            AppLog.Warning("PlaySfx 路径为空", "Sound");
            return;
        }

        var stream = TryLoadStream(resourcePath);
        if (stream == null)
        {
            return;
        }

        var player = FindSfxPlayer();
        player.Stream = stream;
        // 短音效由效果总线静音，不跟随音乐的暂停状态。
        player.Play();
    }

    public void PlayCue(string cueId, float pitchScale = 1f, float volumeDb = 0f) =>
        _cueSynth?.Play(_cuePlayer, cueId, pitchScale, volumeDb);

    private void PlayOn(AudioStreamPlayer player, string resourcePath)
    {
        if (string.IsNullOrWhiteSpace(resourcePath))
        {
            AppLog.Warning("音频路径为空", "Sound");
            return;
        }

        var stream = TryLoadStream(resourcePath);
        if (stream == null)
        {
            return;
        }

        player.Stream = stream;
        player.Play();
        // Godot 4 的 Play() 会清除 StreamPaused：静音态下切换曲目后必须立即重新同步暂停态。
        player.StreamPaused = IsMuted(Buses.Music);
    }

    private AudioStreamPlayer FindSfxPlayer()
    {
        AudioStreamPlayer? idle = null;
        AudioStreamPlayer? oldest = null;
        var oldestPos = -1.0;

        foreach (var p in _sfxPool)
        {
            if (!p.Playing)
            {
                idle = p;
                break;
            }

            var pos = p.GetPlaybackPosition();
            if (pos >= oldestPos)
            {
                oldestPos = pos;
                oldest = p;
            }
        }

        return idle ?? oldest ?? _sfxPool[0];
    }

    #endregion

    #region VolumeMute

    public void SetBusVolumePercent(int busIndex, int volumePercent)
    {
        if (busIndex < 0 || busIndex >= Buses.All.Count)
        {
            AppLog.Warning($"非法总线索引: {busIndex}", "Sound");
            return;
        }

        var clamped = Math.Clamp(volumePercent, 0, 100);
        _volumePercent[busIndex] = clamped;

        var engineBus = ResolveEngineBus(busIndex);
        if (engineBus < 0)
        {
            // 总线布局没生效（引擎只有 Master）时只记录设置值并告警，
            // 不能把越界索引传给引擎，否则 AudioServer 会直接报原生越界错误。
            AppLog.Warning(
                $"总线 {busIndex}（{Buses.All[busIndex].Name}）在引擎中不存在（当前 {AudioServer.BusCount} 条），"
                + $"音量仅记录未应用；请检查 {_busLayoutHint}",
                "Sound");
            return;
        }

        if (IsMuted(busIndex))
        {
            // 静音中只记录音量，取消静音时再应用；若正处于淡出，让淡出继续走完。
            return;
        }

        // 淡入/淡出途中调整音量：终止旧的淡入 Tween，立即对齐新目标，避免下一帧被旧目标覆盖。
        KillBusFade(busIndex);
        AudioServer.SetBusVolumeLinear(engineBus, clamped / 100f);
    }

    public int GetBusVolumePercent(int busIndex)
    {
        if (busIndex < 0 || busIndex >= Buses.All.Count)
        {
            AppLog.Warning($"非法总线索引: {busIndex}", "Sound");
            return 100;
        }

        return _volumePercent[busIndex];
    }

    public void SetMuteFlag(int muteFlag)
    {
        muteFlag &= Buses.MuteMask;
        // 首次（启动装配）且尚无播放器发声时直接落到目标状态：不能解除旧静音再从满音量淡出 0.5s，
        // 否则已保存为静音的玩家启动瞬间会先听到半秒声音。
        if (!_muteInitialized)
        {
            _muteInitialized = true;
            if (!AnyPlayerPlaying())
            {
                _muteFlag = muteFlag;
                KillAllBusFades();
                ApplyMuteFlagsImmediate();
                ApplyStreamPausedFromFlags();
                return;
            }
        }

        var flip = _muteFlag ^ muteFlag;
        _muteFlag = muteFlag;

        if (flip == 0)
        {
            KillAllBusFades();
            ApplyMuteFlagsImmediate();
            ApplyStreamPausedFromFlags();
            return;
        }

        // 取消静音时立即恢复音频流，再淡入，避免淡入期间 BGM/环境音仍处于 StreamPaused。
        // 进入静音时不在开头暂停，等淡出结束回调再暂停（否则淡出会在已暂停的播放器上进行）。
        if (!IsMuted(Buses.Music))
        {
            ApplyStreamPausedFromFlags();
        }

        for (var bus = 0; bus < Buses.All.Count; bus++)
        {
            var engineBus = ResolveEngineBus(bus);
            if (engineBus < 0)
            {
                continue;
            }

            if ((flip & (1 << bus)) == 0)
            {
                // 未翻转总线不要打断仍在进行的淡入/淡出。
                if (!_busFadeTweens.ContainsKey(bus))
                {
                    ApplyBusImmediate(bus, engineBus);
                }

                continue;
            }

            BeginBusFade(bus, engineBus);
        }

        // 引擎缺少音乐总线时淡出回调不会执行，仍按逻辑标志收敛播放器暂停状态。
        if ((flip & (1 << Buses.Music)) != 0 && ResolveEngineBus(Buses.Music) < 0)
        {
            ApplyStreamPausedFromFlags();
        }
    }

    public int GetMuteFlag() => _muteFlag;

    private void ApplyMuteFlagsImmediate()
    {
        for (var bus = 0; bus < Buses.All.Count; bus++)
        {
            var engineBus = ResolveEngineBus(bus);
            if (engineBus < 0)
            {
                continue;
            }

            ApplyBusImmediate(bus, engineBus);
        }
    }

    private void ApplyBusImmediate(int logicalBus, int engineBus)
    {
        var muted = IsMuted(logicalBus);
        AudioServer.SetBusMute(engineBus, muted);
        // 静音时把线性音量归零（静音状态下不可闻），这样下次取消静音会从 0 开始淡入，
        // 而不是从旧的满音量直接跳变。
        AudioServer.SetBusVolumeLinear(engineBus, muted ? 0f : _volumePercent[logicalBus] / 100f);
    }

    private void BeginBusFade(int logicalBus, int engineBus)
    {
        KillBusFade(logicalBus);

        if (!IsInsideTree())
        {
            // 未进树无法 CreateTween，直接落到目标状态。
            ApplyBusImmediate(logicalBus, engineBus);
            if (logicalBus == Buses.Music)
            {
                ApplyStreamPausedFromFlags();
            }
            return;
        }

        var muted = IsMuted(logicalBus);
        var currentLinear = AudioServer.GetBusVolumeLinear(engineBus);
        var targetLinear = muted ? 0f : _volumePercent[logicalBus] / 100f;
        if (Mathf.IsEqualApprox(currentLinear, targetLinear))
        {
            ApplyBusImmediate(logicalBus, engineBus);
            if (logicalBus == Buses.Music)
            {
                ApplyStreamPausedFromFlags();
            }
            return;
        }

        // 淡出期间保持总线未静音，结束时再静音；取消静音则从当前实际音量淡入。
        AudioServer.SetBusMute(engineBus, false);
        var tween = CreateTween();
        if (tween is null)
        {
            ApplyBusImmediate(logicalBus, engineBus);
            if (logicalBus == Buses.Music)
            {
                ApplyStreamPausedFromFlags();
            }
            return;
        }

        tween.SetPauseMode(Tween.TweenPauseMode.Process);
        _busFadeTweens[logicalBus] = tween;
        tween.TweenMethod(
            Callable.From((float v) => AudioServer.SetBusVolumeLinear(engineBus, v)),
            currentLinear,
            targetLinear,
            MuteFadeSeconds);
        tween.TweenCallback(Callable.From(() => FinishBusFade(logicalBus, engineBus)));
    }

    private void FinishBusFade(int logicalBus, int engineBus)
    {
        _busFadeTweens.Remove(logicalBus);
        ApplyBusImmediate(logicalBus, engineBus);
        // 仅在 Sound 总线本身完成（或其未在淡出中）时更新流暂停状态，避免 Sfx/Master 提前截断 Sound 淡出。
        if (logicalBus == Buses.Music || !_busFadeTweens.ContainsKey(Buses.Music))
        {
            ApplyStreamPausedFromFlags();
        }
    }

    private void KillBusFade(int logicalBus)
    {
        if (_busFadeTweens.Remove(logicalBus, out var tween) && GodotObject.IsInstanceValid(tween))
        {
            tween.Kill();
        }
    }

    private void KillAllBusFades()
    {
        foreach (var tween in _busFadeTweens.Values)
        {
            if (GodotObject.IsInstanceValid(tween))
            {
                tween.Kill();
            }
        }

        _busFadeTweens.Clear();
    }

    private void ApplyStreamPausedFromFlags()
    {
        var soundMuted = IsMuted(Buses.Music);
        _bgm.StreamPaused = soundMuted;
        _ambient.StreamPaused = soundMuted;
    }

    private bool AnyPlayerPlaying()
    {
        if (_bgm.Playing || _ambient.Playing || _cuePlayer.Playing)
        {
            return true;
        }

        foreach (var player in _sfxPool)
        {
            if (player.Playing)
            {
                return true;
            }
        }

        return false;
    }

    private bool IsMuted(int busIndex) => (_muteFlag & (1 << busIndex)) != 0;

    /// <summary>逻辑总线 → 引擎总线索引；总线布局缺失时返回 -1（调用方收敛处理）。</summary>
    private int ResolveEngineBus(int busIndex) =>
        AudioServer.GetBusIndex(Buses.All[busIndex].Name);

    #endregion

    #region Cache

    public void ClearCache()
    {
        _cache.Clear();
        _cacheNodes.Clear();
        _cacheOrder.Clear();
        _cueSynth?.Clear();
    }

    private AudioStreamPlayer CreatePlayer(string name, string bus)
    {
        var player = new AudioStreamPlayer { Name = name, Bus = bus };
        AddChild(player);
        return player;
    }

    private AudioStream? TryLoadStream(string resourcePath)
    {
        if (_cache.TryGetValue(resourcePath, out var cached))
        {
            if (_cacheNodes.TryGetValue(resourcePath, out var node))
            {
                _cacheOrder.Remove(node);
                _cacheOrder.AddLast(node);
            }

            return cached;
        }

        if (!ResourceLoader.Exists(resourcePath))
        {
            AppLog.Warning($"音频资源不存在: {resourcePath}", "Sound");
            return null;
        }

        var stream = ResourceLoader.Load<AudioStream>(resourcePath);
        if (stream == null)
        {
            AppLog.Warning($"音频资源加载失败: {resourcePath}", "Sound");
            return null;
        }

        if (_cache.Count >= MaxCacheSize && _cacheOrder.First is { } oldestNode)
        {
            var oldest = oldestNode.Value;
            _cacheOrder.RemoveFirst();
            _cache.Remove(oldest);
            _cacheNodes.Remove(oldest);
        }

        _cache[resourcePath] = stream;
        var addedNode = _cacheOrder.AddLast(resourcePath);
        _cacheNodes[resourcePath] = addedNode;
        return stream;
    }

    #endregion

    public override void _ExitTree()
    {
        KillAllBusFades();
        _bgm.Stop();
        _ambient.Stop();
        _cuePlayer.Stop();
        foreach (var player in _sfxPool)
        {
            player.Stop();
        }
        ClearCache();
        Sound.ResetIfCurrent(this);
        base._ExitTree();
    }
}