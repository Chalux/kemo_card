namespace KemoCard.Mod.Combat.Marble;

public readonly record struct MarbleBallEffectContext(
    MarbleBoard Board,
    MarbleBall Ball,
    List<MarbleEvent>? Events);

public readonly record struct MarbleBallCollisionEffectContext(
    MarbleBoard Board,
    MarbleBall Ball,
    MarbleVec Position,
    List<MarbleEvent>? Events);

public readonly record struct MarbleBallPegStrikeEffectContext(
    MarbleBoard Board,
    MarbleBall Ball,
    MarblePeg Peg,
    MarbleVec Position,
    float RadiusScale,
    List<MarbleEvent>? Events,
    MarbleVec PreImpactVelocity = default);

/// <summary>
/// 弹珠侧可扩展效果接口：把爆弹、连锁、首次碰撞生成及未来新机制统一到可组合管线中。
/// 有状态实现必须在 <see cref="Clone"/> 中返回独立副本，避免待发规格与多颗实弹共享可变状态。
/// </summary>
public interface IMarbleBallEffect
{
    /// <summary>效果是否已耗尽（耗尽后不再触发）。</summary>
    bool IsExhausted => false;

    /// <summary>克隆为独立实例（无状态效果可返回 <c>this</c>）。</summary>
    IMarbleBallEffect Clone();

    /// <summary>物理步内首次碰撞（墙或撞钉）时触发。</summary>
    void OnCollision(in MarbleBallCollisionEffectContext context) { }

    /// <summary>弹珠物理撞击撞钉时触发。</summary>
    void OnPegStrike(in MarbleBallPegStrikeEffectContext context) { }

    /// <summary>物理步结束且弹珠仍在场时触发。</summary>
    void OnStepFinished(in MarbleBallEffectContext context, float deltaSeconds) { }

    /// <summary>弹珠离场（离盘 / 过期 / 困球）时触发。</summary>
    void OnRemoved(in MarbleBallEffectContext context, MarbleBodyRemovalReason reason) { }

    /// <summary>预测下一次撞钉是否会由本效果触发爆弹。</summary>
    EMarbleBombSize? ForecastBombOnNextStrike(MarbleBall ball) => null;
}

/// <summary>弹珠自带命中爆弹效果。</summary>
public sealed class MarbleBallBombEffect : IMarbleBallEffect
{
    public MarbleBallBombEffect(EMarbleBombSize bombSize)
    {
        BombSize = bombSize;
    }

    public EMarbleBombSize BombSize { get; }

    public IMarbleBallEffect Clone() => this;

    public void OnPegStrike(in MarbleBallPegStrikeEffectContext context)
    {
        context.Board.TriggerBomb(
            context.Position,
            BombSize,
            context.RadiusScale,
            context.Ball.Points,
            context.Ball.Color,
            context.Peg.Id,
            context.Ball.Id,
            context.Events);
    }

    public EMarbleBombSize? ForecastBombOnNextStrike(MarbleBall ball) => BombSize;
}

/// <summary>弹珠自带连锁效果（带剩余次数，逐球独立克隆）。</summary>
public sealed class MarbleBallChainEffect : IMarbleBallEffect
{
    public MarbleBallChainEffect(MarbleChainSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        Spec = spec.Clone();
    }

    public MarbleChainSpec Spec { get; }

    public bool IsExhausted => Spec.RemainingCharges <= 0;

    public IMarbleBallEffect Clone() => new MarbleBallChainEffect(Spec);

    public void OnPegStrike(in MarbleBallPegStrikeEffectContext context)
    {
        if (Spec.RemainingCharges <= 0)
            return;

        Spec.RemainingCharges--;
        context.Board.TriggerChain(
            context.Peg,
            Spec,
            context.Ball.Points,
            context.Ball.Color,
            context.Ball.Id,
            context.Events);
    }
}

/// <summary>弹珠自带浪潮效果（水族机制，带剩余次数，逐球独立克隆）。</summary>
public sealed class MarbleBallWaveEffect : IMarbleBallEffect
{
    public MarbleBallWaveEffect(MarbleWaveSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        Spec = spec.Clone();
    }

    public MarbleWaveSpec Spec { get; }

    public bool IsExhausted => Spec.RemainingCharges <= 0;

    public IMarbleBallEffect Clone() => new MarbleBallWaveEffect(Spec);

    public void OnPegStrike(in MarbleBallPegStrikeEffectContext context)
    {
        if (Spec.RemainingCharges <= 0)
            return;

        Spec.RemainingCharges--;
        var velocity = context.PreImpactVelocity.LengthSquared > 1e-8f
            ? context.PreImpactVelocity
            : context.Ball.Velocity;
        var direction = velocity.LengthSquared > 1e-8f ? -velocity.Normalized : new MarbleVec(0f, -1f);
        context.Board.SpawnWave(
            context.Peg.Position,
            direction,
            Spec.Size,
            context.Ball.Points,
            context.Ball.Color,
            context.Ball.Id,
            context.Peg.Id,
            context.Ball.CountMultiplier,
            context.Events);
    }
}

/// <summary>一次性附魔：弹珠首次物理碰撞（墙壁或撞钉）时在碰撞位置生成特殊碰撞物。</summary>
public sealed class MarbleBallFirstHitSpawnEffect : IMarbleBallEffect
{
    public MarbleBallFirstHitSpawnEffect(MarblePegSpawnSpec spawnSpec, bool isConsumed = false)
    {
        ArgumentNullException.ThrowIfNull(spawnSpec);
        if (spawnSpec.Count <= 0)
            throw new ArgumentOutOfRangeException(nameof(spawnSpec), "首次碰撞生成数量必须为正数。");

        SpawnSpec = spawnSpec;
        IsConsumed = isConsumed;
    }

    public MarblePegSpawnSpec SpawnSpec { get; }

    public bool IsConsumed { get; private set; }

    public bool IsExhausted => IsConsumed;

    public IMarbleBallEffect Clone() => new MarbleBallFirstHitSpawnEffect(SpawnSpec, IsConsumed);

    public void OnCollision(in MarbleBallCollisionEffectContext context) =>
        TryTrigger(context.Board, context.Ball, context.Position, context.Events);

    public void OnPegStrike(in MarbleBallPegStrikeEffectContext context) =>
        TryTrigger(context.Board, context.Ball, context.Position, context.Events);

    private void TryTrigger(MarbleBoard board, MarbleBall ball, MarbleVec position, List<MarbleEvent>? events)
    {
        if (IsConsumed)
            return;

        IsConsumed = true;
        board.SpawnSpecialObjectsAt(
            position,
            ball.Color,
            $"ball:{ball.Id}",
            SpawnSpec,
            events);
    }
}
