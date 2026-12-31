using KemoCard.Mod.Combat.NormalAttack;
using KemoCard.Mod.Combat.Runtime;

namespace KemoCard.Mod.Combat.Marble;

/// <summary>
/// 战斗专属的弹珠运行时：独立盘面 + 每回合 FIFO 待发队列 + 本轮轮值归属。
/// </summary>
/// <remarks>
/// <para>
/// <b>归属</b>：每轮轮值角色口径与普攻一致（<c>(TurnNumber - 1) % 队伍人数</c>），
/// 因此被封印角色仍正常轮值；本轮全部弹珠（含队友技能添加的）都归属该角色。
/// </para>
/// <para>
/// <b>盘面生命周期</b>：撞钉布局属于整场战斗，跨回合、跨波保留；
/// <see cref="BeginTurn"/> 只重置本轮点数 / 活跃球 / 待发队列，不重建盘面。
/// 出牌期间清波不会调用 <see cref="BeginTurn"/>，因此本轮已入队的弹珠与盘面改动保留到弹珠阶段。
/// </para>
/// </remarks>
public sealed class MarbleRuntime
{
    /// <summary>瞄准预测的最大物理步数（防止零速 / 极端反弹导致预览无限推进）。</summary>
    public const int MaxPredictionSteps = 1800;

    private readonly MarbleBoard _board;
    private readonly MarbleQueue _queue;

    public MarbleRuntime(
        MarblePhysicsConfig? config = null,
        IEnumerable<MarblePegDefinition>? pegs = null,
        Func<int, int, int>? nextInt = null)
    {
        _board = new MarbleBoard(config, pegs, nextInt);
        _queue = new MarbleQueue(_board.Config.MaxBallRadius);
    }

    public MarblePhysicsConfig Config => _board.Config;

    internal int NextRandomInt(int minInclusive, int maxExclusive) =>
        _board.NextRandomInt(minInclusive, maxExclusive);

    public IReadOnlyList<MarblePeg> Pegs => _board.Pegs;

    public IReadOnlyList<MarbleBall> ActiveBalls => _board.ActiveBalls;

    /// <summary>场上活跃的特殊碰撞物（植物族播种 / 玉米粒 / 石榴籽）。</summary>
    public IReadOnlyList<MarbleSpecialObject> SpecialObjects => _board.SpecialObjects;

    /// <summary>场上活跃的扇形浪潮（水族机制）。</summary>
    public IReadOnlyList<MarbleActiveWave> ActiveWaves => _board.ActiveWaves;

    /// <summary>全队浪潮档位加成（+1 = 浪潮尺寸提升 1 级）。</summary>
    public int WaveTierBonus
    {
        get => _board.WaveTierBonus;
        set => _board.WaveTierBonus = value;
    }

    /// <summary>本轮弹珠发射力度倍率（默认 1.0）。</summary>
    public float LaunchSpeedMultiplier { get; set; } = 1f;

    /// <summary>本轮弹珠大小倍率（默认 1.0）。</summary>
    public float BallSizeMultiplier { get; set; } = 1f;

    /// <summary>场上是否还有需要继续推进的弹珠、特殊碰撞物或浪潮。</summary>
    public bool HasActiveSimulationBodies =>
        _board.ActiveBalls.Count > 0 || _board.SpecialObjects.Count > 0 || _board.ActiveWaves.Count > 0;

    /// <summary>本轮累计普攻点数（保留小数，每轮从 0 开始，不跨波继承；饱和到 <see cref="int.MaxValue"/>）。</summary>
    public double Count => _board.Count;

    /// <summary>本轮累计治疗点数（保留小数，每轮从 0 开始，不跨波继承；饱和到 <see cref="int.MaxValue"/>）。</summary>
    public double HealCount => _board.HealCount;

    /// <summary>结算时使用的普攻点数（对 <see cref="Count"/> 向下取整）。</summary>
    public int SettledCount => _board.SettledCount;

    /// <summary>结算时使用的治疗点数（对 <see cref="HealCount"/> 向下取整）。</summary>
    public int SettledHealCount => _board.SettledHealCount;

