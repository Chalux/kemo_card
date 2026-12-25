using KemoCard.Mod.Combat.Marble;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 弹珠盘面的纯视觉表现状态机（与 Godot 渲染和物理模拟解耦）：
/// 维护撞钉弹性形变与热度、弹珠丝滑拖尾与碰撞挤压、冲击波环、方向性火花/星芒粒子、
/// 墙面能量波纹、合并限流的加分飘字、5 档连击热度与分级盘面微震，
/// 以及爆弹爆炸与镭射光束这两类覆盖整块盘面的大招表现。
/// 所有特效集合均带硬上限，20 球高频碰撞与 2× 倍速下保持稳定帧率，绝不影响物理确定性。
/// </summary>
public sealed class MarbleBoardFx
{
    public const int MaxTrailPoints = 14;
    public const int MaxShockwaves = 40;
    public const int MaxSparks = 160;
    public const int MaxPopups = 24;
    public const int MaxWallPulses = 14;
    public const int MaxLasers = 8;
    public const int MaxChainArcs = 32;
    // 爆炸可持续 0.87s，链式引爆 1s 内可产生 7+ 个；上限按同时在场的最坏情况留足余量。
    public const int MaxBombs = 16;
    public const int MaxWaveAfterimages = 24;

    /// <summary>镭射光束从发射边扫到对边的时长；扫完之后才进入整体淡出。</summary>
    public const float LaserSweepDuration = 0.07f;

    private readonly Dictionary<string, PegFxState> _pegs = new(StringComparer.Ordinal);
    private readonly Dictionary<int, BallFxState> _balls = new();
    private readonly Dictionary<int, MarbleVec> _prevSpecialPos = new();
    private readonly List<ShockwaveFx> _shockwaves = new(MaxShockwaves);
    private readonly List<SparkFx> _sparks = new(MaxSparks);
    private readonly List<ScorePopupFx> _popups = new(MaxPopups);
    private readonly List<WallPulseFx> _wallPulses = new(MaxWallPulses);
    private readonly List<LaserFx> _lasers = new(MaxLasers);
    private readonly List<ChainArcFx> _chainArcs = new(MaxChainArcs);
    private readonly List<BombFx> _bombs = new(MaxBombs);
    private readonly List<WaveAfterimageFx> _waveAfterimages = new(MaxWaveAfterimages);
    private readonly Dictionary<int, WaveTrackState> _waveTrack = new();
    private readonly HashSet<int> _aliveBallScratch = [];
    private readonly List<int> _deadBallScratch = [];
    private readonly List<string> _deadPegScratch = [];
    private uint _visualRng = 0x9E3779B9u;
    private MarbleVec _lastHitPosition;
    private float _lastBoardWidth = 520f;

    public float Clock { get; private set; }
    public float AimAlpha { get; private set; }
    public float LauncherAngle { get; private set; } = MathF.PI * 0.5f;
    public float LauncherRecoil { get; private set; }
    public float MuzzleFlash { get; private set; }

    public int ComboCount { get; private set; }
    public float ComboPop { get; private set; }
    public float ComboFadeTimer { get; private set; }
    public float HeatLevel { get; private set; }

    public float ShakeIntensity { get; private set; }
    public float ShakeOffsetX { get; private set; }
    public float ShakeOffsetY { get; private set; }

    public float ScreenFlashAlpha { get; private set; }
    public int ScreenFlashTier { get; private set; }

    /// <summary>闪光是否用纯白（镭射等无档位效果）；false 时按 <see cref="ScreenFlashTier"/> 取档位色。</summary>
    public bool ScreenFlashWhite { get; private set; }

    public float BottomGatePulse { get; private set; }
    public float BottomGateX { get; private set; } = 0.5f;

    // ── 底盘能量涟漪（高额命中 / 合并 / 爆弹驱动 backdrop Shader） ──

    public float RippleX { get; private set; }
    public float RippleY { get; private set; }
    public float RippleRadius { get; private set; }
    public float RippleMaxRadius { get; private set; }
    public float RippleAge { get; private set; }
    public float RippleDuration { get; private set; }
    public MarbleColor RippleColor { get; private set; }

    public bool HasActiveRipple => RippleDuration > 0f && RippleAge < RippleDuration;

    public float RippleStrength
    {
        get
        {
            if (!HasActiveRipple)
                return 0f;
            var t = Math.Clamp(RippleAge / RippleDuration, 0f, 1f);
            return (1f - t) * (1f - t);
        }
    }

    /// <summary>跨区能量流光回调（CP 增长、充能触发、本发累加定格时触发）。</summary>
    public Action<MarbleEnergyOrbTrigger>? EnergyOrbTriggered { get; set; }

    // ── 单发伤害累加器（哥布林弹珠式：本发弹珠飞行期间的总得分滚动计数，落袋时「砸」一下定格） ──

    /// <summary>本发累计普攻得分目标值（逻辑真值，来自非粉色撞击 Gained 累加，保留小数）。</summary>
    public double TallyTarget { get; private set; }

    /// <summary>普攻滚动显示值（向目标值平滑追赶，制造数字飞涨感）。</summary>
    public float TallyDisplay { get; private set; }

    /// <summary>本发累计治疗得分目标值（逻辑真值，来自粉色撞击 Gained 累加，保留小数）。</summary>
    public double HealTallyTarget { get; private set; }

    /// <summary>治疗滚动显示值（向目标值平滑追赶）。</summary>
    public float HealTallyDisplay { get; private set; }

    /// <summary>本发命中次数。</summary>
    public int TallyHits { get; private set; }

    /// <summary>每次加分的冲击弹跳（1 → 0）。</summary>
    public float TallyPop { get; private set; }

    /// <summary>球全部离场时的「定格砸落」动画（1 → 0）。</summary>
    public float TallySlam { get; private set; }

    /// <summary>仍有球在飞、累加器处于计数中。</summary>
    public bool TallyLive { get; private set; }

    private float _tallyHold;

    /// <summary>累加器整体透明度（计数中恒为 1，定格后停留一会再淡出）。</summary>
    public float TallyAlpha => TallyLive ? 1f : Math.Clamp(_tallyHold / 0.45f, 0f, 1f);

    /// <summary>是否有任意单发累加数值可展示。</summary>
    public bool HasAnyTally => TallyTarget > 0d || HealTallyTarget > 0d;

    /// <summary>累加器档位：分值越高颜色越炽烈（0 青 → 4 彩虹）。</summary>
    public int TallyTier => TallyTarget switch
    {
        >= 80d => 4,
        >= 40d => 3,
        >= 18d => 2,
        >= 7d => 1,
        _ => 0,
    };

    // ── 顿帧（Hit-stop）：只放慢「实时 → 物理步」的推进速率，不改变任何物理结果 ──

    public const float HitStopTimeScale = 0.15f;
    private float _hitStopTimer;
    private float _hitStopCooldown;

    /// <summary>顿帧剩余时长（秒）。</summary>
    public float HitStopTimer => _hitStopTimer;

    /// <summary>物理推进时间缩放：顿帧期间降到 <see cref="HitStopTimeScale"/>，其余时间为 1。</summary>
    public float TimeScale => _hitStopTimer > 0f ? HitStopTimeScale : 1f;

    /// <summary>连击稀有度档位（0=N青 1=R绿 2=SR金 3=SSR粉 4=UR彩虹流光）。</summary>
    public int ComboTier => ResolveComboTier(ComboCount);

    public IReadOnlyList<ShockwaveFx> Shockwaves => _shockwaves;
    public IReadOnlyList<SparkFx> Sparks => _sparks;
    public IReadOnlyList<ScorePopupFx> Popups => _popups;
    public IReadOnlyList<WallPulseFx> WallPulses => _wallPulses;
    public IReadOnlyList<LaserFx> Lasers => _lasers;
    public IReadOnlyList<ChainArcFx> ChainArcs => _chainArcs;
    public IReadOnlyList<BombFx> Bombs => _bombs;
    public IReadOnlyList<WaveAfterimageFx> WaveAfterimages => _waveAfterimages;

    /// <summary>盘面仍有活跃特效需要逐帧重绘。</summary>
    public bool HasActiveEffects =>
        _shockwaves.Count > 0 ||
        _sparks.Count > 0 ||
        _popups.Count > 0 ||
        _wallPulses.Count > 0 ||
        _lasers.Count > 0 ||
        _chainArcs.Count > 0 ||
        _bombs.Count > 0 ||
        _waveAfterimages.Count > 0 ||
        LauncherRecoil > 0.004f ||
        MuzzleFlash > 0.004f ||
        ShakeIntensity > 0.05f ||
        ScreenFlashAlpha > 0.004f ||
        ComboPop > 0.004f ||
        BottomGatePulse > 0.004f ||
        HasActiveRipple ||
        HeatLevel > 0.01f ||
        TallyLive ||
        _tallyHold > 0f ||
        _hitStopTimer > 0f ||
        HasActivePegMotion();

