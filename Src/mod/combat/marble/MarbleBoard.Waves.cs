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
        wave.SyncFronts(Config, VoidFloorY);
        _waves.Add(wave);
        events?.Add(new MarbleWaveSpawnedEvent(wave.Id, wave.Size, wave.Origin, wave.Direction, wave.HalfAngleRadians, wave.MaxDistance));
        return wave;
    }

    private void AdvanceWaves(List<MarbleEvent>? events)
    {
        for (var i = 0; i < _waves.Count; )
        {
            var wave = _waves[i];
            wave.SyncFronts(Config, VoidFloorY);
            var previous = wave.TraveledDistance;
            var current = MathF.Min(wave.MaxDistance, previous + wave.Speed * MarblePhysicsConfig.FixedDelta);
            if (current >= wave.MaxDistance - WaveEpsilon)
                current = wave.MaxDistance;
            wave.TraveledDistance = current;

            // 镜像只表示同一扇形落入盘内的部分。触墙事件仅用于局部水花，不改变波源、半径或命中集合。
            for (var j = 0; j < wave.Fronts.Count; j++)
            {
                var front = wave.Fronts[j];
                if (front.EntryDistance > current)
                    break;
                if (front.Reflections == 0 || (previous > 0f && front.EntryDistance <= previous))
                    continue;
                wave.BounceCount = Math.Max(wave.BounceCount, front.Reflections);
                var outward = front.EntryPoint - front.Origin;
                events?.Add(new MarbleWaveBouncedEvent(wave.Id, front.EntryPoint,
                    outward.LengthSquared > 1e-8f ? outward.Normalized : front.Direction, front.Reflections));
            }

            SweepWavePegs(wave, previous, current, events);
            if (current < wave.MaxDistance)
            {
                i++;
                continue;
            }

            events?.Add(new MarbleWaveEndedEvent(wave.Id, current));
            _waves.RemoveAt(i);
        }
    }

    private void SweepWavePegs(MarbleActiveWave wave, float previous, float current, List<MarbleEvent>? events)
    {
        // 先取每颗钉在本步最早的接触。派发钩子可能改变撞钉集合，不能在遍历盘面时直接派发。
        List<(float Distance, int Index, MarblePeg Peg, MarbleVec Point)>? hits = null;
        for (var i = 0; i < _pegs.Count; i++)
        {
            var peg = _pegs[i];
            if (wave.HitPegIds.Contains(peg.Id))
                continue;

            var first = float.PositiveInfinity;
            var contact = MarbleVec.Zero;
            for (var j = 0; j < wave.Fronts.Count; j++)
            {
                var front = wave.Fronts[j];
                if (front.EntryDistance > current)
                    break;
                if (front.TryContact(peg, previous, current, wave.CosHalfAngle, out var distance, out var point)
                    && distance < first && point.Y <= (VoidFloorY ?? Config.Height) + WaveEpsilon)
                {
                    first = distance;
                    contact = point;
                }
            }
            if (float.IsFinite(first))
                (hits ??= []).Add((first, i, peg, contact));
        }

        if (hits is null)
            return;
        hits.Sort(static (a, b) => a.Distance != b.Distance
            ? a.Distance.CompareTo(b.Distance) : a.Index.CompareTo(b.Index));
        foreach (var hit in hits)
        {
            if (!wave.HitPegIds.Add(hit.Peg.Id))
                continue;
            ScoreAndDispatchPegHit(hit.Peg, MarblePegHitSourceKind.Wave, wave.MultiplierPoints,
                hit.Point, wave.SourceBallId, $"wave:{wave.Id}", wave.SourceColor, events,
                countScaleOverride: wave.CountMultiplier);
        }
    }
}