    internal bool TryMarkHealSettled() => _board.TryMarkHealSettled();

    public int StepIndex => _board.StepIndex;

    /// <summary>待发弹珠队列；入队追加到队尾，发射消耗队首。</summary>
    public MarbleQueue Queue => _queue;

    /// <summary>最近一次 <see cref="BeginTurn"/> 的回合号。</summary>
    public int TurnNumber { get; private set; }

    /// <summary>本轮轮值普攻角色槽位；无队伍时为 -1。</summary>
    public int OwnerSlotIndex { get; private set; } = -1;

    /// <summary>每轮基础弹珠属性（点数 / 半径）。</summary>
    public MarbleBallSpec BaseBallSpec => new(Config.BaseBallPoints, Config.BallRadius);

    /// <summary>场上无活跃球且队首属性有效时才可发射（多球同屏只由场上生成实现）。</summary>
    public bool CanLaunch => _board.ActiveBalls.Count == 0 && _queue.Count > 0;

    /// <summary>本轮弹珠阶段是否已实际发射过至少一颗弹珠（首次提前结束提示用）。</summary>
    public bool HasLaunched { get; private set; }

    /// <summary>
    /// 进入新的玩家回合：刷新轮值归属、清空本轮点数与场上球，并按基础数量重新发放待发弹珠。
    /// 撞钉布局保持不变（跨回合 / 跨波继承）。
    /// </summary>
    public void BeginTurn(int turnNumber, int characterCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(characterCount);
        TurnNumber = turnNumber;
        OwnerSlotIndex = NormalAttackRuntime.ResolveSlotIndex(turnNumber, characterCount);
        _board.CCountOwnerSlot = OwnerSlotIndex;
        HasLaunched = false;
        LaunchSpeedMultiplier = 1f;
        BallSizeMultiplier = 1f;
        _board.ResetRound();
        _queue.Clear();
        for (var i = 0; i < Config.BaseBallsPerTurn; i++)
            _queue.Enqueue(BaseBallSpec);
    }

    /// <summary>通过效果向队列尾部追加一颗弹珠（队友 / 卡牌 / 技能共用）。</summary>
    public void EnqueueBall(MarbleBallSpec spec) => _queue.Enqueue(spec);

    /// <summary>
    /// 为下一颗待发弹珠（队首）附加一次性附魔：首次物理撞钉时在碰撞位置生成特殊碰撞物。
    /// 队列为空时返回 false。
    /// </summary>
    public bool SetNextBallFirstHitSpawn(MarblePegSpawnSpec? spec) => _queue.SetFirstBallFirstHitSpawn(spec);

    /// <summary>为待发队列中的弹珠附加浪潮效果（水族机制）。</summary>
    public bool AddWaveToQueuedBalls(MarbleWaveSpec wave, bool all = false) =>
        _queue.AddWaveToQueued(wave, all);

    /// <summary>
    /// 以任意有限角度发射队首弹珠并消耗 1 颗；场上已有活跃球或队列为空时返回 false。
    /// 角度 0 为 +X（右），<c>π/2</c> 为 +Y（下），不设象限限制。
    /// </summary>
    public bool TryLaunch(float angleRadians)
    {
        if (!CanLaunch || !float.IsFinite(angleRadians))
            return false;

        if (!_queue.TryDequeue(out var spec))
            return false;

        var velocity = MarbleVec.FromAngle(angleRadians) * (Config.LaunchSpeed * Math.Clamp(LaunchSpeedMultiplier, 0.25f, 3f));
        _board.AddLaunchedBall(spec, velocity);
        HasLaunched = true;
        return true;
    }

    /// <summary>推进一个固定 <c>1/60s</c> 物理步（界面按累加器决定每帧调用几次）。</summary>
    public MarbleStepResult Step() => _board.Step();

    /// <summary>推进一个固定物理步并把表现事件写入调用方复用的列表，供界面实时消费。</summary>
    internal void StepInto(List<MarbleEvent> events) => _board.StepInto(events);

