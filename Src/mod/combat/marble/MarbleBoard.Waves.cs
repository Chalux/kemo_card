namespace KemoCard.Mod.Combat.Marble;

public sealed partial class MarbleBoard
{
    private const float WaveEpsilon = 1e-4f;

    /// <summary>在撞钉后方生成一道扇形浪潮（水族机制）；自动叠加全队 <see cref="WaveTierBonus"/>。</summary>
    public MarbleActiveWave? SpawnWave(
        MarbleVec origin,
        MarbleVec direction,
        EMarbleWaveSize baseSize,
        int multiplierPoints = 1,
        MarbleColor sourceColor = MarbleColor.None,
        int? sourceBallId = null,
        string? excludePegId = null,
        float countMultiplier = 1f,
        List<MarbleEvent>? events = null)
    {
        if (!origin.IsFinite || !direction.IsFinite)
            return null;
        if (_waves.Count >= MarblePhysicsConfig.MaxActiveWaves)
            return null;

        var upgradedLevel = Math.Clamp((int)baseSize + Math.Max(0, WaveTierBonus), (int)EMarbleWaveSize.Small, (int)EMarbleWaveSize.XLarge);
        var effectiveSize = (EMarbleWaveSize)upgradedLevel;
        var (halfAngle, maxDistance, speed) = MarblePhysicsConfig.GetWaveGeometry(effectiveSize);
        var normDir = direction.LengthSquared > 1e-8f ? direction.Normalized : new MarbleVec(0f, -1f);

        var wave = new MarbleActiveWave(
            _nextWaveId++,
            effectiveSize,
            origin,
            normDir,
            halfAngle,
            maxDistance,
            speed,
            multiplierPoints,
            sourceColor,
            sourceBallId,
            countMultiplier,
            excludePegId);
        _waves.Add(wave);
        events?.Add(new MarbleWaveSpawnedEvent(wave.Id, wave.Size, wave.Origin, wave.Direction, wave.HalfAngleRadians, wave.MaxDistance));
        return wave;
    }

    private void AdvanceWaves(List<MarbleEvent>? events)
    {
        for (var i = 0; i < _waves.Count; )
        {
            var wave = _waves[i];
            var remaining = MathF.Min(wave.Speed * MarblePhysicsConfig.FixedDelta, wave.MaxDistance - wave.TraveledDistance);
            while (remaining > WaveEpsilon)
            {
                var (hitWall, hitDist, wallNormal) = FindNearestWaveWall(wave.Origin, wave.Direction, wave.SegmentTraveled, remaining);
                var advanceDist = hitWall ? hitDist : remaining;
                var prevRadius = wave.SegmentTraveled;
                wave.SegmentTraveled += advanceDist;
                wave.TraveledDistance += advanceDist;
                remaining -= advanceDist;

                SweepWavePegs(wave, prevRadius, wave.SegmentTraveled, events);

                if (hitWall)
                {
                    if (wave.BounceCount >= MarblePhysicsConfig.MaxWaveWallBounces)
                    {
                        wave.TraveledDistance = wave.MaxDistance;
                        break;
                    }

                    var hitPoint = wave.Origin + wave.Direction * wave.SegmentTraveled;
                    var dot = MarbleVec.Dot(wave.Direction, wallNormal);
                    var reflected = wave.Direction - wallNormal * (2f * dot);
                    wave.Origin = hitPoint + wallNormal * WaveEpsilon;
                    wave.Direction = reflected.LengthSquared > 1e-8f ? reflected.Normalized : -wave.Direction;
                    wave.SegmentTraveled = 0f;
                    wave.BounceCount++;
                    events?.Add(new MarbleWaveBouncedEvent(wave.Id, hitPoint, wave.Direction, wave.BounceCount));
                }
            }

            if (wave.TraveledDistance >= wave.MaxDistance - WaveEpsilon)
            {
                events?.Add(new MarbleWaveEndedEvent(wave.Id));
                _waves.RemoveAt(i);
            }
            else
            {
                i++;
            }
        }
    }

