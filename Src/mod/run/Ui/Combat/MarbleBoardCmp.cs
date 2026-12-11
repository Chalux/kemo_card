using System.Globalization;
using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Global.Ui.Themes;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 弹珠盘面视图：把逻辑坐标等比映射到控件矩形，绘制霓虹街机盘面（参考《哥布林弹珠》《超级卷心菜轰击》的爽感）：
/// 渐变底板 + 连击热度光晕描边、流动点阵瞄准线 + 落点幽灵球、彩色发光弹珠与彩色拖尾、
/// 命中点亮并持续发光的撞钉、白色闪光核 + 冲击波环、拖影火花与旋转星芒、
/// 描边加分飘字、单发伤害滚动累加器（落袋定格砸落）以及连击角标。出牌缩略与大盘主界面共用同一视图。
/// </summary>
/// <remarks>
/// 只读模拟器状态并消费步进事件，不重算任何战斗结果。所有抖动与形变仅作用于绘制层，
/// 不影响 <see cref="TryResolveLaunchAngle"/> 的指针命中精度与物理确定性。
/// 文字缩放统一用绘制变换实现（固定字号），避免逐帧变字号撑爆字体缓存。
/// </remarks>
public partial class MarbleBoardCmp : BaseCmp
{
    private static readonly Color TierEmerald = new("5cf29a");
    private static readonly Color TierGold = new("ffd166");
    private static readonly Color TierRose = new("ff6b9d");
    private static readonly Color MarbleWhite = new("eef6ff");
    private static readonly Color MarbleRed = new("ff3b30");
    private static readonly Color MarbleYellow = new("ffd43b");
    private static readonly Color MarbleGreen = new("38e57d");
    private static readonly Color MarbleBlue = new("38bdf8");
    private static readonly Color MarblePink = new("ff6ec7");
    private static readonly Color DeepBoardBg = new("141026");
    private static readonly Color BoardTopColor = new("251c46");
    private static readonly Color BoardBottomColor = new("0c0a1a");
    private static readonly Color OutlineColor = new(0.04f, 0.02f, 0.10f, 0.92f);
    private static readonly Color GridDotColor = new(0.55f, 0.45f, 0.78f, 0.12f);

    private readonly MarbleBoardFx _fx = new();
    private readonly Vector2[] _quad = new Vector2[4];
    private readonly Color[] _quadColors = new Color[4];
    private MarbleRuntime? _runtime;
    private Vector2? _aimPointer;

    /// <summary>下一次撞钉碰撞的预测（按球 id 索引）；按物理步号失效，同一步内只推演一次。</summary>
    private readonly Dictionary<int, MarbleStrikeForecast> _strikeForecasts = new();
    private MarbleRuntime? _forecastRuntime;
    private int _forecastStepIndex = -1;

    /// <summary>预测前瞻步数（约 1 秒）：够提前量，又不会为远处的碰撞长期空转。</summary>
    private const int StrikeForecastSteps = 60;

    public MarbleRuntime? Runtime => _runtime;

    /// <summary>纯视觉状态机（供单测检查）。</summary>
    public MarbleBoardFx Fx => _fx;

    /// <summary>
    /// 弹珠阶段主盘面为 true：左键按指针方向发射、右键取消瞄准。
    /// 缩略盘面与大屏预览保持 false，只显示轨迹预览，不产生任何指令。
    /// </summary>
    public bool Interactive { get; set; }