    /// <summary>
    /// 推进一个固定物理步，只更新盘面与点数（不构建表现事件 / 路径段）。
    /// 战斗模拟器使用；需要事件的调用方走 <see cref="Step"/>。
    /// </summary>
    internal void StepPhysics() => _board.StepPhysics();

    internal void RecallBalls()
    {
        _queue.Clear();
        _board.RecallBalls();
    }

    /// <summary>
    /// 无副作用的下一颗发射预览：复制队首球属性，在临时球上复用实弹的
    /// <see cref="MarblePhysics.Advance"/> 步进，不写盘面、不改队列、不计分。
    /// </summary>
    /// <param name="angleRadians">发射角度（弧度）。</param>
    /// <param name="maxPathLength">累计路径长度上限；达到后在最后一段内精确裁剪。</param>
    /// <remarks>
    /// <see cref="MarbleTrajectory.Points"/> 保留每个完整物理步的终点供实弹一致性检查；
    /// <see cref="MarbleTrajectory.PathPoints"/> 收集 Advance 给出的实际各段位移终点
    /// （含同一步内的撞击折返与裁剪点），供界面绘制准确折线。
    /// 预测与实弹使用同一困球判定，避免对已经卡死的球空转到最大步数。
    /// </remarks>
    public MarbleTrajectory? PredictNextLaunch(float angleRadians, float maxPathLength = 4000f)
    {
        if (!CanLaunch || !float.IsFinite(angleRadians) ||
            !float.IsFinite(maxPathLength) || maxPathLength <= 0f)
        {
            return null;
        }

        var spec = _queue[0];
        var effectiveEnv = _board.Environment.HasVoidFloor
            ? _board.Environment
            : MarbleBallTraitsRules.Has(spec.Traits, MarbleBallTraits.VoidBound)
                ? new MarblePhysicsEnvironment(Config.Height * 0.92f)
                : _board.Environment;
        var probe = MarblePhysicsBody.CreateForTrajectoryPrediction(
            spec,
            Config.LaunchOrigin,
            MarbleVec.FromAngle(angleRadians) * (Config.LaunchSpeed * Math.Clamp(LaunchSpeedMultiplier, 0.25f, 3f)),
            Config);
        // 与实弹 AddLaunchedBall → ApplyVoidLifetime 保持一致：虚无/虚无绑定球没有显式寿命时套用默认寿命。
        if (effectiveEnv.HasVoidFloor)
            probe.ApplyVoidLifetime(_board.DefaultVoidBallLifetimeSeconds);
        var stepPoints = new List<MarbleVec> { probe.Position };
        var pathPoints = new List<MarbleVec> { probe.Position };
        var pathLength = 0d;
        MarbleVec? firstCollision = null;
        var leftBoard = false;

        for (var step = 0; step < MaxPredictionSteps; step++)
        {
            var advance = MarblePhysics.Advance(
                Config, _board.Pegs, probe, MarblePhysicsConfig.FixedDelta, scoreContacts: false,
                environment: effectiveEnv);

            var remaining = maxPathLength - pathLength;
            var displayedSegments = 0;
            var clipped = false;
            foreach (var segment in advance.PathSegments)
            {
                if (segment.Length <= remaining)
                {
                    pathPoints.Add(segment.End);
                    pathLength += segment.Length;
                    remaining = maxPathLength - pathLength;
                    displayedSegments++;
                    continue;
                }

                if (remaining > 0d)
                {
                    var ratio = (float)(remaining / segment.Length);
                    pathPoints.Add(segment.Start + (segment.End - segment.Start) * ratio);
                }

                pathLength = maxPathLength;
                clipped = true;
                break;
            }

            if (firstCollision is null && advance.FirstCollisionPoint is { } collisionPoint &&
                advance.FirstCollisionSegmentIndex < displayedSegments)
            {
                // 首次撞点必须落在已展示的折线段内；被路径上限裁掉的落点不提示。
                firstCollision = collisionPoint;
            }

            if (advance.LeftBoard)
            {
                leftBoard = !clipped;
                break;
            }

            if (advance.Expired)
                break;

            if (!clipped)
                stepPoints.Add(probe.Position);

            if (clipped || pathLength >= maxPathLength)
                break;

            if (probe.IsNearlyStill(
                    Config.StuckSamples,
                    Config.StuckDisplacementTolerance,
                    Config.StuckPathTolerance))
            {
                break;
            }
        }

        return new MarbleTrajectory(
            stepPoints,
            (float)Math.Min(maxPathLength, pathLength),
            firstCollision,
            leftBoard)
        {
            PathPoints = pathPoints,
        };
    }