    public static int ResolveComboTier(int combo) => combo switch
    {
        >= 15 => 4,
        >= 10 => 3,
        >= 6 => 2,
        >= 3 => 1,
        _ => 0,
    };

    public PegFxState? GetPegState(string pegId) =>
        _pegs.TryGetValue(pegId, out var state) ? state : null;

    public BallFxState? GetBallState(int ballId) =>
        _balls.TryGetValue(ballId, out var state) ? state : null;

    #region 外部事件输入

    public void Reset()
    {
        _pegs.Clear();
        _balls.Clear();
        _prevSpecialPos.Clear();
        _shockwaves.Clear();
        _sparks.Clear();
        _popups.Clear();
        _wallPulses.Clear();
        _lasers.Clear();
        _chainArcs.Clear();
        _bombs.Clear();
        _waveAfterimages.Clear();
        _waveTrack.Clear();
        LauncherRecoil = 0f;
        MuzzleFlash = 0f;
        ComboCount = 0;
        ComboPop = 0f;
        ComboFadeTimer = 0f;
        HeatLevel = 0f;
        ShakeIntensity = 0f;
        ShakeOffsetX = 0f;
        ShakeOffsetY = 0f;
        ScreenFlashAlpha = 0f;
        ScreenFlashTier = 0;
        ScreenFlashWhite = false;
        BottomGatePulse = 0f;
        RippleX = 0f;
        RippleY = 0f;
        RippleRadius = 0f;
        RippleMaxRadius = 0f;
        RippleAge = 0f;
        RippleDuration = 0f;
        RippleColor = MarbleColor.None;
        _lastHitPosition = default;
        TallyTarget = 0;
        TallyDisplay = 0f;
        HealTallyTarget = 0;
        HealTallyDisplay = 0f;
        TallyHits = 0;
        TallyPop = 0f;
        TallySlam = 0f;
        TallyLive = false;
        _tallyHold = 0f;
        _hitStopTimer = 0f;
        _hitStopCooldown = 0f;
    }

    /// <summary>记录玩家发射动作：炮口后坐力 + 出膛冲击波 + 扇形火花。</summary>
    public void TriggerLaunch(MarbleVec launchOrigin, float angleRadians, float ballRadius)
    {
        LauncherAngle = angleRadians;
        LauncherRecoil = 1f;
        MuzzleFlash = 1f;
        AddShake(1.6f);

        AddShockwave(new ShockwaveFx
        {
            X = launchOrigin.X,
            Y = launchOrigin.Y,
            StartRadius = MathF.Max(4f, ballRadius * 0.7f),
            EndRadius = ballRadius * 3.8f,
            Duration = 0.28f,
            Tier = 0,
            Thickness = 2.4f,
            IsDouble = false,
        });

        var baseDirX = MathF.Cos(angleRadians);
        var baseDirY = MathF.Sin(angleRadians);
        for (var i = 0; i < 10; i++)
        {
            var spread = (NextFloat() - 0.5f) * 0.95f;
            var angle = angleRadians + spread;
            var speed = 110f + NextFloat() * 190f;
            AddSpark(new SparkFx
            {
                X = launchOrigin.X + baseDirX * ballRadius * 0.7f,
                Y = launchOrigin.Y + baseDirY * ballRadius * 0.7f,
                Vx = MathF.Cos(angle) * speed,
                Vy = MathF.Sin(angle) * speed,
                Duration = 0.24f + NextFloat() * 0.16f,
                Size = 2.0f + NextFloat() * 2.4f,
                Tier = i % 3 == 0 ? 2 : 0,
                Gravity = 260f,
                IsStar = i % 2 == 0,
            });
        }
    }

    /// <summary>消费一个或多个物理步产出的表现事件。</summary>
    public void ConsumeEvents(IReadOnlyList<MarbleEvent> events, MarbleRuntime? runtime)
    {
        if (events.Count == 0)
            return;

        var config = runtime?.Config ?? MarblePhysicsConfig.Default;
        _lastBoardWidth = config.Width;
        for (var i = 0; i < events.Count; i++)
        {
            switch (events[i])
            {
                case MarblePegHitEvent hit:
                    HandlePegHit(hit, runtime);
                    break;
                case MarblePegScoredEvent scored when scored.TriggerKind != MarblePegScoreTriggerKind.Hit:
                    HandlePegEffectScore(scored, runtime);
                    break;
                case MarbleWallHitEvent wall:
                    HandleWallHit(wall);
                    break;
                case MarblePegMergedEvent merged:
                    HandlePegMerged(merged);
                    break;
                case MarbleBallLeftEvent left:
                    HandleBallLeft(left, config);
                    break;
                case MarbleBallStuckEvent stuck:
                    HandleBallStuck(stuck);
                    break;
                case MarbleBallExpiredEvent expired:
                    HandleBallExpired(expired);
                    break;
                case MarbleSpecialObjectSpawnedEvent spawned:
                    HandleSpecialObjectSpawned(spawned);
                    break;
                case MarbleSpecialObjectRemovedEvent removed:
                    HandleSpecialObjectRemoved(removed);
                    break;
                case MarbleBombExplodedEvent bomb:
                    HandleBombExploded(bomb, config);
                    break;
                case MarbleLaserFiredEvent laser:
                    HandleLaserFired(laser);
                    break;
                case MarbleChainTriggeredEvent chain:
                    HandleChainTriggered(chain, runtime);
                    break;
                case MarbleChargePegTriggeredEvent charge:
                    HandleChargePegTriggered(charge, runtime);
                    break;
                case MarbleWaveSpawnedEvent waveSpawned:
                    HandleWaveSpawned(waveSpawned);
                    break;
                case MarbleWaveBouncedEvent waveBounced:
                    HandleWaveBounced(waveBounced, config);
                    break;
                case MarbleWaveEndedEvent waveEnded:
                    HandleWaveEnded(waveEnded);
                    break;
                case MarbleCpGainedEvent:
                    // C-Count 数值由 CombatWin 直接刷新到每个角色的脚下；同时发射流光球连携提示。
                    if (_lastHitPosition.IsFinite)
                        EnergyOrbTriggered?.Invoke(new MarbleEnergyOrbTrigger(_lastHitPosition, MarbleColor.Yellow, ToCCount: true));
                    break;
            }
        }
    }