    /// <summary>缩略模式标记：关闭连击角标、累加器与飘字，减少光晕层，保持小尺寸下的清晰可读。</summary>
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
            QueueRedraw();
        }
    }

    /// <summary>玩家在主盘面按下左键：参数为发射角度（弧度）。只在 <see cref="Interactive"/> 且可发射时触发。</summary>
    public Action<float>? LaunchRequested { get; set; }

    /// <summary>瞄准被取消（右键 / ESC）后触发，供界面刷新提示。</summary>
    public Action? AimCancelled { get; set; }

    public bool HasAim => _aimPointer is not null;

    public override void _GuiInput(InputEvent input)
    {
        switch (input)
        {
            case InputEventMouseMotion motion:
                _aimPointer = motion.Position;
                QueueRedraw();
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
                QueueRedraw();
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
        QueueRedraw();
        AimCancelled?.Invoke();
    }

    public void Bind(MarbleRuntime? runtime)
    {
        if (!ReferenceEquals(_runtime, runtime))
            _fx.Reset();
        _runtime = runtime;
        QueueRedraw();
    }

    /// <summary>清空全部残余特效（进入新弹珠阶段或关闭战斗界面时调用）。</summary>
    public void ResetFx()
    {
        _fx.Reset();
        QueueRedraw();
    }

    /// <summary>触发发射瞬间视效（炮口后坐力与出膛微光）。</summary>
    public void TriggerLaunchFx(float angleRadians)
    {
        var config = _runtime?.Config ?? MarblePhysicsConfig.Default;
        var ballRadius = _runtime is { ActiveBalls.Count: > 0 }
            ? _runtime.ActiveBalls[^1].Radius
            : config.BallRadius;
        _fx.TriggerLaunch(config.LaunchOrigin, angleRadians, ballRadius);
        QueueRedraw();
    }

    /// <summary>消费物理步产出的表现事件（撞钉 / 撞墙 / 合并 / 离盘 / 困球）。</summary>
    public void ConsumeStepEvents(IReadOnlyList<MarbleEvent> events)
    {
        if (events.Count == 0)
            return;

        _fx.ConsumeEvents(events, _runtime);
        QueueRedraw();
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

        // 主盘面可发射时持续重绘：发射环旋转、待发球呼吸与流动瞄准点需要逐帧动画。
        var idleAnimating = !Compact && runtime?.CanLaunch == true;
        if (runtime?.HasActiveSimulationBodies == true || idleAnimating || _fx.HasActiveEffects || _fx.AimAlpha > 0.005f)
            QueueRedraw();
    }

    public override void _Draw()
    {
        if (!_renderEnabled)
            return;

        var runtime = _runtime;
        var config = runtime?.Config ?? MarblePhysicsConfig.Default;
        var (scale, baseOrigin) = ComputeTransform(config);
        var shake = Compact ? Vector2.Zero : new Vector2(_fx.ShakeOffsetX, _fx.ShakeOffsetY) * 0.85f;
        var origin = baseOrigin + shake;

        Vector2 Map(MarbleVec point) => origin + new Vector2(point.X * scale, point.Y * scale);

        var boardSize = new Vector2(config.Width * scale, config.Height * scale);
        var boardRect = new Rect2(origin, boardSize);

        DrawBoardBackdrop(boardRect, scale);
        if (!Compact)
            DrawHeatAura(boardRect);
        DrawBoardWalls(boardRect, scale);
        DrawVoidField(runtime, Map, scale);
        DrawWallPulses(Map, scale);

        string? aimedPegId = null;
        if (MouseFilter != MouseFilterEnum.Ignore && runtime?.CanLaunch == true && _aimPointer is { } pointer && _fx.AimAlpha > 0.02f)
            aimedPegId = DrawAimPreview(runtime, config, pointer, Map, scale);

        DrawLauncher(runtime, config, Map, scale);

        var font = GetThemeDefaultFont();
        if (runtime is not null)
        {
            RefreshStrikeForecasts(runtime);
            DrawPegs(runtime, aimedPegId, Map, scale, font);
            DrawShockwaves(Map, scale);
            DrawChainArcs(Map, scale);
            DrawActiveBalls(runtime, Map, scale, font);
            DrawSpecialObjects(runtime, Map, scale, font);
            DrawSparks(Map, scale);
            // 镭射与爆弹是覆盖整块盘面的大招：必须画在弹珠与火花之上，否则会被同批命中的火花淹没。
            DrawLaserEffects(Map, scale, boardRect);
            DrawBombs(Map, scale);
        }

        DrawScreenFlash(boardRect);

        if (runtime is not null)
            DrawPopups(Map, font);

        if (!Compact)
        {
            DrawTally(boardRect, font);
            DrawComboBadge(boardRect, font);
        }
    }

    #region 盘面背景与墙壁

    private void DrawBoardBackdrop(Rect2 rect, float scale)
    {
        // 纵向渐变底板：底部随连击热度渗入档位色，越打越「热」。
        var heat = Compact ? 0f : _fx.HeatLevel;
        var heatColor = TierColor(_fx.ComboTier);
        var top = WithAlpha(BoardTopColor, 0.94f);
        var bottom = WithAlpha(LerpColor(BoardBottomColor, heatColor.Darkened(0.55f), heat * 0.4f), 0.96f);
        FillGradientRect(rect, top, bottom);

        // 低对比度点阵底纹，便于目测角度与距离；热度高时轻微呼吸。
        var spacing = Compact ? MathF.Max(16f, 40f * scale) : MathF.Max(18f, 32f * scale);
        var dotAlpha = GridDotColor.A * (1f + heat * 0.8f * (0.6f + 0.4f * MathF.Sin(_fx.Clock * 3f)));
        var dotColor = WithAlpha(LerpColor(GridDotColor, heatColor, heat * 0.5f), dotAlpha);
        for (var y = rect.Position.Y + spacing * 0.6f; y < rect.End.Y - 6f; y += spacing)
        {
            for (var x = rect.Position.X + spacing * 0.6f; x < rect.End.X - 6f; x += spacing)
                DrawCircle(new Vector2(x, y), 1.1f, dotColor, true);
        }

        // 底部出口暖光带。
        var bandHeight = MathF.Min(rect.Size.Y * 0.14f, 56f);
        var bandRect = new Rect2(rect.Position.X, rect.End.Y - bandHeight, rect.Size.X, bandHeight);
        FillGradientRect(bandRect, WithAlpha(KemoPalette.Accent, 0f), WithAlpha(KemoPalette.Accent, 0.10f + heat * 0.08f));
    }

    private void DrawHeatAura(Rect2 rect)
    {
        var heat = _fx.HeatLevel;
        if (heat < 0.03f)
            return;

        var color = TierColor(_fx.ComboTier);
        var pulse = 0.82f + 0.18f * MathF.Sin(_fx.Clock * 7f);
        for (var i = 0; i < 4; i++)
        {
            var inset = 2f + i * 4f;
            var alpha = heat * pulse * (0.32f - i * 0.07f);
            if (alpha <= 0.01f)
                continue;
            DrawRect(rect.Grow(-inset), WithAlpha(color, alpha), filled: false, width: 4f);
        }
    }

    private void DrawBoardWalls(Rect2 rect, float scale)
    {
        var topLeft = rect.Position;
        var topRight = new Vector2(rect.End.X, rect.Position.Y);
        var bottomLeft = new Vector2(rect.Position.X, rect.End.Y);
        var bottomRight = rect.End;

        var neon = LerpColor(KemoPalette.PanelBorder, TierColor(_fx.ComboTier), Compact ? 0f : _fx.HeatLevel * 0.7f);
        if (Compact)
        {
            var subtle = WithAlpha(neon, 0.35f);
            DrawLine(topLeft, topRight, subtle, 1.2f);
            DrawLine(topLeft, bottomLeft, subtle, 1.2f);
            DrawLine(topRight, bottomRight, subtle, 1.2f);
        }
        else
        {
            DrawNeonLine(topLeft, topRight, neon, 2.0f);
            DrawNeonLine(topLeft, bottomLeft, neon, 2.0f);
            DrawNeonLine(topRight, bottomRight, neon, 2.0f);
        }
        DrawDashedLine(bottomLeft, bottomRight, WithAlpha(KemoPalette.AccentDim, Compact ? 0.38f : 0.65f), Compact ? 1f : 1.4f, 6f, true, true);

        if (_fx.BottomGatePulse > 0.02f)
        {
            var exitX = bottomLeft.X + rect.Size.X * _fx.BottomGateX;
            var t = 1f - _fx.BottomGatePulse;
            var spread = (14f + t * 46f) * MathF.Max(0.45f, scale);
            var left = MathF.Max(bottomLeft.X, exitX - spread);
            var right = MathF.Min(bottomRight.X, exitX + spread);
            var pulse = _fx.BottomGatePulse;

            // 出口光柱：从底边向上的渐隐光幕。
            var columnHeight = (46f + t * 30f) * MathF.Max(0.45f, scale);
            var column = new Rect2(left, bottomLeft.Y - columnHeight, right - left, columnHeight);
            FillGradientRect(column, WithAlpha(KemoPalette.Accent, 0f), WithAlpha(LerpColor(KemoPalette.Accent, Colors.White, 0.4f), pulse * 0.38f));
            DrawLine(new Vector2(left, bottomLeft.Y), new Vector2(right, bottomLeft.Y), WithAlpha(Colors.White, pulse * 0.9f), 3f, true);
        }
    }

    /// <summary>虚无底墙：在开放出口上方绘制一层只反弹弹珠的能量墙（不死族地形改造）。</summary>
    private void DrawVoidField(MarbleRuntime? runtime, Func<MarbleVec, Vector2> map, float scale)
    {
        if (runtime?.VoidFloorY is not { } floorY)
            return;

        var config = runtime.Config;
        var left = map(new MarbleVec(0f, floorY));
        var right = map(new MarbleVec(config.Width, floorY));
        var violet = new Color("a78bfa");
        var breath = 0.65f + 0.35f * MathF.Sin(_fx.Clock * 3.2f);
        var alpha = Compact ? 0.5f : 0.85f;

        if (!Compact)
            DrawLine(left, right, WithAlpha(violet, 0.16f * breath * alpha), 14f, true);
        DrawLine(left, right, WithAlpha(violet, 0.55f * breath * alpha), 4f, true);
        DrawLine(left, right, WithAlpha(Colors.White, 0.85f * alpha), 1.6f, true);

        // 墙面上方向上的细碎光点，强调「只反弹弹珠」的封闭感。
        if (!Compact)
        {
            var count = 9;
            for (var i = 0; i < count; i++)
            {
                var t = (i + 0.5f) / count;
                var x = Mathf.Lerp(left.X, right.X, t);
                var y = left.Y - (5f + 7f * MathF.Sin(_fx.Clock * 2.4f + i * 1.7f)) * scale;
                DrawCircle(new Vector2(x, y), MathF.Max(1f, 1.8f * scale), WithAlpha(violet, 0.35f * breath), true);
            }
        }
    }

    private void DrawWallPulses(Func<MarbleVec, Vector2> map, float scale)
    {
        var pulses = _fx.WallPulses;
        for (var i = 0; i < pulses.Count; i++)
        {
            var pulse = pulses[i];
            var progress = Math.Clamp(pulse.Age / pulse.Duration, 0f, 1f);
            var fade = (1f - progress) * (1f - progress) * pulse.Intensity;
            var pos = map(new MarbleVec(pulse.X, pulse.Y));
            var tangent = new Vector2(-pulse.NormalY, pulse.NormalX);
            var halfLen = (8f + EaseOutCubic(progress) * 34f) * scale;
            var a = pos - tangent * halfLen;
            var b = pos + tangent * halfLen;
            if (!Compact)
                DrawLine(a, b, WithAlpha(KemoPalette.Accent, fade * 0.35f), 7f, true);
            DrawLine(a, b, WithAlpha(Colors.White, fade * 0.9f), 2.4f, true);
        }
    }

    #endregion

    #region 瞄准线与发射器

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

        var path = runtime.PredictNextLaunch(direction.Angle(), config.Height);
        if (path is null)
            return null;

        var alpha = _fx.AimAlpha;
        MarbleBallSpec? head = runtime.Queue.Count > 0 ? runtime.Queue[0] : null;
        var tint = ResolveMarbleColor(head?.Color ?? MarbleColor.None);
        var points = path.PathPoints;
        if (points.Count > 1)
        {
            // 流动点阵瞄准线（哥布林弹珠式）：圆点沿轨迹向前流动，越远越小越淡。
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
                    var dotAlpha = MathF.Pow(1f - t, 1.15f) * 0.95f * alpha;
                    if (dotAlpha > 0.015f)
                    {
                        var radius = Mathf.Lerp(3.4f, 1.3f, t) * dotScale;
                        if (!Compact)
                            DrawCircle(pos, radius + 2.2f, WithAlpha(tint, dotAlpha * 0.22f), true);
                        DrawCircle(pos, radius, WithAlpha(LerpColor(Colors.White, tint, 0.25f), dotAlpha), true);
                    }

                    nextDot += spacing;
                }

                travelled += segLen;
            }
        }

        string? hitPegId = null;
        if (path.FirstCollisionPoint is { } hit)
        {
            // 落点幽灵球：半透明球体 + 呼吸外环。
            var hitScreen = map(hit);
            var headRadius = head?.Radius ?? config.BallRadius;
            var screenRadius = MathF.Max(3.5f, headRadius * scale);
            var breathe = 1f + 0.08f * MathF.Sin(_fx.Clock * 8f);
            DrawCircle(hitScreen, screenRadius, WithAlpha(tint, 0.16f * alpha), true);
            DrawArc(hitScreen, screenRadius * breathe, 0f, Mathf.Tau, 28, WithAlpha(Colors.White, 0.8f * alpha), 1.8f, true);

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

    private void DrawLauncher(MarbleRuntime? runtime, MarblePhysicsConfig config, Func<MarbleVec, Vector2> map, float scale)
    {
        var launch = map(config.LaunchOrigin);
        MarbleBallSpec? head = runtime is { Queue.Count: > 0 } ? runtime.Queue[0] : null;
        var headRadius = head?.Radius ?? config.BallRadius;
        var launchRadius = MathF.Max(3f, headRadius * scale);
        var tint = ResolveMarbleColor(head?.Color ?? MarbleColor.None);

        var dir = new Vector2(MathF.Cos(_fx.LauncherAngle), MathF.Sin(_fx.LauncherAngle));
        var recoilVec = -dir * (_fx.LauncherRecoil * MathF.Max(4f, launchRadius * 0.7f));
        var center = launch + recoilVec;
        var canLaunch = runtime?.CanLaunch == true && head is not null;

        // 炮管：指向当前瞄准方向，瞄准时更亮。
        if (canLaunch)
        {
            var barrelAlpha = 0.28f + 0.5f * _fx.AimAlpha;
            var barrelEnd = center + dir * launchRadius * 2.5f;
            if (!Compact)
                DrawLine(center, barrelEnd, WithAlpha(tint, barrelAlpha * 0.35f), launchRadius * 1.5f, true);
            DrawLine(center, barrelEnd, WithAlpha(LerpColor(tint, Colors.White, 0.5f), barrelAlpha), MathF.Max(2f, launchRadius * 0.55f), true);
        }

        // 旋转虚线外环：可发射时转动，提示「就绪」。
        var ringRadius = launchRadius + (Compact ? 3f : 6f);
        var spin = canLaunch && !Compact ? _fx.Clock * 2.4f : 0f;
        var ringColor = WithAlpha(canLaunch ? LerpColor(Colors.White, tint, 0.35f) : Colors.White, canLaunch ? 0.7f : 0.22f);
        var ringWidth = Compact ? 1.1f : 1.6f;
        for (var i = 0; i < 3; i++)
        {
            var start = spin + i * Mathf.Tau / 3f;
            DrawArc(launch, ringRadius, start, start + Mathf.Tau / 3f * 0.62f, 10, ringColor, ringWidth, true);
        }

        if (canLaunch)
        {
            var idle = Compact ? 1f : 1f + 0.05f * MathF.Sin(_fx.Clock * 5f);
            DrawOrb(center, launchRadius * idle, tint, Compact ? 0f : 0.7f);
        }
        else
        {
            DrawCircle(launch, MathF.Max(2f, launchRadius * 0.5f), WithAlpha(Colors.White, 0.25f), true, -1f, true);
        }

        if (_fx.MuzzleFlash > 0.02f)
        {
            var flashRadius = launchRadius * (1.1f + (1f - _fx.MuzzleFlash) * 1.8f);
            DrawCircle(launch, flashRadius, WithAlpha(Colors.White, _fx.MuzzleFlash * 0.55f), true);
            DrawArc(launch, flashRadius * 1.3f, 0f, Mathf.Tau, 24, WithAlpha(tint, _fx.MuzzleFlash * 0.8f), 2f, true);
        }
    }

    #endregion

    #region 撞钉与弹珠

    private void DrawPegs(MarbleRuntime runtime, string? aimedPegId, Func<MarbleVec, Vector2> map, float scale, Font? font)
    {
        foreach (var peg in runtime.Pegs)
        {
            var state = _fx.GetPegState(peg.Id);
            var recoil = state is not null ? new Vector2(state.OffsetX * scale, state.OffsetY * scale) : Vector2.Zero;
            var center = map(peg.Position) + recoil;
            var scaleMul = state is not null ? 1f + state.ScaleOffset : 1f;
            var radius = MathF.Max(1.5f, peg.Radius * scale * scaleMul);
            var heat = state?.Heat ?? 0f;
            var flash = state?.Flash ?? 0f;
            var lit = state?.Lit ?? 0f;
            var isAimed = string.Equals(peg.Id, aimedPegId, StringComparison.Ordinal);

            var baseColor = ResolveMarbleColor(peg.Color);
            // 未命中时略沉稳，命中后点亮变亮；闪光瞬间冲白。
            var restColor = LerpColor(baseColor.Darkened(0.10f), baseColor.Lightened(0.24f), lit);
            var bodyColor = flash > 0.01f ? LerpColor(restColor, Colors.White, Math.Clamp(flash * 0.85f, 0f, 1f)) : restColor;

            // 发光光晕：点亮 / 闪光 / 附带效果 / 粉色治疗微光。
            if (!Compact)
            {
                var glow = lit * 0.7f + flash * 0.9f + heat * 0.18f +
                    (peg.AttachedEffect is not null ? 0.22f : 0f) +
                    (peg.AttachedEffect?.Kind == EMarblePegEffectKind.Charge ? 0.18f : 0f) +
                    (peg.Color == MarbleColor.Pink ? 0.14f : 0f);
                DrawSoftGlow(center, radius, baseColor, glow);
            }

            // 首撞目标钉：呼吸白环预亮。
            if (isAimed && !Compact)
            {
                var breathe = 0.6f + 0.4f * MathF.Sin(_fx.Clock * 10f);
                DrawArc(center, radius + 3.5f + breathe * 1.5f, 0f, Mathf.Tau, 28, WithAlpha(Colors.White, (0.5f + 0.4f * breathe) * _fx.AimAlpha), 1.8f, true);
            }

            // 附带效果的撞钉：充能钉画外围圆形进度，其它附加效果保留金色虚线环。
            if (peg.AttachedEffect is not null)
            {
                var ringR = radius + (Compact ? 2f : 4.5f);
                if (peg.AttachedEffect.Kind == EMarblePegEffectKind.Charge)
                {
                    var (chargeCurrent, chargeMax) = runtime.GetChargePegProgress(peg.Id);
                    var progressR = ringR + 2f;
                    var progressWidth = Compact ? 2f : 3f;
                    // 常驻金色刻度：即使 0 进度也与普通撞钉明显区分。
                    DrawArc(center, progressR, 0f, Mathf.Tau, 32, WithAlpha(TierGold, 0.34f), progressWidth, true);
                    var spin = _fx.Clock * 1.6f;
                    for (var tick = 0; tick < 4; tick++)
                    {
                        var start = spin + tick * MathF.PI * 0.5f;
                        DrawArc(center, progressR, start, start + MathF.PI * 0.22f, 8, WithAlpha(TierGold, 0.92f), progressWidth, true);
                    }

                    if (chargeMax > 0)
                    {
                        var ratio = Math.Clamp(chargeCurrent / (float)chargeMax, 0f, 1f);
                        var progressColor = LerpColor(baseColor, Colors.White, 0.55f);
                        if (ratio > 0.001f)
                        {
                            DrawArc(
                                center,
                                progressR,
                                -MathF.PI * 0.5f,
                                -MathF.PI * 0.5f + Mathf.Tau * ratio,
                                32,
                                progressColor,
                                progressWidth + 1f,
                                true);
                        }
                    }
                }
                else
                {
                    var spin = _fx.Clock * 1.8f;
                    for (var i = 0; i < 4; i++)
                    {
                        var start = spin + i * MathF.PI * 0.5f;
                        DrawArc(center, ringR, start, start + MathF.PI * 0.32f, 8, WithAlpha(TierGold, 0.9f), Compact ? 1.2f : 2f, true);
                    }
                }
            }

            // 阴影 + 深色外缘 + 亮色内盘 + 高光，形成糖果感立体钉。
            DrawCircle(center + new Vector2(0f, MathF.Max(1.2f, radius * 0.18f)), radius, new Color(0.02f, 0.01f, 0.06f, 0.45f), true);
            DrawCircle(center, radius, LerpColor(baseColor.Darkened(0.5f), baseColor.Darkened(0.2f), lit), true, -1f, true);
            DrawCircle(center + new Vector2(0f, -radius * 0.06f), radius * 0.82f, bodyColor, true, -1f, true);
            if (peg.Color == MarbleColor.Pink && radius >= 6f)
            {
                var crossLen = radius * 0.38f;
                var crossWidth = MathF.Max(1.2f, radius * 0.14f);
                var crossColor = WithAlpha(Colors.White, 0.24f + lit * 0.18f);
                DrawLine(center + new Vector2(-crossLen, 0f), center + new Vector2(crossLen, 0f), crossColor, crossWidth, true);
                DrawLine(center + new Vector2(0f, -crossLen), center + new Vector2(0f, crossLen), crossColor, crossWidth, true);
            }
            if (radius >= 6f)
            {
                DrawCircle(
                    center + new Vector2(-radius * 0.28f, -radius * 0.3f),
                    radius * 0.26f,
                    WithAlpha(Colors.White, 0.38f + MathF.Min(0.5f, flash * 0.5f + lit * 0.15f)),
                    true);
            }

            if (lit > 0.02f)
                DrawArc(center, radius + 1.2f, 0f, Mathf.Tau, 32, WithAlpha(Colors.White, lit * 0.85f), Compact ? 1.2f : 2f, true);

            if (font is null)
                continue;

            var label = peg.Points.ToString(CultureInfo.InvariantCulture);
            var drawCenter = center.Round();
            if (radius < 8f)
            {
                DrawPixelDigits(drawCenter, label, pixelSize: 1f, Colors.White, OutlineColor);
                continue;
            }

            // 像素字体仅使用 12px 整数倍字号并对齐像素坐标，避免非整数倍缩放发糊。
            var fontSize = peg.Radius * scale >= 17f ? 24 : 12;
            var textSize = font.GetStringSize(label, HorizontalAlignment.Left, -1f, fontSize);
            var ascent = font.GetAscent(fontSize);
            var baselineOffset = new Vector2(-textSize.X * 0.5f, ascent - textSize.Y * 0.5f).Round();
            if (MathF.Abs(scaleMul - 1f) > 0.01f)
            {
                var labelScale = Math.Clamp(scaleMul, 0.8f, 1.4f);
                DrawSetTransform(drawCenter, 0f, new Vector2(labelScale, labelScale));
                DrawStringOutline(font, baselineOffset, label, HorizontalAlignment.Left, -1f, fontSize, 2, OutlineColor);
                DrawString(font, baselineOffset, label, HorizontalAlignment.Left, -1f, fontSize, Colors.White);
                DrawSetTransform(Vector2.Zero);
            }
            else
            {
                var textPos = (drawCenter + baselineOffset).Round();
                DrawStringOutline(font, textPos, label, HorizontalAlignment.Left, -1f, fontSize, 2, OutlineColor);
                DrawString(font, textPos, label, HorizontalAlignment.Left, -1f, fontSize, Colors.White);
            }
        }
    }

    private void DrawActiveBalls(MarbleRuntime runtime, Func<MarbleVec, Vector2> map, float scale, Font? font)
    {
        foreach (var ball in runtime.ActiveBalls)
        {
            var state = _fx.GetBallState(ball.Id);
            var center = map(ball.Position);
            var radius = MathF.Max(1.8f, ball.Radius * scale);
            var tint = ResolveMarbleColor(ball.Color);
            var ghost = MarbleBallTraitsRules.Has(ball.Traits, MarbleBallTraits.GhostThroughPegs);
            var bodyAlpha = ghost ? 0.55f : 1f;

            // 1. 彩色渐隐拖尾：外层柔光 + 内层由档位色过渡到白色的核心，接缝处补圆。
            if (state is { Trail.Count: > 1 })
            {
                var trail = state.Trail;
                var count = trail.Count;
                for (var i = 1; i < count; i++)
                {
                    var ratio = i / (float)count;
                    var p0 = map(trail[i - 1]);
                    var p1 = map(trail[i]);
                    var width = MathF.Max(1.0f, radius * 1.7f * ratio);
                    var trailAlpha = ratio * ratio * 0.75f;
                    if (!Compact)
                        DrawLine(p0, p1, WithAlpha(tint, trailAlpha * 0.28f), width * 2.3f, true);
                    var core = WithAlpha(LerpColor(tint, Colors.White, ratio * 0.65f), trailAlpha);
                    DrawLine(p0, p1, core, width, true);
                    DrawCircle(p1, width * 0.5f, core, true);
                }
            }

            // 2. 速度拉伸与碰撞挤压。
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

            // 发光彩色弹珠：光晕与球体随形变，镜面高光保持在左上不随旋转。
            DrawSetTransform(center, drawAngle, new Vector2(scaleX, scaleY));
            if (!Compact)
                DrawSoftGlow(Vector2.Zero, radius, tint, (0.65f + glowFlash * 0.9f) * bodyAlpha);
            DrawCircle(Vector2.Zero, radius, WithAlpha(LerpColor(tint, Colors.White, 0.25f + glowFlash * 0.4f), bodyAlpha), true, -1f, true);
            DrawCircle(Vector2.Zero, radius * 0.72f, WithAlpha(LerpColor(tint, Colors.White, 0.72f + glowFlash * 0.28f), bodyAlpha), true, -1f, true);
            DrawSetTransform(Vector2.Zero);
            if (radius >= 4f)
                DrawCircle(center + new Vector2(-radius * 0.32f, -radius * 0.34f), radius * 0.24f, WithAlpha(Colors.White, 0.95f * bodyAlpha), true);

            // 幽体穿钉：外圈虚化光环，与实体的撞钉反弹形成可读差异。
            if (ghost)
            {
                var ghostRing = radius + 2.5f;
                DrawArc(center, ghostRing, 0f, Mathf.Tau, 24, WithAlpha(new Color("a78bfa"), 0.55f), 1.3f, true);
            }

            // 生命周期：虚无状态下球体外的倒计时圆环（耗尽后消散）。
            if (ball.RemainingLifetimeSeconds is { } remaining && ball.LifetimeSeconds is { } lifetime && lifetime > 0f)
            {
                var lifeRatio = Math.Clamp(remaining / lifetime, 0f, 1f);
                var lifeColor = lifeRatio > 0.3f ? new Color("a78bfa") : KemoPalette.Danger;
                var lifeStart = -MathF.PI * 0.5f;
                DrawArc(center, radius + 3.4f, lifeStart, lifeStart + Mathf.Tau * lifeRatio, 24,
                    WithAlpha(lifeColor, 0.9f), Compact ? 1.2f : 1.8f, true);
            }

            // 高点数弹珠在球中央用深色清晰标注点数。
            if (font is not null && !Compact && ball.Points > 1 && radius >= 6.5f)
            {
                var label = ball.Points.ToString(CultureInfo.InvariantCulture);
                var fontSize = Mathf.Clamp((int)(radius * 1.15f), 8, 15);
                var textPos = new Vector2(center.X - radius, center.Y + fontSize * 0.35f);
                DrawString(font, textPos, label, HorizontalAlignment.Center, radius * 2f, fontSize, DeepBoardBg);
            }

            // 困球预警旋转红环。
            if (ball.IsStuckWarning)
            {
                var pulse = 0.55f + 0.45f * MathF.Sin(_fx.Clock * 12f);
                var warnRadius = radius + 4f;
                var spin = _fx.Clock * 4.8f;
                DrawArc(center, warnRadius, spin, spin + MathF.PI * 1.3f, 24, WithAlpha(KemoPalette.Danger, 0.5f + pulse * 0.5f), 2.2f, true);
            }

            // 下一次撞钉碰撞将触发 C-Count / 爆弹时的球上预警。
            if (!Compact && _strikeForecasts.TryGetValue(ball.Id, out var forecast))
                DrawStrikeForecast(center, radius, forecast);
        }
    }

    /// <summary>植物族特殊碰撞物：小型旋转菱形（玉米粒 / 石榴籽），带速度拖影与点数标注。</summary>
    private void DrawSpecialObjects(MarbleRuntime runtime, Func<MarbleVec, Vector2> map, float scale, Font? font)
    {
        foreach (var special in runtime.SpecialObjects)
        {
            var center = map(special.Position);
            var radius = MathF.Max(1.5f, special.Radius * scale);
            var tint = ResolveMarbleColor(special.Color);
            var spin = _fx.Clock * 5.2f + special.Id * 0.7f;

            if (special.Velocity.LengthSquared > 900f)
            {
                var back = new Vector2(-special.Velocity.X, -special.Velocity.Y).Normalized() * radius * 2.4f;
                DrawLine(center, center + back, WithAlpha(tint, 0.22f), MathF.Max(1f, radius * 0.55f), true);
            }

            var points = new Vector2[4];
            for (var i = 0; i < points.Length; i++)
            {
                var angle = spin + i * (MathF.PI * 0.5f);
                points[i] = center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
            }
            DrawColoredPolygon(points, WithAlpha(LerpColor(tint, Colors.White, 0.28f), 0.96f));
            DrawPolyline([points[0], points[1], points[2], points[3], points[0]], WithAlpha(Colors.White, 0.82f), MathF.Max(1f, scale), true);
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

    /// <summary>按物理步号刷新各活跃球的下一次碰撞预测；缩略盘面不画预警，直接跳过推演。</summary>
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

    /// <summary>预警环：爆弹用粉色、C-Count 用金色，两者同时成立时内外各一圈。</summary>
    private void DrawStrikeForecast(Vector2 center, float radius, MarbleStrikeForecast forecast)
    {
        if (!forecast.HasWarning)
            return;

        var pulse = 0.5f + 0.5f * MathF.Sin(_fx.Clock * 14f);
        var ringRadius = radius + 3f + pulse * 2.2f;
        if (forecast.TriggersBomb)
        {
            DrawArc(center, ringRadius, 0f, Mathf.Tau, 28, WithAlpha(TierRose, 0.55f + pulse * 0.45f), 2.4f, true);
            ringRadius += 3.2f;
        }

        if (forecast.TriggersCCount)
            DrawArc(center, ringRadius, 0f, Mathf.Tau, 28, WithAlpha(TierGold, 0.55f + pulse * 0.45f), 2f, true);

        DrawStrikeBadges(center, radius, forecast, pulse);
    }

    /// <summary>头顶角标：金色「C」表示下一次碰撞加 C-Count，粉色炸弹表示下一次碰撞爆炸。</summary>
    private void DrawStrikeBadges(Vector2 center, float radius, MarbleStrikeForecast forecast, float pulse)
    {
        var badgeRadius = Math.Clamp(radius * 0.6f, 5f, 8.5f);
        var count = (forecast.TriggersCCount ? 1 : 0) + (forecast.TriggersBomb ? 1 : 0);
        var cursor = center.X - (count - 1) * (badgeRadius + 1f) * 0.5f;
        var y = center.Y - radius - badgeRadius - 4f;

        if (forecast.TriggersCCount)
        {
            var pos = new Vector2(cursor, y);
            DrawCircle(pos, badgeRadius, WithAlpha(OutlineColor, 0.92f), true);
            DrawCircle(pos, badgeRadius * 0.8f, WithAlpha(TierGold, 0.9f + pulse * 0.1f), true);
            var font = GetThemeDefaultFont();
            if (font is not null)
            {
                var fontSize = Mathf.Clamp((int)(badgeRadius * 1.5f), 8, 14);
                var textSize = font.GetStringSize("C", HorizontalAlignment.Left, -1f, fontSize);
                var baseline = new Vector2(pos.X - textSize.X * 0.5f, pos.Y + font.GetAscent(fontSize) - textSize.Y * 0.5f);
                DrawString(font, baseline, "C", HorizontalAlignment.Left, -1f, fontSize, DeepBoardBg);
            }

            cursor += badgeRadius + 1f;
        }

        if (forecast.TriggersBomb)
        {
            var pos = new Vector2(cursor, y);
            DrawCircle(pos, badgeRadius, WithAlpha(OutlineColor, 0.92f), true);
            DrawCircle(pos, badgeRadius * 0.8f, WithAlpha(TierRose, 0.85f + pulse * 0.15f), true);
            // 引信与火花：让粉色圆点读成炸弹而不是普通撞钉。
            var fuse = pos + new Vector2(badgeRadius * 0.2f, -badgeRadius * 0.4f);
            var spark = pos + new Vector2(badgeRadius * 0.6f, -badgeRadius * 0.85f);
            DrawLine(fuse, spark, WithAlpha(Colors.White, 0.9f), 1.4f, true);
            DrawCircle(spark, 1.5f + pulse * 0.8f, WithAlpha(Colors.White, 0.75f + pulse * 0.25f), true);
        }
    }

    /// <summary>通用发光球体（发射器待发球使用）。</summary>
    private void DrawOrb(Vector2 center, float radius, Color tint, float glow)
    {
        if (glow > 0f)
            DrawSoftGlow(center, radius, tint, glow);
        DrawCircle(center, radius, LerpColor(tint, Colors.White, 0.25f), true, -1f, true);
        DrawCircle(center, radius * 0.72f, LerpColor(tint, Colors.White, 0.72f), true, -1f, true);
        if (radius >= 4f)
            DrawCircle(center + new Vector2(-radius * 0.32f, -radius * 0.34f), radius * 0.24f, WithAlpha(Colors.White, 0.95f), true);
    }

    #endregion

    #region 冲击波、粒子、闪屏、飘字、累加器与连击角标

    private void DrawShockwaves(Func<MarbleVec, Vector2> map, float scale)
    {
        var waves = _fx.Shockwaves;
        for (var i = 0; i < waves.Count; i++)
        {
            var wave = waves[i];
            var t = Math.Clamp(wave.Age / wave.Duration, 0f, 1f);
            var eased = EaseOutCubic(t);
            var fade = (1f - t) * (1f - t);
            var center = map(new MarbleVec(wave.X, wave.Y));
            var radius = Mathf.Lerp(wave.StartRadius, wave.EndRadius, eased) * scale;

            var baseTint = wave.Color == MarbleColor.None ? TierColor(wave.Tier) : ResolveMarbleColor(wave.Color);
            if (wave.IsFlash)
            {
                // 命中瞬间的白色闪光核。
                DrawCircle(center, radius, WithAlpha(LerpColor(baseTint, Colors.White, 0.75f), fade * 0.9f), true);
                continue;
            }

            var color = LerpColor(baseTint, Colors.White, 0.3f);
            var width = MathF.Max(1f, wave.Thickness * (1f - t * 0.6f));
            if (!Compact)
                DrawArc(center, radius, 0f, Mathf.Tau, 32, WithAlpha(color, fade * 0.25f), width * 3f, true);
            DrawArc(center, radius, 0f, Mathf.Tau, 32, WithAlpha(color, fade * 0.95f), width, true);

            if (wave.IsDouble)
            {
                var innerT = Math.Clamp(t * 1.25f, 0f, 1f);
                var innerRadius = Mathf.Lerp(wave.StartRadius, wave.EndRadius * 0.62f, EaseOutCubic(innerT)) * scale;
                var innerFade = (1f - innerT) * (1f - innerT);
                DrawArc(center, innerRadius, 0f, Mathf.Tau, 28, WithAlpha(Colors.White, innerFade * 0.8f), MathF.Max(1f, width * 0.6f), true);
            }
        }
    }

    private void DrawLaserEffects(Func<MarbleVec, Vector2> map, float scale, Rect2 boardRect)
    {
        var lasers = _fx.Lasers;
        for (var i = 0; i < lasers.Count; i++)
        {
            var laser = lasers[i];
            var t = Math.Clamp(laser.Age / laser.Duration, 0f, 1f);
            var fade = (1f - t) * (1f - t);
            var start = map(new MarbleVec(laser.StartX, laser.StartY));
            var end = map(new MarbleVec(laser.EndX, laser.EndY));
            // 默认色（None）镭射表现必须是纯白；KemoPalette.Accent 是暖金色，会被误读为黄/橙。
            var tint = laser.Color == MarbleColor.None ? Colors.White : ResolveMarbleColor(laser.Color);

            // 光束从发射边扫到对边：扫掠期间只画到头部，扫完后整条淡出。
            var sweep = Math.Clamp(laser.Age / MarbleBoardFx.LaserSweepDuration, 0f, 1f);
            var head = start.Lerp(end, EaseOutCubic(sweep));

            if (!float.IsFinite(laser.HalfWidth))
            {
                // 全屏档：整块盘面被光幕洗一遍，中心再压一条白热主干。
                DrawRect(boardRect, WithAlpha(tint, fade * (Compact ? 0.2f : 0.34f)), filled: true);
                DrawLine(start, head, WithAlpha(LerpColor(tint, Colors.White, 0.8f), fade), MathF.Max(2f, 10f * scale), true);
                continue;
            }

            var width = MathF.Max(1.5f, laser.HalfWidth * scale * 0.8f * (1f - t * 0.45f));
            if (!Compact)
            {
                DrawLine(start, head, WithAlpha(tint, fade * 0.18f), width * 5f, true);
                DrawLine(start, head, WithAlpha(tint, fade * 0.4f), width * 2.2f, true);
            }

            DrawLine(start, head, WithAlpha(LerpColor(tint, Colors.White, 0.75f), fade), MathF.Max(1f, width * 0.55f), true);

            // 沿光束流动的能量亮段：扫完之后仍能看出光束在「烧」过去。
            var axis = head - start;
            var length = axis.Length();
            if (!Compact && length > 8f)
            {
                var unit = axis / length;
                var spacing = MathF.Max(24f, length / 6f);
                var travel = (_fx.Clock * 900f) % spacing;
                for (var pulse = travel; pulse < length; pulse += spacing)
                {
                    var from = start + unit * pulse;
                    var to = start + unit * MathF.Min(length, pulse + spacing * 0.28f);
                    DrawLine(from, to, WithAlpha(Colors.White, fade * 0.85f), MathF.Max(1f, width * 0.8f), true);
                }
            }

            // 头部耀斑：扫掠阶段是推进的亮点，扫完后停在终点并随光束一起淡出。
            DrawCircle(head, MathF.Max(2f, width * 1.15f), WithAlpha(tint, fade * 0.45f), true);
            DrawCircle(head, MathF.Max(1.2f, width * 0.6f), WithAlpha(Colors.White, fade * 0.9f), true);
        }
    }

    /// <summary>爆弹爆炸：白热火球 → 放射火线 → 冲击环 → 余烬，整层画在弹珠与火花之上。</summary>
    private void DrawBombs(Func<MarbleVec, Vector2> map, float scale)
    {
        var bombs = _fx.Bombs;
        for (var i = 0; i < bombs.Count; i++)
        {
            var bomb = bombs[i];
            var t = Math.Clamp(bomb.Age / bomb.Duration, 0f, 1f);
            var center = map(new MarbleVec(bomb.X, bomb.Y));
            var radius = bomb.Radius * scale;
            if (radius <= 1f)
                continue;

            var heat = LerpColor(TierRose, TierGold, 0.35f);

            // 1. 余烬：整个爆炸范围残留的暖色底，随时间消散。
            var ember = (1f - t) * (1f - t);
            DrawCircle(center, radius, WithAlpha(heat, ember * (Compact ? 0.08f : 0.16f)), true);

            // 2. 白热火球：起爆瞬间最亮，随后迅速膨胀并熄灭。
            var coreT = Math.Clamp(bomb.Age / 0.18f, 0f, 1f);
            if (coreT < 1f)
            {
                var coreAlpha = 1f - coreT;
                var coreRadius = radius * (0.22f + 0.5f * EaseOutCubic(coreT));
                DrawCircle(center, coreRadius * 1.4f, WithAlpha(heat, coreAlpha * 0.4f), true);
                DrawCircle(center, coreRadius, WithAlpha(LerpColor(heat, Colors.White, 0.85f), coreAlpha * 0.95f), true);
            }

            // 3. 放射火线：让爆炸读成「炸开」而不是单纯放大的一圈。
            if (!Compact)
            {
                var spikeFade = Math.Clamp(1f - t * 1.6f, 0f, 1f);
                if (spikeFade > 0.01f)
                {
                    const int spikes = 14;
                    var innerBase = radius * (0.18f + 0.5f * EaseOutCubic(t));
                    var outerBase = radius * (0.55f + 0.45f * EaseOutCubic(t));
                    for (var k = 0; k < spikes; k++)
                    {
                        var angle = bomb.Seed + k * (MathF.Tau / spikes);
                        var dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
                        var jitter = 0.82f + 0.18f * MathF.Sin(bomb.Seed * 3f + k * 1.7f);
                        DrawLine(
                            center + dir * innerBase * jitter,
                            center + dir * outerBase * jitter,
                            WithAlpha(LerpColor(heat, Colors.White, 0.6f), spikeFade * 0.75f),
                            MathF.Max(1.2f, 2.6f * scale),
                            true);
                    }
                }
            }

            // 4. 主冲击环：粗描边 + 外圈柔光，扫到爆炸范围边缘后停住淡出。
            var ringFade = 1f - t;
            var ringRadius = radius * (0.2f + 0.8f * EaseOutCubic(t));
            var ringWidth = MathF.Max(2f, (4f + bomb.Tier * 1.2f) * (1f - t * 0.5f));
            if (!Compact)
                DrawArc(center, ringRadius, 0f, Mathf.Tau, 48, WithAlpha(heat, ringFade * 0.3f), ringWidth * 3.5f, true);
            DrawArc(center, ringRadius, 0f, Mathf.Tau, 48, WithAlpha(LerpColor(heat, Colors.White, 0.45f), ringFade), ringWidth, true);

            // 5. 领先的白环：比主环跑得更快更远，制造「冲击波先到」的层次。
            var leadT = Math.Clamp(t * 1.35f, 0f, 1f);
            var leadFade = (1f - leadT) * (1f - leadT);
            if (leadFade > 0.01f)
            {
                var leadRadius = radius * (0.3f + 0.95f * EaseOutCubic(leadT));
                DrawArc(center, leadRadius, 0f, Mathf.Tau, 40, WithAlpha(Colors.White, leadFade * 0.85f), MathF.Max(1.2f, ringWidth * 0.55f), true);
            }
        }
    }

    private void DrawChainArcs(Func<MarbleVec, Vector2> map, float scale)
    {
        var arcs = _fx.ChainArcs;
        for (var i = 0; i < arcs.Count; i++)
        {
            var arc = arcs[i];
            var t = Math.Clamp(arc.Age / arc.Duration, 0f, 1f);
            var fade = (1f - t) * (1f - t);
            var start = map(new MarbleVec(arc.StartX, arc.StartY));
            var end = map(new MarbleVec(arc.EndX, arc.EndY));
            var tint = arc.Color == MarbleColor.Blue || arc.Color == MarbleColor.None
                ? ResolveMarbleColor(MarbleColor.Blue)
                : ResolveMarbleColor(arc.Color);
            var width = MathF.Max(1f, 2.2f * scale);
            DrawLine(start, end, WithAlpha(tint, fade * 0.25f), width * 3f, true);
            DrawLine(start, end, WithAlpha(LerpColor(tint, Colors.White, 0.6f), fade), width, true);
        }
    }

    private void DrawSparks(Func<MarbleVec, Vector2> map, float scale)
    {
        var sparks = _fx.Sparks;
        var sizeScale = MathF.Max(0.55f, scale);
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
            var col = WithAlpha(LerpColor(sparkTint, Colors.White, 0.25f + (1f - t) * 0.45f), fade);

            if (spark.IsStar)
            {
                // 旋转四芒星。
                var rot = spark.Age * 9f + i;
                var len = size * 2.3f;
                var axis = new Vector2(MathF.Cos(rot), MathF.Sin(rot)) * len;
                var perp = new Vector2(-axis.Y, axis.X);
                var lineW = MathF.Max(1f, size * 0.45f);
                DrawLine(pos - axis, pos + axis, col, lineW, true);
                DrawLine(pos - perp, pos + perp, col, lineW, true);
                DrawCircle(pos, size * 0.55f, WithAlpha(Colors.White, fade), true);
                continue;
            }

            // 拖影火花：沿速度方向拉出短线，速度越快越长。
            var vel = new Vector2(spark.Vx, spark.Vy) * scale;
            var tail = pos - vel * 0.045f;
            if (tail.DistanceSquaredTo(pos) < size * size)
            {
                DrawCircle(pos, size, col, true);
            }
            else
            {
                DrawLine(tail, pos, col, MathF.Max(1f, size * 0.85f), true);
                DrawCircle(pos, size * 0.5f, WithAlpha(Colors.White, fade), true);
            }
        }
    }

    private void DrawScreenFlash(Rect2 boardRect)
    {
        var alpha = _fx.ScreenFlashAlpha;
        if (alpha <= 0.01f)
            return;

        var color = _fx.ScreenFlashWhite
            ? Colors.White
            : LerpColor(TierColor(_fx.ScreenFlashTier), Colors.White, 0.5f);
        DrawRect(boardRect, WithAlpha(color, alpha * (Compact ? 0.18f : 0.35f)), filled: true);
    }

    private void DrawPopups(Func<MarbleVec, Vector2> map, Font? font)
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

            var valueText = popup.Value.ToString("0.##", CultureInfo.InvariantCulture);
            var text = popup.IsMerge
                ? string.Format(CultureInfo.InvariantCulture, Localization.Tr("UI_MARBLE_MERGE"), valueText)
                : $"+{valueText}";
            // 固定离散字号 + 变换缩放：大额加分字更大。
            var fontSize = popup.IsMerge ? 22 : 16 + Math.Min(4, popup.Tier) * 2 + (popup.Value >= 6d ? 2 : 0);
            var textSize = font.GetStringSize(text, HorizontalAlignment.Left, -1f, fontSize);
            var popupColor = popup.IsHeal
                ? MarblePink
                : popup.Color != MarbleColor.None
                    ? ResolveMarbleColor(popup.Color)
                    : TierColor(popup.Tier);
            var wobble = MathF.Sin(popup.Age * 22f) * (1f - t) * 0.08f;

            DrawSetTransform(pos, wobble, new Vector2(popScale, popScale));
            var baseline = new Vector2(-textSize.X * 0.5f, fontSize * 0.34f);
            DrawStringOutline(font, baseline, text, HorizontalAlignment.Left, -1f, fontSize, 5, WithAlpha(OutlineColor, alpha * 0.92f));
            DrawString(font, baseline, text, HorizontalAlignment.Left, -1f, fontSize, WithAlpha(LerpColor(popupColor, Colors.White, 0.2f), alpha));
            DrawSetTransform(Vector2.Zero);
        }
    }

    /// <summary>
    /// 单发累加器：盘面顶部中央的大号滚动数字（支持普攻与粉色治疗双显示）。每次命中弹跳摇摆，
    /// 球全部离场时放大后「砸」回原位并冲出光环，随后停留淡出。
    /// </summary>
    private void DrawTally(Rect2 boardRect, Font? font)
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
            DrawSingleTally(
                font,
                new Vector2(centerX - spread, boardRect.Position.Y),
                value,
                TierColor(_fx.TallyTier),
                alpha);
        }

        if (hasHeal)
        {
            var healValue = ResolveTallyDisplayValue(_fx.HealTallyDisplay, _fx.HealTallyTarget);
            DrawSingleTally(
                font,
                new Vector2(centerX + spread, boardRect.Position.Y),
                healValue,
                MarblePink,
                alpha);
        }
    }

    private static double ResolveTallyDisplayValue(float display, double target) =>
        MathF.Abs(display - (float)target) < 0.05f ? target : Math.Round(display * 2f) * 0.5d;

    private void DrawSingleTally(Font font, Vector2 topAnchor, double value, Color color, float alpha)
    {
        var pop = _fx.TallyPop;
        var slam = _fx.TallySlam;
        var fontSize = value >= 100d ? 52 : value >= 20d ? 44 : 36;
        var magnitude = MathF.Min(1f, MathF.Log2((float)value + 1f) / 7f);
        var scaleMul = (0.85f + magnitude * 0.25f) * (1f + pop * 0.3f + slam * slam * 0.55f);
        var wobble = MathF.Sin(_fx.Clock * 38f) * pop * 0.07f;

        var text = value.ToString("0.##", CultureInfo.InvariantCulture);
        var textSize = font.GetStringSize(text, HorizontalAlignment.Left, -1f, fontSize);
        var center = new Vector2(topAnchor.X, topAnchor.Y + 16f + fontSize * 0.75f);

        DrawSoftGlow(center, (textSize.X * 0.5f + fontSize * 0.2f) * scaleMul * 0.75f, color, (0.35f + pop * 0.4f + slam * 0.6f) * alpha);
        if (slam > 0.01f)
        {
            var ringR = (fontSize * 0.6f + (1f - slam) * fontSize * 1.8f) * scaleMul;
            DrawArc(center, ringR, 0f, Mathf.Tau, 40, WithAlpha(LerpColor(color, Colors.White, 0.4f), slam * 0.85f * alpha), 3f + slam * 3f, true);
        }

        DrawSetTransform(center, wobble, new Vector2(scaleMul, scaleMul));
        var baseline = new Vector2(-textSize.X * 0.5f, fontSize * 0.34f);
        DrawStringOutline(font, baseline + new Vector2(0f, 3f), text, HorizontalAlignment.Left, -1f, fontSize, 10, WithAlpha(OutlineColor, alpha * 0.6f));
        DrawStringOutline(font, baseline, text, HorizontalAlignment.Left, -1f, fontSize, 8, WithAlpha(OutlineColor, alpha));
        DrawString(font, baseline, text, HorizontalAlignment.Left, -1f, fontSize, WithAlpha(LerpColor(color, Colors.White, 0.2f + pop * 0.55f), alpha));
        DrawSetTransform(Vector2.Zero);
    }

    private void DrawComboBadge(Rect2 boardRect, Font? font)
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
            DrawSoftGlow(anchor, size.X * 0.45f, tierColor, (0.25f + _fx.ComboPop * 0.5f) * fade);

        DrawSetTransform(anchor, tilt, new Vector2(popScale, popScale));
        var rect = new Rect2(-size * 0.5f, size);
        DrawRect(rect, new Color(0.08f, 0.06f, 0.18f, fade * 0.88f), filled: true);
        DrawRect(rect, WithAlpha(tierColor, fade * 0.25f), filled: true);
        DrawRect(rect, WithAlpha(tierColor, fade), filled: false, width: 2f);
        var textPos = new Vector2(rect.Position.X + pad.X, rect.Position.Y + pad.Y + fontSize * 0.85f);
        DrawStringOutline(font, textPos, text, HorizontalAlignment.Left, -1f, fontSize, 4, WithAlpha(OutlineColor, fade));
        DrawString(font, textPos, text, HorizontalAlignment.Left, -1f, fontSize, WithAlpha(LerpColor(Colors.White, tierColor, 0.35f), fade));
        DrawSetTransform(Vector2.Zero);
    }

    #endregion

    #region 颜色与几何辅助

    /// <summary>多层同心半透明圆近似柔光（无需着色器 / 加色混合）。</summary>
    private void DrawSoftGlow(Vector2 center, float radius, Color color, float strength)
    {
        if (strength <= 0.01f || radius <= 0.5f)
            return;

        const int layers = 4;
        strength = MathF.Min(strength, 1.6f);
        for (var i = layers; i >= 1; i--)
        {
            var k = i / (float)layers;
            DrawCircle(center, radius * (1f + k * 1.1f), WithAlpha(color, strength * 0.13f * (1.15f - k)), true);
        }
    }

    /// <summary>霓虹线：宽柔光 + 中层 + 亮核三层叠加。</summary>
    private void DrawNeonLine(Vector2 a, Vector2 b, Color color, float coreWidth)
    {
        if (!Compact)
        {
            DrawLine(a, b, WithAlpha(color, 0.10f), coreWidth * 4f, true);
            DrawLine(a, b, WithAlpha(color, 0.25f), coreWidth * 2f, true);
        }
        DrawLine(a, b, LerpColor(color, Colors.White, 0.15f), coreWidth, true);
    }

    /// <summary>纵向渐变矩形（上 → 下）。</summary>
    private void FillGradientRect(Rect2 rect, Color top, Color bottom)
    {
        if (rect.Size.X <= 0f || rect.Size.Y <= 0f)
            return;

        _quad[0] = rect.Position;
        _quad[1] = new Vector2(rect.End.X, rect.Position.Y);
        _quad[2] = rect.End;
        _quad[3] = new Vector2(rect.Position.X, rect.End.Y);
        _quadColors[0] = top;
        _quadColors[1] = top;
        _quadColors[2] = bottom;
        _quadColors[3] = bottom;
        DrawPolygon(_quad, _quadColors);
    }

    /// <summary>弹珠与撞钉的 6 色调色板（独立于点数阶梯）。</summary>
    private static Color ResolveMarbleColor(MarbleColor color) => color switch
    {
        MarbleColor.Red => MarbleRed,
        MarbleColor.Yellow => MarbleYellow,
        MarbleColor.Green => MarbleGreen,
        MarbleColor.Blue => MarbleBlue,
        MarbleColor.Pink => MarblePink,
        _ => MarbleWhite,
    };

    /// <summary>档位色：0 青 / 1 绿 / 2 金 / 3 粉 / 4 彩虹流光（随时间循环色相）。</summary>
    private Color TierColor(int tier) => tier switch
    {
        >= 4 => Color.FromHsv(_fx.Clock * 0.45f % 1f, 0.55f, 1f),
        3 => TierRose,
        2 => TierGold,
        1 => TierEmerald,
        _ => KemoPalette.Accent,
    };

    /// <summary>把控件内坐标换算成发射角度：与绘制共用同一套等比映射，点击位置即瞄准方向。</summary>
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

    /// <summary>盘面逻辑坐标 → 控件矩形的等比映射（居中、留 4px 边距）；绘制与指针命中共用。</summary>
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

    /// <summary>在极小撞钉上绘制 3×5 整数像素点阵数字，避免矢量/像素字体缩小时发糊。</summary>
    private void DrawPixelDigits(Vector2 center, string text, float pixelSize, Color color, Color outlineColor)
    {
        if (string.IsNullOrEmpty(text))
            return;

        var glyphCount = text.Length;
        var totalWidth = glyphCount * 3f * pixelSize + MathF.Max(0, glyphCount - 1) * pixelSize;
        var totalHeight = 5f * pixelSize;
        var origin = (center - new Vector2(totalWidth * 0.5f, totalHeight * 0.5f)).Round();

        // 先绘制 4 邻接描边，再绘制前景像素，确保在亮色撞钉上也清晰可读。
        for (var pass = 0; pass < 2; pass++)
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