    /// <summary>场上直接生成一颗球（分裂 / 命中效果）；达到活跃上限（硬上限 20，可下调）时被抑制。</summary>
    public bool TrySpawnActive(MarbleBallSpec spec, MarbleVec position, MarbleVec velocity, string? ignorePegId = null) =>
        _board.TrySpawnActive(spec, position, velocity, ignorePegId);

    /// <summary>场上生成一枚特殊碰撞物（植物族）；不阻挡发射、不占活跃弹珠上限。</summary>
    public bool TrySpawnSpecialObject(
        MarbleSpecialObjectSpec spec,
        MarbleVec position,
        MarbleVec velocity,
        string? sourceId = null,
        List<MarbleEvent>? events = null) =>
        _board.TrySpawnSpecialObject(spec, position, velocity, sourceId, events);

    /// <summary>场上生成一枚特殊碰撞物（兼容重载，忽略弹珠效果列表）。</summary>
    public bool TrySpawnSpecialObject(
        MarbleBallSpec spec,
        MarbleVec position,
        MarbleVec velocity,
        string? sourceId = null,
        List<MarbleEvent>? events = null) =>
        _board.TrySpawnSpecialObject(spec, position, velocity, sourceId, events);

    /// <summary>场上分裂/衍生一颗球：默认继承母球颜色，可通过 <paramref name="colorOverride"/> 显式覆写。</summary>
    public bool TrySpawnSplit(
        MarbleBall parent,
        int points,
        float radius,
        MarbleVec position,
        MarbleVec velocity,
        string? ignorePegId = null,
        MarbleColor? colorOverride = null) =>
        _board.TrySpawnSplit(parent, points, radius, position, velocity, ignorePegId, colorOverride);

    /// <summary>注册撞钉三段式钩子（被球撞击 / 被命中 / 触发记分）。</summary>
    public void AddPegHook(IMarblePegHook hook) => _board.AddPegHook(hook);

    /// <summary>注销撞钉钩子。</summary>
    public bool RemovePegHook(IMarblePegHook hook) => _board.RemovePegHook(hook);

    /// <summary>
    /// 非弹珠飞行道具（星星、水滴等）命中指定撞钉：
    /// 触发「被命中」与「触发记分」钩子并增大撞钉半径，不触发「被球撞击」。
    /// </summary>
    public bool TryTriggerPegHit(
        string pegId,
        MarblePegHitSourceKind sourceKind,
        int multiplierPoints = 1,
        MarbleVec? position = null,
        string? sourceId = null,
        List<MarbleEvent>? events = null,
        MarbleColor sourceColor = MarbleColor.None) =>
        _board.TryTriggerPegHit(pegId, sourceKind, multiplierPoints, position, sourceId, events, sourceColor);

    /// <summary>
    /// 非命中效果（如燃烧状态）使指定撞钉触发一次记分：
    /// 仅触发「触发记分」钩子，不触发「被球撞击」/「被命中」，也不触发命中半径膨胀。
    /// </summary>
    public bool TryTriggerPegScore(
        string pegId,
        int multiplierPoints = 1,
        MarblePegScoreTriggerKind triggerKind = MarblePegScoreTriggerKind.Effect,
        string? sourceId = null,
        List<MarbleEvent>? events = null,
        MarbleColor sourceColor = MarbleColor.None) =>
        _board.TryTriggerPegScore(pegId, multiplierPoints, triggerKind, sourceId, events, sourceColor);

