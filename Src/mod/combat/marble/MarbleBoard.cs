namespace KemoCard.Mod.Combat.Marble;

/// <summary>
/// 弹珠盘面：固定/动态撞钉 + 场上活跃球 + 本轮累计点数 + 撞钉膨胀与连锁合并（规格 §12.4–§12.5）。
/// 盘面本身跨回合 / 跨波保留（<see cref="ResetRound"/> 只清本轮球与点数，不动撞钉）；
/// 模拟固定 60Hz 步进，不读取渲染帧、不依赖 Godot、不消耗随机数。
/// </summary>
public sealed class MarbleBoard
{
    private const float OverlapEpsilon = 1e-4f;

    private readonly List<MarbleBall> _balls = [];
    private readonly List<MarblePeg> _pegs = [];
    private readonly List<IMarblePegHook> _pegHooks = [];
    private readonly MarbleAdvanceResult _stepResult = new();
    private readonly List<string> _detachScratch = [];
    private readonly Func<int, int, int> _nextInt;
    private readonly Dictionary<string, int> _chargePegTriggersThisTurn = new(StringComparer.Ordinal);
    private int _nextBallId;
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
        _nextInt = nextInt ?? CreateDefaultNextInt();

        var definitions = pegs?.ToList() ?? MarbleBoardLayout.CreateDefaultPegs(Config).ToList();
        foreach (var definition in definitions)
            _pegs.Add(CreatePeg(definition));
        ValidatePegs();
    }

    public MarblePhysicsConfig Config { get; }

    public IReadOnlyList<MarblePeg> Pegs => _pegs;

    public IReadOnlyList<MarbleBall> ActiveBalls => _balls;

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

    /// <summary>本轮累计 C-Count（由弹珠 CP 阈值触发或卡牌效果叠加；每轮归零）。</summary>
    public int CCount { get; private set; }

    /// <summary>本轮 CP 阈值偏移（负数为降低需求）。</summary>
    public int CpThresholdOffset { get; set; }

    /// <summary>本轮 SCP 阈值偏移（负数为降低需求）。</summary>
    public int ScpThresholdOffset { get; set; }

    /// <summary>本轮蓝弹珠撞钉时额外使撞钉膨胀 1 次（克鲁克斯主动技）。</summary>
    public bool ExpandPegOnBlueHit { get; set; }

    /// <summary>本回合是否触发过充能撞钉（供爱因斯坦卡牌/被动判断）。</summary>
    public bool ChargePegTriggeredThisTurn { get; private set; }

    public int EffectiveCpThreshold => Math.Max(1, Config.DefaultCpThreshold + CpThresholdOffset);

    public int EffectiveScpThreshold => Math.Max(1, Config.DefaultScpThreshold + ScpThresholdOffset);

    #region 回合与生成

    /// <summary>开始新一轮：清空场上球与本轮点数，保留全部撞钉（跨波 / 跨回合继承）。</summary>
    public void ResetRound()
    {
        RecallBalls();
        Count = 0d;
        HealCount = 0d;
        CCount = 0;
        CpThresholdOffset = 0;
        ScpThresholdOffset = 0;
        ExpandPegOnBlueHit = false;
        ChargePegTriggeredThisTurn = false;
        _chargePegTriggersThisTurn.Clear();
        _healSettledThisRound = false;
    }

    public void AddCCount(int delta)
    {
        if (delta == 0)
            return;
        CCount = Math.Max(0, SaturateToInt((long)CCount + delta));
    }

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

    private static Func<int, int, int> CreateDefaultNextInt()
    {
        var state = 0x6D2B79F5u;
        return (minInclusive, maxExclusive) =>
        {
            var span = (uint)(maxExclusive - minInclusive);
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return minInclusive + (int)(state % span);
        };
    }

    internal void RecallBalls() => _balls.Clear();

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
            ball.TryRegisterContact(ignorePegId);
        LegalizeSpawn(ball);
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
        var spec = new MarbleBallSpec(points, radius, color);
        return TrySpawnActive(spec, position, velocity, ignorePegId);
    }

    /// <summary>发射口出射：由 <see cref="MarbleRuntime.TryLaunch"/> 在队列出队后调用。</summary>
    internal MarbleBall AddLaunchedBall(MarbleBallSpec spec, MarbleVec velocity)
    {
        if (!spec.IsValid || spec.Radius > Config.MaxBallRadius)
            throw new ArgumentOutOfRangeException(nameof(spec), "弹珠属性无效或半径超过盘面上限。");

        var ball = new MarbleBall(_nextBallId++, spec, Config.LaunchOrigin, velocity, Config);
        _balls.Add(ball);
        return ball;
    }

    private void LegalizeSpawn(MarbleBall ball)
    {
        ball.Position = ClampToBoard(ball.Position, ball.Radius);
        for (var iteration = 0; iteration < 8; iteration++)
        {
            var moved = false;
            foreach (var peg in _pegs)
            {
                var delta = ball.Position - peg.Position;
                var limit = ball.Radius + peg.Radius;
                var distance = delta.Length;
                if (distance > limit + Config.ContactEpsilon)
                    continue;

                // 生成瞬间贴住的钉先记入接触集合：即使被推出，也不在第 0 帧重复计分。
                ball.TryRegisterContact(peg.Id);
                if (distance >= limit + Config.ContactEpsilon)
                    continue;

                var normal = distance > 1e-4f
                    ? delta * (1f / distance)
                    : ResolveFreeSpaceNormal(peg.Position);
                ball.Position = peg.Position + normal * (limit + Config.ContactEpsilon);
                moved = true;
            }

            ball.Position = ClampToBoard(ball.Position, ball.Radius);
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
        return new MarbleVec(
            Math.Clamp(position.X, radius, maxX),
            MathF.Max(radius, position.Y));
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

    #region 撞钉膨胀、增钉与连锁合并（规格 §12.5）

    /// <summary>向盘面动态新增一枚撞钉；与既有钉严格重叠时立即连锁合并并合法化受影响活跃球。</summary>
    public bool TryAddPeg(MarblePegDefinition definition, List<MarbleEvent>? events = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Radius > Config.MaxPegRadius || _pegs.Any(p => string.Equals(p.Id, definition.Id, StringComparison.Ordinal)))
            return false;

        var clamped = ClampPegGeometry(definition.Position, definition.Radius);
        var color = definition.Color ?? MarbleColorRules.PickRandomPegColor(_nextInt);
        var peg = new MarblePeg(definition.Id, clamped, definition.Radius, definition.Points, _nextPegSpawnOrder++, definition.Effect, color);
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
        MarbleColor sourceColor = MarbleColor.None)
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

        var expandedPegIds = new HashSet<string>(StringComparer.Ordinal);
        if (ApplyPegHitGrowthAndEffect(peg))
            expandedPegIds.Add(peg.Id);
        if (expandedPegIds.Count > 0)
            ResolvePegMergesAndDepenetrate(events, expandedPegIds);
        return true;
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
        MarbleColor sourceColor = MarbleColor.None)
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
            events: events);
        return true;
    }

    /// <summary>膨胀指定撞钉半径（受 <see cref="MarblePhysicsConfig.MaxPegRadius"/> 约束），必要时触发连锁合并与球位推出。</summary>
    public bool TryExpandPeg(string pegId, float deltaRadius, List<MarbleEvent>? events = null)
    {
        if (string.IsNullOrWhiteSpace(pegId) || !float.IsFinite(deltaRadius) || deltaRadius <= 0f)
            return false;

        var peg = _pegs.FirstOrDefault(p => string.Equals(p.Id, pegId, StringComparison.Ordinal));
        if (peg is null)
            return false;

        var nextRadius = MathF.Min(Config.MaxPegRadius, peg.Radius + deltaRadius);
        if (nextRadius <= peg.Radius)
            return false;

        peg.Radius = nextRadius;
        peg.Position = ClampPegGeometry(peg.Position, peg.Radius);
        var expandedPegIds = new HashSet<string>(StringComparer.Ordinal) { peg.Id };
        ResolvePegMergesAndDepenetrate(events, expandedPegIds);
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
                    if (MarbleVec.Distance(a.Position, b.Position) < a.Radius + b.Radius - OverlapEpsilon)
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
        return new MarblePeg(
            mergedId,
            mergedCenter,
            mergedRadius,
            SaturateToInt(totalPoints),
            primary.SpawnOrder,
            retainedEffect,
            mergedColor);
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
        {
            for (var iteration = 0; iteration < 8; iteration++)
            {
                var moved = false;
                foreach (var peg in _pegs)
                {
                    var delta = ball.Position - peg.Position;
                    var limit = ball.Radius + peg.Radius;
                    var distance = delta.Length;
                    if (distance >= limit)
                    {
                        if (mergedPegIds.Contains(peg.Id) && distance <= limit + Config.ContactEpsilon)
                            ball.TryRegisterContact(peg.Id);
                        continue;
                    }

                    // 合并把球包入新钉内：沿最近且优先朝向自由空间的法线推出，并记入接触集合不计分。
                    var normal = distance > 1e-4f
                        ? delta * (1f / distance)
                        : ResolveFreeSpaceNormal(peg.Position);
                    ball.Position = peg.Position + normal * (limit + Config.ContactSkin);
                    ball.Position = ClampToBoard(ball.Position, ball.Radius);
                    ball.TryRegisterContact(peg.Id);
                    moved = true;
                }

                if (!moved)
                    break;
            }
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
        var removedBalls = new List<MarbleBall>();
        var collectWallHits = events is not null;

        // 1. 按确定性正序推进所有活跃球并结清全部同时命中计分（规格 §12.4）。
        foreach (var ball in _balls)
        {
            var advance = MarblePhysics.Advance(
                Config,
                _pegs,
                ball,
                MarblePhysicsConfig.FixedDelta,
                scoreContacts: true,
                collectPath: collectPath,
                scratch: _stepResult,
                detachScratch: _detachScratch,
                collectWallHits: collectWallHits);

            foreach (var contact in advance.PegContacts)
            {
                stepContacts.Add(contact);
                // 钩子 1：撞钉被球撞击；随后触发钩子 2（被命中）与钩子 3（触发一次记分），以及弹珠 CP/SCP/充能/连锁。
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
                HandleBallPhysicalStrike(ball, contact, events);
            }

            if (events is not null)
            {
                foreach (var wall in advance.WallContacts)
                    events.Add(new MarbleWallHitEvent(ball.Id, wall.Position, wall.Normal, wall.ImpactSpeed));
            }

            if (advance.LeftBoard)
            {
                removedBalls.Add(ball);
                events?.Add(new MarbleBallLeftEvent(ball.Id, Count, HealCount));
                continue;
            }

            ball.IsStuckWarning = ball.Motion.IsNearlyStill(
                Config.StuckWarningSamples,
                Config.StuckWarningDisplacementTolerance,
                Config.StuckWarningPathTolerance);
            if (ball.Motion.IsNearlyStill(
                Config.StuckSamples,
                Config.StuckDisplacementTolerance,
                Config.StuckPathTolerance))
            {
                removedBalls.Add(ball);
                events?.Add(new MarbleBallStuckEvent(ball.Id, Count, HealCount));
            }
        }

        foreach (var ball in removedBalls)
            _balls.Remove(ball);

        // 2. 同一步全部命中计分结清后，统一处理撞钉附加效果（膨胀/加点）与连锁合并（规格 §12.4/§12.5）。
        if (stepContacts.Count > 0)
            ApplyStepPegEffectsAndMerge(stepContacts, events);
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
        List<MarbleEvent>? events)
    {
        var pegPoints = peg.Points;
        var pegColor = peg.Color;
        var isHeal = MarbleColorRules.IsPinkInteraction(sourceColor, pegColor);
        var gained = ComputeGained(multiplierPoints, pegPoints, sourceColor, pegColor);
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

        // 撞钉自身的爆弹/连锁附加效果：仅弹珠本体或镭射命中触发，派生爆炸/连锁不递归触发（§3.5）。
        if (sourceKind is MarblePegHitSourceKind.Ball or MarblePegHitSourceKind.Laser &&
            peg.AttachedEffect is { } attached)
        {
            if (attached.Kind == EMarblePegEffectKind.Bomb && attached.BombSize is { } bombSize)
            {
                TriggerBomb(
                    peg.Position,
                    bombSize,
                    radiusScale: 1f,
                    multiplierPoints,
                    sourceColor,
                    excludePegId: peg.Id,
                    sourceBallId: ballId,
                    events);
            }
            else if (attached.Kind == EMarblePegEffectKind.Chain && attached.ChainSpec is { RemainingCharges: > 0 } chain)
            {
                chain.RemainingCharges--;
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
        List<MarbleEvent>? events)
    {
        var pegPoints = peg.Points;
        var pegColor = peg.Color;
        var isHeal = MarbleColorRules.IsPinkInteraction(sourceColor, pegColor);
        var gained = ComputeGained(multiplierPoints, pegPoints, sourceColor, pegColor);
        if (isHeal)
            HealCount = SaturateToCount(HealCount + gained);
        else
        {
            var oldCount = Count;
            Count = SaturateToCount(Count + gained);
            NotifyCountChanged(oldCount, Count);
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

            if (ApplyPegHitGrowthAndEffect(peg))
                expandedPegIds.Add(peg.Id);
        }

        if (expandedPegIds.Count > 0)
            ResolvePegMergesAndDepenetrate(events, expandedPegIds);
    }

    private bool ApplyPegHitGrowthAndEffect(MarblePeg peg)
    {
        var expanded = false;
        var totalExpand = Config.PegRadiusGrowthOnHit;
        if (peg.AttachedEffect is { } effect)
        {
            if (effect.BonusPointsOnHit > 0)
                peg.Points = SaturateToInt((long)peg.Points + effect.BonusPointsOnHit);

            if (effect.ExpandRadiusOnHit > 0f)
                totalExpand += effect.ExpandRadiusOnHit;

            if (effect.RemainingTriggers is { } triggers)
            {
                var next = triggers - 1;
                peg.AttachedEffect = next > 0 ? effect with { RemainingTriggers = next } : null;
            }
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

    #region 新弹珠机制（CP / SCP / 爆弹 / 镭射 / 连锁 / 充能撞钉 / 盘面操作）

    private void HandleBallPhysicalStrike(MarbleBall ball, MarblePegContact contact, List<MarbleEvent>? events)
    {
        ball.PhysicalStrikeCount++;
        ball.CpStrikeCounter++;
        ball.ScpStrikeCounter++;

        // 1. CP 计数（§3.2）：每球独立，按触发次数 1, 2, 4, 8, 16, 32 封顶递增，不重置。
        var cpThreshold = EffectiveCpThreshold;
        while (ball.CpStrikeCounter >= cpThreshold)
        {
            ball.CpStrikeCounter -= cpThreshold;
            ball.CpTriggerCount++;
            var gain = ball.CpTriggerCount >= 6
                ? MarblePhysicsConfig.MaxCpGainPerTrigger
                : 1 << (ball.CpTriggerCount - 1);
            CCount = SaturateToInt((long)CCount + gain);
            events?.Add(new MarbleCpGainedEvent(ball.Id, ball.CpTriggerCount, gain, CCount));
        }

        // 2. SCP 计数（§3.1）：每球独立，6 档递增并在「激烈」后重置；爆弹半径按弹珠尺寸缩放。
        var scpThreshold = EffectiveScpThreshold;
        var radiusScale = ball.Radius / Config.BallRadius;
        while (ball.ScpStrikeCounter >= scpThreshold)
        {
            ball.ScpStrikeCounter -= scpThreshold;
            var size = (EMarbleBombSize)ball.ScpTierIndex;
            TriggerBomb(contact.Position, size, radiusScale, ball.Points, ball.Color, contact.Peg.Id, ball.Id, events);
            if (size == EMarbleBombSize.Intense)
            {
                ball.ScpTierIndex = 0;
                ball.ScpStrikeCounter = 0;
            }
            else
            {
                ball.ScpTierIndex++;
            }
        }

        // 3. 弹珠自带爆弹与连锁
        if (ball.Spec.BombOnHit is { } ballBomb)
            TriggerBomb(contact.Position, ballBomb, radiusScale, ball.Points, ball.Color, contact.Peg.Id, ball.Id, events);

        foreach (var chain in ball.Chains)
        {
            if (chain.RemainingCharges <= 0)
                continue;
            chain.RemainingCharges--;
            TriggerChain(contact.Peg, chain, ball.Points, ball.Color, ball.Id, events);
        }

        // 4. 充能撞钉（§3.7）：单颗弹珠在场期间每枚充能撞钉最多触发 1 次
        if (contact.Peg.AttachedEffect is { Kind: EMarblePegEffectKind.Charge } chargeEffect)
        {
            var effectKey = string.IsNullOrWhiteSpace(chargeEffect.CombatEffectId)
                ? chargeEffect.EffectId
                : chargeEffect.CombatEffectId;
            var turnTriggers = _chargePegTriggersThisTurn.GetValueOrDefault(effectKey);
            if ((chargeEffect.MaxTriggersPerTurn <= 0 || turnTriggers < chargeEffect.MaxTriggersPerTurn) &&
                ball.TryMarkChargePegTriggered(contact.Peg.Id))
            {
                _chargePegTriggersThisTurn[effectKey] = turnTriggers + 1;
                ChargePegTriggeredThisTurn = true;
                events?.Add(new MarbleChargePegTriggeredEvent(contact.Peg.Id, effectKey, ball.Id));
                if (_pegHooks.Count > 0)
                {
                    var context = new MarbleChargePegTriggerContext(this, ball, contact.Peg, chargeEffect, contact.Position);
                    foreach (var hook in _pegHooks.ToArray())
                        hook.OnChargePegTriggered(in context);
                }
            }
        }

        // 5. 克鲁克斯主动技：蓝弹珠撞钉时额外膨胀 1 次
        if (ExpandPegOnBlueHit && ball.Color == MarbleColor.Blue && _pegs.Contains(contact.Peg))
            TryExpandPeg(contact.Peg.Id, Config.PegRadiusGrowthOnHit, events);
    }

    /// <summary>触发爆弹（§3.1）：对爆炸范围内相邻撞钉触发 OnPegHit，不计入 CP/SCP。</summary>
    public IReadOnlyList<string> TriggerBomb(
        MarbleVec center,
        EMarbleBombSize size,
        float radiusScale = 1f,
        int multiplierPoints = 1,
        MarbleColor sourceColor = MarbleColor.None,
        string? excludePegId = null,
        int? sourceBallId = null,
        List<MarbleEvent>? events = null)
    {
        var baseRadius = MarblePhysicsConfig.GetBombRadius(size);
        var effectiveRadius = float.IsPositiveInfinity(baseRadius)
            ? float.PositiveInfinity
            : baseRadius * MathF.Max(0.1f, radiusScale);

        var targets = new List<MarblePeg>();
        foreach (var peg in _pegs)
        {
            if (excludePegId is not null && string.Equals(peg.Id, excludePegId, StringComparison.Ordinal))
                continue;
            if (float.IsPositiveInfinity(effectiveRadius) ||
                MarbleVec.Distance(center, peg.Position) <= effectiveRadius + peg.Radius)
            {
                targets.Add(peg);
            }
        }

        var hitIds = new List<string>(targets.Count);
        foreach (var target in targets)
        {
            if (TryTriggerPegHit(
                target.Id,
                MarblePegHitSourceKind.Bomb,
                multiplierPoints,
                target.Position,
                sourceId: "bomb",
                events: events,
                sourceColor: sourceColor))
            {
                hitIds.Add(target.Id);
            }
        }

        events?.Add(new MarbleBombExplodedEvent(center, size, effectiveRadius, hitIds, sourceBallId));
        return hitIds;
    }

    /// <summary>发射镭射（§3.4）：8 方位 × 7 档粗细，默认无色，支持带色。</summary>
    public IReadOnlyList<string> FireLaser(
        EMarbleLaserDirection direction,
        EMarbleLaserWidth width,
        MarbleColor color = MarbleColor.None,
        int multiplierPoints = 1,
        List<MarbleEvent>? events = null)
    {
        MarbleColorRules.Validate(color, nameof(color));
        var center = new MarbleVec(Config.Width * 0.5f, Config.Height * 0.5f);
        var (start, end, unitDir) = ResolveLaserGeometry(direction, center);
        var halfWidth = MarblePhysicsConfig.GetLaserHalfWidth(width);

        var targets = new List<MarblePeg>();
        foreach (var peg in _pegs)
        {
            if (float.IsPositiveInfinity(halfWidth))
            {
                targets.Add(peg);
                continue;
            }

            var rel = peg.Position - center;
            var perp = MathF.Abs((rel.X * unitDir.Y) - (rel.Y * unitDir.X));
            if (perp <= halfWidth + peg.Radius)
                targets.Add(peg);
        }

        var hitIds = new List<string>(targets.Count);
        foreach (var target in targets)
        {
            if (TryTriggerPegHit(
                target.Id,
                MarblePegHitSourceKind.Laser,
                multiplierPoints,
                target.Position,
                sourceId: $"laser:{(int)direction}",
                events: events,
                sourceColor: color))
            {
                hitIds.Add(target.Id);
            }
        }

        events?.Add(new MarbleLaserFiredEvent(direction, width, color, start, end, hitIds));
        return hitIds;
    }

    private (MarbleVec Start, MarbleVec End, MarbleVec UnitDir) ResolveLaserGeometry(
        EMarbleLaserDirection direction,
        MarbleVec center)
    {
        var w = Config.Width;
        var h = Config.Height;
        const float invSqrt2 = 0.70710677f;
        return direction switch
        {
            EMarbleLaserDirection.Top => (new MarbleVec(center.X, 0f), new MarbleVec(center.X, h), new MarbleVec(0f, 1f)),
            EMarbleLaserDirection.Bottom => (new MarbleVec(center.X, h), new MarbleVec(center.X, 0f), new MarbleVec(0f, -1f)),
            EMarbleLaserDirection.Left => (new MarbleVec(0f, center.Y), new MarbleVec(w, center.Y), new MarbleVec(1f, 0f)),
            EMarbleLaserDirection.Right => (new MarbleVec(w, center.Y), new MarbleVec(0f, center.Y), new MarbleVec(-1f, 0f)),
            EMarbleLaserDirection.TopLeft => (new MarbleVec(0f, 0f), new MarbleVec(w, h), new MarbleVec(invSqrt2, invSqrt2)),
            EMarbleLaserDirection.BottomRight => (new MarbleVec(w, h), new MarbleVec(0f, 0f), new MarbleVec(-invSqrt2, -invSqrt2)),
            EMarbleLaserDirection.TopRight => (new MarbleVec(w, 0f), new MarbleVec(0f, h), new MarbleVec(-invSqrt2, invSqrt2)),
            EMarbleLaserDirection.BottomLeft => (new MarbleVec(0f, h), new MarbleVec(w, 0f), new MarbleVec(invSqrt2, -invSqrt2)),
            _ => (new MarbleVec(center.X, 0f), new MarbleVec(center.X, h), new MarbleVec(0f, 1f)),
        };
    }

    /// <summary>触发连锁（§3.5）：按条件筛选盘面撞钉触发 OnPegHit，不计 CP/SCP 且不递归连锁。</summary>
    private void TriggerChain(
        MarblePeg sourcePeg,
        MarbleChainSpec chain,
        int multiplierPoints,
        MarbleColor sourceColor,
        int? sourceBallId,
        List<MarbleEvent>? events)
    {
        var candidates = _pegs.Where(p => !string.Equals(p.Id, sourcePeg.Id, StringComparison.Ordinal)).ToList();
        if (chain.Filter == EMarbleChainTargetFilter.Color && chain.RequiredColor is { } reqColor)
        {
            var matching = candidates.Where(p => p.Color == reqColor).ToList();
            if (matching.Count > 0)
                candidates = matching;
        }

        if (candidates.Count == 0)
            return;

        List<MarblePeg> selected;
        if (chain.Filter is EMarbleChainTargetFilter.Nearest or EMarbleChainTargetFilter.SameRowOrNearby)
        {
            selected = candidates
                .OrderBy(p => MarbleVec.Distance(sourcePeg.Position, p.Position))
                .Take(chain.TargetCount)
                .ToList();
        }
        else
        {
            selected = PickRandomPegs(candidates, chain.TargetCount);
        }

        var hitIds = new List<string>(selected.Count);
        foreach (var target in selected)
        {
            if (TryTriggerPegHit(
                target.Id,
                MarblePegHitSourceKind.Chain,
                multiplierPoints,
                target.Position,
                sourceId: sourcePeg.Id,
                events: events,
                sourceColor: sourceColor))
            {
                hitIds.Add(target.Id);
            }
        }

        events?.Add(new MarbleChainTriggeredEvent(sourcePeg.Id, hitIds, sourceBallId));
    }

    /// <summary>盘面空位生成指定颜色撞钉；若无空位则随机使现有撞钉点数 +1。</summary>
    public bool TrySpawnRandomPeg(
        MarbleColor color,
        int points = 1,
        MarblePegEffect? effect = null,
        List<MarbleEvent>? events = null)
    {
        MarbleColorRules.Validate(color, nameof(color));
        var slots = MarbleBoardLayout.CreatePresetSlots(Config);
        var freeSlots = new List<MarblePegDefinition>();
        foreach (var slot in slots)
        {
            var overlaps = _pegs.Any(p =>
                MarbleVec.Distance(p.Position, slot.Position) < p.Radius + slot.Radius - OverlapEpsilon);
            if (!overlaps)
                freeSlots.Add(slot);
        }

        if (freeSlots.Count > 0)
        {
            var chosen = freeSlots[_nextInt(0, freeSlots.Count)];
            var id = $"spawned-{_nextPegSpawnOrder}";
            return TryAddPeg(new MarblePegDefinition(id, chosen.Position, chosen.Radius, points, effect, color), events);
        }

        if (_pegs.Count > 0)
        {
            var target = _pegs[_nextInt(0, _pegs.Count)];
            target.Points = SaturateToInt((long)target.Points + 1);
            return true;
        }

        return false;
    }

    public int RecolorRandomPegs(int count, MarbleColor color, int bonusPoints = 0)
    {
        MarbleColorRules.Validate(color, nameof(color));
        if (count <= 0 || _pegs.Count == 0)
            return 0;

        var preferred = _pegs.Where(p => p.Color != color).ToList();
        var pool = preferred.Count >= count ? preferred : _pegs.ToList();
        var picked = PickRandomPegs(pool, count);
        foreach (var peg in picked)
        {
            peg.Color = color;
            if (bonusPoints > 0)
                peg.Points = SaturateToInt((long)peg.Points + bonusPoints);
        }
        return picked.Count;
    }

    public int BoostRandomPegPoints(int count, int deltaPoints)
    {
        if (count <= 0 || deltaPoints == 0 || _pegs.Count == 0)
            return 0;
        var picked = PickRandomPegs(_pegs, count);
        foreach (var peg in picked)
            peg.Points = Math.Max(0, SaturateToInt((long)peg.Points + deltaPoints));
        return picked.Count;
    }

    public int ConvertRandomPegsToEffect(int count, MarblePegEffect effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        if (count <= 0 || _pegs.Count == 0)
            return 0;
        var withoutEffect = _pegs.Where(p => p.AttachedEffect is null).ToList();
        var pool = withoutEffect.Count >= count ? withoutEffect : _pegs.ToList();
        var picked = PickRandomPegs(pool, count);
        foreach (var peg in picked)
            peg.AttachedEffect = effect;
        return picked.Count;
    }

    public int CountPegsByColor(MarbleColor color) => _pegs.Count(p => p.Color == color);

    public bool HasChargePeg() => _pegs.Any(p => p.AttachedEffect?.Kind == EMarblePegEffectKind.Charge);

    /// <summary>回合结束处理盘面燃烧撞钉与带回合期限的撞钉附加效果。</summary>
    public void TickTurnEndPegEffects(List<MarbleEvent>? events = null)
    {
        var burningPegs = _pegs
            .Where(p => p.AttachedEffect?.Kind == EMarblePegEffectKind.Burning)
            .ToArray();
        foreach (var peg in burningPegs)
        {
            TryTriggerPegScore(
                peg.Id,
                multiplierPoints: 1,
                MarblePegScoreTriggerKind.Effect,
                sourceId: peg.AttachedEffect?.EffectId,
                events: events,
                sourceColor: peg.Color);
            if (_pegHooks.Count > 0 && peg.AttachedEffect is { } eff)
            {
                var context = new MarbleBurningPegContext(this, peg, eff);
                foreach (var hook in _pegHooks.ToArray())
                    hook.OnBurningPegTurnEnd(in context);
            }
        }

        foreach (var peg in _pegs)
        {
            if (peg.AttachedEffect is { Persistent: false, RemainingTurns: { } turns } effect)
            {
                var next = turns - 1;
                peg.AttachedEffect = next > 0 ? effect with { RemainingTurns = next } : null;
            }
        }
    }

    private List<MarblePeg> PickRandomPegs(IReadOnlyList<MarblePeg> pool, int count)
    {
        if (pool.Count == 0 || count <= 0)
            return [];
        var copy = pool.ToList();
        var take = Math.Min(count, copy.Count);
        var result = new List<MarblePeg>(take);
        for (var i = 0; i < take; i++)
        {
            var idx = _nextInt(i, copy.Count);
            (copy[i], copy[idx]) = (copy[idx], copy[i]);
            result.Add(copy[i]);
        }
        return result;
    }

    private void NotifyCountChanged(double oldCount, double newCount)
    {
        if (newCount <= oldCount || _pegHooks.Count == 0)
            return;
        foreach (var hook in _pegHooks.ToArray())
            hook.OnCountChanged(this, oldCount, newCount);
    }

    #endregion

    /// <summary>计算单次碰撞/记分的获得点数（含同色 1.5× 加成并饱和到 <see cref="int.MaxValue"/>）。</summary>
    private static double ComputeGained(int multiplierPoints, int pegPoints, MarbleColor sourceColor, MarbleColor pegColor)
    {
        var baseProduct = (double)multiplierPoints * pegPoints;
        return SaturateToCount(baseProduct * MarbleColorRules.GetScoreMultiplier(sourceColor, pegColor));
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