    private void HandlePegHit(MarblePegHitEvent hit, MarbleRuntime? runtime)
    {
        ComboCount++;
        ComboPop = 1f;
        ComboFadeTimer = 2.4f;
        var tier = ComboTier;
        var highGain = hit.Gained >= 6 || tier >= 2;
        HeatLevel = MathF.Min(1f, HeatLevel + 0.085f + tier * 0.025f);

        var peg = FindPeg(runtime, hit.PegId);
        var pegX = peg?.Position.X ?? hit.Position.X;
        var pegY = peg?.Position.Y ?? hit.Position.Y;
        var pegRadius = peg?.Radius ?? (runtime?.Config.PegRadius ?? 12f);
        var effectColor = hit.IsHeal ? MarbleColor.Pink : (peg?.Color ?? hit.PegColor);
        _lastHitPosition = hit.Position;

        // 撞钉弹性挤压与定向回弹。
        var pegState = GetOrCreatePeg(hit.PegId);
        pegState.HitCount++;
        pegState.Flash = 1f;
        pegState.Lit = 1f;
        pegState.Heat = MathF.Min(1.5f, pegState.Heat + 0.28f + tier * 0.06f);
        pegState.ScaleVelocity += 7.5f + MathF.Min(3.4f, tier * 0.85f);
        pegState.ScaleOffset = MathF.Max(pegState.ScaleOffset, 0.18f);

        // 单发累加器：新一发的首次命中重新开局，之后按普攻 / 治疗分流滚动累加。
        if (!TallyLive)
        {
            TallyTarget = 0d;
            TallyDisplay = 0f;
            HealTallyTarget = 0d;
            HealTallyDisplay = 0f;
            TallyHits = 0;
            TallySlam = 0f;
            TallyLive = true;
        }
        if (hit.IsHeal)
            HealTallyTarget = Math.Clamp(HealTallyTarget + hit.Gained, 0d, int.MaxValue);
        else
            TallyTarget = Math.Clamp(TallyTarget + hit.Gained, 0d, int.MaxValue);
        TallyHits++;
        TallyPop = 1f;
        _tallyHold = 0f;

        var dx = pegX - hit.Position.X;
        var dy = pegY - hit.Position.Y;
        var dist = MathF.Sqrt(dx * dx + dy * dy);
        var nx = dist > 1e-3f ? dx / dist : 0f;
        var ny = dist > 1e-3f ? dy / dist : 1f;
        var recoilPower = 48f + tier * 10f;
        pegState.VelX += nx * recoilPower;
        pegState.VelY += ny * recoilPower;

        // 弹珠受击微挤压（仅限弹珠本体命中；非弹珠飞行道具无活跃球实体）。
        if (hit.BallId >= 0)
        {
            var ballState = GetOrCreateBall(hit.BallId);
            ballState.Squash = 1f;
            ballState.SquashAngle = MathF.Atan2(-ny, -nx);
            ballState.GlowFlash = 1f;
        }

        // 派生命中只点亮目标，避免整排撞钉同时覆盖主特效。
        if (hit.SourceKind == MarblePegHitSourceKind.Ball)
        {
            var hitFxColor = hit.IsHeal
                ? MarbleColor.Pink
                : effectColor != MarbleColor.None
                    ? effectColor
                    : MarbleColor.Blue;
            AddShockwave(new ShockwaveFx
            {
                X = hit.Position.X,
                Y = hit.Position.Y,
                StartRadius = pegRadius,
                Duration = 0.12f,
                IsFlash = true,
                NormalX = -nx,
                NormalY = -ny,
                Color = hitFxColor,
            });
            if (highGain)
            {
                AddShockwave(new ShockwaveFx
                {
                    X = hit.Position.X,
                    Y = hit.Position.Y,
                    StartRadius = MathF.Max(4f, pegRadius * 0.75f),
                    EndRadius = pegRadius * (2.8f + MathF.Min(tier, 3) * 0.45f),
                    Duration = 0.22f,
                    Tier = tier,
                    Thickness = 2.0f,
                    IsDouble = tier >= 3,
                    Color = hitFxColor,
                });
                TriggerRipple(hit.Position.X, hit.Position.Y, MathF.Max(110f, pegRadius * 8.5f), 0.42f, hitFxColor);
            }
            for (var i = 0; i < (highGain ? 7 : 4); i++)
            {
                var angle = MathF.Atan2(-ny, -nx) + (NextFloat() - 0.5f) * 2.8f;
                var speed = 100f + NextFloat() * 170f;
                AddSpark(new SparkFx
                {
                    X = hit.Position.X,
                    Y = hit.Position.Y,
                    Vx = MathF.Cos(angle) * speed,
                    Vy = MathF.Sin(angle) * speed,
                    Duration = 0.15f + NextFloat() * 0.09f,
                    Size = 1.8f,
                    Gravity = 280f,
                    Color = hitFxColor,
                });
            }
        }

        // 加分飘字（高频密集命中时邻近合并，防止糊屏）。
        AddOrCoalescePopup(pegX, pegY - pegRadius * 0.85f, hit.Gained, tier, isMerge: false, effectColor, hit.IsHeal);

        // 分级微震与闪光（100bcards 阶梯式张力）。
        var shake = tier switch
        {
            >= 4 => 5.2f,
            3 => 3.8f,
            2 => 2.6f,
            1 => 1.9f,
            _ => 1.35f,
        };
        if (hit.Gained >= 6)
            shake += 0.9f;
        AddShake(shake);

        if (tier >= 3 || hit.Gained >= 8)
        {
            ScreenFlashAlpha = MathF.Max(ScreenFlashAlpha, tier >= 4 ? 0.34f : 0.2f);
            ScreenFlashTier = Math.Max(ScreenFlashTier, tier);
            ScreenFlashWhite = false;
        }

        // 顿帧：大额命中或高档连击的里程碑（每 5 连击）短暂放慢，强化「打中了」的重量感。
        if (hit.Gained >= 8)
            TriggerHitStop(0.06f);
        else if (tier >= 2 && ComboCount % 5 == 0)
            TriggerHitStop(0.045f);
    }

    /// <summary>非命中效果（如燃烧状态）触发的撞钉记分反馈：不触发球体挤压与定向撞击，只播闪光、飘字与累加。</summary>
    private void HandlePegEffectScore(MarblePegScoredEvent scored, MarbleRuntime? runtime)
    {
        var tier = ComboTier;
        var peg = FindPeg(runtime, scored.PegId);
        var pegX = peg?.Position.X ?? scored.Position.X;
        var pegY = peg?.Position.Y ?? scored.Position.Y;
        var pegRadius = peg?.Radius ?? (runtime?.Config.PegRadius ?? 12f);
        var effectColor = scored.IsHeal ? MarbleColor.Pink : (peg?.Color ?? scored.PegColor);

        var pegState = GetOrCreatePeg(scored.PegId);
        pegState.Flash = MathF.Max(pegState.Flash, 0.85f);
        pegState.Lit = MathF.Max(pegState.Lit, 0.85f);
        pegState.Heat = MathF.Min(1.5f, pegState.Heat + 0.22f);
        pegState.ScaleOffset = MathF.Max(pegState.ScaleOffset, 0.12f);

        if (!TallyLive)
        {
            TallyTarget = 0d;
            TallyDisplay = 0f;
            HealTallyTarget = 0d;
            HealTallyDisplay = 0f;
            TallyHits = 0;
            TallySlam = 0f;
            TallyLive = true;
        }
        if (scored.IsHeal)
            HealTallyTarget = Math.Clamp(HealTallyTarget + scored.Gained, 0d, int.MaxValue);
        else
            TallyTarget = Math.Clamp(TallyTarget + scored.Gained, 0d, int.MaxValue);
        TallyHits++;
        TallyPop = 1f;
        _tallyHold = 0f;

        AddOrCoalescePopup(pegX, pegY - pegRadius * 0.85f, scored.Gained, tier, isMerge: false, effectColor, scored.IsHeal);
    }

    private void HandleBombExploded(MarbleBombExplodedEvent bomb, MarblePhysicsConfig config)
    {
        var maxRadius = MathF.Sqrt(config.Width * config.Width + config.Height * config.Height);
        var radius = float.IsPositiveInfinity(bomb.EffectiveRadius)
            ? maxRadius
            : Math.Clamp(bomb.EffectiveRadius, 12f, maxRadius);
        var tier = (int)bomb.Size;

        // 爆炸本体使用独立图层，范围来自实际事件。
        AddBomb(new BombFx
        {
            X = bomb.Position.X,
            Y = bomb.Position.Y,
            Radius = radius,
            Duration = 0.62f + tier * 0.05f,
            Tier = tier,
        });

        // 向外飞散的碎片火花：给爆炸体积感，而不是只有一圈环。
        var sparkCount = 14 + tier * 5;
        for (var i = 0; i < sparkCount; i++)
        {
            var angle = (i / (float)sparkCount) * MathF.Tau + (NextFloat() - 0.5f) * 0.5f;
            var speed = radius * (1.6f + NextFloat() * 2.4f);
            AddSpark(new SparkFx
            {
                X = bomb.Position.X + MathF.Cos(angle) * radius * 0.12f,
                Y = bomb.Position.Y + MathF.Sin(angle) * radius * 0.12f,
                Vx = MathF.Cos(angle) * speed,
                Vy = MathF.Sin(angle) * speed,
                Duration = 0.34f + NextFloat() * 0.3f,
                Size = 3.0f + NextFloat() * (2.6f + tier * 0.5f),
                Gravity = 260f,
                Tier = Math.Min(tier, 4),
                IsStar = i % 2 == 0,
                Color = MarbleColor.Pink,
            });
        }

        ScreenFlashAlpha = MathF.Max(ScreenFlashAlpha, 0.55f + tier * 0.06f);
        ScreenFlashTier = Math.Max(ScreenFlashTier, Math.Min(tier + 1, 4));
        ScreenFlashWhite = false;
        TriggerRipple(bomb.Position.X, bomb.Position.Y, MathF.Max(radius * 1.45f, 160f), 0.58f, MarbleColor.Red);
        AddShake(2.6f + tier * 0.55f);
        TriggerHitStop(0.07f + tier * 0.012f);
    }

    private void HandleLaserFired(MarbleLaserFiredEvent laser)
    {
        var halfWidth = MarblePhysicsConfig.GetLaserHalfWidth(laser.Width);
        AddLaser(new LaserFx
        {
            StartX = laser.Start.X,
            StartY = laser.Start.Y,
            EndX = laser.End.X,
            EndY = laser.End.Y,
            HalfWidth = halfWidth,
            Color = laser.Color,
            Duration = 0.5f,
        });

        // 沿光束散落的能量火花：让镭射读成「扫过整块盘面」而不是一条静态线。
        var dx = laser.End.X - laser.Start.X;
        var dy = laser.End.Y - laser.Start.Y;
        var length = MathF.Sqrt(dx * dx + dy * dy);
        if (length > 1e-3f)
        {
            var ux = dx / length;
            var uy = dy / length;
            var spread = float.IsFinite(halfWidth) ? halfWidth : 40f;
            const int count = 12;
            for (var i = 0; i < count; i++)
            {
                var along = NextFloat() * length;
                var side = (NextFloat() - 0.5f) * 2f * spread;
                var speed = 60f + NextFloat() * 160f;
                var sideSign = NextFloat() < 0.5f ? -1f : 1f;
                AddSpark(new SparkFx
                {
                    X = laser.Start.X + ux * along - uy * side,
                    Y = laser.Start.Y + uy * along + ux * side,
                    Vx = (-uy * sideSign + ux * 0.5f) * speed,
                    Vy = (ux * sideSign + uy * 0.5f) * speed,
                    Duration = 0.28f + NextFloat() * 0.24f,
                    Size = 2.2f + NextFloat() * 2.2f,
                    Gravity = 60f,
                    Tier = 2,
                    IsStar = i % 3 == 0,
                    Color = laser.Color,
                    // 默认色（None）镭射必须是纯白：不能走 None → 档位金 的回退。
                    ForceWhite = laser.Color == MarbleColor.None,
                });
            }
        }

        var widthRatio = float.IsFinite(halfWidth) ? Math.Clamp(halfWidth / 110f, 0.2f, 1f) : 1f;
        ScreenFlashAlpha = MathF.Max(ScreenFlashAlpha, 0.18f + widthRatio * 0.22f);
        ScreenFlashWhite = true;
        AddShake(0.9f + widthRatio * 1.2f);
    }