    /// <summary>动态新增撞钉（严格重叠时自动连锁合并并推出受影响活跃球）。</summary>
    public bool TryAddPeg(MarblePegDefinition definition) => _board.TryAddPeg(definition);

    /// <summary>膨胀指定撞钉半径（受最大半径约束，重叠时触发连锁合并与球位推出）。</summary>
    public bool TryExpandPeg(string pegId, float deltaRadius) => _board.TryExpandPeg(pegId, deltaRadius);

    /// <summary>当前轮值角色的累计 C-Count；其他角色用 <see cref="GetCCount"/> 查询。</summary>
    public int CCount => _board.CCount;

    /// <summary>指定角色槽位的累计 C-Count（每名角色独立）。</summary>
    public int GetCCount(int slotIndex) => _board.GetCCount(slotIndex);

    public int CpThresholdOffset
    {
        get => _board.CpThresholdOffset;
        set => _board.CpThresholdOffset = value;
    }

    public int ScpThresholdOffset
    {
        get => _board.ScpThresholdOffset;
        set => _board.ScpThresholdOffset = value;
    }

    public bool ExpandPegOnBlueHit
    {
        get => _board.ExpandPegOnBlueHit;
        set => _board.ExpandPegOnBlueHit = value;
    }

    public double ChainCountMultiplier
    {
        get => _board.ChainCountMultiplier;
        set => _board.ChainCountMultiplier = value;
    }

    public bool ChargePegTriggeredThisTurn => _board.ChargePegTriggeredThisTurn;

    public void AddCCount(int delta) => _board.AddCCount(delta);

    /// <summary>
    /// 卡牌 / 效果按来源角色结算 C-Count 时的槽位：玩家来源用其槽位，其余回落到本轮轮值角色。
    /// </summary>
    public int ResolveCCountSlot(CombatTargetRef source) =>
        source.Side == ECombatSide.Player && source.Index >= 0 ? source.Index : OwnerSlotIndex;

    /// <summary>给指定角色槽位增加 C-Count（卡牌/效果按来源角色结算时使用）。</summary>
    public void AddCCount(int slotIndex, int delta) => _board.AddCCount(slotIndex, delta);

    /// <summary>按来源角色结算 C-Count：玩家来源落到其槽位，其余落到本轮轮值角色。</summary>
    public void AddCCountForSource(CombatTargetRef source, int delta) =>
        _board.AddCCount(ResolveCCountSlot(source), delta);

    /// <summary>清空指定角色的 C-Count（C 技结算后调用）。</summary>
    public void ClearCCount(int slotIndex) => _board.ClearCCount(slotIndex);

    public void AddDestructionCount(double amount) => _board.AddDestructionCount(amount);

    public void AddDestructionHealCount(double amount) => _board.AddDestructionHealCount(amount);

    public IReadOnlyList<string> TriggerBomb(
        MarbleVec center,
        EMarbleBombSize size,
        float radiusScale = 1f,
        int multiplierPoints = 1,
        MarbleColor sourceColor = MarbleColor.None,
        string? excludePegId = null,
        int? sourceBallId = null,
        List<MarbleEvent>? events = null) =>
        _board.TriggerBomb(center, size, radiusScale, multiplierPoints, sourceColor, excludePegId, sourceBallId, events);

    public IReadOnlyList<string> FireLaser(
        EMarbleLaserDirection direction,
        EMarbleLaserWidth width,
        MarbleColor color = MarbleColor.None,
        int multiplierPoints = 1,
        List<MarbleEvent>? events = null,
        bool allowSpawn = true,
        EMarbleLaserDirection? originAnchor = null) =>
        _board.FireLaser(direction, width, color, multiplierPoints, events, allowSpawn, originAnchor);

    internal bool TryTriggerChain(
        MarbleChainSpec chain,
        string? sourcePegId = null,
        List<MarbleEvent>? events = null) =>
        _board.TryTriggerChain(chain, sourcePegId, events);