    private (bool HitWall, float AdvanceDist, MarbleVec Normal) FindNearestWaveWall(
        MarbleVec origin,
        MarbleVec direction,
        float currentDist,
        float stepDist)
    {
        var hitWall = false;
        var best = float.MaxValue;
        var bestNormal = MarbleVec.Zero;
        var endDist = currentDist + stepDist;

        void Consider(float totalDist, MarbleVec normal)
        {
            if (totalDist < currentDist - WaveEpsilon || totalDist > endDist)
                return;
            var delta = MathF.Max(0f, totalDist - currentDist);
            if (delta < best)
            {
                best = delta;
                bestNormal = normal;
                hitWall = true;
            }
        }

        if (direction.X < -WaveEpsilon)
            Consider((0f - origin.X) / direction.X, new MarbleVec(1f, 0f));
        else if (direction.X > WaveEpsilon)
            Consider((Config.Width - origin.X) / direction.X, new MarbleVec(-1f, 0f));

        if (direction.Y < -WaveEpsilon)
            Consider((0f - origin.Y) / direction.Y, new MarbleVec(0f, 1f));
        else if (direction.Y > WaveEpsilon && VoidFloorY is { } floorY)
            Consider((floorY - origin.Y) / direction.Y, new MarbleVec(0f, -1f));

        return (hitWall, hitWall ? best : stepDist, bestNormal);
    }

    private void SweepWavePegs(
        MarbleActiveWave wave,
        float prevRadius,
        float nextRadius,
        List<MarbleEvent>? events)
    {
        var leftEdge = Rotate(wave.Direction, -wave.HalfAngleRadians);
        var rightEdge = Rotate(wave.Direction, wave.HalfAngleRadians);
        List<MarblePeg>? hits = null;

        for (var i = 0; i < _pegs.Count; i++)
        {
            var peg = _pegs[i];
            if (wave.HitPegIds.Contains(peg.Id))
                continue;

            var delta = peg.Position - wave.Origin;
            var dist = delta.Length;
            if (dist > nextRadius + peg.Radius)
                continue;
            // 若该钉位于当前波前内（或刚扫过），判断角度是否落在扇形内（含边缘半径容差）。
            var insideAngle = dist <= peg.Radius + WaveEpsilon;
            if (!insideAngle)
            {
                var dirToPeg = delta * (1f / dist);
                if (MarbleVec.Dot(dirToPeg, wave.Direction) >= wave.CosHalfAngle)
                {
                    insideAngle = true;
                }
                else if (MarbleVec.Dot(delta, wave.Direction) >= -peg.Radius)
                {
                    insideAngle =
                        DistanceToRay(delta, leftEdge) <= peg.Radius ||
                        DistanceToRay(delta, rightEdge) <= peg.Radius;
                }
            }

            if (!insideAngle)
                continue;

            // 仅在半径推进覆盖该钉时命中；bounce 新段 prevRadius=0 会直接覆盖贴壁钉。
            if (dist + peg.Radius < prevRadius - Config.MaxPegRadius * 2f)
                continue;

            wave.HitPegIds.Add(peg.Id);
            (hits ??= []).Add(peg);
        }

        if (hits is null)
            return;

        for (var i = 0; i < hits.Count; i++)
        {
            var peg = hits[i];
            // 浪潮只触发「被命中 / 记分」，不触发钩子 1、CP/SCP、撞钉膨胀、爆弹/连锁/递归浪潮。
            ScoreAndDispatchPegHit(
                peg,
                MarblePegHitSourceKind.Wave,
                wave.MultiplierPoints,
                peg.Position,
                ballId: wave.SourceBallId,
                sourceId: $"wave:{wave.Id}",
                sourceColor: wave.SourceColor,
                events: events,
                countScaleOverride: wave.CountMultiplier);
        }
    }

    private static MarbleVec Rotate(MarbleVec v, float radians)
    {
        var cos = MathF.Cos(radians);
        var sin = MathF.Sin(radians);
        return new MarbleVec(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);
    }

    private static float DistanceToRay(MarbleVec point, MarbleVec unitDir)
    {
        var proj = MathF.Max(0f, MarbleVec.Dot(point, unitDir));
        var closest = unitDir * proj;
        return MarbleVec.Distance(point, closest);
    }
}