    private void HandleChainTriggered(MarbleChainTriggeredEvent chain, MarbleRuntime? runtime)
    {
        var source = FindPeg(runtime, chain.SourcePegId);
        var sourceX = source?.Position.X;
        var sourceY = source?.Position.Y;
        if (sourceX is null || sourceY is null)
            return;

        var delay = 0f;
        foreach (var targetId in chain.TargetPegIds)
        {
            var target = FindPeg(runtime, targetId);
            if (target is null)
                continue;

            AddChainArc(new ChainArcFx
            {
                StartX = sourceX.Value,
                StartY = sourceY.Value,
                EndX = target.Position.X,
                EndY = target.Position.Y,
                Age = -delay,
                Duration = 0.26f,
            });
            delay = MathF.Min(0.15f, delay + 0.045f);
        }
    }

    private void HandleChargePegTriggered(MarbleChargePegTriggeredEvent charge, MarbleRuntime? runtime)
    {
        var peg = FindPeg(runtime, charge.PegId);
        if (peg is null)
            return;

        var state = GetOrCreatePeg(peg.Id);
        state.Flash = 1f;
        state.Lit = 1f;
        state.ChargePulse = 1f;
        EnergyOrbTriggered?.Invoke(new MarbleEnergyOrbTrigger(peg.Position, peg.Color, ToCCount: false));
    }

    private void HandleWallHit(MarbleWallHitEvent wall)
    {
        var intensity = Math.Clamp(wall.ImpactSpeed / 650f, 0.25f, 1f);
        AddWallPulse(new WallPulseFx
        {
            X = wall.Position.X,
            Y = wall.Position.Y,
            NormalX = wall.Normal.X,
            NormalY = wall.Normal.Y,
            Duration = 0.26f,
            Intensity = intensity,
        });

        var ballState = GetOrCreateBall(wall.BallId);
        ballState.Squash = MathF.Max(ballState.Squash, 0.65f * intensity);
        ballState.SquashAngle = MathF.Atan2(wall.Normal.Y, wall.Normal.X);

        var count = intensity > 0.55f ? 5 : 3;
        var baseAngle = MathF.Atan2(wall.Normal.Y, wall.Normal.X);
        for (var i = 0; i < count; i++)
        {
            var angle = baseAngle + (NextFloat() - 0.5f) * 1.45f;
            var speed = (65f + NextFloat() * 120f) * intensity;
            AddSpark(new SparkFx
            {
                X = wall.Position.X,
                Y = wall.Position.Y,
                Vx = MathF.Cos(angle) * speed,
                Vy = MathF.Sin(angle) * speed,
                Duration = 0.18f + NextFloat() * 0.14f,
                Size = 1.6f + NextFloat() * 1.6f,
                Tier = 0,
                Gravity = 260f,
                IsStar = false,
            });
        }

        if (intensity > 0.6f)
            AddShake(0.8f * intensity);
    }

    private void HandlePegMerged(MarblePegMergedEvent merged)
    {
        var pegState = GetOrCreatePeg(merged.ResultPegId);
        pegState.Flash = 1.25f;
        pegState.Heat = 1.35f;
        pegState.ScaleOffset = 0.35f;
        pegState.ScaleVelocity = 5.5f;

        AddShockwave(new ShockwaveFx
        {
            X = merged.Position.X,
            Y = merged.Position.Y,
            StartRadius = merged.Radius * 0.6f,
            EndRadius = merged.Radius * 4.4f,
            Duration = 0.45f,
            Tier = 4,
            Thickness = 3.4f,
            IsDouble = true,
            Color = merged.ResultColor,
        });

        for (var i = 0; i < 18; i++)
        {
            var angle = (i / 18f) * MathF.Tau + NextFloat() * 0.25f;
            var speed = 120f + NextFloat() * 180f;
            AddSpark(new SparkFx
            {
                X = merged.Position.X,
                Y = merged.Position.Y,
                Vx = MathF.Cos(angle) * speed,
                Vy = MathF.Sin(angle) * speed,
                Duration = 0.38f + NextFloat() * 0.25f,
                Size = 3.0f + NextFloat() * 2.8f,
                Tier = 4,
                Gravity = 220f,
                IsStar = true,
                Color = merged.ResultColor,
            });
        }

        AddOrCoalescePopup(merged.Position.X, merged.Position.Y - merged.Radius, merged.Points, tier: 4, isMerge: true, merged.ResultColor, isHeal: false);
        TriggerRipple(merged.Position.X, merged.Position.Y, MathF.Max(merged.Radius * 9f, 170f), 0.52f, merged.ResultColor);
        AddShake(5.5f);
        ScreenFlashAlpha = MathF.Max(ScreenFlashAlpha, 0.38f);
        ScreenFlashTier = 4;
        ScreenFlashWhite = false;
        TriggerHitStop(0.09f);
    }

    private void HandleBallLeft(MarbleBallLeftEvent left, MarblePhysicsConfig config)
    {
        if (_balls.TryGetValue(left.BallId, out var ballState) && ballState.Trail.Count > 0)
        {
            var last = ballState.Trail[^1];
            BottomGateX = config.Width > 0f ? Math.Clamp(last.X / config.Width, 0.05f, 0.95f) : 0.5f;
            BottomGatePulse = 1f;

            for (var i = 0; i < 6; i++)
            {
                var angle = -MathF.PI * 0.5f + (NextFloat() - 0.5f) * 1.3f;
                var speed = 55f + NextFloat() * 95f;
                AddSpark(new SparkFx
                {
                    X = Math.Clamp(last.X, 8f, config.Width - 8f),
                    Y = config.Height - 2f,
                    Vx = MathF.Cos(angle) * speed,
                    Vy = MathF.Sin(angle) * speed,
                    Duration = 0.28f + NextFloat() * 0.15f,
                    Size = 1.8f + NextFloat() * 2.0f,
                    Tier = Math.Min(ComboTier, 2),
                    Gravity = 120f,
                    IsStar = i % 2 == 0,
                });
            }
        }
        else
        {
            BottomGatePulse = MathF.Max(BottomGatePulse, 0.7f);
        }

        _balls.Remove(left.BallId);
    }

    /// <summary>生命周期耗尽：球在原地化作虚无光屑消散（不触发底部出口脉冲）。</summary>
    private void HandleBallExpired(MarbleBallExpiredEvent expired)
    {
        if (_balls.TryGetValue(expired.BallId, out var ballState) && ballState.Trail.Count > 0)
        {
            var last = ballState.Trail[^1];
            AddShockwave(new ShockwaveFx
            {
                X = last.X,
                Y = last.Y,
                StartRadius = 4f,
                EndRadius = 48f,
                Duration = 0.46f,
                Tier = 4,
                Thickness = 1.8f,
            });
            for (var i = 0; i < 9; i++)
            {
                var angle = NextFloat() * MathF.Tau;
                var speed = 40f + NextFloat() * 110f;
                AddSpark(new SparkFx
                {
                    X = last.X,
                    Y = last.Y,
                    Vx = MathF.Cos(angle) * speed,
                    Vy = MathF.Sin(angle) * speed - 30f,
                    Duration = 0.34f + NextFloat() * 0.22f,
                    Size = 1.8f + NextFloat() * 2.2f,
                    Tier = 4,
                    Gravity = -40f,
                    IsStar = i % 3 == 0,
                    Color = MarbleColor.None,
                });
            }
        }
        _balls.Remove(expired.BallId);
    }

