namespace KemoCard.Mod.Combat.Marble;

/// <summary>
/// 场上活跃的扇形浪潮（水族机制）：
/// 从撞钉处沿弹珠碰撞前速度反方向推进，按镜面反射在墙壁（含虚无底墙）上反弹，
/// 沿途对尚未命中的撞钉触发一次 <see cref="MarblePegHitSourceKind.Wave"/> 命中与记分。
/// </summary>
public sealed class MarbleActiveWave
{
    public MarbleActiveWave(
        int id,
        EMarbleWaveSize size,
        MarbleVec origin,
        MarbleVec direction,
        float halfAngleRadians,
        float maxDistance,
        float speed,
        int multiplierPoints,
        MarbleColor sourceColor,
        int? sourceBallId,
        float countMultiplier,
        string? excludePegId = null)
    {
        Id = id;
        Size = size;
        Origin = origin;
        Direction = direction.LengthSquared > 1e-8f ? direction.Normalized : new MarbleVec(0f, -1f);
        HalfAngleRadians = halfAngleRadians;
        CosHalfAngle = MathF.Cos(halfAngleRadians);
        MaxDistance = MathF.Max(1f, maxDistance);
        Speed = MathF.Max(1f, speed);
        MultiplierPoints = Math.Max(0, multiplierPoints);
        SourceColor = sourceColor;
        SourceBallId = sourceBallId;
        CountMultiplier = float.IsFinite(countMultiplier) && countMultiplier > 0f ? countMultiplier : 1f;
        if (!string.IsNullOrWhiteSpace(excludePegId))
            HitPegIds.Add(excludePegId);
    }

    public int Id { get; }

    public EMarbleWaveSize Size { get; }

    /// <summary>当前传播段的起点（初始为撞钉位置，碰墙反弹后更新为撞墙点）。</summary>
    public MarbleVec Origin { get; internal set; }

    /// <summary>当前传播方向（单位向量）。</summary>
    public MarbleVec Direction { get; internal set; }

    public float HalfAngleRadians { get; }

    public float CosHalfAngle { get; }

    /// <summary>本段已推进距离。</summary>
    public float SegmentTraveled { get; internal set; }

    /// <summary>总已推进距离（含反弹前各段）。</summary>
    public float TraveledDistance { get; internal set; }

    public float MaxDistance { get; }

    public float Speed { get; }

    public int BounceCount { get; internal set; }

    public int MultiplierPoints { get; }

    public MarbleColor SourceColor { get; }

    public int? SourceBallId { get; }

    public float CountMultiplier { get; }

    /// <summary>本道浪潮已命中过的撞钉集合（全程去重，避免贴墙反弹反复刷同一枚钉）。</summary>
    internal HashSet<string> HitPegIds { get; } = new(StringComparer.Ordinal);
}
