namespace KemoCard.Mod.Combat.Marble;

/// <summary>
/// 弹珠盘面：固定 / 动态撞钉 + 活跃弹珠 / 特殊碰撞物 + 本轮累计点数 + 撞钉膨胀与连锁合并（规格 §12.4–§12.5）。
/// 盘面本身跨回合 / 跨波保留（<see cref="ResetRound"/> 只清本轮球与点数，不动撞钉）；
/// 模拟固定 60Hz 步进，不读取渲染帧、不依赖 Godot、不消耗随机数。
/// </summary>
public sealed partial class MarbleBoard
{
    private const float OverlapEpsilon = 1e-4f;

    private readonly List<MarbleBall> _balls = [];
    private readonly List<MarbleSpecialObject> _specialObjects = [];
    private readonly List<MarbleActiveWave> _waves = [];
    private readonly List<MarblePeg> _pegs = [];
    private readonly List<IMarblePegHook> _pegHooks = [];
    private readonly MarbleAdvanceResult _stepResult = new();
    private readonly List<string> _detachScratch = [];
    private readonly Func<int, int, int> _nextInt;
    private readonly Dictionary<string, int> _chargePegTriggersThisTurn = new(StringComparer.Ordinal);
    private readonly Dictionary<int, int> _ccountBySlot = [];
    private int _nextBallId;
    // 特殊碰撞物使用独立正数 ID 序列，与 MarbleBall 列表与类型彻底分离。
    private int _nextSpecialObjectId = 1;
    private int _nextWaveId = 1;
    private int _nextPegSpawnOrder;
    private int _nextMergedPegId;
    private bool _healSettledThisRound;

    public MarbleBoard(
        MarblePhysicsConfig? config = null,
        IEnumerable<MarblePegDefinition>? pegs = null,
        Func<int, int, int>? nextInt = null)
    {
        Config = config ?? MarblePhysicsConfig.Default;
        Config.Validate();
        _nextInt = nextInt ?? MarbleBoardLayout.CreateDeterministicNextInt();

        var definitions = pegs?.ToList() ?? MarbleBoardLayout.CreateDefaultPegs(Config).ToList();
        foreach (var definition in definitions)
            _pegs.Add(CreatePeg(definition));
        ValidatePegs();
    }

    public MarblePhysicsConfig Config { get; }

    /// <summary>盘面专属随机流（<c>combat.marble</c>）：随机镭射方向 / 随机爆弹钉等必须走这里。</summary>
    internal int NextRandomInt(int minInclusive, int maxExclusive) => _nextInt(minInclusive, maxExclusive);

    public IReadOnlyList<MarblePeg> Pegs => _pegs;

    public IReadOnlyList<MarbleBall> ActiveBalls => _balls;

    /// <summary>场上活跃的特殊碰撞物（植物族播种等生成；与 <see cref="ActiveBalls"/> 分开计）。</summary>
    public IReadOnlyList<MarbleSpecialObject> SpecialObjects => _specialObjects;

    /// <summary>场上活跃的扇形浪潮（水族机制）。</summary>
    public IReadOnlyList<MarbleActiveWave> ActiveWaves => _waves;

    /// <summary>全队浪潮档位加成（由 <see cref="KemoCard.Domain.Gas.AttributeIds.MarbleWaveTierBonus"/> 同步）。</summary>
    public int WaveTierBonus { get; set; }

    /// <summary>本轮累计普攻点数（保留小数，每轮从 0 开始，不跨波继承；达到 <see cref="int.MaxValue"/> 后饱和）。</summary>
    public double Count { get; private set; }

    /// <summary>本轮累计治疗点数（保留小数，每轮从 0 开始，不跨波继承；达到 <see cref="int.MaxValue"/> 后饱和）。</summary>
    public double HealCount { get; private set; }

    /// <summary>结算时使用的普攻点数（对 <see cref="Count"/> 向下取整）。</summary>
    public int SettledCount => FloorCount(Count);

    /// <summary>结算时使用的治疗点数（对 <see cref="HealCount"/> 向下取整）。</summary>
    public int SettledHealCount => FloorCount(HealCount);

    /// <summary>累计物理步数（诊断 / 界面闪烁节拍；跨轮不清零）。</summary>
    public int StepIndex { get; private set; }

    /// <summary>当前轮值角色槽位；C-Count 按角色槽位独立累计。</summary>
    public int CCountOwnerSlot { get; internal set; }

    /// <summary>当前轮值角色本轮累计 C-Count（按角色独立，每名角色各自在自己的回合归零）。</summary>
    public int CCount => GetCCount(CCountOwnerSlot);

    /// <summary>本轮 CP 阈值偏移（负数为降低需求）。</summary>
    public int CpThresholdOffset { get; set; }

    /// <summary>本轮 SCP 阈值偏移（负数为降低需求）。</summary>
    public int ScpThresholdOffset { get; set; }

    /// <summary>连锁命中获得 Count 的倍率（1 = 默认，2 = 增加 1 倍）。</summary>
    public double ChainCountMultiplier { get; set; } = 1d;

    /// <summary>红元素撞钉记分加成（0 = 无加成，0.5 = 红钉得分 ×1.5；由轮值角色 RedPegScoreScale 同步）。</summary>
    public double RedPegScoreBonus { get; set; } = 0d;

    // 领域只影响结算，不改动撞钉的原始点数、成长和合并。
    private readonly double[] _pegPointScales = Enumerable.Repeat(1d, Enum.GetValues<MarbleColor>().Length).ToArray();

    internal void ResetPegPointScales() => Array.Fill(_pegPointScales, 1d);

    internal void ScalePegPoints(MarbleColor color, double multiplier) =>
        _pegPointScales[(int)color] *= multiplier;

    internal double EffectivePegPoints(int points, MarbleColor color)
    {
        var scale = _pegPointScales[(int)color];
        if (scale == 1d || points == 0)
            return points;
        if (scale <= 0d)
            return 0d;
        var scaled = points * scale;
        // 正点数受领域压制时保留 0.1 的底线；负点数没有这条下限，仍按同一倍率缩放。
        return points > 0 ? Math.Max(0.1d, scaled) : scaled;
    }

    /// <summary>当前生效的弹珠元素「协同」列表（多条并集生效，命中的异色组合同样享 1.5× Count）。</summary>
    public IReadOnlyList<MarbleColorSynergy> ColorSynergies { get; set; } = [];

    /// <summary>本轮蓝弹珠撞钉时额外使撞钉膨胀 1 次（克鲁克斯主动技）。</summary>
    public bool ExpandPegOnBlueHit { get; set; }

    /// <summary>本回合是否触发过充能撞钉（供爱因斯坦卡牌/被动判断）。</summary>
    public bool ChargePegTriggeredThisTurn { get; private set; }

    /// <summary>虚无底墙的上表面逻辑 Y；<c>null</c> 表示底部照常开放（默认）。</summary>
    public float? VoidFloorY { get; private set; }

    /// <summary>虚无状态是否生效。</summary>
    public bool VoidActive => VoidFloorY is not null;

    /// <summary>虚无状态下自动赋予弹珠的默认生命周期（秒）。</summary>
    public float DefaultVoidBallLifetimeSeconds { get; private set; } = 6f;

    /// <summary>撞钉每次被命中时的点数成长（植物族「撞钉数值成长」；0 为关闭）。</summary>
    public int PegPointsGrowthOnHit { get; private set; }

    /// <summary>每回合结束时全部撞钉的点数成长。</summary>
    public int PegPointsGrowthPerTurn { get; private set; }

    /// <summary>每回合结束时全部撞钉的半径成长（受最大半径约束）。</summary>
    public float PegRadiusGrowthPerTurn { get; private set; }

    /// <summary>当前盘面物理环境（虚无底墙）；供实弹与预测共用。</summary>
    internal MarblePhysicsEnvironment Environment => new(VoidFloorY);

    public int EffectiveCpThreshold => Math.Max(1, Config.DefaultCpThreshold + CpThresholdOffset);

    public int EffectiveScpThreshold => Math.Max(1, Config.DefaultScpThreshold + ScpThresholdOffset);

    #region 回合与生成

