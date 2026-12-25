using System.Globalization;
using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Global.Ui.Themes;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 弹珠盘与缩略图共用的 6 阶段分层光影渲染层。
/// 底盘保持静止，碰撞反馈集中在接触点，并利用 Forward+ HDR 2D 与加色混合叠加泛光特效。
/// </summary>
/// <remarks>
/// 只读模拟器状态并消费步进事件，不重算任何战斗结果。所有抖动、插值与形变仅作用于绘制层，
/// 不影响 <see cref="TryResolveLaunchAngle"/> 的指针命中精度与物理确定性。
/// 文字缩放统一用绘制变换实现（固定字号），避免逐帧变字号撑爆字体缓存。
/// </remarks>
public partial class MarbleBoardCmp : BaseCmp
{
    private const string BackdropShaderPath = "res://Src/mod/run/Ui/Combat/Shaders/MarbleBoardBackdrop.gdshader";
    private const string EnergyShaderPath = "res://Src/mod/run/Ui/Combat/Shaders/MarbleBoardEnergyFx.gdshader";
    private const string SoftGlowTexPath = "res://Resource/Asset/Theme/light_radial_soft.tres";

    private const int MaxShaderLights = 8;
    private const int MaxShaderBombs = 6;
    private const int MaxShaderLasers = 4;
    private const int StrikeForecastSteps = 60;

    private static readonly Color TierEmerald = new("5cf29a");
    private static readonly Color TierGold = new("ffd166");
    private static readonly Color TierRose = new("ff6b9d");
    private static readonly Color MarbleWhite = new("eef6ff");
    private static readonly Color MarbleRed = new("ff8276");
    private static readonly Color MarbleYellow = new("ffc862");
    private static readonly Color MarbleGreen = new("65e8bb");
    private static readonly Color MarbleBlue = new("76d6ff");
    private static readonly Color MarblePink = new("ff8bce");
    private static readonly Color DeepBoardBg = new("19182f");
    private static readonly Color Boundary = new("7d7aa8");
    private static readonly Color RailHighlight = new("b9c2ff");
    private static readonly Color Ink = new("11132a");
    private static readonly Color Blast = new("ff9047");
    private static readonly Color Ghost = new("ba8aff");
    private static readonly Color SpawnGreen = new("84e15c");
    private static readonly Color AntiGravityCyan = new("80e8ff");
    private static readonly Color OutlineColor = new(0.04f, 0.02f, 0.10f, 0.92f);

    private readonly MarbleBoardFx _fx = new();
    private readonly Vector2[] _quad = new Vector2[4];
    private readonly Vector2[] _polyLine5 = new Vector2[5];
    private readonly Vector2[] _trailLeft = new Vector2[MarbleBoardFx.MaxTrailPoints + 1];
    private readonly Vector2[] _trailRight = new Vector2[MarbleBoardFx.MaxTrailPoints + 1];
    private readonly Vector2[] _triPts = new Vector2[3];
    private readonly Color[] _triCols = new Color[3];
    private readonly Color[] _trailColors = new Color[MarbleBoardFx.MaxTrailPoints + 1];
    private readonly Vector2[] _trailPointsScratch = new Vector2[MarbleBoardFx.MaxTrailPoints + 1];

    // 预分配 Shader Uniform 数组（零逐帧 GC，且严格避开 Godot C# 不支持的 Vector4[]）。
    private readonly Vector2[] _lightPos = new Vector2[MaxShaderLights];
    private readonly float[] _lightRadius = new float[MaxShaderLights];
    private readonly float[] _lightStrength = new float[MaxShaderLights];
    private readonly Color[] _lightCol = new Color[MaxShaderLights];

    private readonly Vector2[] _bombPos = new Vector2[MaxShaderBombs];
    private readonly float[] _bombRadius = new float[MaxShaderBombs];
    private readonly float[] _bombProgress = new float[MaxShaderBombs];
    private readonly Color[] _bombCol = new Color[MaxShaderBombs];

    private readonly Vector2[] _laserStart = new Vector2[MaxShaderLasers];
    private readonly Vector2[] _laserEnd = new Vector2[MaxShaderLasers];
    private readonly float[] _laserHalfWidth = new float[MaxShaderLasers];
    private readonly float[] _laserProgress = new float[MaxShaderLasers];
    private readonly float[] _laserSweep = new float[MaxShaderLasers];
    private readonly Color[] _laserCol = new Color[MaxShaderLasers];

    private readonly Dictionary<int, MarbleStrikeForecast> _strikeForecasts = new();
    private MarbleRuntime? _runtime;
    private MarbleRuntime? _forecastRuntime;
    private int _forecastStepIndex = -1;
    private Vector2? _aimPointer;
    private float _interpAlpha = 1f;

    // 6 阶段分层渲染子节点（运行期动态创建，不改动 .tscn）
    private ColorRect? _backdropRect;
    private ColorRect? _energyShaderRect;
    private Control? _underGlowLayer;
    private Control? _overGlowLayer;
    private Control? _hudLayer;
    private ShaderMaterial? _backdropMat;
    private ShaderMaterial? _energyMat;
    private CanvasItemMaterial? _additiveMat;
    private Texture2D? _softGlowTex;

    public MarbleRuntime? Runtime => _runtime;

    /// <summary>纯视觉状态机（供单测检查）。</summary>
    public MarbleBoardFx Fx => _fx;

    /// <summary>
    /// 弹珠阶段主盘面为 true：左键按指针方向发射、右键取消瞄准。
    /// 缩略盘面与大屏预览保持 false，只显示轨迹预览，不产生任何指令。
    /// </summary>
    public bool Interactive { get; set; }

    /// <summary>缩略模式标记：关闭连击角标、累加器与飘字，减弱底纹与光晕层，保持小尺寸清晰可读。</summary>
    public bool Compact { get; set; }

    private bool _renderEnabled = true;

    /// <summary>是否推进表现动画并重绘。缩略盘在弹珠阶段被主盘遮住时由宿主关闭，避免隐形盘面空转。</summary>
    public bool RenderEnabled
    {
        get => _renderEnabled;
        set
        {
            if (_renderEnabled == value)
                return;

            _renderEnabled = value;
            if (!value)
                _aimPointer = null;
            SetLayersVisible(value);
            RequestRedraw();
        }
    }

    /// <summary>玩家在主盘面按下左键：参数为发射角度（弧度）。只在 <see cref="Interactive"/> 且可发射时触发。</summary>
    public Action<float>? LaunchRequested { get; set; }

    /// <summary>瞄准被取消（右键 / ESC）后触发，供界面刷新提示。</summary>
    public Action? AimCancelled { get; set; }

    public bool HasAim => _aimPointer is not null;

    protected override void OnReady()
    {
        InitializeRenderPipeline();
        SetLayersVisible(_renderEnabled);
    }

    private void InitializeRenderPipeline()
    {
        if (_underGlowLayer is not null)
            return;

        _softGlowTex = ResourceLoader.Exists(SoftGlowTexPath)
            ? GD.Load<Texture2D>(SoftGlowTexPath)
            : null;
        _additiveMat = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add };

        if (ResourceLoader.Exists(BackdropShaderPath))
        {
            var shader = GD.Load<Shader>(BackdropShaderPath);
            if (shader is not null)
                _backdropMat = new ShaderMaterial { Shader = shader };
        }

        if (ResourceLoader.Exists(EnergyShaderPath))
        {
            var shader = GD.Load<Shader>(EnergyShaderPath);
            if (shader is not null)
                _energyMat = new ShaderMaterial { Shader = shader };
        }

        // 层 1：底盘环境 Shader（位于父节点下方）
        _backdropRect = new ColorRect
        {
            Name = "BackdropShaderLayer",
            MouseFilter = MouseFilterEnum.Ignore,
            ShowBehindParent = true,
            Color = DeepBoardBg,
            Material = _backdropMat,
        };
        AddChild(_backdropRect);

        // 层 2：底层 Additive 光晕与丝滑多边形拖尾（位于撞钉与弹珠下方）
        _underGlowLayer = CreateOverlayControl("UnderGlowLayer", behindParent: true, _additiveMat);
        _underGlowLayer.Draw += DrawUnderGlowLayer;

        // 层 3：爆弹火球 / 湍流镭射 / 过载边焰 Shader（位于撞钉下方，保数字可读）
        _energyShaderRect = new ColorRect
        {
            Name = "EnergyShaderLayer",
            MouseFilter = MouseFilterEnum.Ignore,
            ShowBehindParent = true,
            Color = Colors.White,
            Material = _energyMat,
        };
        AddChild(_energyShaderRect);

        // 层 5：顶层 Additive 耀斑 / 冲击波 / 闪电链 / 火花
        _overGlowLayer = CreateOverlayControl("OverGlowLayer", behindParent: false, _additiveMat);
        _overGlowLayer.Draw += DrawOverGlowLayer;