    internal bool TryTriggerChargePeg(string pegId, List<MarbleEvent>? events = null) =>
        _board.TryTriggerChargePeg(pegId, events);

    public bool TrySpawnRandomPeg(
        MarbleColor color,
        int points = 1,
        MarblePegEffect? effect = null,
        List<MarbleEvent>? events = null) =>
        _board.TrySpawnRandomPeg(color, points, effect, events);

    public int RecolorRandomPegs(int count, MarbleColor color, int bonusPoints = 0) =>
        _board.RecolorRandomPegs(count, color, bonusPoints);

    public void RecolorAllPegs(MarbleColor color)
    {
        MarbleColorRules.Validate(color, nameof(color));
        foreach (var peg in _board.Pegs)
            peg.Color = color;
    }

    public int AbsorbPegs(MarbleColor color, int count = int.MaxValue) => _board.AbsorbPegs(color, count);

    public double EffectivePegPoints(MarblePeg peg) => _board.EffectivePegPoints(peg.Points, peg.Color);

    internal void ResetPegPointScales() => _board.ResetPegPointScales();

    internal void ScalePegPoints(MarbleColor color, double multiplier) => _board.ScalePegPoints(color, multiplier);

    public int BoostRandomPegPoints(int count, int deltaPoints) =>
        _board.BoostRandomPegPoints(count, deltaPoints);

    public int ConvertRandomPegsToEffect(int count, MarblePegEffect effect, bool nonSpecialOnly = false, MarbleColor overrideColor = MarbleColor.None) =>
        _board.ConvertRandomPegsToEffect(count, effect, nonSpecialOnly, overrideColor);

    public int SpawnOrReplacePegsAtAnchors(
        IReadOnlyList<string> anchors,
        MarbleColor color,
        int points,
        MarblePegEffect? effect,
        List<MarbleEvent>? events = null) =>
        _board.SpawnOrReplacePegsAtAnchors(anchors, color, points, effect, events);

    /// <summary>当前生效的弹珠元素「协同」列表；由 CombatSimulation 同步。</summary>
    public IReadOnlyList<MarbleColorSynergy> ColorSynergies
    {
        get => _board.ColorSynergies;
        set => _board.ColorSynergies = value;
    }

    /// <summary>红元素撞钉记分加成（0 = 无加成）；由 CombatSimulation 按轮值角色 RedPegScoreScale 同步。</summary>
    public double RedPegScoreBonus
    {
        get => _board.RedPegScoreBonus;
        set => _board.RedPegScoreBonus = value;
    }

    public int CountPegsByColor(MarbleColor color) => _board.CountPegsByColor(color);

    public bool HasChargePeg() => _board.HasChargePeg();

    /// <summary>是否存在指定 CombatEffectId 前缀的充能撞钉（空 = 任意充能撞钉）。</summary>
    public bool HasChargePeg(string? combatEffectPrefix) => _board.HasChargePeg(combatEffectPrefix);

    /// <summary>充能撞钉当前进度（本回合已触发次数 / 上限）。</summary>
    public (int Current, int Max) GetChargePegProgress(string pegId) =>
        _board.GetChargePegProgress(pegId);

    public void TickTurnEndPegEffects(List<MarbleEvent>? events = null) =>
        _board.TickTurnEndPegEffects(events);

    public int RecolorQueuedBalls(MarbleColor color, bool onlyColorless = false) =>
        _queue.RecolorAll(color, onlyColorless);

    public bool ModifyNextQueuedBallPoints(int deltaPoints) =>
        _queue.ModifyFirstBallPoints(deltaPoints);

    public bool AddChainToQueuedBalls(MarbleChainSpec chain, bool all = false) =>
        _queue.AddChainToQueued(chain, all);

    public bool AddEffectToQueuedBalls(IMarbleBallEffect effect, bool all = false) =>
        _queue.AddEffectToQueued(effect, all);

    public int AddEffectToActiveBalls(IMarbleBallEffect effect) =>
        _board.AddEffectToActiveBalls(effect);