    /// <summary>开始新一轮：清空场上球与本轮点数，保留全部撞钉（跨波 / 跨回合继承）。</summary>
    public void ResetRound()
    {
        RecallBalls();
        Count = 0d;
        HealCount = 0d;
        // C-Count 按角色独立；回合结束结算 C 技后本应已清空，这里再兜底一次。
        _ccountBySlot.Clear();
        CpThresholdOffset = 0;
        ScpThresholdOffset = 0;
        ExpandPegOnBlueHit = false;
        ChargePegTriggeredThisTurn = false;
        _chargePegTriggersThisTurn.Clear();
        _healSettledThisRound = false;
    }

    public int GetCCount(int slotIndex) =>
        slotIndex >= 0 && _ccountBySlot.TryGetValue(slotIndex, out var value) ? value : 0;

    public void AddCCount(int delta) => AddCCount(CCountOwnerSlot, delta);

    public void AddCCount(int slotIndex, int delta)
    {
        if (slotIndex < 0 || delta == 0)
            return;

        var next = Math.Max(0, SaturateToInt((long)GetCCount(slotIndex) + delta));
        _ccountBySlot[slotIndex] = next;
    }

    /// <summary>清空指定角色的 C-Count（C 技结算后调用）。</summary>
    public void ClearCCount(int slotIndex) => _ccountBySlot.Remove(slotIndex);

    public void AddDestructionCount(double amount)
    {
        if (!double.IsFinite(amount) || amount <= 0d)
            return;
        var oldCount = Count;
        Count = SaturateToCount(Count + amount);
        NotifyCountChanged(oldCount, Count);
    }

    public void AddDestructionHealCount(double amount)
    {
        if (!double.IsFinite(amount) || amount <= 0d)
            return;
        HealCount = SaturateToCount(HealCount + amount);
    }

    internal bool TryMarkHealSettled()
    {
        if (_healSettledThisRound)
            return false;
        _healSettledThisRound = true;
        return true;
    }

    /// <summary>重置盘面撞钉（预留供 Boss 出场/切条技能 <c>ResetMarbleBoard</c> 调用）。</summary>
    public void ResetBoard(IEnumerable<MarblePegDefinition>? pegs = null)
    {
        RecallBalls();
        _pegs.Clear();
        _nextPegSpawnOrder = 0;
        // 重置盘面也走本盘面的确定性随机流，保证同种子布局与 5 色撞钉可复现。
        var definitions = pegs?.ToList()
            ?? MarbleBoardLayout.CreateRandomPegs(Config, Config.InitialPegCount, _nextInt).ToList();
        foreach (var definition in definitions)
            _pegs.Add(CreatePeg(definition));
        ValidatePegs();
    }

    private MarblePeg CreatePeg(MarblePegDefinition definition)
    {
        var color = definition.Color ?? MarbleColorRules.PickRandomPegColor(_nextInt);
        return new MarblePeg(definition, _nextPegSpawnOrder++, color);
    }

    internal void RecallBalls()
    {
        _balls.Clear();
        _specialObjects.Clear();
        _waves.Clear();
    }

    /// <summary>
    /// 场上直接生成一颗活跃弹珠（分裂 / 命中效果）。属性无效、半径超过盘面上限
    /// 或达到活跃上限时返回 false，抑制生成。
    /// 生成位置会按该球实际半径做墙壁裁剪（底部开放，允许生成在底界之外），
    /// 并把触发分裂钉（<paramref name="ignorePegId"/>）及重叠/贴合的撞钉预先记入 <c>ContactedPegIds</c>，
    /// 避免第 0 帧原地重复计分。
    /// </summary>
    public bool TrySpawnActive(MarbleBallSpec spec, MarbleVec position, MarbleVec velocity, string? ignorePegId = null)
    {
        if (!spec.IsValid || spec.Radius > Config.MaxBallRadius)
            return false;
        // 设计硬上限 20：配置只能下调实际生效值，不能突破。
        if (_balls.Count >= Math.Min(Config.MaxActiveBalls, MarblePhysicsConfig.MaxActiveBallsLimit))
            return false;
        if (!position.IsFinite || !velocity.IsFinite)
            throw new ArgumentOutOfRangeException(nameof(position), "生成位置与速度必须为有限值。");

        var ball = new MarbleBall(_nextBallId++, spec, position, velocity, Config);
        if (!string.IsNullOrWhiteSpace(ignorePegId))
            ball.Body.TryRegisterContact(ignorePegId);
        LegalizeSpawn(ball.Body);
        ApplyVoidLifetime(ball.Body);
        _balls.Add(ball);
        return true;
    }

    /// <summary>
    /// 场上分裂/衍生一颗新弹珠：未显式覆写颜色时默认继承母球（<paramref name="parent"/>）的颜色。
    /// </summary>
    public bool TrySpawnSplit(
        MarbleBall parent,
        int points,
        float radius,
        MarbleVec position,
        MarbleVec velocity,
        string? ignorePegId = null,
        MarbleColor? colorOverride = null)
    {
        ArgumentNullException.ThrowIfNull(parent);
        var color = colorOverride ?? parent.Color;
        var inheritedLifetime = parent.Lifetime.InheritableDurationSeconds;
        var spec = new MarbleBallSpec(
            points,
            radius,
            color,
            traits: parent.Traits,
            lifetimeSeconds: inheritedLifetime);
        return TrySpawnActive(spec, position, velocity, ignorePegId);
    }

    /// <summary>
    /// 生成一枚特殊碰撞物（植物族播种 / 玉米粒 / 石榴籽）。
    /// 它与弹珠共享连续碰撞物理，但独立于 <see cref="ActiveBalls"/>：不阻挡发射、不占活跃球上限，
    /// 撞钉接触只走「被命中 / 记分」链路，不触发「被弹珠撞击」钩子与弹珠侧 CP / SCP / 球效果。
    /// </summary>
    public bool TrySpawnSpecialObject(
        MarbleSpecialObjectSpec spec,
        MarbleVec position,
        MarbleVec velocity,
        string? sourceId = null,
        List<MarbleEvent>? events = null)
    {
        if (!spec.IsValid || spec.Radius > Config.MaxBallRadius)
            return false;
        if (_specialObjects.Count >= Math.Min(Config.MaxSpecialObjects, MarblePhysicsConfig.MaxSpecialObjectsLimit))
            return false;
        if (!position.IsFinite || !velocity.IsFinite)
            throw new ArgumentOutOfRangeException(nameof(position), "特殊碰撞物生成位置与速度必须为有限值。");

        var id = _nextSpecialObjectId++;
        var special = new MarbleSpecialObject(id, spec, position, velocity, Config);
        LegalizeSpawn(special.Body);
        ApplyVoidLifetime(special.Body);
        _specialObjects.Add(special);
        events?.Add(new MarbleSpecialObjectSpawnedEvent(
            id,
            sourceId ?? string.Empty,
            special.Position,
            special.Velocity,
            special.Radius,
            special.Points,
            special.Color));
        return true;
    }

    /// <summary>兼容重载：从 <see cref="MarbleBallSpec"/> 提取物理与基础属性生成特殊碰撞物（忽略弹珠效果）。</summary>
    public bool TrySpawnSpecialObject(
        MarbleBallSpec spec,
        MarbleVec position,
        MarbleVec velocity,
        string? sourceId = null,
        List<MarbleEvent>? events = null)
    {
        if (!spec.IsValid)
            return false;

        return TrySpawnSpecialObject(
            MarbleSpecialObjectSpec.FromBallSpec(spec),
            position,
            velocity,
            sourceId,
            events);
    }

    /// <summary>发射口出射：由 <see cref="MarbleRuntime.TryLaunch"/> 在队列出队后调用。</summary>
    internal MarbleBall AddLaunchedBall(MarbleBallSpec spec, MarbleVec velocity)
    {
        if (!spec.IsValid || spec.Radius > Config.MaxBallRadius)
            throw new ArgumentOutOfRangeException(nameof(spec), "弹珠属性无效或半径超过盘面上限。");

        var ball = new MarbleBall(_nextBallId++, spec, Config.LaunchOrigin, velocity, Config);
        ApplyVoidLifetime(ball.Body);
        _balls.Add(ball);
        return ball;
    }