    /// <summary>特殊碰撞物生成：父钉位置爆出环形冲击波与种子火花。</summary>
    private void HandleSpecialObjectSpawned(MarbleSpecialObjectSpawnedEvent spawned)
    {
        AddShockwave(new ShockwaveFx
        {
            X = spawned.Position.X,
            Y = spawned.Position.Y,
            StartRadius = spawned.Radius * 0.6f,
            EndRadius = spawned.Radius * 3.0f,
            Duration = 0.3f,
            Tier = 2,
            Thickness = 1.6f,
        });
        for (var i = 0; i < 4; i++)
        {
            var angle = NextFloat() * MathF.Tau;
            var speed = 35f + NextFloat() * 80f;
            AddSpark(new SparkFx
            {
                X = spawned.Position.X,
                Y = spawned.Position.Y,
                Vx = MathF.Cos(angle) * speed,
                Vy = MathF.Sin(angle) * speed,
                Duration = 0.3f + NextFloat() * 0.18f,
                Size = 1.6f + NextFloat() * 1.8f,
                Tier = 2,
                Gravity = 90f,
                IsStar = i % 2 == 0,
                Color = spawned.Color,
            });
        }
    }

    /// <summary>特殊碰撞物离场 / 消散：原地小冲击波与尾迹火花。</summary>
    private void HandleSpecialObjectRemoved(MarbleSpecialObjectRemovedEvent removed)
    {
        AddShockwave(new ShockwaveFx
        {
            X = removed.Position.X,
            Y = removed.Position.Y,
            StartRadius = 3f,
            EndRadius = 26f,
            Duration = 0.26f,
            Tier = 1,
            Thickness = 1.2f,
        });
        for (var i = 0; i < 3; i++)
        {
            var angle = NextFloat() * MathF.Tau;
            var speed = 25f + NextFloat() * 60f;
            AddSpark(new SparkFx
            {
                X = removed.Position.X,
                Y = removed.Position.Y,
                Vx = MathF.Cos(angle) * speed,
                Vy = MathF.Sin(angle) * speed,
                Duration = 0.22f + NextFloat() * 0.14f,
                Size = 1.4f + NextFloat() * 1.4f,
                Tier = 1,
                Gravity = 70f,
                IsStar = false,
            });
        }
    }

    private void HandleBallStuck(MarbleBallStuckEvent stuck)
    {
        if (_balls.TryGetValue(stuck.BallId, out var ballState) && ballState.Trail.Count > 0)
        {
            var last = ballState.Trail[^1];
            AddShockwave(new ShockwaveFx
            {
                X = last.X,
                Y = last.Y,
                StartRadius = 6f,
                EndRadius = 32f,
                Duration = 0.34f,
                Tier = 3,
                Thickness = 2f,
                IsDouble = false,
            });
            for (var i = 0; i < 10; i++)
            {
                var angle = (i / 10f) * MathF.Tau;
                var speed = 70f + NextFloat() * 90f;
                AddSpark(new SparkFx
                {
                    X = last.X,
                    Y = last.Y,
                    Vx = MathF.Cos(angle) * speed,
                    Vy = MathF.Sin(angle) * speed,
                    Duration = 0.3f,
                    Size = 2.2f,
                    Tier = 3,
                    Gravity = 80f,
                    IsStar = true,
                });
            }
        }

        _balls.Remove(stuck.BallId);
    }

    private void HandleWaveSpawned(MarbleWaveSpawnedEvent ev)
    {
        var tier = (int)ev.Size;
        _waveTrack[ev.WaveId] = new WaveTrackState
        {
            Origin = ev.Origin,
            Direction = ev.Direction,
            HalfAngleRadians = ev.HalfAngleRadians,
            SegmentTraveled = 0f,
            MaxDistance = ev.MaxDistance,
            Tier = tier,
        };

        var centerAngle = MathF.Atan2(ev.Direction.Y, ev.Direction.X);
        var sparkCount = 6 + tier * 2;
        for (var i = 0; i < sparkCount; i++)
        {
            var u = sparkCount <= 1 ? 0f : (i / (float)(sparkCount - 1) - 0.5f) * 2f;
            var angle = centerAngle + u * ev.HalfAngleRadians * 0.92f + (NextFloat() - 0.5f) * 0.14f;
            var speed = 135f + tier * 28f + NextFloat() * 145f;
            AddSpark(new SparkFx
            {
                X = ev.Origin.X + MathF.Cos(angle) * 6f,
                Y = ev.Origin.Y + MathF.Sin(angle) * 6f,
                Vx = MathF.Cos(angle) * speed,
                Vy = MathF.Sin(angle) * speed,
                Duration = 0.24f + NextFloat() * 0.16f,
                Size = 2.0f + NextFloat() * (1.5f + tier * 0.4f),
                Gravity = 190f,
                Tier = Math.Min(tier, 3),
                IsStar = false,
                ForceWhite = i % 2 == 0,
                Color = MarbleColor.Blue,
            });
        }

        AddShockwave(new ShockwaveFx
        {
            X = ev.Origin.X,
            Y = ev.Origin.Y,
            StartRadius = 5f,
            EndRadius = 24f + tier * 8f,
            Duration = 0.26f,
            Tier = Math.Min(tier, 2),
            Thickness = 2.2f + tier * 0.35f,
            Color = MarbleColor.Blue,
        });

        if (tier >= (int)EMarbleWaveSize.Large)
        {
            TriggerRipple(ev.Origin.X, ev.Origin.Y, 95f + tier * 25f, 0.36f, MarbleColor.Blue);
            AddShake(0.8f + tier * 0.25f);
        }
    }

    private void HandleWaveBounced(MarbleWaveBouncedEvent ev, MarblePhysicsConfig config)
    {
        var tier = 0;
        if (_waveTrack.TryGetValue(ev.WaveId, out var track))
        {
            tier = track.Tier;
            var preRadius = MathF.Max(track.SegmentTraveled, MarbleVec.Distance(track.Origin, ev.Position));
            AddWaveAfterimage(new WaveAfterimageFx
            {
                OriginX = track.Origin.X,
                OriginY = track.Origin.Y,
                DirX = track.Direction.X,
                DirY = track.Direction.Y,
                HalfAngleRadians = track.HalfAngleRadians,
                Radius = MathF.Max(10f, preRadius),
                BandThickness = ResolveWaveBandThickness(tier),
                Tier = tier,
                Duration = 0.22f,
                DriftSpeed = 20f,
                IsBounceSplash = true,
            });

            track.Origin = ev.Position;
            track.Direction = ev.NewDirection;
            track.SegmentTraveled = 0f;
        }

        var (nx, ny) = InferWaveWallNormal(ev.Position, config);
        AddWallPulse(new WallPulseFx
        {
            X = ev.Position.X,
            Y = ev.Position.Y,
            NormalX = nx,
            NormalY = ny,
            Duration = 0.28f,
            Intensity = 0.85f + tier * 0.1f,
        });

        AddShockwave(new ShockwaveFx
        {
            X = ev.Position.X,
            Y = ev.Position.Y,
            StartRadius = 4f,
            EndRadius = 26f + tier * 7f,
            Duration = 0.26f,
            Tier = Math.Min(tier + 1, 3),
            Thickness = 2.4f,
            NormalX = nx,
            NormalY = ny,
            Color = MarbleColor.Blue,
        });

        var reflectAngle = MathF.Atan2(ev.NewDirection.Y, ev.NewDirection.X);
        var sparkCount = 7 + tier * 2;
        for (var i = 0; i < sparkCount; i++)
        {
            var angle = reflectAngle + (NextFloat() - 0.5f) * 1.1f;
            var speed = 110f + NextFloat() * (165f + tier * 25f);
            AddSpark(new SparkFx
            {
                X = ev.Position.X + nx * 2f,
                Y = ev.Position.Y + ny * 2f,
                Vx = MathF.Cos(angle) * speed,
                Vy = MathF.Sin(angle) * speed,
                Duration = 0.22f + NextFloat() * 0.18f,
                Size = 1.9f + NextFloat() * 2.0f,
                Gravity = 220f,
                Tier = Math.Min(tier, 3),
                IsStar = false,
                ForceWhite = i % 3 == 0,
                Color = MarbleColor.Blue,
            });
        }
    }

    private void HandleWaveEnded(MarbleWaveEndedEvent ev)
    {
        if (!_waveTrack.Remove(ev.WaveId, out var track))
            return;

        var finalRadius = MathF.Max(14f, track.SegmentTraveled);
        AddWaveAfterimage(new WaveAfterimageFx
        {
            OriginX = track.Origin.X,
            OriginY = track.Origin.Y,
            DirX = track.Direction.X,
            DirY = track.Direction.Y,
            HalfAngleRadians = track.HalfAngleRadians,
            Radius = finalRadius,
            BandThickness = ResolveWaveBandThickness(track.Tier),
            Tier = track.Tier,
            Duration = 0.18f,
            DriftSpeed = 55f,
            IsBounceSplash = false,
        });

        var centerAngle = MathF.Atan2(track.Direction.Y, track.Direction.X);
        var mistCount = 4 + track.Tier;
        for (var i = 0; i < mistCount; i++)
        {
            var u = mistCount <= 1 ? 0f : (i / (float)(mistCount - 1) - 0.5f) * 2f;
            var angle = centerAngle + u * track.HalfAngleRadians * 0.85f;
            var px = track.Origin.X + MathF.Cos(angle) * finalRadius;
            var py = track.Origin.Y + MathF.Sin(angle) * finalRadius;
            var speed = 45f + NextFloat() * 75f;
            AddSpark(new SparkFx
            {
                X = px,
                Y = py,
                Vx = MathF.Cos(angle) * speed,
                Vy = MathF.Sin(angle) * speed,
                Duration = 0.2f + NextFloat() * 0.12f,
                Size = 1.6f + NextFloat() * 1.4f,
                Gravity = 120f,
                Tier = 0,
                IsStar = false,
                ForceWhite = i % 2 == 0,
                Color = MarbleColor.Blue,
            });
        }
    }