    /// <summary>设置或替换指定撞钉的唯一附加效果。</summary>
    public bool TrySetPegEffect(string pegId, MarblePegEffect? effect) => _board.TrySetPegEffect(pegId, effect);

    /// <summary>重置盘面撞钉布局（供 Boss 技能 <c>ResetMarbleBoard</c> 使用）。</summary>
    public void ResetBoard(IEnumerable<MarblePegDefinition>? pegs = null) => _board.ResetBoard(pegs);

    #region 虚无 / 地形改造 / 弹珠特殊改造 / 撞钉成长

    /// <summary>虚无状态是否生效（盘面底部上方存在仅反弹弹珠的底墙）。</summary>
    public bool VoidActive => _board.VoidActive;

    /// <summary>虚无底墙的上表面逻辑 Y；未开启时为 <c>null</c>。</summary>
    public float? VoidFloorY => _board.VoidFloorY;

    /// <summary>虚无状态下自动赋予弹珠的默认生命周期（秒）。</summary>
    public float DefaultVoidBallLifetimeSeconds => _board.DefaultVoidBallLifetimeSeconds;

    /// <summary>撞钉每次被命中时的点数成长。</summary>
    public int PegPointsGrowthOnHit => _board.PegPointsGrowthOnHit;

    /// <summary>每回合结束时全部撞钉的点数成长。</summary>
    public int PegPointsGrowthPerTurn => _board.PegPointsGrowthPerTurn;

    /// <summary>每回合结束时全部撞钉的半径成长。</summary>
    public float PegRadiusGrowthPerTurn => _board.PegRadiusGrowthPerTurn;

    /// <summary>开启 / 关闭虚无状态（地形改造核心原语）。</summary>
    public void SetVoidField(
        bool active,
        float floorY,
        float ballLifetimeSeconds,
        List<MarbleEvent>? events = null) =>
        _board.SetVoidField(active, floorY, ballLifetimeSeconds, events);

    /// <summary>移动虚无底墙高度（地形改造）。</summary>
    public void MoveVoidFloor(float floorY, List<MarbleEvent>? events = null) =>
        _board.MoveVoidFloor(floorY, events);

    /// <summary>
    /// 给待发 / 场上弹珠追加特殊改造（<see cref="MarbleBallTraits"/>）与可选生命周期。
    /// <paramref name="replace"/> 为 true 时覆盖既有改造，否则按位或追加。
    /// </summary>
    public int ApplyBallTraits(
        MarbleBallTraits traits,
        float? lifetimeSeconds = null,
        bool includeQueued = true,
        bool includeActive = true,
        bool replace = false,
        List<MarbleEvent>? events = null,
        int? maxQueuedCount = null)
    {
        var applied = 0;
        if (includeQueued)
        {
            applied += maxQueuedCount is { } limit
                ? _queue.ApplyTraitsToNext(limit, traits, lifetimeSeconds, replace)
                : _queue.ApplyTraits(traits, lifetimeSeconds, replace);
        }
        if (includeActive)
            applied += _board.ApplyBallTraits(traits, lifetimeSeconds, replace, events);
        return applied;
    }

    /// <summary>设置撞钉数值成长（植物族）。</summary>
    public void SetPegGrowth(int pointsOnHit, int pointsPerTurn, float radiusPerTurn) =>
        _board.SetPegGrowth(pointsOnHit, pointsPerTurn, radiusPerTurn);

    #endregion

    /// <summary>接近困球阈值的提示状态（界面画微弱闪烁 / 进度环用）。</summary>
    public bool IsStuckWarning(MarbleBall ball) => ball.IsStuckWarning;

    /// <summary>
    /// 预测某颗活跃弹珠的下一次撞钉碰撞是否会触发 C-Count / 爆弹（界面预警用，不改变任何战斗状态）。
    /// </summary>
    public bool TryForecastNextStrike(MarbleBall ball, int maxSteps, out MarbleStrikeForecast forecast) =>
        _board.TryForecastNextStrike(ball, maxSteps, out forecast);
}