    /// <summary>
    /// 虚无状态下为没有自身生命周期的物理体补上默认生命周期。
    /// 来源标记由 <see cref="MarbleLifetime"/> 内部维护，不影响内容显式指定的生命周期。
    /// </summary>
    private void ApplyVoidLifetime(MarblePhysicsBody body)
    {
        if (!VoidActive && !MarbleBallTraitsRules.Has(body.Traits, MarbleBallTraits.VoidBound))
            return;
        body.ApplyVoidLifetime(DefaultVoidBallLifetimeSeconds);
    }

    private void LegalizeSpawn(MarblePhysicsBody body)
    {
        body.Position = ClampToBoard(body.Position, body.Radius);
        var collidesWithPegs = !MarbleBallTraitsRules.Has(body.Traits, MarbleBallTraits.GhostThroughPegs);
        for (var iteration = 0; iteration < 8; iteration++)
        {
            var moved = false;
            if (collidesWithPegs)
            {
                foreach (var peg in _pegs)
                {
                    var delta = body.Position - peg.Position;
                    var limit = body.Radius + peg.Radius;
                    var distance = delta.Length;
                    if (distance > limit + Config.ContactEpsilon)
                        continue;

                    // 生成瞬间贴住的钉先记入接触集合：即使被推出，也不在第 0 帧重复计分。
                    body.TryRegisterContact(peg.Id);
                    if (distance >= limit + Config.ContactEpsilon)
                        continue;

                    var normal = distance > 1e-4f
                        ? delta * (1f / distance)
                        : ResolveFreeSpaceNormal(peg.Position);
                    body.Position = peg.Position + normal * (limit + Config.ContactEpsilon);
                    moved = true;
                }
            }

            body.Position = ClampToBoard(body.Position, body.Radius);
            if (!moved)
                break;
        }
    }

    /// <summary>
    /// 按球的实际半径做合法化：左右与顶部按半径裁剪；底部是开放离盘出口，
    /// 不设上限，允许球生成在底界之外（下一次步进即按离盘回收）。
    /// </summary>
    private MarbleVec ClampToBoard(MarbleVec position, float radius)
    {
        var maxX = MathF.Max(radius, Config.Width - radius);
        var y = MathF.Max(radius, position.Y);
        if (VoidFloorY is { } floor)
            y = MathF.Min(y, MathF.Max(radius, floor - radius));
        return new MarbleVec(
            Math.Clamp(position.X, radius, maxX),
            y);
    }

    /// <summary>球心与钉心重合时的退化推出方向：优先朝向远离最近墙壁的自由空间。</summary>
    private MarbleVec ResolveFreeSpaceNormal(MarbleVec center)
    {
        var leftSpace = center.X;
        var rightSpace = Config.Width - center.X;
        var topSpace = center.Y;
        var bottomSpace = Config.Height - center.Y;
        var best = bottomSpace;
        var dir = new MarbleVec(0f, 1f);
        if (topSpace > best)
        {
            best = topSpace;
            dir = new MarbleVec(0f, -1f);
        }

        if (rightSpace > best)
        {
            best = rightSpace;
            dir = new MarbleVec(1f, 0f);
        }

        if (leftSpace > best)
            dir = new MarbleVec(-1f, 0f);

        return dir;
    }

    #endregion

    #region 虚无 / 地形改造 / 弹珠特殊改造

    /// <summary>
    /// 开启或关闭虚无状态：开启时在 <paramref name="floorY"/> 处生成一层只反弹弹珠的底墙，
    /// 并给场上没有自身生命周期的弹珠补上 <paramref name="ballLifetimeSeconds"/> 秒生命周期。
    /// 关闭时移除底墙，并清除虚无状态自动赋予的生命周期（内容显式指定的生命周期保留）。
    /// </summary>
    public void SetVoidField(
        bool active,
        float floorY,
        float ballLifetimeSeconds,
        List<MarbleEvent>? events = null)
    {
        if (!active)
        {
            if (VoidFloorY is null)
                return;
            VoidFloorY = null;
            foreach (var ball in _balls)
                ball.Body.ClearVoidLifetime();
            foreach (var special in _specialObjects)
                special.Body.ClearVoidLifetime();
            events?.Add(new MarbleVoidStateChangedEvent(false, 0f, 0f));
            return;
        }

        ValidateVoidGeometry(floorY);
        if (!float.IsFinite(ballLifetimeSeconds) || ballLifetimeSeconds <= 0f)
            throw new ArgumentOutOfRangeException(nameof(ballLifetimeSeconds), "虚无状态下的弹珠生命周期必须为正有限值。");

        VoidFloorY = floorY;
        DefaultVoidBallLifetimeSeconds = ballLifetimeSeconds;
        foreach (var ball in _balls)
        {
            ball.Body.Position = ClampToBoard(ball.Body.Position, ball.Body.Radius);
            ApplyVoidLifetime(ball.Body);
        }
        foreach (var special in _specialObjects)
        {
            special.Body.Position = ClampToBoard(special.Body.Position, special.Body.Radius);
            ApplyVoidLifetime(special.Body);
        }
        events?.Add(new MarbleVoidStateChangedEvent(true, floorY, ballLifetimeSeconds));
    }

    /// <summary>移动虚无底墙高度（地形改造）；不改变已赋予的生命周期。</summary>
    public void MoveVoidFloor(float floorY, List<MarbleEvent>? events = null)
    {
        if (VoidFloorY is null)
            throw new InvalidOperationException("虚无状态未开启，无法移动底墙。");
        ValidateVoidGeometry(floorY);
        VoidFloorY = floorY;
        foreach (var ball in _balls)
            ball.Body.Position = ClampToBoard(ball.Body.Position, ball.Body.Radius);
        foreach (var special in _specialObjects)
            special.Body.Position = ClampToBoard(special.Body.Position, special.Body.Radius);
        events?.Add(new MarbleVoidStateChangedEvent(true, floorY, DefaultVoidBallLifetimeSeconds));
    }

    /// <summary>给场上活跃球追加 / 覆盖特殊改造与生命周期（虚无 / 幽体）。</summary>
    public int ApplyBallTraits(
        MarbleBallTraits traits,
        float? lifetimeSeconds = null,
        bool replace = false,
        List<MarbleEvent>? events = null)
    {
        if (!MarbleBallTraitsRules.IsValid(traits))
            throw new ArgumentOutOfRangeException(nameof(traits), "弹珠特殊改造包含未定义标志。");
        if (lifetimeSeconds is { } lifetime && (!float.IsFinite(lifetime) || lifetime <= 0f))
            throw new ArgumentOutOfRangeException(nameof(lifetimeSeconds), "弹珠生命周期必须为正有限值。");

        var applied = 0;
        foreach (var ball in _balls)
        {
            ball.Body.ApplyTraits(traits, lifetimeSeconds, replace);
            events?.Add(new MarbleBallTraitsAppliedEvent(ball.Id, ball.Traits, ball.LifetimeSeconds));
            applied++;
        }
        return applied;
    }

    /// <summary>为场上全部活跃弹珠追加可扩展效果（按 <see cref="IMarbleBallEffect.Clone"/> 逐球独立克隆）。</summary>
    public int AddEffectToActiveBalls(IMarbleBallEffect effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        foreach (var ball in _balls)
            ball.AddEffect(effect);
        return _balls.Count;
    }

    /// <summary>设置撞钉数值成长（植物族）：命中成长 / 每回合点数成长 / 每回合半径成长。</summary>
    public void SetPegGrowth(int pointsOnHit, int pointsPerTurn, float radiusPerTurn)
    {
        if (pointsOnHit < 0)
            throw new ArgumentOutOfRangeException(nameof(pointsOnHit), "撞钉命中点数成长不能为负。");
        if (pointsPerTurn < 0)
            throw new ArgumentOutOfRangeException(nameof(pointsPerTurn), "撞钉每回合点数成长不能为负。");
        if (!float.IsFinite(radiusPerTurn) || radiusPerTurn < 0f)
            throw new ArgumentOutOfRangeException(nameof(radiusPerTurn), "撞钉每回合半径成长必须为非负有限值。");

        PegPointsGrowthOnHit = pointsOnHit;
        PegPointsGrowthPerTurn = pointsPerTurn;
        PegRadiusGrowthPerTurn = radiusPerTurn;
    }