    internal static float ResolveWaveBandThickness(int tier) => 22f + tier * 6f;

    private static (float Nx, float Ny) InferWaveWallNormal(MarbleVec pos, MarblePhysicsConfig config)
    {
        if (pos.X <= 4f)
            return (1f, 0f);
        if (pos.X >= config.Width - 4f)
            return (-1f, 0f);
        if (pos.Y <= 4f)
            return (0f, 1f);
        return (0f, -1f);
    }

    #endregion

    #region 逐帧推进

    /// <summary>按渲染帧推进全部视觉动画与轨迹采样（不影响物理模拟）。</summary>
    public void Update(float delta, MarbleRuntime? runtime, bool isAiming, float? aimAngleRadians)
    {
        var dt = Math.Clamp(delta, 0f, 0.05f);
        Clock += dt;

        // 瞄准显隐与炮口平滑转向。
        var aimTarget = isAiming ? 1f : 0f;
        var aimRate = isAiming ? 16f : 12f;
        AimAlpha += (aimTarget - AimAlpha) * MathF.Min(1f, dt * aimRate);
        if (aimAngleRadians is { } targetAngle && float.IsFinite(targetAngle))
        {
            var diff = WrapAngle(targetAngle - LauncherAngle);
            LauncherAngle += diff * MathF.Min(1f, dt * 24f);
        }

        // 发射器后坐力与闪光衰减。
        LauncherRecoil = MathF.Max(0f, LauncherRecoil - dt * 5.2f);
        MuzzleFlash = MathF.Max(0f, MuzzleFlash - dt * 6.5f);
        ComboPop = MathF.Max(0f, ComboPop - dt * 4.5f);
        BottomGatePulse = MathF.Max(0f, BottomGatePulse - dt * 2.8f);
        ScreenFlashAlpha = MathF.Max(0f, ScreenFlashAlpha - dt * 1.9f);
        if (ScreenFlashAlpha <= 0f)
        {
            // 闪光结束后清档位，否则下一次无档位的闪白（镭射）会继承上一发的彩虹/档位色。
            ScreenFlashTier = 0;
            ScreenFlashWhite = false;
        }

        // 场上无活动体（弹珠或特殊碰撞物）时连击与热度缓慢冷却。
        if (runtime is not null)
            _lastBoardWidth = runtime.Config.Width;
        var hasActiveBodies = runtime?.HasActiveSimulationBodies == true;

        // 顿帧计时用真实时间推进（不受自身缩放影响）。
        _hitStopTimer = MathF.Max(0f, _hitStopTimer - dt);
        _hitStopCooldown = MathF.Max(0f, _hitStopCooldown - dt);

        UpdateTally(dt, hasActiveBodies);
        if (!hasActiveBodies)
        {
            if (ComboFadeTimer > 0f)
            {
                ComboFadeTimer -= dt;
                if (ComboFadeTimer <= 0f)
                    ComboCount = 0;
            }
            HeatLevel = MathF.Max(0f, HeatLevel - dt * 0.42f);
        }
        else
        {
            HeatLevel = MathF.Max(0f, HeatLevel - dt * 0.06f);
        }

        // 盘面分级微震（指数衰减 + 轻高频抖动）。
        if (ShakeIntensity > 0.04f)
        {
            ShakeIntensity *= MathF.Exp(-dt * 15f);
            var phase = Clock * 72f;
            ShakeOffsetX = MathF.Sin(phase) * ShakeIntensity * (0.65f + 0.35f * NextFloat());
            ShakeOffsetY = MathF.Cos(phase * 1.37f) * ShakeIntensity * (0.65f + 0.35f * NextFloat());
        }
        else
        {
            ShakeIntensity = 0f;
            ShakeOffsetX = 0f;
            ShakeOffsetY = 0f;
        }

        UpdatePegStates(dt, runtime, hasActiveBodies);
        UpdateBallTrails(dt, runtime);
        UpdateRipple(dt);
        UpdateShockwaves(dt);
        UpdateSparks(dt);
        UpdatePopups(dt);
        UpdateWallPulses(dt);
        UpdateLasers(dt);
        UpdateChainArcs(dt);
        UpdateBombs(dt);
        UpdateWaveAfterimages(dt, runtime);
    }

    private void UpdateTally(float dt, bool hasActiveBodies)
    {
        TallyPop = MathF.Max(0f, TallyPop - dt * 5.5f);
        TallySlam = MathF.Max(0f, TallySlam - dt * 2.6f);

        // 滚动计数：指数追赶 + 最低速度，保证大额跳分时数字「哗哗」往上涨。
        var target = (float)TallyTarget;
        var diff = target - TallyDisplay;
        if (diff > 0f)
        {
            var step = MathF.Max(diff * MathF.Min(1f, dt * 11f), dt * 24f);
            TallyDisplay = MathF.Min(target, TallyDisplay + step);
        }
        else
        {
            TallyDisplay = target;
        }

        var healTarget = (float)HealTallyTarget;
        var healDiff = healTarget - HealTallyDisplay;
        if (healDiff > 0f)
        {
            var healStep = MathF.Max(healDiff * MathF.Min(1f, dt * 11f), dt * 24f);
            HealTallyDisplay = MathF.Min(healTarget, HealTallyDisplay + healStep);
        }
        else
        {
            HealTallyDisplay = healTarget;
        }

        if (TallyLive)
        {
            if (!hasActiveBodies)
            {
                // 本发全部落袋：定格砸落，停留后淡出，并向统计栏发送能量流光。
                TallyLive = false;
                TallySlam = 1f;
                _tallyHold = 1.6f;
                var tallyOrigin = new MarbleVec(_lastBoardWidth * 0.5f, 48f);
                if (TallyTarget > 0d)
                    EnergyOrbTriggered?.Invoke(new MarbleEnergyOrbTrigger(tallyOrigin, MarbleColor.Yellow, ToCCount: false));
                if (HealTallyTarget > 0d)
                    EnergyOrbTriggered?.Invoke(new MarbleEnergyOrbTrigger(tallyOrigin, MarbleColor.Pink, ToCCount: false));
                if (TallyTarget + HealTallyTarget >= 18d)
                    AddShake(2.2f + TallyTier * 0.6f);
            }
        }
        else if (_tallyHold > 0f)
        {
            _tallyHold = MathF.Max(0f, _tallyHold - dt);
        }
    }

    private void TriggerHitStop(float seconds)
    {
        if (_hitStopCooldown > 0f)
            return;

        _hitStopTimer = MathF.Max(_hitStopTimer, seconds);
        _hitStopCooldown = seconds + 0.3f;
    }

    private void UpdatePegStates(float dt, MarbleRuntime? runtime, bool hasActiveBodies)
    {
        if (_pegs.Count == 0)
            return;

        _deadPegScratch.Clear();
        foreach (var (id, state) in _pegs)
        {
            // 阻尼弹簧缩放（弹性 Q 弹手感）。
            const float scaleStiffness = 260f;
            const float scaleDamping = 14f;
            var scaleAccel = -scaleStiffness * state.ScaleOffset - scaleDamping * state.ScaleVelocity;
            state.ScaleVelocity += scaleAccel * dt;
            state.ScaleOffset = Math.Clamp(state.ScaleOffset + state.ScaleVelocity * dt, -0.28f, 0.55f);

            // 撞击定向位移回弹。
            const float posStiffness = 320f;
            const float posDamping = 17f;
            state.VelX += (-posStiffness * state.OffsetX - posDamping * state.VelX) * dt;
            state.VelY += (-posStiffness * state.OffsetY - posDamping * state.VelY) * dt;
            state.OffsetX = Math.Clamp(state.OffsetX + state.VelX * dt, -6f, 6f);
            state.OffsetY = Math.Clamp(state.OffsetY + state.VelY * dt, -6f, 6f);

            state.ChargePulse = MathF.Max(0f, state.ChargePulse - dt * 3.5f);
            state.Flash = MathF.Max(0f, state.Flash - dt * 6.5f);
            state.Heat = MathF.Max(0f, state.Heat - dt * 0.14f);
            // 本发命中过的钉持续点亮，直到球全部离场后才熄灭（哥布林弹珠式「已击中」标记）。
            if (!hasActiveBodies)
                state.Lit = MathF.Max(0f, state.Lit - dt * 1.6f);

            if (runtime is not null && FindPeg(runtime, id) is null && state.Flash <= 0f && state.Heat <= 0f)
                _deadPegScratch.Add(id);
        }

        for (var i = 0; i < _deadPegScratch.Count; i++)
            _pegs.Remove(_deadPegScratch[i]);
    }