        // 层 6：HUD 清晰层（头顶角标 / 屏闪 / 飘字 / 累加器 / 连击角标）
        _hudLayer = CreateOverlayControl("HudLayer", behindParent: false, material: null);
        _hudLayer.Draw += DrawHudLayer;
    }

    private Control CreateOverlayControl(string name, bool behindParent, Material? material)
    {
        var layer = new Control
        {
            Name = name,
            MouseFilter = MouseFilterEnum.Ignore,
            ShowBehindParent = behindParent,
            Material = material,
        };
        layer.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(layer);
        return layer;
    }

    private void SetLayersVisible(bool visible)
    {
        if (_backdropRect is not null) _backdropRect.Visible = visible;
        if (_underGlowLayer is not null) _underGlowLayer.Visible = visible;
        if (_energyShaderRect is not null) _energyShaderRect.Visible = visible && _energyMat is not null;
        if (_overGlowLayer is not null) _overGlowLayer.Visible = visible;
        if (_hudLayer is not null) _hudLayer.Visible = visible;
    }

    private void RequestRedraw()
    {
        QueueRedraw();
        _underGlowLayer?.QueueRedraw();
        _overGlowLayer?.QueueRedraw();
        _hudLayer?.QueueRedraw();
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what == NotificationResized)
        {
            SyncShaderRectsAndUniforms(_runtime);
            RequestRedraw();
        }
    }

    public override void _GuiInput(InputEvent input)
    {
        switch (input)
        {
            case InputEventMouseMotion motion:
                _aimPointer = motion.Position;
                RequestRedraw();
                break;
            case InputEventMouseButton { Pressed: true } button:
                if (button.ButtonIndex == MouseButton.Right)
                {
                    CancelAim();
                    AcceptEvent();
                    return;
                }

                if (button.ButtonIndex != MouseButton.Left || !Interactive)
                    return;

                _aimPointer = button.Position;
                RequestRedraw();
                if (_runtime?.CanLaunch == true && TryResolveLaunchAngle(button.Position, out var angle))
                    LaunchRequested?.Invoke(angle);
                AcceptEvent();
                break;
        }
    }

    /// <summary>清空指针瞄准（轨迹预览随之淡出，下一颗球需要重新移动指针瞄准）。</summary>
    public void CancelAim()
    {
        if (_aimPointer is null)
            return;

        _aimPointer = null;
        RequestRedraw();
        AimCancelled?.Invoke();
    }

    public void Bind(MarbleRuntime? runtime)
    {
        if (!ReferenceEquals(_runtime, runtime))
        {
            _fx.Reset();
            _interpAlpha = 1f;
        }
        _runtime = runtime;
        SyncShaderRectsAndUniforms(runtime);
        RequestRedraw();
    }

    /// <summary>清空全部残余特效（进入新弹珠阶段或关闭战斗界面时调用）。</summary>
    public void ResetFx()
    {
        _fx.Reset();
        _interpAlpha = 1f;
        SyncShaderRectsAndUniforms(_runtime);
        RequestRedraw();
    }

    /// <summary>物理步推进前捕获活动体位置快照，供顿帧与高刷屏平滑插值。</summary>
    public void CapturePreStepPositions(MarbleRuntime? runtime) => _fx.CapturePreStepPositions(runtime);

    /// <summary>设置本帧物理插值系数（0 = 上一步，1 = 当前步）。</summary>
    public void SetInterpolationAlpha(float alpha)
    {
        _interpAlpha = Math.Clamp(alpha, 0f, 1f);
        RequestRedraw();
    }

    /// <summary>将盘面逻辑坐标换算为当前控件本地坐标（供外层面板绘制跨区能量流光）。</summary>
    public Vector2 MapLogicToLocal(MarbleVec logicPos)
    {
        var config = _runtime?.Config ?? MarblePhysicsConfig.Default;
        var (scale, origin) = ComputeTransform(config);
        return origin + new Vector2(logicPos.X * scale, logicPos.Y * scale);
    }

    /// <summary>触发发射瞬间视效（炮口后坐力与出膛微光）。</summary>
    public void TriggerLaunchFx(float angleRadians)
    {
        var config = _runtime?.Config ?? MarblePhysicsConfig.Default;
        var ballRadius = _runtime is { ActiveBalls.Count: > 0 }
            ? _runtime.ActiveBalls[^1].Radius
            : config.BallRadius;
        _fx.TriggerLaunch(config.LaunchOrigin, angleRadians, ballRadius);
        RequestRedraw();
    }

    /// <summary>消费物理步产出的表现事件（撞钉 / 撞墙 / 合并 / 离盘 / 困球）。</summary>
    public void ConsumeStepEvents(IReadOnlyList<MarbleEvent> events)
    {
        if (events.Count == 0)
            return;

        _fx.ConsumeEvents(events, _runtime);
        RequestRedraw();
    }

    public override void _Process(double delta)
    {
        if (!_renderEnabled || !IsVisibleInTree())
            return;

        var runtime = _runtime;
        var canAim = MouseFilter != MouseFilterEnum.Ignore && runtime?.CanLaunch == true && _aimPointer is not null;
        float? aimAngle = null;
        if (canAim && _aimPointer is { } pointer && TryResolveLaunchAngle(pointer, out var resolved))
            aimAngle = resolved;

        _fx.Update((float)delta, runtime, canAim, aimAngle);
        SyncShaderRectsAndUniforms(runtime);

        // 主盘面持续轻动画（星轨网格流动、待发球呼吸、瞄准流光）；缩略模式仅在有动态时重绘。
        var idleAnimating = !Compact && (runtime?.CanLaunch == true || runtime is not null);
        if (runtime?.HasActiveSimulationBodies == true || idleAnimating || _fx.HasActiveEffects || _fx.AimAlpha > 0.005f)
            RequestRedraw();
    }

    #region Shader 同步与动态光源采集

    private void SyncShaderRectsAndUniforms(MarbleRuntime? runtime)
    {
        var config = runtime?.Config ?? MarblePhysicsConfig.Default;
        var (scale, origin) = GetShakenTransform(config);
        var boardSize = new Vector2(MathF.Max(1f, config.Width * scale), MathF.Max(1f, config.Height * scale));

        if (_backdropRect is not null)
        {
            _backdropRect.Position = origin;
            _backdropRect.Size = boardSize;
        }
        if (_energyShaderRect is not null)
        {
            _energyShaderRect.Position = origin;
            _energyShaderRect.Size = boardSize;
            _energyShaderRect.Visible = _renderEnabled && _energyMat is not null &&
                (_fx.Bombs.Count > 0 || _fx.Lasers.Count > 0 || (!Compact && (_fx.ComboTier >= 3 || _fx.HeatLevel > 0.52f)));
        }

        var invW = 1f / MathF.Max(1f, config.Width);
        var invH = 1f / MathF.Max(1f, config.Height);

        if (_backdropMat is not null)
        {
            _backdropMat.SetShaderParameter("time", _fx.Clock);
            _backdropMat.SetShaderParameter("board_size", boardSize);
            _backdropMat.SetShaderParameter("heat_level", Compact ? _fx.HeatLevel * 0.5f : _fx.HeatLevel);
            _backdropMat.SetShaderParameter("heat_tint", TierColor(_fx.ComboTier));
            _backdropMat.SetShaderParameter("compact_mode", Compact ? 1f : 0f);
            _backdropMat.SetShaderParameter("gate_pulse", _fx.BottomGatePulse);
            _backdropMat.SetShaderParameter("gate_x", _fx.BottomGateX);

            if (runtime?.VoidFloorY is { } floorY)
            {
                _backdropMat.SetShaderParameter("void_active", 1f);
                _backdropMat.SetShaderParameter("void_floor_y", Math.Clamp(floorY * invH, 0f, 1f));
            }
            else
            {
                _backdropMat.SetShaderParameter("void_active", 0f);
            }

            if (_fx.HasActiveRipple)
            {
                _backdropMat.SetShaderParameter("ripple_pos", new Vector2(_fx.RippleX * invW, _fx.RippleY * invH));
                _backdropMat.SetShaderParameter("ripple_radius", _fx.RippleRadius * scale);
                _backdropMat.SetShaderParameter("ripple_strength", Compact ? _fx.RippleStrength * 0.45f : _fx.RippleStrength);
                _backdropMat.SetShaderParameter("ripple_col", ResolveMarbleColor(_fx.RippleColor));
            }
            else
            {
                _backdropMat.SetShaderParameter("ripple_strength", 0f);
            }

            var lightCount = CollectDynamicLights(runtime, config, scale, invW, invH);
            _backdropMat.SetShaderParameter("light_count", lightCount);
            if (lightCount > 0)
            {
                _backdropMat.SetShaderParameter("light_pos", _lightPos);
                _backdropMat.SetShaderParameter("light_radius", _lightRadius);
                _backdropMat.SetShaderParameter("light_strength", _lightStrength);
                _backdropMat.SetShaderParameter("light_col", _lightCol);
            }
        }

        if (_energyMat is not null && _energyShaderRect?.Visible == true)
        {
            _energyMat.SetShaderParameter("time", _fx.Clock);
            _energyMat.SetShaderParameter("board_size", boardSize);
            _energyMat.SetShaderParameter("compact_mode", Compact ? 1f : 0f);

            var overdrive = Compact
                ? 0f
                : MathF.Max(
                    _fx.ComboTier >= 3 ? (_fx.ComboTier >= 4 ? 1f : 0.62f) : 0f,
                    Math.Clamp((_fx.HeatLevel - 0.52f) / 0.48f, 0f, 1f) * 0.85f);
            _energyMat.SetShaderParameter("overdrive", overdrive);
            _energyMat.SetShaderParameter("overdrive_col", TierColor(Math.Max(_fx.ComboTier, 2)));

            var bombCount = FillBombUniforms(invW, invH, scale);
            _energyMat.SetShaderParameter("bomb_count", bombCount);
            if (bombCount > 0)
            {
                _energyMat.SetShaderParameter("bomb_pos", _bombPos);
                _energyMat.SetShaderParameter("bomb_radius", _bombRadius);
                _energyMat.SetShaderParameter("bomb_progress", _bombProgress);
                _energyMat.SetShaderParameter("bomb_col", _bombCol);
            }

            var laserCount = FillLaserUniforms(invW, invH, scale);
            _energyMat.SetShaderParameter("laser_count", laserCount);
            if (laserCount > 0)
            {
                _energyMat.SetShaderParameter("laser_start", _laserStart);
                _energyMat.SetShaderParameter("laser_end", _laserEnd);
                _energyMat.SetShaderParameter("laser_half_width", _laserHalfWidth);
                _energyMat.SetShaderParameter("laser_progress", _laserProgress);
                _energyMat.SetShaderParameter("laser_sweep", _laserSweep);
                _energyMat.SetShaderParameter("laser_col", _laserCol);
            }
        }
    }

    private int CollectDynamicLights(MarbleRuntime? runtime, MarblePhysicsConfig config, float scale, float invW, float invH)
    {
        var count = 0;

        // 优先级 1：爆炸火球强暖光
        var bombs = _fx.Bombs;
        for (var i = bombs.Count - 1; i >= 0 && count < MaxShaderLights; i--)
        {
            var bomb = bombs[i];
            var t = Math.Clamp(bomb.Age / bomb.Duration, 0f, 1f);
            var fade = (1f - t) * (1f - t);
            _lightPos[count] = new Vector2(bomb.X * invW, bomb.Y * invH);
            _lightRadius[count] = MathF.Max(60f, bomb.Radius * scale * 1.1f);
            _lightStrength[count] = (1.6f + bomb.Tier * 0.25f) * fade;
            _lightCol[count] = Blast;
            count++;
        }

        // 优先级 2：活跃弹珠（按插值坐标照亮底盘晶格）
        if (runtime is not null)
        {
            var balls = runtime.ActiveBalls;
            for (var i = 0; i < balls.Count && count < MaxShaderLights; i++)
            {
                var ball = balls[i];
                var pos = _fx.GetInterpolatedBallPosition(ball, _interpAlpha);
                var state = _fx.GetBallState(ball.Id);
                var ghost = MarbleBallTraitsRules.Has(ball.Traits, MarbleBallTraits.GhostThroughPegs);
                var flash = state?.GlowFlash ?? 0f;
                _lightPos[count] = new Vector2(pos.X * invW, pos.Y * invH);
                _lightRadius[count] = MathF.Max(40f, ball.Radius * scale * 5.8f);
                _lightStrength[count] = (Compact ? 0.5f : 0.92f) + flash * 0.9f;
                _lightCol[count] = ghost ? Ghost : ResolveMarbleColor(ball.Color);
                count++;
            }

            // 优先级 2.5：活跃浪潮波前水光
            if (!Compact && count < MaxShaderLights)
            {
                var waves = runtime.ActiveWaves;
                var aquaLight = new Color("38bdf8");
                for (var i = 0; i < waves.Count && count < MaxShaderLights; i++)
                {
                    var wave = waves[i];
                    var lifeRatio = Math.Clamp(wave.TraveledDistance / MathF.Max(1f, wave.MaxDistance), 0f, 1f);
                    var crestPos = wave.Origin + wave.Direction * wave.SegmentTraveled;
                    _lightPos[count] = new Vector2(crestPos.X * invW, crestPos.Y * invH);
                    _lightRadius[count] = MathF.Max(52f, (66f + (int)wave.Size * 18f) * scale);
                    _lightStrength[count] = (0.78f + (int)wave.Size * 0.1f) * (1f - lifeRatio * 0.65f);
                    _lightCol[count] = aquaLight;
                    count++;
                }
            }

            // 优先级 3：强闪光撞钉
            if (!Compact && count < MaxShaderLights)
            {
                var pegs = runtime.Pegs;
                for (var i = 0; i < pegs.Count && count < MaxShaderLights; i++)
                {
                    var peg = pegs[i];
                    var state = _fx.GetPegState(peg.Id);
                    if (state is null || state.Flash < 0.25f)
                        continue;
                    _lightPos[count] = new Vector2(peg.Position.X * invW, peg.Position.Y * invH);
                    _lightRadius[count] = MathF.Max(48f, peg.Radius * scale * 4.5f);
                    _lightStrength[count] = state.Flash * 0.95f;
                    _lightCol[count] = ResolveMarbleColor(peg.Color);
                    count++;
                }
            }
        }

        // 优先级 4：炮口出膛 / 待发球呼吸微光
        if (count < MaxShaderLights && (runtime?.CanLaunch == true || _fx.MuzzleFlash > 0.02f))
        {
            var headColor = runtime is { Queue.Count: > 0 } ? ResolveMarbleColor(runtime.Queue[0].Color) : MarbleBlue;
            _lightPos[count] = new Vector2(config.LaunchOrigin.X * invW, config.LaunchOrigin.Y * invH);
            _lightRadius[count] = MathF.Max(42f, config.BallRadius * scale * (5.2f + _fx.MuzzleFlash * 3.5f));
            _lightStrength[count] = 0.42f + _fx.MuzzleFlash * 1.45f;
            _lightCol[count] = headColor;
            count++;
        }

        return count;
    }

    private int FillBombUniforms(float invW, float invH, float scale)
    {
        var bombs = _fx.Bombs;
        var count = 0;
        for (var i = Math.Max(0, bombs.Count - MaxShaderBombs); i < bombs.Count && count < MaxShaderBombs; i++)
        {
            var bomb = bombs[i];
            var t = Math.Clamp(bomb.Age / bomb.Duration, 0f, 1f);
            _bombPos[count] = new Vector2(bomb.X * invW, bomb.Y * invH);
            _bombRadius[count] = MathF.Max(16f, bomb.Radius * scale);
            _bombProgress[count] = t;
            _bombCol[count] = bomb.Tier >= 3 ? TierRose : Blast;
            count++;
        }
        return count;
    }

    private int FillLaserUniforms(float invW, float invH, float scale)
    {
        var lasers = _fx.Lasers;
        var count = 0;
        for (var i = Math.Max(0, lasers.Count - MaxShaderLasers); i < lasers.Count && count < MaxShaderLasers; i++)
        {
            var laser = lasers[i];
            var t = Math.Clamp(laser.Age / laser.Duration, 0f, 1f);
            var sweep = Math.Clamp((laser.Age - 0.035f) / MarbleBoardFx.LaserSweepDuration, 0f, 1f);
            _laserStart[count] = new Vector2(laser.StartX * invW, laser.StartY * invH);
            _laserEnd[count] = new Vector2(laser.EndX * invW, laser.EndY * invH);
            _laserHalfWidth[count] = float.IsFinite(laser.HalfWidth) ? laser.HalfWidth * scale : -1f;
            _laserProgress[count] = t;
            _laserSweep[count] = sweep;
            // 默认色（None）镭射保持纯白，避免与蓝色弹珠混淆。
            _laserCol[count] = laser.Color == MarbleColor.None ? Colors.White : ResolveMarbleColor(laser.Color);
            count++;
        }
        return count;
    }

    #endregion

    #region 分层绘制入口

    private (float Scale, Vector2 Origin) GetShakenTransform(MarblePhysicsConfig config)
    {
        var (scale, baseOrigin) = ComputeTransform(config);
        var shake = Compact ? Vector2.Zero : new Vector2(_fx.ShakeOffsetX, _fx.ShakeOffsetY) * 0.32f;
        return (scale, baseOrigin + shake);
    }

    private void DrawUnderGlowLayer()
    {
        if (!_renderEnabled)
            return;

        var runtime = _runtime;
        var config = runtime?.Config ?? MarblePhysicsConfig.Default;
        var (scale, origin) = GetShakenTransform(config);
        Vector2 Map(MarbleVec point) => origin + new Vector2(point.X * scale, point.Y * scale);

        if (_backdropMat is null)
        {
            var boardRect = new Rect2(origin, new Vector2(config.Width * scale, config.Height * scale));
            _underGlowLayer?.DrawRect(boardRect, DeepBoardBg);
        }

        if (runtime is null)
            return;

        // 1. 撞钉底层发光（Flash + Lit + Heat 全面接通）
        if (!Compact)
        {
            foreach (var peg in runtime.Pegs)
            {
                var state = _fx.GetPegState(peg.Id);
                if (state is null)
                    continue;
                var glowStrength = state.Flash * 0.95f + state.Lit * 0.34f + MathF.Min(1f, state.Heat) * 0.24f;
                if (glowStrength <= 0.02f)
                    continue;

                var recoil = new Vector2(state.OffsetX * scale, state.OffsetY * scale);
                var center = Map(peg.Position) + recoil;
                var radius = MathF.Max(2f, peg.Radius * scale * (1f + state.ScaleOffset));
                DrawSoftGlowOn(_underGlowLayer!, center, radius * 1.45f, ResolveMarbleColor(peg.Color), glowStrength, hdrBoost: 1.15f);
            }
        }

        // 2. 活跃弹珠平滑多边形丝带拖尾（消除逐段 DrawLine+DrawCircle 接缝亮斑）
        foreach (var ball in runtime.ActiveBalls)
        {
            var state = _fx.GetBallState(ball.Id);
            if (state is null || state.Trail.Count == 0)
                continue;

            var radius = MathF.Max(1.8f, ball.Radius * scale);
            var ghost = MarbleBallTraitsRules.Has(ball.Traits, MarbleBallTraits.GhostThroughPegs);
            var tint = ghost ? Ghost : ResolveMarbleColor(ball.Color);
            var headPos = _fx.GetInterpolatedBallPosition(ball, _interpAlpha);

            if (ghost)
            {
                var trail = state.Trail;
                var count = trail.Count;
                for (var i = 1; i < count; i += 2)
                {
                    var ratio = i / (float)count;
                    _underGlowLayer!.DrawArc(Map(trail[i]), radius * ratio, 0f, Mathf.Tau, 16, WithAlpha(Ghost, ratio * 0.55f), 1.1f, true);
                }
                continue;
            }

            DrawRibbonTrail(_underGlowLayer!, state.Trail, headPos, Map, radius, tint);
        }

        // 3. 发射器待发球底层柔光
        if (!Compact && runtime.CanLaunch && runtime.Queue.Count > 0)
        {
            var launch = Map(config.LaunchOrigin);
            var head = runtime.Queue[0];
            var breath = 0.72f + 0.28f * MathF.Sin(_fx.Clock * 4.5f);
            DrawSoftGlowOn(_underGlowLayer!, launch, MathF.Max(8f, head.Radius * scale * 1.8f), ResolveMarbleColor(head.Color), breath * 0.72f, hdrBoost: 1.1f);
        }
    }

    private void DrawRibbonTrail(CanvasItem canvas, List<MarbleVec> trail, MarbleVec headPos, Func<MarbleVec, Vector2> map, float radius, Color tint)
    {
        var count = 0;
        for (var i = 0; i < trail.Count && count < _trailPointsScratch.Length - 1; i++)
            _trailPointsScratch[count++] = map(trail[i]);
        var mappedHead = map(headPos);
        if (count == 0 || _trailPointsScratch[count - 1].DistanceSquaredTo(mappedHead) > 0.25f)
            _trailPointsScratch[count++] = mappedHead;

        if (count < 2)
            return;

        // 外层彩色 HDR 光带
        DrawSingleRibbon(canvas, count, radius * 1.35f, tint, maxAlpha: Compact ? 0.35f : 0.58f, hdrBoost: Compact ? 1.0f : 1.25f);
        // 内层高光白芯
        DrawSingleRibbon(canvas, count, radius * 0.62f, LerpColor(tint, Colors.White, 0.72f), maxAlpha: 0.78f, hdrBoost: Compact ? 1.0f : 1.4f);
    }

    private void DrawSingleRibbon(CanvasItem canvas, int count, float maxHalfWidth, Color color, float maxAlpha, float hdrBoost)
    {
        var validCount = 0;
        for (var i = 0; i < count; i++)
        {
            Vector2 dir;
            if (i == 0)
                dir = _trailPointsScratch[1] - _trailPointsScratch[0];
            else if (i == count - 1)
                dir = _trailPointsScratch[count - 1] - _trailPointsScratch[count - 2];
            else
                dir = _trailPointsScratch[i + 1] - _trailPointsScratch[i - 1];

            var lenSq = dir.LengthSquared();
            if (lenSq < 0.01f)
                continue;

            var invLen = 1f / MathF.Sqrt(lenSq);
            var normal = new Vector2(-dir.Y * invLen, dir.X * invLen);
            var ratio = i / (float)(count - 1);
            var halfW = MathF.Max(0.4f, maxHalfWidth * ratio);
            var alpha = ratio * ratio * maxAlpha;

            _trailLeft[validCount] = _trailPointsScratch[i] + normal * halfW;
            _trailRight[validCount] = _trailPointsScratch[i] - normal * halfW;
            _trailColors[validCount] = BoostHdr(WithAlpha(color, alpha), hdrBoost);
            validCount++;
        }

        if (validCount < 2)
            return;

        // 逐段直接提交三角形（不走闭合多边形耳切三角化）：急折返/自交也不报错，零逐帧堆分配。
        for (var i = 0; i < validCount - 1; i++)
        {
            var l0 = _trailLeft[i];
            var r0 = _trailRight[i];
            var l1 = _trailLeft[i + 1];
            var r1 = _trailRight[i + 1];
            var c0 = _trailColors[i];
            var c1 = _trailColors[i + 1];
            DrawTriangle(canvas, l0, l1, r1, c0, c1, c1);
            DrawTriangle(canvas, l0, r1, r0, c0, c1, c0);
        }
    }

    private void DrawTriangle(CanvasItem canvas, Vector2 a, Vector2 b, Vector2 c, Color ca, Color cb, Color cc)
    {
        var area2 = MathF.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X));
        if (area2 < 0.01f)
            return;

        _triPts[0] = a;
        _triPts[1] = b;
        _triPts[2] = c;
        _triCols[0] = ca;
        _triCols[1] = cb;
        _triCols[2] = cc;
        canvas.DrawPrimitive(_triPts, _triCols, []);
    }

    public override void _Draw()
    {
        if (!_renderEnabled)
            return;

        var runtime = _runtime;
        var config = runtime?.Config ?? MarblePhysicsConfig.Default;
        var (scale, origin) = GetShakenTransform(config);
        Vector2 Map(MarbleVec point) => origin + new Vector2(point.X * scale, point.Y * scale);

        var boardSize = new Vector2(config.Width * scale, config.Height * scale);
        var boardRect = new Rect2(origin, boardSize);

        DrawBoardRails(boardRect);
        if (_backdropMat is null)
            DrawVoidFieldFallback(runtime, Map, scale);

        string? aimedPegId = null;
        if (MouseFilter != MouseFilterEnum.Ignore && runtime?.CanLaunch == true && _aimPointer is { } pointer && _fx.AimAlpha > 0.02f)
            aimedPegId = DrawAimPreview(runtime, config, pointer, Map, scale);

        DrawLauncher(runtime, config, Map, scale);

        var font = GetThemeDefaultFont();
        if (runtime is not null)
        {
            RefreshStrikeForecasts(runtime);
            DrawBombWarnings(runtime, Map, scale, boardRect);
            // Shader 不可用时保留矢量兜底
            if (_energyMat is null)
            {
                DrawLaserFallback(Map, scale, boardRect);
                DrawBombsFallback(Map, scale);
            }
            DrawPegs(runtime, aimedPegId, Map, scale, font);
            DrawSpecialObjects(runtime, Map, scale, font);
            DrawActiveWavesBase(runtime, Map, scale, boardRect);
            DrawActiveBalls(runtime, Map, scale, font);
        }
    }

    private void DrawOverGlowLayer()
    {
        if (!_renderEnabled || _overGlowLayer is null)
            return;

        var runtime = _runtime;
        var config = runtime?.Config ?? MarblePhysicsConfig.Default;
        var (scale, origin) = GetShakenTransform(config);
        Vector2 Map(MarbleVec point) => origin + new Vector2(point.X * scale, point.Y * scale);

        DrawWallPulses(_overGlowLayer, Map, scale);

        if (runtime is not null)
        {
            DrawActiveWavesGlow(_overGlowLayer, runtime, Map, scale, new Rect2(origin, new Vector2(config.Width * scale, config.Height * scale)));
            DrawChainArcs(_overGlowLayer, Map, scale);
            DrawShockwaves(_overGlowLayer, Map, scale);
            DrawSparks(_overGlowLayer, Map, scale);
        }

        if (!Compact && _fx.MuzzleFlash > 0.02f)
        {
            var head = runtime is { Queue.Count: > 0 } ? (MarbleBallSpec?)runtime.Queue[0] : null;
            var tint = ResolveMarbleColor(head?.Color ?? MarbleColor.None);
            var launch = Map(config.LaunchOrigin);
            var launchRadius = MathF.Max(4f, (head?.Radius ?? config.BallRadius) * scale);
            DrawSoftGlowOn(_overGlowLayer, launch, launchRadius * 1.9f, tint, _fx.MuzzleFlash, hdrBoost: 1.5f);
            DrawFlareOn(_overGlowLayer, launch, Vector2.FromAngle(_fx.LauncherAngle), launchRadius * 2.1f * _fx.MuzzleFlash, BoostHdr(WithAlpha(Colors.White, _fx.MuzzleFlash), 1.6f));
        }

        // 活跃球体顶部微弱 HDR 辉光，强化宝石通透感
        if (!Compact && runtime is not null)
        {
            foreach (var ball in runtime.ActiveBalls)
            {
                var state = _fx.GetBallState(ball.Id);
                var flash = state?.GlowFlash ?? 0f;
                if (flash <= 0.05f)
                    continue;
                var center = Map(_fx.GetInterpolatedBallPosition(ball, _interpAlpha));
                var radius = MathF.Max(2f, ball.Radius * scale);
                var tint = MarbleBallTraitsRules.Has(ball.Traits, MarbleBallTraits.GhostThroughPegs)
                    ? Ghost
                    : ResolveMarbleColor(ball.Color);
                DrawSoftGlowOn(_overGlowLayer, center, radius * 1.6f, tint, flash * 0.9f, hdrBoost: 1.4f);
            }
        }
    }

    private void DrawHudLayer()
    {
        if (!_renderEnabled || _hudLayer is null)
            return;

        var runtime = _runtime;
        var config = runtime?.Config ?? MarblePhysicsConfig.Default;
        var (scale, origin) = GetShakenTransform(config);
        Vector2 Map(MarbleVec point) => origin + new Vector2(point.X * scale, point.Y * scale);
        var boardRect = new Rect2(origin, new Vector2(config.Width * scale, config.Height * scale));
        var font = GetThemeDefaultFont();

        if (runtime is not null && !Compact)
        {
            foreach (var ball in runtime.ActiveBalls)
            {
                if (_strikeForecasts.TryGetValue(ball.Id, out var forecast) && forecast.HasWarning)
                {
                    var center = Map(_fx.GetInterpolatedBallPosition(ball, _interpAlpha));
                    var radius = MathF.Max(1.8f, ball.Radius * scale);
                    DrawStrikeForecast(_hudLayer, center, radius, forecast, font);
                }
            }
        }

        DrawScreenFlash(_hudLayer, boardRect);

        if (runtime is not null)
            DrawPopups(_hudLayer, Map, font);

        if (!Compact)
        {
            DrawTally(_hudLayer, boardRect, font);
            DrawComboBadge(_hudLayer, boardRect, font);
        }
    }

    #endregion

    #region 盘面边框与墙壁

    private void DrawBoardRails(Rect2 rect)
    {
        var width = Compact ? 1.2f : 2.0f;
        var railColor = LerpColor(Boundary, TierColor(_fx.ComboTier), _fx.HeatLevel * 0.22f);
        var topLeft = rect.Position;
        var topRight = new Vector2(rect.End.X, rect.Position.Y);
        var botLeft = new Vector2(rect.Position.X, rect.End.Y);
        var botRight = rect.End;

        DrawLine(topLeft, topRight, railColor, width, true);
        DrawLine(topLeft, botLeft, railColor, width, true);
        DrawLine(topRight, botRight, railColor, width, true);

        if (!Compact)
        {
            // 安静克制的金属内收边高光
            var inset = 2.0f;
            var spec = WithAlpha(RailHighlight, 0.16f + _fx.HeatLevel * 0.12f);
            DrawLine(topLeft + new Vector2(inset, inset), topRight + new Vector2(-inset, inset), spec, 1f, true);
            DrawLine(topLeft + new Vector2(inset, inset), botLeft + new Vector2(inset, 0f), spec, 1f, true);
            DrawLine(topRight + new Vector2(-inset, inset), botRight + new Vector2(-inset, 0f), spec, 1f, true);

            // 底部开放出口两侧的小导流端帽
            DrawCircle(botLeft, 2.8f, railColor.Lightened(0.14f), true);
            DrawCircle(botRight, 2.8f, railColor.Lightened(0.14f), true);
        }
    }

    private void DrawVoidFieldFallback(MarbleRuntime? runtime, Func<MarbleVec, Vector2> map, float scale)
    {
        if (runtime is null)
            return;

        if (runtime.VoidFloorY is { } floorY)
        {
            var config = runtime.Config;
            var left = map(new MarbleVec(0f, floorY));
            var right = map(new MarbleVec(config.Width, floorY));
            var violet = new Color("a78bfa");
            DrawLine(left, right, WithAlpha(violet, 0.65f), 4f, true);
            DrawLine(left, right, Colors.White, 1.5f, true);
            return;
        }

        // 单球虚无提示：盘面未开全局虚无但场上活跃球或队首待发球带 VoidBound 时画虚线底墙。
        var hasVoidBound = false;
        for (var i = 0; i < runtime.ActiveBalls.Count; i++)
        {
            if (MarbleBallTraitsRules.Has(runtime.ActiveBalls[i].Traits, MarbleBallTraits.VoidBound))
            {
                hasVoidBound = true;
                break;
            }
        }
        if (!hasVoidBound && runtime.Queue.Count > 0 &&
            MarbleBallTraitsRules.Has(runtime.Queue[0].Traits, MarbleBallTraits.VoidBound))
        {
            hasVoidBound = true;
        }
        if (!hasVoidBound)
            return;

        var singleFloorY = runtime.Config.Height * 0.92f;
        var singleLeft = map(new MarbleVec(0f, singleFloorY));
        var singleRight = map(new MarbleVec(runtime.Config.Width, singleFloorY));
        DrawDashedLine(singleLeft, singleRight, WithAlpha(new Color("a78bfa"), 0.5f), 2.5f, 8f, true, true);
    }

    private void DrawActiveWavesBase(MarbleRuntime runtime, Func<MarbleVec, Vector2> map, float scale, Rect2 boardRect)
    {
        var waves = runtime.ActiveWaves;
        var afterimages = _fx.WaveAfterimages;
        if (waves.Count == 0 && afterimages.Count == 0)
            return;

        var deepWake = new Color("0369a1");
        var coreAqua = new Color("0ea5e9");
        var innerRipple = new Color("7dd3fc");

        // 1. 碰墙 / 消散月牙残影
        for (var i = 0; i < afterimages.Count; i++)
        {
            var img = afterimages[i];
            var t = Math.Clamp(img.Age / MathF.Max(0.01f, img.Duration), 0f, 1f);
            var fade = (1f - t) * (1f - t);
            var origin = map(new MarbleVec(img.OriginX, img.OriginY));
            var centerAngle = MathF.Atan2(img.DirY, img.DirX);
            var radius = MathF.Max(6f, img.Radius) * scale;
            var band = img.BandThickness * (img.IsBounceSplash ? 0.9f : 0.7f) * (1f - t * 0.45f) * scale;

            DrawCrescentBand(
                this,
                origin,
                centerAngle,
                img.HalfAngleRadians,
                radius,
                band,
                _fx.Clock * 14f + i * 1.7f,
                scale,
                boardRect,
                WithAlpha(deepWake, (img.IsBounceSplash ? 0.30f : 0.20f) * fade),
                outerRim: default,
                outerRimWidth: 0f);
        }

        // 2. 活跃扇形月牙浪潮（双层渐变带 + 内层回流涟漪）
        for (var i = 0; i < waves.Count; i++)
        {
            var wave = waves[i];
            var remaining = MathF.Max(0f, wave.MaxDistance - wave.TraveledDistance);
            var interpAdvance = MathF.Min(remaining, _interpAlpha * wave.Speed * MarblePhysicsConfig.FixedDelta);
            var radius = MathF.Max(4f, wave.SegmentTraveled + interpAdvance) * scale;
            var lifeRatio = Math.Clamp(wave.TraveledDistance / MathF.Max(1f, wave.MaxDistance), 0f, 1f);
            var fade = (1f - lifeRatio) * (1f - lifeRatio * 0.30f);
            var tier = (int)wave.Size;
            var baseBand = MarbleBoardFx.ResolveWaveBandThickness(tier) * scale;
            var band = MathF.Min(radius * 0.88f, baseBand * (0.72f + 0.28f * (1f - lifeRatio)));
            var origin = map(wave.Origin);
            var centerAngle = MathF.Atan2(wave.Direction.Y, wave.Direction.X);
            var phase = _fx.Clock * 15f + wave.Id * 2.1f;

            // 外层深海尾流带
            DrawCrescentBand(
                this,
                origin,
                centerAngle,
                wave.HalfAngleRadians,
                radius,
                band * 1.18f,
                phase,
                scale,
                boardRect,
                WithAlpha(deepWake, 0.30f * fade),
                outerRim: default,
                outerRimWidth: 0f);

            // 主体亮青月牙水带
            DrawCrescentBand(
                this,
                origin,
                centerAngle,
                wave.HalfAngleRadians,
                radius,
                band * 0.72f,
                phase,
                scale,
                boardRect,
                WithAlpha(coreAqua, 0.38f * fade),
                outerRim: default,
                outerRimWidth: 0f);

            // 后方二次微涟漪弧
            var trailRadius = radius * 0.68f;
            if (trailRadius > 6f * scale)
            {
                DrawWaveArc(
                    this,
                    origin,
                    centerAngle,
                    wave.HalfAngleRadians * 0.86f,
                    trailRadius,
                    phase - 1.2f,
                    2.0f * scale,
                    scale,
                    boardRect,
                    WithAlpha(innerRipple, 0.32f * fade),
                    MathF.Max(1.2f, 2.2f * scale));
            }
        }
    }

    private void DrawActiveWavesGlow(CanvasItem canvas, MarbleRuntime runtime, Func<MarbleVec, Vector2> map, float scale, Rect2 boardRect)
    {
        var waves = runtime.ActiveWaves;
        var afterimages = _fx.WaveAfterimages;
        if (waves.Count == 0 && afterimages.Count == 0)
            return;

        var hdrOuter = Compact ? 1f : 1.45f;
        var hdrCore = Compact ? 1f : 1.85f;
        var glowCyan = new Color("38bdf8");
        var foamWhite = new Color("f0f9ff");

        // 碰墙溅射闪光弧
        for (var i = 0; i < afterimages.Count; i++)
        {
            var img = afterimages[i];
            if (!img.IsBounceSplash)
                continue;
            var t = Math.Clamp(img.Age / MathF.Max(0.01f, img.Duration), 0f, 1f);
            var fade = (1f - t) * (1f - t);
            var origin = map(new MarbleVec(img.OriginX, img.OriginY));
            var centerAngle = MathF.Atan2(img.DirY, img.DirX);
            var radius = MathF.Max(6f, img.Radius) * scale;
            DrawWaveArc(
                canvas,
                origin,
                centerAngle,
                img.HalfAngleRadians,
                radius,
                _fx.Clock * 14f + i * 1.7f,
                2.5f * scale,
                scale,
                boardRect,
                BoostHdr(WithAlpha(glowCyan, 0.55f * fade), hdrOuter),
                MathF.Max(2f, 5.0f * scale * (1f - t * 0.4f)));
        }

        // 活跃浪潮 HDR 浪冠与泡沫飞沫
        for (var i = 0; i < waves.Count; i++)
        {
            var wave = waves[i];
            var remaining = MathF.Max(0f, wave.MaxDistance - wave.TraveledDistance);
            var interpAdvance = MathF.Min(remaining, _interpAlpha * wave.Speed * MarblePhysicsConfig.FixedDelta);
            var radius = MathF.Max(4f, wave.SegmentTraveled + interpAdvance) * scale;
            var lifeRatio = Math.Clamp(wave.TraveledDistance / MathF.Max(1f, wave.MaxDistance), 0f, 1f);
            var fade = (1f - lifeRatio) * (1f - lifeRatio * 0.25f);
            var tier = (int)wave.Size;
            var origin = map(wave.Origin);
            var centerAngle = MathF.Atan2(wave.Direction.Y, wave.Direction.X);
            var phase = _fx.Clock * 15f + wave.Id * 2.1f;
            var rippleAmp = (2.8f + tier * 0.8f) * scale;

            // 外发光青色浪峰
            DrawWaveArc(
                canvas,
                origin,
                centerAngle,
                wave.HalfAngleRadians,
                radius,
                phase,
                rippleAmp,
                scale,
                boardRect,
                BoostHdr(WithAlpha(glowCyan, 0.68f * fade), hdrOuter),
                MathF.Max(3.2f, (6.5f + tier * 1.4f) * scale * (0.45f + 0.55f * fade)));

            // 中心高光冰白浪脊（向两端略收窄增强锋利感）
            DrawWaveArc(
                canvas,
                origin,
                centerAngle,
                wave.HalfAngleRadians * 0.88f,
                radius,
                phase,
                rippleAmp,
                scale,
                boardRect,
                BoostHdr(WithAlpha(foamWhite, 0.95f * fade), hdrCore),
                MathF.Max(1.6f, (2.6f + tier * 0.4f) * scale));

            // 乘在浪冠上的泡沫珠点
            var beadCount = 4 + tier;
            for (var b = 0; b < beadCount; b++)
            {
                var u = beadCount <= 1 ? 0.5f : (b + 0.5f) / beadCount;
                var env = MathF.Sin(u * MathF.PI);
                var ang = centerAngle - wave.HalfAngleRadians + wave.HalfAngleRadians * 2f * u;
                var wobble = MathF.Sin(u * MathF.PI * 5f + phase) * rippleAmp * env;
                var r = MathF.Max(2f, radius + wobble - (2.5f + ((b + i) % 3) * 2.8f) * scale);
                var p = ClampToRect(origin + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * r, boardRect);
                var beadRadius = MathF.Max(1.3f, (2.0f + env * (1.2f + tier * 0.25f)) * scale);
                canvas.DrawCircle(p, beadRadius, BoostHdr(WithAlpha(foamWhite, 0.82f * fade * env), hdrCore));
            }
        }
    }

    private static void DrawCrescentBand(
        CanvasItem canvas,
        Vector2 origin,
        float centerAngle,
        float halfAngle,
        float radius,
        float bandThickness,
        float phase,
        float scale,
        Rect2 boardRect,
        Color fillColor,
        Color outerRim,
        float outerRimWidth)
    {
        const int arcSegments = 20;
        var startAngle = centerAngle - halfAngle;
        var span = halfAngle * 2f;
        var rippleAmp = 2.6f * scale;
        var outer = new Vector2[arcSegments + 1];
        var poly = new Vector2[(arcSegments + 1) * 2];

        for (var s = 0; s <= arcSegments; s++)
        {
            var u = s / (float)arcSegments;
            var env = MathF.Sin(u * MathF.PI);
            var ang = startAngle + span * u;
            var dir = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
            var outerR = MathF.Max(2f, radius + MathF.Sin(u * MathF.PI * 5f + phase) * rippleAmp * env);
            var localBand = bandThickness * MathF.Pow(MathF.Max(0f, env), 0.72f);
            var innerR = MathF.Max(0f, outerR - localBand);
            var outerPt = ClampToRect(origin + dir * outerR, boardRect);
            var innerPt = ClampToRect(origin + dir * innerR, boardRect);
            outer[s] = outerPt;
            poly[s] = outerPt;
            poly[poly.Length - 1 - s] = innerPt;
        }

        canvas.DrawColoredPolygon(poly, fillColor);
        if (outerRimWidth > 0f)
            canvas.DrawPolyline(outer, outerRim, outerRimWidth, true);
    }

    private static void DrawWaveArc(
        CanvasItem canvas,
        Vector2 origin,
        float centerAngle,
        float halfAngle,
        float radius,
        float phase,
        float rippleAmp,
        float scale,
        Rect2 boardRect,
        Color color,
        float width)
    {
        const int arcSegments = 20;
        var startAngle = centerAngle - halfAngle;
        var span = halfAngle * 2f;
        var points = new Vector2[arcSegments + 1];
        for (var s = 0; s <= arcSegments; s++)
        {
            var u = s / (float)arcSegments;
            var env = MathF.Sin(u * MathF.PI);
            var ang = startAngle + span * u;
            var r = MathF.Max(2f, radius + MathF.Sin(u * MathF.PI * 5f + phase) * rippleAmp * env);
            points[s] = ClampToRect(origin + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * r, boardRect);
        }

        canvas.DrawPolyline(points, color, MathF.Max(1f, width), true);
    }

    private static Vector2 ClampToRect(Vector2 point, Rect2 rect) =>
        new(
            Math.Clamp(point.X, rect.Position.X, rect.End.X),
            Math.Clamp(point.Y, rect.Position.Y, rect.End.Y));

    private void DrawWallPulses(CanvasItem canvas, Func<MarbleVec, Vector2> map, float scale)
    {
        var pulses = _fx.WallPulses;
        for (var i = 0; i < pulses.Count; i++)
        {
            var pulse = pulses[i];
            var progress = Math.Clamp(pulse.Age / pulse.Duration, 0f, 1f);
            var fade = (1f - progress) * (1f - progress) * pulse.Intensity;
            var pos = map(new MarbleVec(pulse.X, pulse.Y));
            var tangent = new Vector2(-pulse.NormalY, pulse.NormalX);
            var halfLen = (10f + EaseOutCubic(progress) * 42f) * scale;
            var a = pos - tangent * halfLen;
            var b = pos + tangent * halfLen;
            if (!Compact)
                canvas.DrawLine(a, b, BoostHdr(WithAlpha(KemoPalette.Accent, fade * 0.55f), 1.35f), 6.5f, true);
            canvas.DrawLine(a, b, BoostHdr(WithAlpha(Colors.White, fade * 0.95f), 1.5f), 2.2f, true);
        }
    }

    #endregion

    #region 瞄准线（含折射箭头）与机械发射器

    private string? DrawAimPreview(
        MarbleRuntime runtime,
        MarblePhysicsConfig config,
        Vector2 pointer,
        Func<MarbleVec, Vector2> map,
        float scale)
    {
        var launch = map(config.LaunchOrigin);
        var direction = pointer - launch;
        if (direction.IsZeroApprox())
            return null;

        var path = runtime.PredictNextLaunch(direction.Angle(), config.Height * 1.15f);
        if (path is null)
            return null;

        var alpha = _fx.AimAlpha;
        MarbleBallSpec? head = runtime.Queue.Count > 0 ? runtime.Queue[0] : null;
        var tint = ResolveMarbleColor(head?.Color ?? MarbleColor.None);
        var points = path.PathPoints;
        if (points.Count > 1)
        {
            var maxDist = MathF.Max(1f, path.PathLength * scale);
            var spacing = Compact ? 10f : 15f;
            var nextDot = _fx.Clock * 42f % spacing;
            var travelled = 0f;
            var dotScale = Compact ? 0.7f : 1f;

            for (var i = 1; i < points.Count; i++)
            {
                var a = map(points[i - 1]);
                var b = map(points[i]);
                var segLen = a.DistanceTo(b);
                if (segLen <= 0.01f)
                    continue;

                while (nextDot <= travelled + segLen)
                {
                    var pos = a.Lerp(b, (nextDot - travelled) / segLen);
                    var t = Math.Clamp(nextDot / maxDist, 0f, 1f);
                    var dotAlpha = Mathf.Lerp(0.92f, 0.42f, t) * alpha;
                    var dotRadius = Mathf.Lerp(2.4f, 1.5f, t) * dotScale;
                    DrawCircle(pos, dotRadius, WithAlpha(LerpColor(tint, Colors.White, 0.35f), dotAlpha), true, -1f, true);
                    nextDot += spacing;
                }

                travelled += segLen;
            }
        }

        string? hitPegId = null;
        if (path.FirstCollisionPoint is { } hit)
        {
            var hitScreen = map(hit);
            var headRadius = head?.Radius ?? config.BallRadius;
            var screenRadius = MathF.Max(3.5f, headRadius * scale);
            var breathe = 1f + 0.08f * MathF.Sin(_fx.Clock * 8f);
            DrawCircle(hitScreen, screenRadius, WithAlpha(tint, 0.16f * alpha), true);
            DrawArc(hitScreen, screenRadius * breathe, 0f, Mathf.Tau, 28, WithAlpha(Colors.White, 0.85f * alpha), 1.8f, true);

            // 折射反弹方向小箭头：从路径折线中提取首次撞点之后的首段有效方向
            if (!Compact && TryResolveBounceDirection(hit, points, out var bounceDir))
            {
                var arrowLen = Math.Clamp(44f * scale, 26f, 54f);
                var tip = hitScreen + bounceDir * arrowLen;
                var arrowColor = WithAlpha(LerpColor(tint, TierGold, 0.42f), 0.85f * alpha);
                DrawLine(hitScreen + bounceDir * (screenRadius * 0.6f), tip, arrowColor, 2f, true);
                var back = -bounceDir;
                var perp = new Vector2(-bounceDir.Y, bounceDir.X);
                DrawLine(tip, tip + back * 8f + perp * 5f, arrowColor, 1.8f, true);
                DrawLine(tip, tip + back * 8f - perp * 5f, arrowColor, 1.8f, true);
            }

            foreach (var peg in runtime.Pegs)
            {
                if (MarbleVec.Distance(hit, peg.Position) <= headRadius + peg.Radius + 2.5f)
                {
                    hitPegId = peg.Id;
                    break;
                }
            }
        }

        return hitPegId;
    }

    private static bool TryResolveBounceDirection(MarbleVec hit, IReadOnlyList<MarbleVec> points, out Vector2 dir)
    {
        dir = Vector2.Zero;
        var foundHit = false;
        for (var i = 0; i < points.Count - 1; i++)
        {
            if (!foundHit && MarbleVec.Distance(points[i], hit) <= 2.5f)
                foundHit = true;

            if (!foundHit)
                continue;

            var dx = points[i + 1].X - points[i].X;
            var dy = points[i + 1].Y - points[i].Y;
            var lenSq = dx * dx + dy * dy;
            if (lenSq >= 16f)
            {
                dir = new Vector2(dx, dy) / MathF.Sqrt(lenSq);
                return true;
            }
        }
        return false;
    }

    private void DrawLauncher(MarbleRuntime? runtime, MarblePhysicsConfig config, Func<MarbleVec, Vector2> map, float scale)
    {
        var launch = map(config.LaunchOrigin);
        MarbleBallSpec? head = runtime is { Queue.Count: > 0 } ? runtime.Queue[0] : null;
        var headRadius = head?.Radius ?? config.BallRadius;
        var launchRadius = MathF.Max(3f, headRadius * scale);
        var tint = ResolveMarbleColor(head?.Color ?? MarbleColor.None);

        var dir = new Vector2(MathF.Cos(_fx.LauncherAngle), MathF.Sin(_fx.LauncherAngle));
        var perp = new Vector2(-dir.Y, dir.X);
        var recoil = _fx.LauncherRecoil;
        var recoilVec = -dir * (recoil * MathF.Max(4f, launchRadius * 0.7f));
        var center = launch + recoilVec;
        var canLaunch = runtime?.CanLaunch == true && head is not null;

        var ringRadius = launchRadius + (Compact ? 3.5f : 8.5f);
        var spin = _fx.Clock * 0.85f;
        var ringColor = canLaunch ? LerpColor(new Color("8f8bc4"), tint, 0.45f) : new Color("5c5882");

        // 底座外环（分段旋转光弧，强化发射机台感）
        if (Compact)
        {
            DrawArc(launch, ringRadius, 0f, Mathf.Tau, 28, ringColor, 1.1f, true);
        }
        else
        {
            for (var i = 0; i < 3; i++)
            {
                var start = spin + i * (MathF.Tau / 3f);
                DrawArc(launch, ringRadius, start, start + MathF.Tau / 3f * 0.72f, 20, ringColor, 1.8f, true);
            }

            // 机械双翼导轨与炮口方向尖标
            var clawGap = launchRadius + 4.5f - recoil * 2.2f;
            var railBack = -dir * (launchRadius * 0.35f) + recoilVec;
            var railTip = dir * (launchRadius * 1.65f) + recoilVec;
            var metal = canLaunch ? new Color("d5dbff") : new Color("7d7fa6");
            var railTint = canLaunch ? LerpColor(metal, tint, 0.35f) : metal;

            DrawLine(launch + railBack + perp * clawGap, launch + railTip + perp * (clawGap * 0.62f), railTint, 2.2f, true);
            DrawLine(launch + railBack - perp * clawGap, launch + railTip - perp * (clawGap * 0.62f), railTint, 2.2f, true);

            // 方向指针尖标（复用顶点缓冲，防退化）
            var ptrBase = launch + dir * (ringRadius + 2f) + recoilVec * 0.5f;
            var ptrTip = ptrBase + dir * 7.5f;
            _triPts[0] = ptrTip;
            _triPts[1] = ptrBase + perp * 4.5f;
            _triPts[2] = ptrBase - perp * 4.5f;
            var ptrColor = WithAlpha(canLaunch ? tint.Lightened(0.3f) : metal, canLaunch ? 0.95f : 0.5f);
            _triCols[0] = ptrColor;
            _triCols[1] = ptrColor;
            _triCols[2] = ptrColor;
            DrawPrimitive(_triPts, _triCols, []);
        }

        if (canLaunch && head is { } spec)
        {
            var breath = 1f + 0.045f * MathF.Sin(_fx.Clock * 5.2f);
            var r = launchRadius * breath;
            var ghost = MarbleBallTraitsRules.Has(spec.Traits, MarbleBallTraits.GhostThroughPegs);
            DrawOrb(center, r, ghost ? Ghost : tint, ghost ? 0.48f : 1f);
            if (!Compact)
                DrawBallTraitMarkers(center, r, spec.Traits, spec.Effects, isPreview: true);
        }
    }

    #endregion

    #region 撞钉与弹珠（分级材质 / 徽记 / 词条可视化）

    private void DrawPegs(MarbleRuntime runtime, string? aimedPegId, Func<MarbleVec, Vector2> map, float scale, Font? font)
    {
        foreach (var peg in runtime.Pegs)
        {
            var state = _fx.GetPegState(peg.Id);
            var recoil = state is not null ? new Vector2(state.OffsetX * scale, state.OffsetY * scale) : Vector2.Zero;
            var center = map(peg.Position) + recoil;
            var scaleMul = state is not null ? 1f + state.ScaleOffset : 1f;
            var radius = MathF.Max(1.5f, peg.Radius * scale * scaleMul);
            var flash = state?.Flash ?? 0f;
            var lit = state?.Lit ?? 0f;
            var tint = ResolveMarbleColor(peg.Color);

            // 瞄准锁定四段旋转准星
            if (!Compact && peg.Id == aimedPegId)
            {
                var lockR = radius + 6.5f + MathF.Sin(_fx.Clock * 10f) * 1.4f;
                var spin = _fx.Clock * 2.2f;
                var lockCol = WithAlpha(LerpColor(MarbleBlue, Colors.White, 0.35f), _fx.AimAlpha);
                for (var i = 0; i < 4; i++)
                {
                    var s = spin + i * (MathF.PI * 0.5f);
                    DrawArc(center, lockR, s - 0.32f, s + 0.32f, 10, lockCol, 2f, true);
                }
            }

            if (peg.AttachedEffect is { } effect)
                DrawPegEffectVisual(runtime, peg.Id, effect, center, radius, state?.ChargePulse ?? 0f);

            // 分层立体撞钉：投射阴影 -> 金属底座 -> 渐变顶面 -> 本发点亮内环 -> 高点金属包边 -> 弧光
            DrawCircle(center + new Vector2(0f, radius * 0.2f), radius * 1.03f, new Color(0f, 0f, 0f, 0.36f), true, -1f, true);
            DrawCircle(center + Vector2.Down * radius * 0.11f, radius, tint.Darkened(0.56f), true, -1f, true);

            var litBoost = MathF.Min(1f, flash * 0.85f + lit * 0.18f);
            var faceColor = tint.Lightened(litBoost);
            DrawCircle(center, radius, faceColor, true, -1f, true);
            if (radius >= 4f)
                DrawCircle(center + new Vector2(-radius * 0.12f, -radius * 0.14f), radius * 0.72f, faceColor.Lightened(0.14f), true, -1f, true);

            // 高点或大合并钉追加金属双高光边
            if (!Compact && (peg.Points >= 5 || peg.Radius >= 16f))
                DrawArc(center, radius * 0.94f, 0f, Mathf.Tau, 28, WithAlpha(TierGold.Lerp(Colors.White, 0.4f), 0.78f), 1.3f, true);

            // 本发已命中常亮内环
            if (lit > 0.02f && radius >= 4f)
                DrawArc(center, radius * 0.78f, 0f, Mathf.Tau, 24, WithAlpha(Colors.White, lit * 0.78f), MathF.Max(1f, radius * 0.1f), true);

            if (radius >= 6f)
                DrawArc(center, radius * 0.84f, 3.68f, 4.72f, 12, WithAlpha(Colors.White, 0.76f), MathF.Max(1f, radius * 0.09f), true);

            if (font is null)
                continue;
            var label = peg.Points.ToString(CultureInfo.InvariantCulture);
            if (radius < 8f)
            {
                DrawPixelDigits(center.Round(), label, 1f, Ink, Colors.Transparent);
                continue;
            }

            var fontSize = peg.Radius * scale >= 17f ? 24 : 12;
            var size = font.GetStringSize(label, HorizontalAlignment.Left, -1f, fontSize);
            var fit = MathF.Min(1f, radius * 1.65f / MathF.Max(1f, size.X));
            DrawSetTransform(center.Round(), 0f, Vector2.One * MathF.Min(fit, scaleMul));
            var baseline = new Vector2(-size.X * 0.5f, font.GetAscent(fontSize) - size.Y * 0.5f).Round();
            DrawString(font, baseline, label, HorizontalAlignment.Left, -1f, fontSize, Ink);
            DrawSetTransform(Vector2.Zero);
        }
    }

    private void DrawPegEffectVisual(MarbleRuntime runtime, string pegId, MarblePegEffect effect, Vector2 center, float radius, float chargePulse)
    {
        switch (effect.Kind)
        {
            case EMarblePegEffectKind.Charge:
            {
                var (current, max) = runtime.GetChargePegProgress(pegId);
                DrawChargeRing(center, radius, current, max, chargePulse);
                break;
            }
            case EMarblePegEffectKind.Bomb:
            {
                var pulse = 0.55f + 0.45f * MathF.Sin(_fx.Clock * 9.5f);
                DrawArc(center, radius + (Compact ? 2f : 3.2f), 0f, Mathf.Tau, 28, WithAlpha(Blast, 0.65f + pulse * 0.35f), Compact ? 1.4f : 2.1f, true);
                if (!Compact)
                {
                    var fuseStart = center + new Vector2(radius * 0.65f, -radius * 0.65f);
                    var fuseTip = fuseStart + new Vector2(4.2f, -4.6f);
                    DrawLine(fuseStart, fuseTip, WithAlpha(Colors.White, 0.9f), 1.4f, true);
                    DrawCircle(fuseTip, 1.8f + pulse * 1.2f, LerpColor(Blast, Colors.White, pulse), true);
                }
                break;
            }
            case EMarblePegEffectKind.Chain:
            {
                var ringR = radius + (Compact ? 2f : 3.6f);
                DrawArc(center, ringR, 0f, Mathf.Tau, 28, WithAlpha(MarbleGreen, 0.85f), Compact ? 1.3f : 1.7f, true);
                if (!Compact)
                {
                    var spin = _fx.Clock * 2.1f;
                    for (var i = 0; i < 4; i++)
                    {
                        var node = center + Vector2.FromAngle(spin + i * MathF.PI * 0.5f) * ringR;
                        DrawDiamond(node, 2.8f, MarbleGreen.Lightened(0.35f), Colors.White);
                    }
                }
                break;
            }
            case EMarblePegEffectKind.Burning:
            {
                DrawArc(center, radius + 2.2f, 0f, Mathf.Tau, 24, WithAlpha(MarbleRed, 0.85f), 1.6f, true);
                if (!Compact)
                {
                    for (var i = 0; i < 3; i++)
                    {
                        var phase = (_fx.Clock * 3.2f + i * 0.37f) % 1f;
                        var sway = MathF.Sin(_fx.Clock * 10f + i * 2.3f) * 2.6f;
                        var fx = center.X + (i - 1) * radius * 0.55f + sway;
                        var fy = center.Y - radius * 0.65f - phase * (radius * 0.85f + 5f);
                        var alpha = (1f - phase) * 0.9f;
                        DrawCircle(new Vector2(fx, fy), (1f - phase) * 2.4f + 0.8f, WithAlpha(LerpColor(MarbleRed, TierGold, phase), alpha), true);
                    }
                }
                break;
            }
            case EMarblePegEffectKind.Spawn:
            {
                DrawArc(center, radius + 2.4f, 0f, Mathf.Tau, 24, WithAlpha(SpawnGreen, 0.9f), 1.7f, true);
                if (!Compact)
                {
                    var sprout = center + new Vector2(0f, -(radius + 4.5f));
                    DrawDiamond(sprout, 3.6f, SpawnGreen, Colors.White);
                }
                break;
            }
            default:
                DrawArc(center, radius + 2f, 0f, Mathf.Tau, 28, TierGold, 1.4f, true);
                break;
        }

        // 膨胀词条小箭头提示
        if (!Compact && effect.ExpandRadiusOnHit > 0f)
        {
            var arrowCol = WithAlpha(Colors.White, 0.72f);
            var side = radius + 4.5f;
            DrawLine(center + new Vector2(-side, 0f), center + new Vector2(-side - 3.5f, 0f), arrowCol, 1.4f, true);
            DrawLine(center + new Vector2(side, 0f), center + new Vector2(side + 3.5f, 0f), arrowCol, 1.4f, true);
        }

        // 剩余触发次数小圆点（1..5）
        if (!Compact && effect.RemainingTriggers is > 0 and <= 5 and var rem)
        {
            var spacing = 5.2f;
            var startX = center.X - (rem - 1) * spacing * 0.5f;
            var y = center.Y + radius + 5.2f;
            for (var i = 0; i < rem; i++)
            {
                var p = new Vector2(startX + i * spacing, y);
                DrawCircle(p, 2.2f, OutlineColor, true);
                DrawCircle(p, 1.5f, TierGold, true);
            }
        }
    }

    private void DrawChargeRing(Vector2 center, float radius, int current, int max, float pulse)
    {
        var ring = radius + (Compact ? 2f : 5.2f);
        var segments = Math.Clamp(max, 1, Compact ? 4 : 12);
        var filled = max > 0 ? current / (float)max * segments : 1f;
        var step = Mathf.Tau / segments;
        for (var i = 0; i < segments; i++)
        {
            var start = i * step - Mathf.Pi / 2f;
            var span = step * 0.86f;
            var width = Compact ? 1.2f : 2.3f;
            DrawArc(center, ring, start, start + span, 20, WithAlpha(TierGold, 0.34f), width, true);
            if (filled > i)
                DrawArc(center, ring, start, start + span * MathF.Min(1f, filled - i), 20, TierGold, width, true);
        }
        if (Compact || pulse <= 0f)
            return;
        for (var i = 0; i < 6; i++)
        {
            var offset = Vector2.FromAngle(i * Mathf.Tau / 6f + pulse) * (ring + 22f * pulse * pulse);
            DrawFlareOn(this, center + offset, Vector2.Right, 5.5f * pulse, TierGold);
        }
    }

    private void DrawActiveBalls(MarbleRuntime runtime, Func<MarbleVec, Vector2> map, float scale, Font? font)
    {
        foreach (var ball in runtime.ActiveBalls)
        {
            var state = _fx.GetBallState(ball.Id);
            var interpPos = _fx.GetInterpolatedBallPosition(ball, _interpAlpha);
            var center = map(interpPos);
            var radius = MathF.Max(1.8f, ball.Radius * scale);
            var ghost = MarbleBallTraitsRules.Has(ball.Traits, MarbleBallTraits.GhostThroughPegs);
            var tint = ghost ? Ghost : ResolveMarbleColor(ball.Color);
            var bodyAlpha = ghost ? 0.48f : 1f;

            // 速度拉伸与碰撞挤压
            var speed = ball.Velocity.Length;
            var stretchAngle = speed > 25f ? MathF.Atan2(ball.Velocity.Y, ball.Velocity.X) : 0f;
            var speedStretch = Math.Clamp((speed - 300f) / 1200f, 0f, 1f) * 0.2f;
            var scaleX = 1f + speedStretch;
            var scaleY = 1f - speedStretch * 0.55f;
            var drawAngle = stretchAngle;

            if (state is { Squash: > 0.05f })
            {
                var sq = state.Squash * 0.3f;
                drawAngle = state.SquashAngle;
                scaleX = 1f - sq;
                scaleY = 1f + sq * 0.8f;
            }

            var glowFlash = state?.GlowFlash ?? 0f;

            // 立体宝石弹珠本体（暗边压底 + 饱满色体 + 发光内芯 + 左上高光 + 右下反光）
            DrawSetTransform(center, drawAngle, new Vector2(scaleX, scaleY));
            DrawCircle(Vector2.Zero, radius, WithAlpha(tint.Darkened(0.32f), bodyAlpha), true, -1f, true);
            DrawCircle(Vector2.Zero, radius * 0.90f, WithAlpha(LerpColor(tint, Colors.White, 0.22f + glowFlash * 0.4f), bodyAlpha), true, -1f, true);
            DrawCircle(new Vector2(-radius * 0.14f, -radius * 0.16f), radius * 0.62f, WithAlpha(LerpColor(tint, Colors.White, 0.68f + glowFlash * 0.30f), bodyAlpha), true, -1f, true);
            DrawSetTransform(Vector2.Zero);

            if (radius >= 4f)
            {
                DrawCircle(center + new Vector2(-radius * 0.30f, -radius * 0.32f), radius * 0.24f, WithAlpha(Colors.White, 0.96f * bodyAlpha), true);
                DrawArc(center, radius * 0.78f, 0.35f, 1.35f, 8, WithAlpha(tint.Lightened(0.5f), 0.55f * bodyAlpha), 1.1f, true);
            }

            // 词条与自带效果可视化（幽体 / 无重力 / 自带爆弹 / 连锁 / 首次生成）
            DrawBallTraitMarkers(center, radius, ball.Traits, ball.Effects, isPreview: false);

            // 生命周期倒计时圆环
            if (ball.RemainingLifetimeSeconds is { } remaining && ball.LifetimeSeconds is { } lifetime && lifetime > 0f)
            {
                var lifeRatio = Math.Clamp(remaining / lifetime, 0f, 1f);
                var lifeColor = lifeRatio > 0.3f ? new Color("a78bfa") : KemoPalette.Danger;
                var lifeStart = -MathF.PI * 0.5f;
                DrawArc(center, radius + 3.8f, lifeStart, lifeStart + Mathf.Tau * lifeRatio, 24,
                    WithAlpha(lifeColor, 0.9f), Compact ? 1.2f : 1.9f, true);
            }

            // 高点数弹珠中央标注
            if (font is not null && !Compact && ball.Points > 1 && radius >= 6.5f)
            {
                var label = ball.Points.ToString(CultureInfo.InvariantCulture);
                var fontSize = Mathf.Clamp((int)(radius * 1.15f), 8, 15);
                var textPos = new Vector2(center.X - radius, center.Y + fontSize * 0.35f);
                DrawString(font, textPos, label, HorizontalAlignment.Center, radius * 2f, fontSize, DeepBoardBg);
            }

            // 困球预警旋转红环
            if (ball.IsStuckWarning)
            {
                var pulse = 0.55f + 0.45f * MathF.Sin(_fx.Clock * 12f);
                var warnRadius = radius + 4.5f;
                var spin = _fx.Clock * 4.8f;
                DrawArc(center, warnRadius, spin, spin + MathF.PI * 1.3f, 24, WithAlpha(KemoPalette.Danger, 0.5f + pulse * 0.5f), 2.2f, true);
            }
        }
    }

    private void DrawBallTraitMarkers(
        Vector2 center,
        float radius,
        MarbleBallTraits traits,
        IReadOnlyList<IMarbleBallEffect> effects,
        bool isPreview)
    {
        if (MarbleBallTraitsRules.Has(traits, MarbleBallTraits.GhostThroughPegs))
        {
            var spin = _fx.Clock * 2.4f;
            var r = radius + 2.6f;
            for (var i = 0; i < 4; i++)
            {
                var s = spin + i * (MathF.PI * 0.5f);
                DrawArc(center, r, s, s + 0.9f, 8, WithAlpha(Ghost.Lightened(0.45f), 0.9f), 1.3f, true);
            }
        }

        if (MarbleBallTraitsRules.Has(traits, MarbleBallTraits.IgnoreGravity))
        {
            var r = radius + (Compact ? 1.8f : 3.4f);
            var wingCol = WithAlpha(AntiGravityCyan, 0.85f);
            DrawArc(center, r, -0.55f, 0.55f, 10, wingCol, Compact ? 1.1f : 1.7f, true);
            DrawArc(center, r, MathF.PI - 0.55f, MathF.PI + 0.55f, 10, wingCol, Compact ? 1.1f : 1.7f, true);
        }

        if (Compact || effects.Count == 0)
            return;

        var hasBomb = false;
        var hasChain = false;
        var hasSpawn = false;
        for (var i = 0; i < effects.Count; i++)
        {
            var eff = effects[i];
            if (eff.IsExhausted)
                continue;
            switch (eff)
            {
                case MarbleBallBombEffect: hasBomb = true; break;
                case MarbleBallChainEffect: hasChain = true; break;
                case MarbleBallFirstHitSpawnEffect: hasSpawn = true; break;
            }
        }

        if (hasBomb)
        {
            var pulse = 0.5f + 0.5f * MathF.Sin(_fx.Clock * 12f);
            DrawArc(center, radius + 2.2f, 0f, Mathf.Tau, 24, WithAlpha(Blast, 0.65f + pulse * 0.35f), isPreview ? 1.8f : 2.1f, true);
        }

        if (hasChain)
        {
            var orbitR = radius + 4.2f;
            var angle = _fx.Clock * 4.2f;
            for (var i = 0; i < 2; i++)
            {
                var p = center + Vector2.FromAngle(angle + i * MathF.PI) * orbitR;
                DrawCircle(p, 2.1f, MarbleGreen.Lightened(0.35f), true);
            }
        }

        if (hasSpawn)
        {
            var orbitR = radius + 4.2f;
            var angle = -_fx.Clock * 3.1f + 0.8f;
            var p = center + Vector2.FromAngle(angle) * orbitR;
            DrawDiamond(p, 2.6f, SpawnGreen, Colors.White);
        }
    }

    /// <summary>植物族特殊碰撞物：小型旋转菱形（复用预分配顶点缓冲，零 GC）。</summary>
    private void DrawSpecialObjects(MarbleRuntime runtime, Func<MarbleVec, Vector2> map, float scale, Font? font)
    {
        var outlineColor = WithAlpha(Colors.White, 0.82f);
        var lineWidth = MathF.Max(1f, scale);

        foreach (var special in runtime.SpecialObjects)
        {
            var center = map(_fx.GetInterpolatedSpecialPosition(special, _interpAlpha));
            var radius = MathF.Max(1.5f, special.Radius * scale);
            var tint = ResolveMarbleColor(special.Color);
            var spin = _fx.Clock * 5.2f + special.Id * 0.7f;

            if (special.Velocity.LengthSquared > 900f)
            {
                var back = new Vector2(-special.Velocity.X, -special.Velocity.Y).Normalized() * radius * 2.4f;
                DrawLine(center, center + back, WithAlpha(tint, 0.28f), MathF.Max(1f, radius * 0.55f), true);
            }

            for (var i = 0; i < 4; i++)
            {
                var angle = spin + i * (MathF.PI * 0.5f);
                var pt = center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
                _quad[i] = pt;
                _polyLine5[i] = pt;
            }
            _polyLine5[4] = _quad[0];

            DrawColoredPolygon(_quad, WithAlpha(LerpColor(tint, Colors.White, 0.28f), 0.96f));
            DrawPolyline(_polyLine5, outlineColor, lineWidth, true);
            DrawCircle(center + new Vector2(-radius * 0.22f, -radius * 0.22f), radius * 0.22f, WithAlpha(Colors.White, 0.9f), true);

            if (font is not null && !Compact && special.Points > 1 && radius >= 5f)
            {
                var label = special.Points.ToString(CultureInfo.InvariantCulture);
                var fontSize = Mathf.Clamp((int)(radius * 1.15f), 8, 14);
                var textPos = new Vector2(center.X - radius, center.Y + fontSize * 0.35f);
                DrawString(font, textPos, label, HorizontalAlignment.Center, radius * 2f, fontSize, DeepBoardBg);
            }
        }
    }

    private void RefreshStrikeForecasts(MarbleRuntime runtime)
    {
        if (ReferenceEquals(_forecastRuntime, runtime) && _forecastStepIndex == runtime.StepIndex)
            return;

        _forecastRuntime = runtime;
        _forecastStepIndex = runtime.StepIndex;
        _strikeForecasts.Clear();
        if (Compact)
            return;

        foreach (var ball in runtime.ActiveBalls)
        {
            if (runtime.TryForecastNextStrike(ball, StrikeForecastSteps, out var forecast))
                _strikeForecasts[ball.Id] = forecast;
        }
    }

    private void DrawBombWarnings(MarbleRuntime runtime, Func<MarbleVec, Vector2> map, float scale, Rect2 rect)
    {
        if (Compact)
            return;
        foreach (var ball in runtime.ActiveBalls)
        {
            if (!_strikeForecasts.TryGetValue(ball.Id, out var forecast) || forecast.StepsUntilStrike > 24 ||
                forecast.BombCenter is not { } origin || forecast.BombSize is not { } size)
                continue;
            var radius = MarblePhysicsConfig.GetBombRadius(size) * MathF.Max(0.1f, ball.Radius / runtime.Config.BallRadius) * scale;
            var color = WithAlpha(Blast, 0.60f - forecast.StepsUntilStrike * 0.018f);
            if (float.IsFinite(radius))
                DrawArc(map(origin), radius, 0f, Mathf.Tau, 64, color, 1.4f, true);
            else
                DrawRect(rect.Grow(-1f), color, false, 2f);
        }
    }

    private void DrawStrikeForecast(CanvasItem canvas, Vector2 center, float radius, MarbleStrikeForecast forecast, Font? font)
    {
        var pulse = 0.5f + 0.5f * MathF.Sin(_fx.Clock * 14f);
        var ringRadius = radius + 3.2f + pulse * 2.2f;
        if (forecast.TriggersBomb)
        {
            canvas.DrawArc(center, ringRadius, 0f, Mathf.Tau, 28, WithAlpha(Blast, 0.55f + pulse * 0.45f), 2.4f, true);
            ringRadius += 3.2f;
        }
        if (forecast.TriggersCCount)
            canvas.DrawArc(center, ringRadius, 0f, Mathf.Tau, 28, WithAlpha(TierGold, 0.55f + pulse * 0.45f), 2f, true);

        var badgeRadius = Math.Clamp(radius * 0.6f, 5f, 8.5f);
        var count = (forecast.TriggersCCount ? 1 : 0) + (forecast.TriggersBomb ? 1 : 0);
        var cursor = center.X - (count - 1) * (badgeRadius + 1f) * 0.5f;
        var y = center.Y - radius - badgeRadius - 4f;

        if (forecast.TriggersCCount)
        {
            var pos = new Vector2(cursor, y);
            canvas.DrawCircle(pos, badgeRadius, WithAlpha(OutlineColor, 0.92f), true);
            canvas.DrawCircle(pos, badgeRadius * 0.8f, WithAlpha(TierGold, 0.9f + pulse * 0.1f), true);
            if (font is not null)
            {
                var fontSize = Mathf.Clamp((int)(badgeRadius * 1.5f), 8, 14);
                var textSize = font.GetStringSize("C", HorizontalAlignment.Left, -1f, fontSize);
                var baseline = new Vector2(pos.X - textSize.X * 0.5f, pos.Y + font.GetAscent(fontSize) - textSize.Y * 0.5f);
                canvas.DrawString(font, baseline, "C", HorizontalAlignment.Left, -1f, fontSize, DeepBoardBg);
            }
            cursor += badgeRadius + 1f;
        }

        if (forecast.TriggersBomb)
        {
            var pos = new Vector2(cursor, y);
            canvas.DrawCircle(pos, badgeRadius, WithAlpha(OutlineColor, 0.92f), true);
            canvas.DrawCircle(pos, badgeRadius * 0.8f, WithAlpha(TierRose, 0.85f + pulse * 0.15f), true);
            var fuse = pos + new Vector2(badgeRadius * 0.2f, -badgeRadius * 0.4f);
            var spark = pos + new Vector2(badgeRadius * 0.6f, -badgeRadius * 0.85f);
            canvas.DrawLine(fuse, spark, WithAlpha(Colors.White, 0.9f), 1.4f, true);
            canvas.DrawCircle(spark, 1.5f + pulse * 0.8f, WithAlpha(Colors.White, 0.75f + pulse * 0.25f), true);
        }
    }

    private void DrawOrb(Vector2 center, float radius, Color tint, float alpha)
    {
        DrawCircle(center, radius, WithAlpha(tint.Darkened(0.32f), alpha), true, -1f, true);
        DrawCircle(center, radius * 0.9f, WithAlpha(LerpColor(tint, Colors.White, 0.25f), alpha), true, -1f, true);
        DrawCircle(center + new Vector2(-radius * 0.14f, -radius * 0.16f), radius * 0.62f, WithAlpha(LerpColor(tint, Colors.White, 0.72f), alpha), true, -1f, true);
        if (radius >= 4f)
            DrawCircle(center + new Vector2(-radius * 0.30f, -radius * 0.32f), radius * 0.24f, WithAlpha(Colors.White, 0.95f * alpha), true);
    }

    private void DrawDiamond(Vector2 center, float radius, Color fill, Color outline)
    {
        _quad[0] = center + new Vector2(0f, -radius);
        _quad[1] = center + new Vector2(radius * 0.75f, 0f);
        _quad[2] = center + new Vector2(0f, radius);
        _quad[3] = center + new Vector2(-radius * 0.75f, 0f);
        _polyLine5[0] = _quad[0];
        _polyLine5[1] = _quad[1];
        _polyLine5[2] = _quad[2];
        _polyLine5[3] = _quad[3];
        _polyLine5[4] = _quad[0];
        DrawColoredPolygon(_quad, fill);
        DrawPolyline(_polyLine5, outline, 1f, true);
    }

    #endregion

    #region 顶层 Additive 特效（HDR 冲击波 / 闪电链 / 火花 / Shader 兜底）

    private void DrawShockwaves(CanvasItem canvas, Func<MarbleVec, Vector2> map, float scale)
    {
        var waves = _fx.Shockwaves;
        for (var i = 0; i < waves.Count; i++)
        {
            var wave = waves[i];
            var t = Math.Clamp(wave.Age / wave.Duration, 0f, 1f);
            var eased = EaseOutCubic(t);
            var fade = (1f - t) * (1f - t);
            var center = map(new MarbleVec(wave.X, wave.Y));
            var baseTint = wave.Color == MarbleColor.None ? TierColor(wave.Tier) : ResolveMarbleColor(wave.Color);

            if (wave.IsFlash)
            {
                var axis = new Vector2(wave.NormalX, wave.NormalY);
                var flashBase = wave.StartRadius * scale * 3.1f;
                var length = (Compact ? Math.Clamp(flashBase, 4f, 16f) : Math.Clamp(flashBase, 14f, 52f)) * (1f - t);
                DrawSoftGlowOn(canvas, center, length * 0.55f, baseTint, fade, hdrBoost: Compact ? 1f : 1.4f);
                DrawFlareOn(canvas, center, axis.Orthogonal(), length, BoostHdr(WithAlpha(baseTint, fade), Compact ? 1f : 1.5f));
                DrawFlareOn(canvas, center, axis.Orthogonal(), length * 0.76f, BoostHdr(WithAlpha(Colors.White, fade), Compact ? 1f : 1.75f));
                continue;
            }

            var radius = Mathf.Lerp(wave.StartRadius, wave.EndRadius, eased) * scale;
            var color = LerpColor(baseTint, Colors.White, 0.3f);
            var width = MathF.Max(1f, wave.Thickness * (1f - t * 0.6f));
            var hdr = Compact ? 1f : 1.35f;
            if (!Compact)
                canvas.DrawArc(center, radius, 0f, Mathf.Tau, 32, BoostHdr(WithAlpha(color, fade * 0.35f), hdr), width * 2.8f, true);
            canvas.DrawArc(center, radius, 0f, Mathf.Tau, 32, BoostHdr(WithAlpha(color, fade * 0.95f), hdr), width, true);

            if (wave.IsDouble)
            {
                var innerT = Math.Clamp(t * 1.25f, 0f, 1f);
                var innerRadius = Mathf.Lerp(wave.StartRadius, wave.EndRadius * 0.62f, EaseOutCubic(innerT)) * scale;
                var innerFade = (1f - innerT) * (1f - innerT);
                canvas.DrawArc(center, innerRadius, 0f, Mathf.Tau, 28, BoostHdr(WithAlpha(Colors.White, innerFade * 0.9f), Compact ? 1f : 1.6f), MathF.Max(1f, width * 0.6f), true);
            }
        }
    }

    private void DrawChainArcs(CanvasItem canvas, Func<MarbleVec, Vector2> map, float scale)
    {
        var hdr = Compact ? 1f : 1.55f;
        foreach (var arc in _fx.ChainArcs)
        {
            if (arc.Age < 0f)
                continue;
            var fade = Math.Clamp(1f - arc.Age / arc.Duration, 0f, 1f);
            var start = map(new MarbleVec(arc.StartX, arc.StartY));
            var end = map(new MarbleVec(arc.EndX, arc.EndY));
            var dir = end - start;
            var len = dir.Length();
            if (len < 1f)
                continue;
            var normal = new Vector2(-dir.Y, dir.X) / len;
            var previous = start;
            var steps = Math.Clamp((int)(len / 11f), 4, 22);

            for (var i = 1; i <= steps; i++)
            {
                var frac = i / (float)steps;
                var jitter = MathF.Sin(i * 2.45f + arc.Age * 40f + arc.EndX) * 7f * scale * (1f - MathF.Abs(frac - 0.5f) * 1.2f);
                var next = i == steps ? end : start.Lerp(end, frac) + normal * jitter;
                canvas.DrawLine(previous, next, BoostHdr(WithAlpha(MarbleGreen, fade * 0.35f), hdr), 6.5f, true);
                canvas.DrawLine(previous, next, BoostHdr(WithAlpha(MarbleGreen, fade), hdr), 2.8f, true);
                canvas.DrawLine(previous, next, BoostHdr(WithAlpha(Colors.White, fade), Compact ? 1f : 1.85f), 1.2f, true);

                // 细小分叉电弧增强雷电张力
                if (!Compact && i % 4 == 2 && i < steps - 1)
                {
                    var branchSign = ((i & 4) == 0) ? 1f : -1f;
                    var forkDir = (dir / len * 0.65f + normal * branchSign * 0.76f).Normalized();
                    var forkTip = next + forkDir * (14f + MathF.Abs(jitter) * 1.4f) * scale;
                    canvas.DrawLine(next, forkTip, BoostHdr(WithAlpha(MarbleGreen.Lightened(0.35f), fade * 0.75f), hdr), 1.2f, true);
                }
                previous = next;
            }
            DrawSoftGlowOn(canvas, end, 18f * scale, MarbleGreen, fade, hdrBoost: hdr);
        }
    }

    private void DrawSparks(CanvasItem canvas, Func<MarbleVec, Vector2> map, float scale)
    {
        var sparks = _fx.Sparks;
        var sizeScale = MathF.Max(0.55f, scale);
        var hdr = Compact ? 1f : 1.45f;
        for (var i = 0; i < sparks.Count; i++)
        {
            var spark = sparks[i];
            var t = Math.Clamp(spark.Age / spark.Duration, 0f, 1f);
            var fade = 1f - t * t;
            var pos = map(new MarbleVec(spark.X, spark.Y));
            var size = MathF.Max(1.1f, spark.Size * (1f - t * 0.5f) * sizeScale);
            var sparkTint = spark.ForceWhite
                ? Colors.White
                : spark.Color == MarbleColor.None
                    ? TierColor(spark.Tier)
                    : ResolveMarbleColor(spark.Color);
            var col = BoostHdr(WithAlpha(LerpColor(sparkTint, Colors.White, 0.25f + (1f - t) * 0.45f), fade), hdr);

            if (spark.IsStar)
            {
                var rot = spark.Age * 9f + i;
                var len = size * 2.4f;
                var axis = new Vector2(MathF.Cos(rot), MathF.Sin(rot)) * len;
                var perp = new Vector2(-axis.Y, axis.X);
                var lineW = MathF.Max(1f, size * 0.45f);
                canvas.DrawLine(pos - axis, pos + axis, col, lineW, true);
                canvas.DrawLine(pos - perp, pos + perp, col, lineW, true);
                canvas.DrawCircle(pos, size * 0.55f, BoostHdr(WithAlpha(Colors.White, fade), Compact ? 1f : 1.7f), true);
                continue;
            }

            var vel = new Vector2(spark.Vx, spark.Vy) * scale;
            var tail = pos - vel * 0.048f;
            if (tail.DistanceSquaredTo(pos) < size * size)
            {
                canvas.DrawCircle(pos, size, col, true);
            }
            else
            {
                canvas.DrawLine(tail, pos, col, MathF.Max(1f, size * 0.9f), true);
                canvas.DrawCircle(pos, size * 0.5f, BoostHdr(WithAlpha(Colors.White, fade), Compact ? 1f : 1.6f), true);
            }
        }
    }

    private void DrawLaserFallback(Func<MarbleVec, Vector2> map, float scale, Rect2 boardRect)
    {
        foreach (var laser in _fx.Lasers)
        {
            var t = Math.Clamp(laser.Age / laser.Duration, 0f, 1f);
            var fade = (1f - t) * (1f - t);
            var start = map(new MarbleVec(laser.StartX, laser.StartY));
            var end = map(new MarbleVec(laser.EndX, laser.EndY));
            var tint = laser.Color == MarbleColor.None ? Colors.White : ResolveMarbleColor(laser.Color);
            if (!float.IsFinite(laser.HalfWidth))
                DrawRect(boardRect, WithAlpha(tint, fade * 0.22f));
            DrawLine(start, end, WithAlpha(tint, fade * 0.65f), 8f, true);
            DrawLine(start, end, WithAlpha(Colors.White, 1f - t), 3f, true);
        }
    }

    private void DrawBombsFallback(Func<MarbleVec, Vector2> map, float scale)
    {
        foreach (var bomb in _fx.Bombs)
        {
            var t = Math.Clamp(bomb.Age / bomb.Duration, 0f, 1f);
            var center = map(new MarbleVec(bomb.X, bomb.Y));
            var front = bomb.Radius * scale * EaseOutCubic(MathF.Min(1f, t * 2f));
            var fade = 1f - t;
            DrawCircle(center, front, WithAlpha(Blast, 0.28f * fade * fade), true);
            if (front > 1f)
                DrawArc(center, front, 0f, Mathf.Tau, 64, WithAlpha(TierGold, fade), 3f * fade + 1f, true);
        }
    }

    #endregion

    #region HUD 清晰层（屏闪 / 飘字 / 累加器 / 连击角标）

    private void DrawScreenFlash(CanvasItem canvas, Rect2 boardRect)
    {
        var alpha = _fx.ScreenFlashAlpha;
        if (alpha <= 0.01f)
            return;

        var color = _fx.ScreenFlashWhite
            ? Colors.White
            : LerpColor(TierColor(_fx.ScreenFlashTier), Colors.White, 0.5f);
        canvas.DrawRect(boardRect, WithAlpha(color, alpha * (Compact ? 0.05f : 0.12f)), filled: true);
    }

    private void DrawPopups(CanvasItem canvas, Func<MarbleVec, Vector2> map, Font? font)
    {
        if (font is null || Compact)
            return;

        var popups = _fx.Popups;
        for (var i = 0; i < popups.Count; i++)
        {
            var popup = popups[i];
            var t = Math.Clamp(popup.Age / popup.Duration, 0f, 1f);
            var popScale = t < 0.2f
                ? Mathf.Lerp(0.4f, 1.3f, EaseOutBack(t / 0.2f))
                : Mathf.Lerp(1.3f, 1.0f, Math.Clamp((t - 0.2f) / 0.25f, 0f, 1f));
            var alpha = t < 0.62f ? 1f : 1f - (t - 0.62f) / 0.38f;
            var pos = map(new MarbleVec(popup.X, popup.Y));

            var valueText = Localization.FormatNumber(popup.Value);
            var text = popup.IsMerge
                ? string.Format(CultureInfo.InvariantCulture, Localization.Tr("UI_MARBLE_MERGE"), valueText)
                : $"+{valueText}";
            var fontSize = popup.IsMerge ? 22 : 16 + Math.Min(4, popup.Tier) * 2 + (popup.Value >= 6d ? 2 : 0);
            var textSize = font.GetStringSize(text, HorizontalAlignment.Left, -1f, fontSize);
            var popupColor = popup.IsHeal
                ? MarblePink
                : popup.Color != MarbleColor.None
                    ? ResolveMarbleColor(popup.Color)
                    : TierColor(popup.Tier);
            var wobble = MathF.Sin(popup.Age * 22f) * (1f - t) * 0.08f;

            canvas.DrawSetTransform(pos, wobble, new Vector2(popScale, popScale));
            var baseline = new Vector2(-textSize.X * 0.5f, fontSize * 0.34f);
            canvas.DrawStringOutline(font, baseline, text, HorizontalAlignment.Left, -1f, fontSize, 5, WithAlpha(OutlineColor, alpha * 0.92f));
            canvas.DrawString(font, baseline, text, HorizontalAlignment.Left, -1f, fontSize, WithAlpha(LerpColor(popupColor, Colors.White, 0.2f), alpha));
            canvas.DrawSetTransform(Vector2.Zero);
        }
    }

    private void DrawTally(CanvasItem canvas, Rect2 boardRect, Font? font)
    {
        if (font is null || !_fx.HasAnyTally)
            return;

        var alpha = _fx.TallyAlpha;
        if (alpha <= 0.01f)
            return;

        var hasAttack = _fx.TallyTarget > 0d;
        var hasHeal = _fx.HealTallyTarget > 0d;
        var centerX = boardRect.GetCenter().X;
        var spread = hasAttack && hasHeal ? MathF.Min(78f, boardRect.Size.X * 0.16f) : 0f;

        if (hasAttack)
        {
            var value = ResolveTallyDisplayValue(_fx.TallyDisplay, _fx.TallyTarget);
            DrawSingleTally(canvas, font, new Vector2(centerX - spread, boardRect.Position.Y), value, TierColor(_fx.TallyTier), alpha);
        }

        if (hasHeal)
        {
            var healValue = ResolveTallyDisplayValue(_fx.HealTallyDisplay, _fx.HealTallyTarget);
            DrawSingleTally(canvas, font, new Vector2(centerX + spread, boardRect.Position.Y), healValue, MarblePink, alpha);
        }
    }

    private static double ResolveTallyDisplayValue(float display, double target) =>
        MathF.Abs(display - (float)target) < 0.05f ? target : Math.Round(display * 2f) * 0.5d;

    private void DrawSingleTally(CanvasItem canvas, Font font, Vector2 topAnchor, double value, Color color, float alpha)
    {
        var pop = _fx.TallyPop;
        var slam = _fx.TallySlam;
        var fontSize = value >= 100d ? 52 : value >= 20d ? 44 : 36;
        var magnitude = MathF.Min(1f, MathF.Log2((float)value + 1f) / 7f);
        var scaleMul = (0.85f + magnitude * 0.25f) * (1f + pop * 0.3f + slam * slam * 0.55f);
        var wobble = MathF.Sin(_fx.Clock * 38f) * pop * 0.07f;

        var text = Localization.FormatNumber(value);
        var textSize = font.GetStringSize(text, HorizontalAlignment.Left, -1f, fontSize);
        var center = new Vector2(topAnchor.X, topAnchor.Y + 16f + fontSize * 0.75f);

        DrawSoftGlowOn(canvas, center, (textSize.X * 0.5f + fontSize * 0.2f) * scaleMul * 0.85f, color, (0.35f + pop * 0.4f + slam * 0.6f) * alpha, hdrBoost: 1f);
        if (slam > 0.01f)
        {
            var ringR = (fontSize * 0.6f + (1f - slam) * fontSize * 1.8f) * scaleMul;
            canvas.DrawArc(center, ringR, 0f, Mathf.Tau, 40, WithAlpha(LerpColor(color, Colors.White, 0.4f), slam * 0.85f * alpha), 3f + slam * 3f, true);
        }

        canvas.DrawSetTransform(center, wobble, new Vector2(scaleMul, scaleMul));
        var baseline = new Vector2(-textSize.X * 0.5f, fontSize * 0.34f);
        canvas.DrawStringOutline(font, baseline + new Vector2(0f, 3f), text, HorizontalAlignment.Left, -1f, fontSize, 10, WithAlpha(OutlineColor, alpha * 0.6f));
        canvas.DrawStringOutline(font, baseline, text, HorizontalAlignment.Left, -1f, fontSize, 8, WithAlpha(OutlineColor, alpha));
        canvas.DrawString(font, baseline, text, HorizontalAlignment.Left, -1f, fontSize, WithAlpha(LerpColor(color, Colors.White, 0.2f + pop * 0.55f), alpha));
        canvas.DrawSetTransform(Vector2.Zero);
    }

    private void DrawComboBadge(CanvasItem canvas, Rect2 boardRect, Font? font)
    {
        if (font is null || _fx.ComboCount < 2)
            return;

        var fade = _fx.ComboFadeTimer > 0.45f ? 1f : Math.Clamp(_fx.ComboFadeTimer / 0.45f, 0f, 1f);
        if (fade <= 0.02f)
            return;

        var tier = _fx.ComboTier;
        var popScale = 1f + _fx.ComboPop * 0.32f;
        var text = string.Format(CultureInfo.InvariantCulture, Localization.Tr("UI_MARBLE_COMBO"), _fx.ComboCount);
        var fontSize = 13 + Math.Min(3, tier);
        var textSize = font.GetStringSize(text, HorizontalAlignment.Left, -1f, fontSize);

        var pad = new Vector2(10f, 5f);
        var size = new Vector2(textSize.X + pad.X * 2f, textSize.Y + pad.Y * 2f);
        var anchor = new Vector2(boardRect.End.X - size.X * 0.5f - 10f, boardRect.Position.Y + size.Y * 0.5f + 10f);
        var tierColor = TierColor(tier);
        var tilt = MathF.Sin(_fx.Clock * 30f) * _fx.ComboPop * 0.08f;

        if (tier >= 2)
            DrawSoftGlowOn(canvas, anchor, size.X * 0.5f, tierColor, (0.28f + _fx.ComboPop * 0.5f) * fade, hdrBoost: 1f);

        canvas.DrawSetTransform(anchor, tilt, new Vector2(popScale, popScale));
        var rect = new Rect2(-size * 0.5f, size);
        canvas.DrawRect(rect, new Color(0.08f, 0.06f, 0.18f, fade * 0.88f), filled: true);
        canvas.DrawRect(rect, WithAlpha(tierColor, fade * 0.25f), filled: true);
        canvas.DrawRect(rect, WithAlpha(tierColor, fade), filled: false, width: 2f);
        var textPos = new Vector2(rect.Position.X + pad.X, rect.Position.Y + pad.Y + fontSize * 0.85f);
        canvas.DrawStringOutline(font, textPos, text, HorizontalAlignment.Left, -1f, fontSize, 4, WithAlpha(OutlineColor, fade));
        canvas.DrawString(font, textPos, text, HorizontalAlignment.Left, -1f, fontSize, WithAlpha(LerpColor(Colors.White, tierColor, 0.35f), fade));
        canvas.DrawSetTransform(Vector2.Zero);
    }

    #endregion

    #region 颜色、贴图柔光与几何辅助

    private void DrawSoftGlowOn(CanvasItem canvas, Vector2 center, float radius, Color color, float strength, float hdrBoost)
    {
        if (strength <= 0.01f || radius <= 0.5f)
            return;

        var clamped = MathF.Min(strength, 1.5f);
        if (_softGlowTex is not null)
        {
            var extent = radius * 1.95f;
            var rect = new Rect2(center - new Vector2(extent, extent), new Vector2(extent * 2f, extent * 2f));
            var mod = BoostHdr(WithAlpha(color, clamped * 0.52f), hdrBoost);
            canvas.DrawTextureRect(_softGlowTex, rect, tile: false, modulate: mod);
            return;
        }

        // 贴图缺失时的极简 2 层回退
        canvas.DrawCircle(center, radius * 1.7f, WithAlpha(color, clamped * 0.14f), true);
        canvas.DrawCircle(center, radius * 1.15f, WithAlpha(color, clamped * 0.26f), true);
    }

    private void DrawFlareOn(CanvasItem canvas, Vector2 center, Vector2 axis, float length, Color color)
    {
        if (length < 1.5f)
            return;
        var normal = axis.Orthogonal();
        for (var i = 0; i < 2; i++)
        {
            var along = i == 0 ? axis : normal;
            var across = i == 0 ? normal : axis;
            _quad[0] = center - along * length;
            _quad[1] = center + across * length * 0.09f;
            _quad[2] = center + along * length;
            _quad[3] = center - across * length * 0.09f;
            canvas.DrawColoredPolygon(_quad, color);
            length *= 0.52f;
        }
    }

    internal static Color ResolveMarbleColor(MarbleColor color) => color switch
    {
        MarbleColor.Red => MarbleRed,
        MarbleColor.Yellow => MarbleYellow,
        MarbleColor.Green => MarbleGreen,
        MarbleColor.Blue => MarbleBlue,
        MarbleColor.Pink => MarblePink,
        _ => MarbleWhite,
    };

    private Color TierColor(int tier) => tier switch
    {
        >= 4 => Color.FromHsv(_fx.Clock * 0.45f % 1f, 0.55f, 1f),
        3 => TierRose,
        2 => TierGold,
        1 => TierEmerald,
        _ => KemoPalette.Accent,
    };

    private bool TryResolveLaunchAngle(Vector2 local, out float angleRadians)
    {
        angleRadians = 0f;
        var runtime = _runtime;
        if (runtime is null)
            return false;

        var config = runtime.Config;
        var (scale, origin) = ComputeTransform(config);
        if (scale <= 0f)
            return false;

        var logicX = (local.X - origin.X) / scale;
        var logicY = (local.Y - origin.Y) / scale;
        var dx = logicX - config.LaunchOrigin.X;
        var dy = logicY - config.LaunchOrigin.Y;
        if (MathF.Abs(dx) < 0.001f && MathF.Abs(dy) < 0.001f)
            return false;

        angleRadians = MathF.Atan2(dy, dx);
        return float.IsFinite(angleRadians);
    }

    private (float Scale, Vector2 Origin) ComputeTransform(MarblePhysicsConfig config)
    {
        const float padding = 4f;
        var availableWidth = MathF.Max(1f, Size.X - padding * 2f);
        var availableHeight = MathF.Max(1f, Size.Y - padding * 2f);
        var scale = MathF.Min(availableWidth / config.Width, availableHeight / config.Height);
        var origin = new Vector2(
            (Size.X - config.Width * scale) * 0.5f,
            (Size.Y - config.Height * scale) * 0.5f);
        return (scale, origin);
    }

    private static Color BoostHdr(Color color, float factor) =>
        factor <= 1.001f ? color : new Color(color.R * factor, color.G * factor, color.B * factor, color.A);

    private static float EaseOutCubic(float t)
    {
        var inv = 1f - t;
        return 1f - inv * inv * inv;
    }

    private static float EaseOutBack(float t)
    {
        const float c1 = 1.70158f;
        const float c3 = c1 + 1f;
        var p = t - 1f;
        return 1f + c3 * p * p * p + c1 * p * p;
    }

    private static Color LerpColor(Color a, Color b, float t) => a.Lerp(b, Math.Clamp(t, 0f, 1f));

    private static Color WithAlpha(Color color, float alpha) => new(color.R, color.G, color.B, Math.Clamp(alpha, 0f, 1f));

    private static readonly byte[][] PixelDigitMasks =
    [
        [0b111, 0b101, 0b101, 0b101, 0b111], // 0
        [0b010, 0b110, 0b010, 0b010, 0b111], // 1
        [0b111, 0b001, 0b111, 0b100, 0b111], // 2
        [0b111, 0b001, 0b111, 0b001, 0b111], // 3
        [0b101, 0b101, 0b111, 0b001, 0b001], // 4
        [0b111, 0b100, 0b111, 0b001, 0b111], // 5
        [0b111, 0b100, 0b111, 0b101, 0b111], // 6
        [0b111, 0b001, 0b001, 0b010, 0b010], // 7
        [0b111, 0b101, 0b111, 0b101, 0b111], // 8
        [0b111, 0b101, 0b111, 0b001, 0b111], // 9
    ];

    private void DrawPixelDigits(Vector2 center, string text, float pixelSize, Color color, Color outlineColor)
    {
        if (string.IsNullOrEmpty(text))
            return;

        var glyphCount = text.Length;
        var totalWidth = glyphCount * 3f * pixelSize + MathF.Max(0, glyphCount - 1) * pixelSize;
        var totalHeight = 5f * pixelSize;
        var origin = (center - new Vector2(totalWidth * 0.5f, totalHeight * 0.5f)).Round();

        for (var pass = outlineColor.A > 0f ? 0 : 1; pass < 2; pass++)
        {
            var cursorX = origin.X;
            foreach (var ch in text)
            {
                if (ch is >= '0' and <= '9')
                {
                    var rows = PixelDigitMasks[ch - '0'];
                    for (var y = 0; y < 5; y++)
                    {
                        var mask = rows[y];
                        for (var x = 0; x < 3; x++)
                        {
                            if ((mask & (1 << (2 - x))) == 0)
                                continue;

                            var px = cursorX + x * pixelSize;
                            var py = origin.Y + y * pixelSize;
                            if (pass == 0)
                            {
                                DrawRect(new Rect2(px - pixelSize, py, pixelSize * 3f, pixelSize), outlineColor, true);
                                DrawRect(new Rect2(px, py - pixelSize, pixelSize, pixelSize * 3f), outlineColor, true);
                            }
                            else
                            {
                                DrawRect(new Rect2(px, py, pixelSize, pixelSize), color, true);
                            }
                        }
                    }
                }

                cursorX += 4f * pixelSize;
            }
        }
    }

    #endregion
}
