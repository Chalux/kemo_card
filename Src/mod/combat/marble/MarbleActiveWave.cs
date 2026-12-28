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

    /// <summary>初始波源和方向在整段传播中保持不变。</summary>
    public MarbleVec Origin { get; }
    public MarbleVec Direction { get; }

    private float? _floorY;
    public IReadOnlyList<MarbleWaveFront> Fronts { get; private set; } = [];

    internal void SyncFronts(MarblePhysicsConfig config, float? floorY)
    {
        if (Fronts.Count > 0 && _floorY == floorY)
            return;
        _floorY = floorY;
        Fronts = MarbleWaveFront.Build(Origin, Direction, HalfAngleRadians, MaxDistance, config, floorY);
    }

    public float HalfAngleRadians { get; }

    public float CosHalfAngle { get; }

    /// <summary>所有入射与反射部分共享的波面半径。</summary>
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

/// <summary>
/// 展开矩形边界后同一波面的镜像。所有镜像共用从初始波源算起的半径，
/// 墙内可见的部分自然衔接；横纵两个方向各反射一次即可覆盖墙角。
/// </summary>
public readonly record struct MarbleWaveFront(
    MarbleVec Origin, MarbleVec Direction, MarbleVec Left, MarbleVec Right,
    int Reflections, float EntryDistance, MarbleVec EntryPoint)
{
    public static IReadOnlyList<MarbleWaveFront> Build(
        MarbleVec origin, MarbleVec direction, float halfAngle, float range,
        MarblePhysicsConfig config, float? floorY)
    {
        var fronts = new List<MarbleWaveFront>(4);
        var width = config.Width;
        var height = floorY ?? config.Height;
        var cos = MathF.Cos(halfAngle);
        var sin = MathF.Sin(halfAngle);
        const int limit = MarblePhysicsConfig.MaxWaveWallBounces;
        for (var x = -limit; x <= limit; x++)
        {
            var ox = Image(origin.X, width, x);
            if (ox < -range || ox > width + range)
                continue;
            var vertical = limit - Math.Abs(x);
            for (var y = -vertical; y <= vertical; y++)
            {
                // 开放底边只允许向上经过顶墙一次。
                if (floorY is null && (y < -1 || y > 0))
                    continue;
                var source = new MarbleVec(ox, Image(origin.Y, height, y));
                var axis = new MarbleVec((x & 1) == 0 ? direction.X : -direction.X,
                    (y & 1) == 0 ? direction.Y : -direction.Y);
                var tangent = new MarbleVec(-axis.Y, axis.X) * sin;
                var left = axis * cos - tangent;
                var right = axis * cos + tangent;
                var depth = Math.Abs(x) + Math.Abs(y);
                var contact = source;
                var entry = depth == 0 ? 0f : FirstEntry(source, axis, left, right, cos, width, height, out contact);
                if (entry > range)
                    continue;
                fronts.Add(new MarbleWaveFront(source, axis, left, right, depth, entry, contact));
            }
        }
        fronts.Sort(static (a, b) => a.EntryDistance.CompareTo(b.EntryDistance));
        return fronts;
    }

    private static float Image(float value, float extent, int tile) =>
        (tile & 1) == 0 ? value - tile * extent : (tile + 1) * extent - value;

    private static float Cross(MarbleVec a, MarbleVec b) => a.X * b.Y - a.Y * b.X;

    // 若矩形最近点在扇形外，首次接触只能发生在靠近该点的扇形边缘。
    private static float FirstEntry(MarbleVec source, MarbleVec axis, MarbleVec left, MarbleVec right,
        float cos, float width, float height, out MarbleVec contact)
    {
        contact = new MarbleVec(Math.Clamp(source.X, 0f, width), Math.Clamp(source.Y, 0f, height));
        var nearest = contact - source;
        if (MarbleVec.Dot(nearest, axis) >= nearest.Length * cos)
            return nearest.Length;
        var edge = Cross(axis, nearest) < 0f ? left : right;
        var near = 0f;
        var far = float.PositiveInfinity;
        if (!ClipAxis(source.X, edge.X, width, ref near, ref far) ||
            !ClipAxis(source.Y, edge.Y, height, ref near, ref far))
            return float.PositiveInfinity;
        contact = source + edge * near;
        return near;
    }

    private static bool ClipAxis(float origin, float dir, float extent, ref float near, ref float far)
    {
        if (MathF.Abs(dir) < 1e-6f)
            return origin >= 0f && origin <= extent;
        var a = -origin / dir;
        var b = (extent - origin) / dir;
        near = MathF.Max(near, MathF.Min(a, b));
        far = MathF.Min(far, MathF.Max(a, b));
        return near <= far;
    }

    /// <summary>求扇形与圆钉的径向交集，扇边擦碰用射线与圆的交点，不能简单减去整颗钉的半径。</summary>
    internal bool TryContact(MarblePeg peg, float previous, float current, float cosHalfAngle,
        out float distance, out MarbleVec point)
    {
        distance = 0f;
        point = default;
        var delta = peg.Position - Origin;
        var radius = peg.Radius;
        var centerDistance = delta.Length;
        if (centerDistance > current + radius || centerDistance + radius < previous)
            return false;

        var ray = centerDistance > 1e-6f ? delta * (1f / centerDistance) : Direction;
        var along = centerDistance;
        var chord = radius;
        if (MarbleVec.Dot(delta, Direction) < centerDistance * cosHalfAngle)
        {
            ray = Cross(Direction, delta) < 0f ? Left : Right;
            along = MarbleVec.Dot(delta, ray);
            var offset = Cross(ray, delta);
            if (MathF.Abs(offset) > radius)
                return false;
            chord = MathF.Sqrt(MathF.Max(0f, radius * radius - offset * offset));
        }
        distance = MathF.Max(MathF.Max(previous, EntryDistance), along - chord);
        if (distance > current || distance > along + chord)
            return false;
        point = Origin + ray * distance;
        return true;
    }
}