    #region 物理渲染插值快照

    /// <summary>在执行一次物理步之前记录当前活动体坐标，供顿帧与高刷屏线性插值渲染。</summary>
    public void CapturePreStepPositions(MarbleRuntime? runtime)
    {
        if (runtime is null)
            return;

        foreach (var ball in runtime.ActiveBalls)
        {
            var state = GetOrCreateBall(ball.Id);
            state.PrevPosition = ball.Position;
            state.HasPrevPosition = true;
        }

        _deadBallScratch.Clear();
        foreach (var id in _prevSpecialPos.Keys)
        {
            var alive = false;
            var specials = runtime.SpecialObjects;
            for (var i = 0; i < specials.Count; i++)
            {
                if (specials[i].Id == id)
                {
                    alive = true;
                    break;
                }
            }
            if (!alive)
                _deadBallScratch.Add(id);
        }
        for (var i = 0; i < _deadBallScratch.Count; i++)
            _prevSpecialPos.Remove(_deadBallScratch[i]);

        foreach (var special in runtime.SpecialObjects)
            _prevSpecialPos[special.Id] = special.Position;
    }

    /// <summary>获取弹珠在当前渲染帧的插值位置（首帧或大跨度瞬移时直接返回实际物理位置）。</summary>
    public MarbleVec GetInterpolatedBallPosition(MarbleBall ball, float alpha)
    {
        if (alpha >= 0.999f || !_balls.TryGetValue(ball.Id, out var state) || !state.HasPrevPosition)
            return ball.Position;

        var dx = ball.Position.X - state.PrevPosition.X;
        var dy = ball.Position.Y - state.PrevPosition.Y;
        var maxDist = MathF.Max(16f, ball.Radius * 8f);
        if (dx * dx + dy * dy > maxDist * maxDist)
            return ball.Position;

        var t = Math.Clamp(alpha, 0f, 1f);
        return new MarbleVec(
            state.PrevPosition.X + dx * t,
            state.PrevPosition.Y + dy * t);
    }

    /// <summary>获取特殊碰撞物在当前渲染帧的插值位置。</summary>
    public MarbleVec GetInterpolatedSpecialPosition(MarbleSpecialObject special, float alpha)
    {
        if (alpha >= 0.999f || !_prevSpecialPos.TryGetValue(special.Id, out var prev))
            return special.Position;

        var dx = special.Position.X - prev.X;
        var dy = special.Position.Y - prev.Y;
        var maxDist = MathF.Max(16f, special.Radius * 8f);
        if (dx * dx + dy * dy > maxDist * maxDist)
            return special.Position;

        var t = Math.Clamp(alpha, 0f, 1f);
        return new MarbleVec(prev.X + dx * t, prev.Y + dy * t);
    }

    private void TriggerRipple(float x, float y, float maxRadius, float duration, MarbleColor color)
    {
        RippleX = x;
        RippleY = y;
        RippleRadius = 0f;
        RippleMaxRadius = MathF.Max(20f, maxRadius);
        RippleAge = 0f;
        RippleDuration = MathF.Max(0.1f, duration);
        RippleColor = color;
    }

    private void UpdateRipple(float dt)
    {
        if (!HasActiveRipple)
            return;

        RippleAge += dt;
        if (RippleAge >= RippleDuration)
        {
            RippleAge = RippleDuration;
            RippleRadius = RippleMaxRadius;
            return;
        }

        var t = Math.Clamp(RippleAge / RippleDuration, 0f, 1f);
        var inv = 1f - t;
        RippleRadius = RippleMaxRadius * (1f - inv * inv * inv);
    }

    #endregion

    private void UpdateBallTrails(float dt, MarbleRuntime? runtime)
    {
        _aliveBallScratch.Clear();
        if (runtime is not null)
        {
            foreach (var ball in runtime.ActiveBalls)
            {
                _aliveBallScratch.Add(ball.Id);
                var state = GetOrCreateBall(ball.Id);
                if (!state.HasPrevPosition)
                {
                    state.PrevPosition = ball.Position;
                    state.HasPrevPosition = true;
                }
                state.Squash = MathF.Max(0f, state.Squash - dt * 7.5f);
                state.GlowFlash = MathF.Max(0f, state.GlowFlash - dt * 6f);

                var trail = state.Trail;
                if (trail.Count == 0 || MarbleVec.Distance(trail[^1], ball.Position) >= 1.5f)
                {
                    if (trail.Count >= MaxTrailPoints)
                        trail.RemoveAt(0);
                    trail.Add(ball.Position);
                }
                else if (trail.Count > 1 && ball.Velocity.LengthSquared < 900f)
                {
                    trail.RemoveAt(0);
                }
            }
        }

        _deadBallScratch.Clear();
        foreach (var id in _balls.Keys)
        {
            if (!_aliveBallScratch.Contains(id))
                _deadBallScratch.Add(id);
        }

        for (var i = 0; i < _deadBallScratch.Count; i++)
            _balls.Remove(_deadBallScratch[i]);
    }

    private void UpdateShockwaves(float dt)
    {
        for (var i = _shockwaves.Count - 1; i >= 0; i--)
        {
            var item = _shockwaves[i];
            item.Age += dt;
            if (item.Age >= item.Duration)
                _shockwaves.RemoveAt(i);
            else
                _shockwaves[i] = item;
        }
    }

    private void UpdateSparks(float dt)
    {
        for (var i = _sparks.Count - 1; i >= 0; i--)
        {
            var item = _sparks[i];
            item.Age += dt;
            if (item.Age >= item.Duration)
            {
                _sparks.RemoveAt(i);
                continue;
            }

            item.Vy += item.Gravity * dt;
            var drag = MathF.Exp(-dt * 2.8f);
            item.Vx *= drag;
            item.Vy *= drag;
            item.X += item.Vx * dt;
            item.Y += item.Vy * dt;
            _sparks[i] = item;
        }
    }

    private void UpdatePopups(float dt)
    {
        for (var i = _popups.Count - 1; i >= 0; i--)
        {
            var item = _popups[i];
            item.Age += dt;
            if (item.Age >= item.Duration)
            {
                _popups.RemoveAt(i);
                continue;
            }

            item.X += item.Vx * dt;
            item.Y += item.Vy * dt;
            item.Vx *= MathF.Exp(-dt * 4f);
            item.Vy *= MathF.Exp(-dt * 3.2f);
            _popups[i] = item;
        }
    }

    private void UpdateWallPulses(float dt)
    {
        for (var i = _wallPulses.Count - 1; i >= 0; i--)
        {
            var item = _wallPulses[i];
            item.Age += dt;
            if (item.Age >= item.Duration)
                _wallPulses.RemoveAt(i);
            else
                _wallPulses[i] = item;
        }
    }

    private void UpdateLasers(float dt)
    {
        for (var i = _lasers.Count - 1; i >= 0; i--)
        {
            var item = _lasers[i];
            item.Age += dt;
            if (item.Age >= item.Duration)
                _lasers.RemoveAt(i);
            else
                _lasers[i] = item;
        }
    }

    private void UpdateChainArcs(float dt)
    {
        for (var i = _chainArcs.Count - 1; i >= 0; i--)
        {
            var item = _chainArcs[i];
            item.Age += dt;
            if (item.Age >= item.Duration)
                _chainArcs.RemoveAt(i);
            else
                _chainArcs[i] = item;
        }
    }

    private void UpdateBombs(float dt)
    {
        for (var i = _bombs.Count - 1; i >= 0; i--)
        {
            var item = _bombs[i];
            item.Age += dt;
            if (item.Age >= item.Duration)
                _bombs.RemoveAt(i);
            else
                _bombs[i] = item;
        }
    }

    private void UpdateWaveAfterimages(float dt, MarbleRuntime? runtime)
    {
        for (var i = _waveAfterimages.Count - 1; i >= 0; i--)
        {
            var item = _waveAfterimages[i];
            item.Age += dt;
            item.Radius += item.DriftSpeed * dt;
            if (item.Age >= item.Duration)
                _waveAfterimages.RemoveAt(i);
            else
                _waveAfterimages[i] = item;
        }

        if (runtime is null)
            return;

        var active = runtime.ActiveWaves;
        for (var i = 0; i < active.Count; i++)
        {
            var w = active[i];
            if (_waveTrack.TryGetValue(w.Id, out var state))
            {
                state.Origin = w.Origin;
                state.Direction = w.Direction;
                state.HalfAngleRadians = w.HalfAngleRadians;
                state.SegmentTraveled = w.SegmentTraveled;
                state.MaxDistance = w.MaxDistance;
                state.Tier = (int)w.Size;
            }
            else
            {
                _waveTrack[w.Id] = new WaveTrackState
                {
                    Origin = w.Origin,
                    Direction = w.Direction,
                    HalfAngleRadians = w.HalfAngleRadians,
                    SegmentTraveled = w.SegmentTraveled,
                    MaxDistance = w.MaxDistance,
                    Tier = (int)w.Size,
                };
            }
        }
    }