    private void ValidateVoidGeometry(float floorY)
    {
        if (!float.IsFinite(floorY) || floorY <= 0f || floorY > Config.Height)
            throw new ArgumentOutOfRangeException(nameof(floorY), "虚无底墙高度必须位于盘面内。");
        if (floorY < Config.MaxBallRadius * 2f)
            throw new ArgumentOutOfRangeException(nameof(floorY), "虚无底墙距顶部空间不足以容纳最大弹珠。");
    }

    #endregion

    #region 撞钉膨胀、增钉与连锁合并（规格 §12.5）

    /// <summary>向盘面动态新增一枚撞钉；与既有钉严格重叠时立即连锁合并并合法化受影响活跃球。</summary>
    public bool TryAddPeg(MarblePegDefinition definition, List<MarbleEvent>? events = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Radius > Config.MaxPegRadius || _pegs.Any(p => string.Equals(p.Id, definition.Id, StringComparison.Ordinal)))
            return false;

        var clamped = ClampPegGeometry(definition.Position, definition.Radius);
        var color = definition.Color ?? MarbleColorRules.PickRandomPegColor(_nextInt);
        // 同一份内容效果可能被投放到多枚撞钉；连锁次数是可变状态，必须逐钉复制，避免共享充能池。
        var effect = definition.Effect is { ChainSpec: { } chainSpec }
            ? definition.Effect with { ChainSpec = chainSpec.Clone() }
            : definition.Effect;
        var peg = new MarblePeg(definition.Id, clamped, definition.Radius, definition.Points, _nextPegSpawnOrder++, effect, color);
        _pegs.Add(peg);
        ResolvePegMergesAndDepenetrate(events);
        return true;
    }

    /// <summary>注册撞钉三段式钩子（被球撞击 / 被命中 / 触发记分）。</summary>
    public void AddPegHook(IMarblePegHook hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        if (!_pegHooks.Contains(hook))
            _pegHooks.Add(hook);
    }

    /// <summary>注销撞钉钩子。</summary>
    public bool RemovePegHook(IMarblePegHook hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        return _pegHooks.Remove(hook);
    }

    /// <summary>
    /// 外部非弹珠来源（如星星、水滴等飞行道具）命中指定撞钉：
    /// 仅触发「被命中」与「触发记分」两个钩子并按命中规则增大半径，不触发「被球撞击」。
    /// </summary>
    public bool TryTriggerPegHit(
        string pegId,
        MarblePegHitSourceKind sourceKind,
        int multiplierPoints = 1,
        MarbleVec? position = null,
        string? sourceId = null,
        List<MarbleEvent>? events = null,
        MarbleColor sourceColor = MarbleColor.None,
        bool deferGrowth = false)
    {
        if (string.IsNullOrWhiteSpace(pegId) || multiplierPoints < 0)
            return false;
        MarbleColorRules.Validate(sourceColor, nameof(sourceColor));
        if (position is { } pos && !pos.IsFinite)
            throw new ArgumentOutOfRangeException(nameof(position), "命中坐标必须为有限值。");

        var peg = _pegs.FirstOrDefault(p => string.Equals(p.Id, pegId, StringComparison.Ordinal));
        if (peg is null)
            return false;

        var hitPos = position ?? peg.Position;
        ScoreAndDispatchPegHit(
            peg,
            sourceKind,
            multiplierPoints,
            hitPos,
            ballId: null,
            sourceId: sourceId,
            sourceColor: sourceColor,
            events: events);

        if (deferGrowth)
            return true;

        var expandedPegIds = new HashSet<string>(StringComparer.Ordinal);
        if (ApplyPegHitGrowthAndEffect(
            peg,
            events,
            allowSpawn: sourceKind is MarblePegHitSourceKind.Ball
                or MarblePegHitSourceKind.Laser
                or MarblePegHitSourceKind.Projectile,
            growRadius: sourceKind == MarblePegHitSourceKind.Ball))
            expandedPegIds.Add(peg.Id);
        if (expandedPegIds.Count > 0)
            ResolvePegMergesAndDepenetrate(events, expandedPegIds);
        return true;
    }

    /// <summary>
    /// 批量命中先统一记分，再统一膨胀/合并：避免前一目标膨胀后与后一目标合并，
    /// 导致后续目标按旧 ID 找不到而漏结算。
    /// </summary>
    private void ApplyDeferredHitGrowth(IReadOnlyList<string> pegIds, List<MarbleEvent>? events, bool allowSpawn = false)
    {
        var expandedPegIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pegId in pegIds)
        {
            var peg = _pegs.FirstOrDefault(p => string.Equals(p.Id, pegId, StringComparison.Ordinal));
            if (peg is not null && ApplyPegHitGrowthAndEffect(peg, events, allowSpawn: allowSpawn, growRadius: false))
                expandedPegIds.Add(peg.Id);
        }

        if (expandedPegIds.Count > 0)
            ResolvePegMergesAndDepenetrate(events, expandedPegIds);
    }

    /// <summary>弹珠触发的撞钉爆弹按来源弹珠半径缩放；镭射/派生来源保持 1.0。</summary>
    private float ResolveBombRadiusScale(MarblePegHitSourceKind sourceKind, int? ballId)
    {
        if (sourceKind != MarblePegHitSourceKind.Ball || ballId is not { } id || Config.BallRadius <= 0f)
            return 1f;

        var ball = _balls.FirstOrDefault(candidate => candidate.Id == id);
        return ball is null ? 1f : MathF.Max(0.1f, ball.Radius / Config.BallRadius);
    }

    /// <summary>
    /// 非命中效果（如燃烧状态）使指定撞钉触发一次记分：
    /// 仅触发「触发记分」钩子，不触发「被球撞击」或「被命中」，也不触发命中半径膨胀。
    /// </summary>
    public bool TryTriggerPegScore(
        string pegId,
        int multiplierPoints = 1,
        MarblePegScoreTriggerKind triggerKind = MarblePegScoreTriggerKind.Effect,
        string? sourceId = null,
        List<MarbleEvent>? events = null,
        MarbleColor sourceColor = MarbleColor.None,
        bool countTowardTotals = true)
    {
        if (string.IsNullOrWhiteSpace(pegId) || multiplierPoints < 0)
            return false;
        MarbleColorRules.Validate(sourceColor, nameof(sourceColor));

        var peg = _pegs.FirstOrDefault(p => string.Equals(p.Id, pegId, StringComparison.Ordinal));
        if (peg is null)
            return false;

        ScoreAndDispatchPegScore(
            peg,
            triggerKind,
            multiplierPoints,
            peg.Position,
            ballId: null,
            sourceId: sourceId,
            sourceColor: sourceColor,
            events: events,
            countTowardTotals: countTowardTotals);
        return true;
    }

    /// <summary>膨胀指定撞钉半径（受 <see cref="MarblePhysicsConfig.MaxPegRadius"/> 约束），必要时触发连锁合并与球位推出。</summary>
    public bool TryExpandPeg(string pegId, float deltaRadius, List<MarbleEvent>? events = null)
    {
        if (string.IsNullOrWhiteSpace(pegId) || !float.IsFinite(deltaRadius) || deltaRadius <= 0f)
            return false;

        var peg = _pegs.FirstOrDefault(p => string.Equals(p.Id, pegId, StringComparison.Ordinal));
        if (peg is null || !ExpandPegRadius(peg, deltaRadius))
            return false;

        var expandedPegIds = new HashSet<string>(StringComparer.Ordinal) { peg.Id };
        ResolvePegMergesAndDepenetrate(events, expandedPegIds);
        return true;
    }

    /// <summary>只修改撞钉半径与位置（不触发连锁合并），供批量膨胀在最后统一合并。</summary>
    private bool ExpandPegRadius(MarblePeg peg, float deltaRadius)
    {
        if (!float.IsFinite(deltaRadius) || deltaRadius <= 0f)
            return false;

        var nextRadius = MathF.Min(Config.MaxPegRadius, peg.Radius + deltaRadius);
        if (nextRadius <= peg.Radius)
            return false;

        peg.Radius = nextRadius;
        peg.Position = ClampPegGeometry(peg.Position, peg.Radius);
        return true;
    }

    /// <summary>为指定撞钉设置或替换唯一附加效果（单钉至多 1 份）。</summary>
    public bool TrySetPegEffect(string pegId, MarblePegEffect? effect)
    {
        if (string.IsNullOrWhiteSpace(pegId))
            return false;

        var peg = _pegs.FirstOrDefault(p => string.Equals(p.Id, pegId, StringComparison.Ordinal));
        if (peg is null)
            return false;

        peg.AttachedEffect = effect;
        return true;
    }

    /// <summary>
    /// 连锁合并全部严格重叠（dist &lt; r1 + r2，相切保留）的撞钉直至盘面几何稳定，
    /// 随后把落入膨胀或合并新钉内的活跃球沿自由空间推出并登记进 <c>ContactedPegIds</c>（不计分）。
    /// </summary>
    private void ResolvePegMergesAndDepenetrate(List<MarbleEvent>? events, HashSet<string>? expandedPegIds = null)
    {
        var affectedPegIds = expandedPegIds is not null
            ? new HashSet<string>(expandedPegIds, StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        var safety = 0;
        while (safety++ < 64)
        {
            var components = FindOverlappingComponents();
            var anyMerged = false;
            var nextPegs = new List<MarblePeg>(_pegs.Count);

            foreach (var component in components)
            {
                if (component.Count == 1)
                {
                    nextPegs.Add(component[0]);
                    continue;
                }

                anyMerged = true;
                var merged = MergeComponent(component);
                nextPegs.Add(merged);
                affectedPegIds.Add(merged.Id);
                events?.Add(new MarblePegMergedEvent(
                    component.Select(p => p.Id).ToArray(),
                    merged.Id,
                    merged.Position,
                    merged.Radius,
                    merged.Points,
                    merged.Color));
            }

            if (!anyMerged)
                break;

            _pegs.Clear();
            _pegs.AddRange(nextPegs);
        }

        if (affectedPegIds.Count > 0)
            DepenetrateBallsAfterMerge(affectedPegIds);
    }

    private List<List<MarblePeg>> FindOverlappingComponents()
    {
        var count = _pegs.Count;
        var visited = new bool[count];
        var components = new List<List<MarblePeg>>(count);

        for (var i = 0; i < count; i++)
        {
            if (visited[i])
                continue;

            var component = new List<MarblePeg>();
            var queue = new Queue<int>();
            visited[i] = true;
            queue.Enqueue(i);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                var a = _pegs[current];
                component.Add(a);
                for (var j = 0; j < count; j++)
                {
                    if (visited[j])
                        continue;
                    var b = _pegs[j];
                    // 严格重叠才合并；恰好相切（dist >= r1 + r2 - eps）保留。
                    var overlapLimit = a.Radius + b.Radius - OverlapEpsilon;
                    if (overlapLimit > 0f &&
                        (a.Position - b.Position).LengthSquared < overlapLimit * overlapLimit)
                    {
                        visited[j] = true;
                        queue.Enqueue(j);
                    }
                }
            }

            components.Add(component);
        }

        return components;
    }

    private MarblePeg MergeComponent(List<MarblePeg> component)
    {
        // 主钉优先级：半径最大 → 点数较高 → 生成序号最早（§12.5）。
        var ordered = component
            .OrderByDescending(p => p.Radius)
            .ThenByDescending(p => p.Points)
            .ThenBy(p => p.SpawnOrder)
            .ToArray();
        var primary = ordered[0];

        long totalPoints = 0;
        double sumArea = 0d;
        double weightedX = 0d;
        double weightedY = 0d;
        foreach (var peg in component)
        {
            totalPoints += peg.Points;
            var area = (double)peg.Radius * peg.Radius;
            sumArea += area;
            weightedX += peg.Position.X * area;
            weightedY += peg.Position.Y * area;
        }

        var mergedRadius = MathF.Min(Config.MaxPegRadius, (float)Math.Sqrt(sumArea));
        var mergedCenter = sumArea > 0d
            ? new MarbleVec((float)(weightedX / sumArea), (float)(weightedY / sumArea))
            : primary.Position;
        mergedCenter = ClampPegGeometry(mergedCenter, mergedRadius);

        // 附加效果至多保留 1 份：优先主钉；主钉无效果时按同优先级从其它被合并钉选 1 份。
        MarblePegEffect? retainedEffect = null;
        foreach (var peg in ordered)
        {
            if (peg.AttachedEffect is not null)
            {
                retainedEffect = peg.AttachedEffect;
                break;
            }
        }

        var mergedColor = MarbleColorRules.PickMergedPegColor(component, _nextInt);
        var mergedId = $"merged-{++_nextMergedPegId}";
        var merged = new MarblePeg(
            mergedId,
            mergedCenter,
            mergedRadius,
            SaturateToInt(totalPoints),
            primary.SpawnOrder,
            retainedEffect,
            mergedColor);
        // 继承全部被合并钉的历史 ID，避免合并改 ID 绕过单球单次触发上限。
        foreach (var peg in component)
            merged.MergeLineageFrom(peg);
        return merged;
    }

    private MarbleVec ClampPegGeometry(MarbleVec center, float radius)
    {
        var minX = radius;
        var maxX = MathF.Max(minX, Config.Width - radius);
        var minY = radius;
        var maxY = MathF.Max(minY, Config.Height - radius);
        var clamped = new MarbleVec(
            Math.Clamp(center.X, minX, maxX),
            Math.Clamp(center.Y, minY, maxY));

        // 保护发射口区域：避免合并或膨胀覆盖发射口。
        var minOriginDistance = radius + Config.MaxBallRadius + Config.LaunchClearance + OverlapEpsilon;
        var fromOrigin = clamped - Config.LaunchOrigin;
        var dist = fromOrigin.Length;
        if (dist < minOriginDistance)
        {
            var pushDir = dist > 1e-4f ? fromOrigin * (1f / dist) : new MarbleVec(0f, 1f);
            clamped = Config.LaunchOrigin + pushDir * minOriginDistance;
            clamped = new MarbleVec(
                Math.Clamp(clamped.X, minX, maxX),
                Math.Clamp(clamped.Y, minY, maxY));
        }

        return clamped;
    }

    private void DepenetrateBallsAfterMerge(HashSet<string> mergedPegIds)
    {
        foreach (var ball in _balls)
            DepenetrateBodyAfterMerge(ball.Body, mergedPegIds);
        foreach (var special in _specialObjects)
            DepenetrateBodyAfterMerge(special.Body, mergedPegIds);
    }

    private void DepenetrateBodyAfterMerge(MarblePhysicsBody body, HashSet<string> mergedPegIds)
    {
        // 幽体穿钉的球与撞钉没有物理约束，合并 / 膨胀不应推动它。
        if (MarbleBallTraitsRules.Has(body.Traits, MarbleBallTraits.GhostThroughPegs))
            return;

        for (var iteration = 0; iteration < 8; iteration++)
        {
            var moved = false;
            foreach (var peg in _pegs)
            {
                var delta = body.Position - peg.Position;
                var limit = body.Radius + peg.Radius;
                var distance = delta.Length;
                if (distance >= limit)
                {
                    if (mergedPegIds.Contains(peg.Id) && distance <= limit + Config.ContactEpsilon)
                        body.TryRegisterContact(peg.Id);
                    continue;
                }

                // 合并把球包入新钉内：沿最近且优先朝向自由空间的法线推出，并记入接触集合不计分。
                var normal = distance > 1e-4f
                    ? delta * (1f / distance)
                    : ResolveFreeSpaceNormal(peg.Position);
                body.Position = peg.Position + normal * (limit + Config.ContactSkin);
                body.Position = ClampToBoard(body.Position, body.Radius);
                body.TryRegisterContact(peg.Id);
                moved = true;
            }

            if (!moved)
                break;
        }
    }

    #endregion

    #region 物理步进

    /// <summary>推进一个固定 <c>1/60s</c> 物理步，返回本步事件与最新累计点数。</summary>
    public MarbleStepResult Step()
    {
        var events = new List<MarbleEvent>();
        AdvanceStep(events, collectPath: true);
        return new MarbleStepResult(events, Count, _balls.Count, HealCount, CCount);
    }

    /// <summary>
    /// 推进一个固定物理步并把本步表现事件写入调用方复用的缓冲（跳过折线路径分配），
    /// 供战斗界面实时驱动粒子、飘字与音效。
    /// </summary>
    internal void StepInto(List<MarbleEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        AdvanceStep(events, collectPath: false);
    }

    /// <summary>
    /// 固定步进的轻量版本：与 <see cref="Step"/> 共用同一推进与合并逻辑，只跳过事件与折线路径分配。
    /// </summary>
    internal void StepPhysics() => AdvanceStep(events: null, collectPath: false);

    private void AdvanceStep(List<MarbleEvent>? events, bool collectPath)
    {
        StepIndex++;
        var stepContacts = new List<MarblePegContact>();
        List<(MarbleBall Ball, MarbleBodyRemovalReason Reason)>? settledBalls = null;
        var collectWallHits = events is not null;

        // 1. 按确定性正序推进所有活跃球并结清全部同时命中计分（规格 §12.4）。
        // 捕获数量：单步内的派生效果允许追加新活动体，新活动体从下一步开始推进。
        // 离场时先从 _balls 移除，再派发 OnRemoved 与离场事件，保证回调内看到的 ActiveBalls 与上限判定一致。
        var ballCount = _balls.Count;
        for (var i = 0; i < ballCount && i < _balls.Count;)
        {
            var ball = _balls[i];
            if (AdvanceBall(ball, stepContacts, events, collectPath, collectWallHits) is { } reason)
            {
                _balls.RemoveAt(i);
                ballCount--;
                ball.DispatchRemovedEffects(this, reason, events);
                EmitBallRemovedEvent(ball, reason, events);
                (settledBalls ??= []).Add((ball, reason));
            }
            else
            {
                i++;
            }
        }

        // 1.5 特殊碰撞物：物理碰撞 / 反弹与弹珠一致，但只走撞钉「被命中 / 记分」链路。
        var specialCount = _specialObjects.Count;
        for (var i = 0; i < specialCount && i < _specialObjects.Count;)
        {
            var special = _specialObjects[i];
            if (AdvanceSpecialObject(special, stepContacts, events))
            {
                _specialObjects.RemoveAt(i);
                specialCount--;
            }
            else
            {
                i++;
            }
        }

        // 1.75 扇形浪潮（水族机制）：推进、镜面反射并触发沿途撞钉被命中/记分。
        if (_waves.Count > 0)
            AdvanceWaves(events);

        // 2. 同一步全部命中计分结清后，统一处理撞钉附加效果（膨胀/加点）与连锁合并（规格 §12.4/§12.5）。
        if (stepContacts.Count > 0)
            ApplyStepPegEffectsAndMerge(stepContacts, events);

        // 3. 在本步碰撞、特殊碰撞物与撞钉合并全部完成后，再派发单颗弹珠离场结算钩子，
        // 避免回调内发射镭射等操作修改 _pegs / _balls 时干扰当步迭代。
        if (settledBalls is not null && _pegHooks.Count > 0)
        {
            var hooks = _pegHooks.ToArray();
            for (var i = 0; i < settledBalls.Count; i++)
            {
                var settled = settledBalls[i];
                var context = new MarbleBallSettledContext(this, settled.Ball, settled.Reason);
                foreach (var hook in hooks)
                    hook.OnBallSettled(in context);
            }
        }
    }

    private MarbleBodyRemovalReason? AdvanceBall(
        MarbleBall ball,
        List<MarblePegContact> stepContacts,
        List<MarbleEvent>? events,
        bool collectPath,
        bool collectWallHits)
    {
        var advance = MarblePhysics.Advance(
            Config,
            _pegs,
            ball.Body,
            MarblePhysicsConfig.FixedDelta,
            scoreContacts: true,
            collectPath: collectPath,
            scratch: _stepResult,
            detachScratch: _detachScratch,
            collectWallHits: collectWallHits,
            environment: Environment);

        // 本步首次物理碰撞（墙壁或撞钉）时派发弹珠碰撞效果。
        if (advance.FirstCollisionPoint is { } firstCollision)
            ball.DispatchCollisionEffects(this, firstCollision, events);

        foreach (var contact in advance.PegContacts)
        {
            // 前一接触的爆弹/连锁可能已合并并移除当前钉；旧钉不再命中新钉 ID，直接跳过。
            if (!_pegs.Contains(contact.Peg))
                continue;

            var enriched = new MarblePegContact(contact.Peg, contact.Position, MarblePegHitSourceKind.Ball, contact.PreImpactVelocity);
            stepContacts.Add(enriched);
            // 钩子 1：撞钉被球撞击；随后触发钩子 2（被命中）与钩子 3（触发一次记分），以及弹珠 CP/SCP/充能/效果。
            DispatchPegBallStrike(ball, contact.Peg, contact.Position, events);
            ScoreAndDispatchPegHit(
                contact.Peg,
                MarblePegHitSourceKind.Ball,
                ball.Points,
                contact.Position,
                ballId: ball.Id,
                sourceId: null,
                sourceColor: ball.Color,
                events: events);
            if (HandleBallPhysicalStrike(ball, enriched, events))
                stepContacts[^1] = enriched with { ExtraExpand = true };
        }

        if (events is not null)
        {
            foreach (var wall in advance.WallContacts)
                events.Add(new MarbleWallHitEvent(ball.Id, wall.Position, wall.Normal, wall.ImpactSpeed));
        }

        if (advance.LeftBoard)
            return MarbleBodyRemovalReason.LeftBoard;

        if (advance.Expired)
            return MarbleBodyRemovalReason.Expired;

        ball.IsStuckWarning = ball.Body.IsNearlyStill(
            Config.StuckWarningSamples,
            Config.StuckWarningDisplacementTolerance,
            Config.StuckWarningPathTolerance);

        if (ball.Body.IsNearlyStill(
            Config.StuckSamples,
            Config.StuckDisplacementTolerance,
            Config.StuckPathTolerance))
        {
            return MarbleBodyRemovalReason.Stuck;
        }

        ball.DispatchStepFinishedEffects(this, MarblePhysicsConfig.FixedDelta, events);
        return null;
    }

    private void EmitBallRemovedEvent(MarbleBall ball, MarbleBodyRemovalReason reason, List<MarbleEvent>? events)
    {
        if (events is null)
            return;

        events.Add(reason switch
        {
            MarbleBodyRemovalReason.LeftBoard => new MarbleBallLeftEvent(ball.Id, Count, HealCount),
            MarbleBodyRemovalReason.Expired => new MarbleBallExpiredEvent(ball.Id, Count, HealCount),
            _ => new MarbleBallStuckEvent(ball.Id, Count, HealCount),
        });
    }

    private bool AdvanceSpecialObject(
        MarbleSpecialObject special,
        List<MarblePegContact> stepContacts,
        List<MarbleEvent>? events)
    {
        var advance = MarblePhysics.Advance(
            Config,
            _pegs,
            special.Body,
            MarblePhysicsConfig.FixedDelta,
            scoreContacts: true,
            collectPath: false,
            scratch: _stepResult,
            detachScratch: _detachScratch,
            collectWallHits: false,
            environment: Environment);

        foreach (var contact in advance.PegContacts)
        {
            stepContacts.Add(new MarblePegContact(contact.Peg, contact.Position, MarblePegHitSourceKind.Projectile));
            // 只触发撞钉侧「被命中 / 记分」，不触发钩子 1 与弹珠侧物理效果。
            ScoreAndDispatchPegHit(
                contact.Peg,
                MarblePegHitSourceKind.Projectile,
                special.Points,
                contact.Position,
                ballId: null,
                sourceId: $"projectile:{special.Id}",
                sourceColor: special.Color,
                events: events);
        }

        if (advance.LeftBoard)
        {
            events?.Add(new MarbleSpecialObjectRemovedEvent(special.Id, special.Position, MarbleBodyRemovalReason.LeftBoard));
            return true;
        }

        if (advance.Expired)
        {
            events?.Add(new MarbleSpecialObjectRemovedEvent(special.Id, special.Position, MarbleBodyRemovalReason.Expired));
            return true;
        }

        if (special.Body.IsNearlyStill(
            Config.StuckSamples,
            Config.StuckDisplacementTolerance,
            Config.StuckPathTolerance))
        {
            events?.Add(new MarbleSpecialObjectRemovedEvent(special.Id, special.Position, MarbleBodyRemovalReason.Stuck));
            return true;
        }

        return false;
    }

    private void DispatchPegBallStrike(MarbleBall ball, MarblePeg peg, MarbleVec position, List<MarbleEvent>? events)
    {
        events?.Add(new MarblePegBallStruckEvent(ball.Id, peg.Id, position));
        if (_pegHooks.Count == 0)
            return;

        var context = new MarblePegBallStrikeContext(this, ball, peg, position);
        foreach (var hook in _pegHooks.ToArray())
            hook.OnPegStruckByBall(in context);
    }

    private void ScoreAndDispatchPegHit(
        MarblePeg peg,
        MarblePegHitSourceKind sourceKind,
        int multiplierPoints,
        MarbleVec position,
        int? ballId,
        string? sourceId,
        MarbleColor sourceColor,
        List<MarbleEvent>? events,
        float? countScaleOverride = null)
    {
        var pegPoints = peg.Points;
        var pegColor = peg.Color;
        var isHeal = MarbleColorRules.IsPinkInteraction(sourceColor, pegColor);
        var gained = ComputeGained(multiplierPoints, pegPoints, sourceColor, pegColor);
        if (sourceKind == MarblePegHitSourceKind.Chain && ChainCountMultiplier != 1d)
            gained = SaturateToCount(gained * Math.Max(0d, ChainCountMultiplier));
        if (!isHeal)
        {
            var ballCountScale = countScaleOverride ?? 1f;
            if (countScaleOverride is null && ballId is { } id)
            {
                var sourceBall = _balls.FirstOrDefault(candidate => candidate.Id == id);
                if (sourceBall is not null)
                    ballCountScale = sourceBall.CountMultiplier;
            }
            if (MathF.Abs(ballCountScale - 1f) > 1e-4f)
                gained = SaturateToCount(gained * Math.Max(0d, ballCountScale));
        }
        if (isHeal)
            HealCount = SaturateToCount(HealCount + gained);
        else
        {
            var oldCount = Count;
            Count = SaturateToCount(Count + gained);
            NotifyCountChanged(oldCount, Count);
        }

        events?.Add(new MarblePegHitEvent(
            ballId ?? -1,
            peg.Id,
            multiplierPoints,
            pegPoints,
            gained,
            Count,
            position,
            sourceKind,
            sourceId,
            isHeal,
            HealCount,
            sourceColor,
            pegColor));
        events?.Add(new MarblePegScoredEvent(
            peg.Id,
            multiplierPoints,
            pegPoints,
            gained,
            Count,
            position,
            MarblePegScoreTriggerKind.Hit,
            ballId,
            sourceId,
            isHeal,
            HealCount,
            sourceColor,
            pegColor));

        if (_pegHooks.Count > 0)
        {
            var hooks = _pegHooks.ToArray();
            var hitContext = new MarblePegHitContext(
                this,
                peg,
                sourceKind,
                multiplierPoints,
                position,
                ballId,
                sourceId,
                sourceColor,
                isHeal,
                Count,
                HealCount);
            foreach (var hook in hooks)
                hook.OnPegHit(in hitContext);

            var scoreContext = new MarblePegScoreContext(
                this,
                peg,
                MarblePegScoreTriggerKind.Hit,
                multiplierPoints,
                pegPoints,
                gained,
                Count,
                position,
                ballId,
                sourceId,
                sourceColor,
                isHeal,
                HealCount);
            foreach (var hook in hooks)
                hook.OnPegScored(in scoreContext);
        }

        // 撞钉自身的爆弹/连锁附加效果：弹珠本体、镭射或特殊碰撞物命中时触发，派生爆炸/连锁不递归触发（§3.5）。
        if (sourceKind is MarblePegHitSourceKind.Ball or MarblePegHitSourceKind.Laser or MarblePegHitSourceKind.Projectile &&
            peg.AttachedEffect is { } attached)
        {
            if (attached.Kind == EMarblePegEffectKind.Bomb && attached.BombSize is { } bombSize)
            {
                TriggerBomb(
                    peg.Position,
                    bombSize,
                    radiusScale: ResolveBombRadiusScale(sourceKind, ballId),
                    multiplierPoints,
                    sourceColor,
                    excludePegId: peg.Id,
                    sourceBallId: ballId,
                    events);
            }
            else if (attached.Kind == EMarblePegEffectKind.Chain && attached.ChainSpec is { RemainingCharges: > 0 } chain)
            {
                chain.RemainingCharges--;
                if (chain.RemainingCharges <= 0 && !attached.Persistent)
                    peg.AttachedEffect = null;
                TriggerChain(peg, chain, multiplierPoints, sourceColor, ballId, events);
            }
        }
    }

    private void ScoreAndDispatchPegScore(
        MarblePeg peg,
        MarblePegScoreTriggerKind triggerKind,
        int multiplierPoints,
        MarbleVec position,
        int? ballId,
        string? sourceId,
        MarbleColor sourceColor,
        List<MarbleEvent>? events,
        bool countTowardTotals = true)
    {
        var pegPoints = peg.Points;
        var pegColor = peg.Color;
        var isHeal = MarbleColorRules.IsPinkInteraction(sourceColor, pegColor);
        var gained = ComputeGained(multiplierPoints, pegPoints, sourceColor, pegColor);
        if (countTowardTotals)
        {
            if (isHeal)
                HealCount = SaturateToCount(HealCount + gained);
            else
            {
                var oldCount = Count;
                Count = SaturateToCount(Count + gained);
                NotifyCountChanged(oldCount, Count);
            }
        }

        events?.Add(new MarblePegScoredEvent(
            peg.Id,
            multiplierPoints,
            pegPoints,
            gained,
            Count,
            position,
            triggerKind,
            ballId,
            sourceId,
            isHeal,
            HealCount,
            sourceColor,
            pegColor));

        if (_pegHooks.Count > 0)
        {
            var scoreContext = new MarblePegScoreContext(
                this,
                peg,
                triggerKind,
                multiplierPoints,
                pegPoints,
                gained,
                Count,
                position,
                ballId,
                sourceId,
                sourceColor,
                isHeal,
                HealCount);
            foreach (var hook in _pegHooks.ToArray())
                hook.OnPegScored(in scoreContext);
        }
    }

    private void ApplyStepPegEffectsAndMerge(List<MarblePegContact> contacts, List<MarbleEvent>? events)
    {
        var expandedPegIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var contact in contacts)
        {
            var peg = contact.Peg;
            if (!_pegs.Contains(peg))
                continue;

            var isBallHit = contact.SourceKind == MarblePegHitSourceKind.Ball;
            var allowSpawn = isBallHit || contact.SourceKind == MarblePegHitSourceKind.Projectile;
            if (ApplyPegHitGrowthAndEffect(peg, events, allowSpawn: allowSpawn, growRadius: isBallHit))
                expandedPegIds.Add(peg.Id);

            // 克鲁克斯主动技：蓝弹珠撞钉额外膨胀 1 次；延迟到全部接触计分结束后再统一膨胀/合并。
            if (contact.ExtraExpand && ExpandPegRadius(peg, Config.PegRadiusGrowthOnHit))
                expandedPegIds.Add(peg.Id);
        }

        if (expandedPegIds.Count > 0)
            ResolvePegMergesAndDepenetrate(events, expandedPegIds);
    }

    /// <summary>植物族「撞钉数值成长」：回合结束时统一增加撞钉点数 / 半径，并处理由此产生的重叠合并。</summary>
    private void ApplyTurnEndPegGrowth(List<MarbleEvent>? events)
    {
        var expandedPegIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var peg in _pegs)
        {
            if (PegPointsGrowthPerTurn > 0)
                peg.Points = SaturateToInt((long)peg.Points + PegPointsGrowthPerTurn);

            if (PegRadiusGrowthPerTurn <= 0f || peg.Radius >= Config.MaxPegRadius)
                continue;

            var nextRadius = MathF.Min(Config.MaxPegRadius, peg.Radius + PegRadiusGrowthPerTurn);
            if (nextRadius <= peg.Radius)
                continue;
            peg.Radius = nextRadius;
            peg.Position = ClampPegGeometry(peg.Position, peg.Radius);
            expandedPegIds.Add(peg.Id);
        }

        if (expandedPegIds.Count > 0)
            ResolvePegMergesAndDepenetrate(events, expandedPegIds);
    }

    private bool ApplyPegHitGrowthAndEffect(
        MarblePeg peg,
        List<MarbleEvent>? events,
        bool allowSpawn,
        bool growRadius)
    {
        var expanded = false;
        var totalExpand = growRadius ? Config.PegRadiusGrowthOnHit : 0f;
        if (PegPointsGrowthOnHit > 0)
            peg.Points = SaturateToInt((long)peg.Points + PegPointsGrowthOnHit);

        if (peg.AttachedEffect is { } effect)
        {
            if (effect.BonusPointsOnHit > 0)
                peg.Points = SaturateToInt((long)peg.Points + effect.BonusPointsOnHit);

            if (growRadius && effect.ExpandRadiusOnHit > 0f)
                totalExpand += effect.ExpandRadiusOnHit;

            int? nextTriggers = effect.RemainingTriggers;
            if (effect.Kind == EMarblePegEffectKind.Spawn && effect.SpawnSpec is { } spawnSpec)
            {
                // 播种只在直接命中（弹珠 / 镭射 / 特殊碰撞物）时触发；爆弹、连锁等派生命中不消耗次数。
                if (allowSpawn)
                {
                    var remaining = effect.RemainingTriggers ?? 1;
                    if (remaining > 0)
                    {
                        SpawnSpecialObjectsFrom(peg, spawnSpec, events);
                        nextTriggers = remaining - 1;
                    }
                }
            }
            else if (nextTriggers is { } triggers)
            {
                nextTriggers = triggers - 1;
            }

            if (nextTriggers is { } next)
                peg.AttachedEffect = next > 0 ? effect with { RemainingTriggers = next } : null;
        }

        if (totalExpand > 0f && peg.Radius < Config.MaxPegRadius)
        {
            var nextRadius = MathF.Min(Config.MaxPegRadius, peg.Radius + totalExpand);
            if (nextRadius > peg.Radius)
            {
                peg.Radius = nextRadius;
                peg.Position = ClampPegGeometry(peg.Position, peg.Radius);
                expanded = true;
            }
        }

        return expanded;
    }

    /// <summary>
    /// 植物族「特殊碰撞物生成」：围绕父钉生成 <see cref="MarblePegSpawnSpec.Count"/> 枚飞行碰撞物（玉米粒 / 石榴籽）。
    /// 生成物与弹珠共用碰撞物理，撞钉接触只触发「被命中 / 记分 / 附加效果」，不触发「被弹珠撞击」。
    /// </summary>
    private void SpawnSpecialObjectsFrom(MarblePeg parent, MarblePegSpawnSpec spec, List<MarbleEvent>? events) =>
        SpawnSpecialObjectsAt(parent.Position, parent.Color, parent.Id, spec, events);

    /// <summary>在指定位置周围环状生成飞行碰撞物（播种 / 弹珠首次碰撞附魔共用）。</summary>
    internal void SpawnSpecialObjectsAt(
        MarbleVec origin,
        MarbleColor sourceColor,
        string sourceId,
        MarblePegSpawnSpec spec,
        List<MarbleEvent>? events)
    {
        var count = Math.Clamp(spec.Count, 0, MarblePegSpawnSpec.MaxCount);
        if (count == 0)
            return;

        var radius = MathF.Min(
            Config.MaxBallRadius,
            MathF.Max(2f, Config.BallRadius * Math.Clamp(spec.RadiusScale, 0.1f, 1.5f)));
        var spread = MathF.Max(0f, spec.SpreadRadius);
        var speed = MathF.Max(0f, spec.Speed);
        var lifetime = float.IsFinite(spec.LifetimeSeconds) && spec.LifetimeSeconds > 0f
            ? spec.LifetimeSeconds
            : 4f;
        var baseAngle = NextRandomInt(0, 360) * (MathF.PI / 180f);

        for (var i = 0; i < count; i++)
        {
            var angle = baseAngle + i * (MathF.Tau / count);
            var direction = new MarbleVec(MathF.Cos(angle), MathF.Sin(angle));
            var position = origin + direction * spread;
            var velocity = direction * speed;
            var color = spec.InheritColor ? sourceColor : MarbleColorRules.PickRandomPegColor(_nextInt);
            var objectSpec = new MarbleSpecialObjectSpec(
                Math.Max(0, spec.Points),
                radius,
                color,
                lifetimeSeconds: lifetime);
            if (!TrySpawnSpecialObject(objectSpec, position, velocity, sourceId, events))
                break;
        }
    }


    /// <summary>
    /// 计算单次碰撞/记分的获得点数（含同色 1.5× 加成、红元素撞钉数值强化与饱和到 <see cref="int.MaxValue"/>）。
    /// </summary>
    private double ComputeGained(int multiplierPoints, int pegPoints, MarbleColor sourceColor, MarbleColor pegColor)
    {
        var baseProduct = multiplierPoints * EffectivePegPoints(pegPoints, pegColor);
        var gained = baseProduct * MarbleColorRules.GetScoreMultiplier(sourceColor, pegColor, ColorSynergies);
        if (pegColor == MarbleColor.Red)
            gained *= Math.Max(0d, 1d + RedPegScoreBonus);
        return SaturateToCount(gained);
    }

    /// <summary>将累计值饱和到 <c>[0, int.MaxValue]</c>，同时保留小数精度。</summary>
    private static double SaturateToCount(double value)
    {
        if (double.IsNaN(value) || value <= 0d)
            return 0d;
        if (double.IsPositiveInfinity(value) || value >= int.MaxValue)
            return int.MaxValue;
        return value;
    }

    /// <summary>结算时对累计 Count / HealCount 向下取整为非负整数。</summary>
    public static int FloorCount(double count)
    {
        if (double.IsPositiveInfinity(count))
            return int.MaxValue;
        if (!double.IsFinite(count) || count <= 0d)
            return 0;
        var floored = Math.Floor(count);
        return floored >= int.MaxValue ? int.MaxValue : (int)floored;
    }

    /// <summary>把 long 口径的累计值按 int 上下限饱和，作为撞钉点数的统一口径。</summary>
    private static int SaturateToInt(long value) =>
        (int)Math.Clamp(value, int.MinValue, int.MaxValue);

    #endregion

    #region 配置校验

    private void ValidatePegs()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < _pegs.Count; i++)
        {
            var peg = _pegs[i];
            if (!ids.Add(peg.Id))
                throw new ArgumentException($"撞钉 id 重复：{peg.Id}", nameof(_pegs));
            if (peg.Radius > Config.MaxPegRadius)
                throw new ArgumentException($"撞钉 {peg.Id} 半径超过上限。", nameof(_pegs));
            if (peg.Position.X - peg.Radius < 0f || peg.Position.X + peg.Radius > Config.Width ||
                peg.Position.Y - peg.Radius < 0f || peg.Position.Y + peg.Radius > Config.Height)
            {
                throw new ArgumentException($"撞钉 {peg.Id} 必须完全位于盘面内。", nameof(_pegs));
            }

            // 发射口与初始出射路径保护区：任何最大半径的球都不能在发射口覆盖撞钉。
            if (MarbleVec.Distance(Config.LaunchOrigin, peg.Position) <=
                peg.Radius + Config.MaxBallRadius + Config.LaunchClearance)
            {
                throw new ArgumentException($"撞钉 {peg.Id} 覆盖了发射口保护区。", nameof(_pegs));
            }

            for (var j = i + 1; j < _pegs.Count; j++)
            {
                var other = _pegs[j];
                if (MarbleVec.Distance(peg.Position, other.Position) < peg.Radius + other.Radius - OverlapEpsilon)
                    throw new ArgumentException($"初始撞钉 {peg.Id} 与 {other.Id} 重叠。", nameof(_pegs));
            }
        }
    }

    #endregion
}