    #endregion

    #region 辅助池化

    private PegFxState GetOrCreatePeg(string pegId)
    {
        if (!_pegs.TryGetValue(pegId, out var state))
        {
            state = new PegFxState();
            _pegs[pegId] = state;
        }

        return state;
    }

    private BallFxState GetOrCreateBall(int ballId)
    {
        if (!_balls.TryGetValue(ballId, out var state))
        {
            state = new BallFxState();
            _balls[ballId] = state;
        }

        return state;
    }

    private void AddShockwave(ShockwaveFx wave)
    {
        if (_shockwaves.Count >= MaxShockwaves)
            _shockwaves.RemoveAt(0);
        _shockwaves.Add(wave);
    }

    private void AddSpark(SparkFx spark)
    {
        if (_sparks.Count >= MaxSparks)
            _sparks.RemoveAt(0);
        _sparks.Add(spark);
    }

    private void AddWallPulse(WallPulseFx pulse)
    {
        if (_wallPulses.Count >= MaxWallPulses)
            _wallPulses.RemoveAt(0);
        _wallPulses.Add(pulse);
    }

    private void AddLaser(LaserFx laser)
    {
        if (_lasers.Count >= MaxLasers)
            _lasers.RemoveAt(0);
        _lasers.Add(laser);
    }

    private void AddChainArc(ChainArcFx arc)
    {
        if (_chainArcs.Count >= MaxChainArcs)
            _chainArcs.RemoveAt(0);
        _chainArcs.Add(arc);
    }

    private void AddBomb(BombFx bomb)
    {
        if (_bombs.Count >= MaxBombs)
            _bombs.RemoveAt(0);
        _bombs.Add(bomb);
    }

    private void AddWaveAfterimage(WaveAfterimageFx afterimage)
    {
        if (_waveAfterimages.Count >= MaxWaveAfterimages)
            _waveAfterimages.RemoveAt(0);
        _waveAfterimages.Add(afterimage);
    }

    private void AddOrCoalescePopup(float x, float y, double gained, int tier, bool isMerge, MarbleColor color, bool isHeal)
    {
        if (!isMerge)
        {
            for (var i = _popups.Count - 1; i >= 0; i--)
            {
                var existing = _popups[i];
                if (existing.IsMerge || existing.IsHeal != isHeal || existing.Age > 0.08f)
                    continue;
                var dx = existing.X - x;
                var dy = existing.Y - y;
                if (dx * dx + dy * dy <= 28f * 28f)
                {
                    existing.Value = Math.Clamp(existing.Value + gained, 0d, int.MaxValue);
                    existing.Tier = Math.Max(existing.Tier, tier);
                    existing.Age = 0f;
                    existing.Vy = -58f;
                    _popups[i] = existing;
                    return;
                }
            }
        }

        if (_popups.Count >= MaxPopups)
            _popups.RemoveAt(0);

        _popups.Add(new ScorePopupFx
        {
            X = x + (NextFloat() - 0.5f) * 14f,
            Y = y,
            Vx = (NextFloat() - 0.5f) * 34f,
            Vy = isMerge ? -64f : -52f - tier * 5f,
            Age = 0f,
            Duration = isMerge ? 0.92f : 0.68f + tier * 0.05f,
            Value = gained,
            Tier = tier,
            IsMerge = isMerge,
            IsHeal = isHeal,
            Color = color,
        });
    }

    private void AddShake(float amplitude)
    {
        ShakeIntensity = MathF.Min(7.5f, MathF.Max(ShakeIntensity, amplitude));
    }

    private bool HasActivePegMotion()
    {
        foreach (var state in _pegs.Values)
        {
            if (state.Flash > 0.005f || state.ChargePulse > 0.005f ||
                state.Heat > 0.005f ||
                state.Lit > 0.005f ||
                MathF.Abs(state.ScaleOffset) > 0.004f ||
                MathF.Abs(state.ScaleVelocity) > 0.02f ||
                MathF.Abs(state.OffsetX) > 0.04f ||
                MathF.Abs(state.OffsetY) > 0.04f)
            {
                return true;
            }
        }

        return false;
    }

    private static MarblePeg? FindPeg(MarbleRuntime? runtime, string pegId)
    {
        if (runtime is null)
            return null;

        var pegs = runtime.Pegs;
        for (var i = 0; i < pegs.Count; i++)
        {
            if (string.Equals(pegs[i].Id, pegId, StringComparison.Ordinal))
                return pegs[i];
        }

        return null;
    }

    private float NextFloat()
    {
        // 仅用于表现层微随机（粒子角度 / 飘字错位），绝不参与战斗逻辑。
        var x = _visualRng;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _visualRng = x;
        return (x & 0x00FFFFFFu) / 16777216f;
    }

    private static float WrapAngle(float radians)
    {
        while (radians > MathF.PI)
            radians -= MathF.Tau;
        while (radians < -MathF.PI)
            radians += MathF.Tau;
        return radians;
    }

    #endregion

    public sealed class PegFxState
    {
        public float ScaleOffset;
        public float ScaleVelocity;
        public float OffsetX;
        public float OffsetY;
        public float VelX;
        public float VelY;
        public float Flash;
        public float ChargePulse;
        public float Heat;
        public float Lit;
        public int HitCount;
    }

    public sealed class BallFxState
    {
        public List<MarbleVec> Trail { get; } = new(MaxTrailPoints);
        public MarbleVec PrevPosition;
        public bool HasPrevPosition;
        public float Squash;
        public float SquashAngle;
        public float GlowFlash;
    }

    /// <summary>跨区能量流光事件参数（供 <see cref="MarblePanelCmp"/> 绘制飞往统计栏 / C-Count 列表的彗星）。</summary>
    public readonly record struct MarbleEnergyOrbTrigger(MarbleVec Origin, MarbleColor Color, bool ToCCount);

    public struct ShockwaveFx
    {
        public float X;
        public float Y;
        public float StartRadius;
        public float EndRadius;
        public float Age;
        public float Duration;
        public float Thickness;
        public int Tier;
        public bool IsDouble;
        public float NormalX;
        public float NormalY;
        public bool IsFlash;
        public MarbleColor Color;
    }

    public struct SparkFx
    {
        public float X;
        public float Y;
        public float Vx;
        public float Vy;
        public float Age;
        public float Duration;
        public float Size;
        public float Gravity;
        public int Tier;
        public bool IsStar;
        /// <summary>忽略 <see cref="Color"/> 的 None 档位回退，强制纯白（默认色镭射的火花）。</summary>
        public bool ForceWhite;
        public MarbleColor Color;
    }

    public struct ScorePopupFx
    {
        public float X;
        public float Y;
        public float Vx;
        public float Vy;
        public float Age;
        public float Duration;
        public double Value;
        public int Tier;
        public bool IsMerge;
        public bool IsHeal;
        public MarbleColor Color;
    }

    public struct WallPulseFx
    {
        public float X;
        public float Y;
        public float NormalX;
        public float NormalY;
        public float Age;
        public float Duration;
        public float Intensity;
    }

    public struct LaserFx
    {
        public float StartX;
        public float StartY;
        public float EndX;
        public float EndY;
        public float HalfWidth;
        public float Age;
        public float Duration;
        public MarbleColor Color;
    }

    public struct ChainArcFx
    {
        public float StartX;
        public float StartY;
        public float EndX;
        public float EndY;
        public float Age;
        public float Duration;
    }

    /// <summary>爆弹主体在钉阵下方绘制，保留命中数字的可读性。</summary>
    public struct BombFx
    {
        public float X;
        public float Y;
        public float Radius;
        public float Age;
        public float Duration;
        public int Tier;
    }

    /// <summary>浪潮碰墙反弹或消散时的短暂月牙残影。</summary>
    public struct WaveAfterimageFx
    {
        public float OriginX;
        public float OriginY;
        public float DirX;
        public float DirY;
        public float HalfAngleRadians;
        public float Radius;
        public float BandThickness;
        public int Tier;
        public float Age;
        public float Duration;
        public float DriftSpeed;
        public bool IsBounceSplash;
    }

    private sealed class WaveTrackState
    {
        public MarbleVec Origin;
        public MarbleVec Direction;
        public float HalfAngleRadians;
        public float SegmentTraveled;
        public float MaxDistance;
        public int Tier;
    }
}
