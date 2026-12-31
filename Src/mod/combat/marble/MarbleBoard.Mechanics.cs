namespace KemoCard.Mod.Combat.Marble;

public sealed partial class MarbleBoard
{
    #region 新弹珠机制（CP / SCP / 爆弹 / 镭射 / 连锁 / 充能撞钉 / 盘面操作）

    private bool HandleBallPhysicalStrike(MarbleBall ball, MarblePegContact contact, List<MarbleEvent>? events)
    {
        ref var strikes = ref ball.StrikesRef;
        strikes.RecordPhysicalStrike();

        // 1. CP 计数（§3.2）：每球独立，按触发次数 1, 2, 4, 8, 16, 32 封顶递增，不重置。
        var cpThreshold = EffectiveCpThreshold;
        while (strikes.TryConsumeCpTrigger(cpThreshold, out var triggerCount, out var gain))
        {
            AddCCount(CCountOwnerSlot, gain);
            events?.Add(new MarbleCpGainedEvent(ball.Id, triggerCount, gain, GetCCount(CCountOwnerSlot)));
        }

        // 2. SCP 计数（§3.1）：每球独立，6 档递增并在「激烈」后重置；爆弹半径按弹珠尺寸缩放。
        var scpThreshold = EffectiveScpThreshold;
        var radiusScale = ball.Radius / Config.BallRadius;
        while (strikes.TryConsumeScpTrigger(scpThreshold, out var size))
        {
            TriggerBomb(contact.Position, size, radiusScale, ball.Points, ball.Color, contact.Peg.Id, ball.Id, events);
        }

        // 3. 弹珠自身挂载的可扩展撞钉效果（爆弹 / 连锁 / 浪潮 / 自定义附魔）。
        ball.DispatchPegStrikeEffects(this, contact.Peg, contact.Position, radiusScale, events, contact.PreImpactVelocity);

        // 4. 充能撞钉（§3.7）：单颗弹珠在场期间每枚充能撞钉最多触发 1 次
        if (contact.Peg.AttachedEffect is { Kind: EMarblePegEffectKind.Charge } chargeEffect)
            TryTriggerChargePeg(contact.Peg, chargeEffect, ball, contact.Position, events);

        // 5. 克鲁克斯主动技：蓝弹珠撞钉时额外膨胀 1 次；延迟到本步全部接触计分结束后统一执行，
        // 避免在 advance.PegContacts 循环中途合并撞钉，破坏同一步后续接触的计分与效果。
        return ExpandPegOnBlueHit && ball.Color == MarbleColor.Blue && _pegs.Contains(contact.Peg);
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
                sourceColor: sourceColor,
                deferGrowth: true))
            {
                hitIds.Add(target.Id);
            }
        }

        ApplyDeferredHitGrowth(hitIds, events);

        events?.Add(new MarbleBombExplodedEvent(center, size, effectiveRadius, hitIds, sourceBallId));
        return hitIds;
    }

    /// <summary>发射镭射（§3.4）：8 方位 × 7 档粗细，默认无色，支持带色与独立发射锚点。</summary>
    public IReadOnlyList<string> FireLaser(
        EMarbleLaserDirection direction,
        EMarbleLaserWidth width,
        MarbleColor color = MarbleColor.None,
        int multiplierPoints = 1,
        List<MarbleEvent>? events = null,
        bool allowSpawn = true,
        EMarbleLaserDirection? originAnchor = null)
    {
        MarbleColorRules.Validate(color, nameof(color));
        var center = new MarbleVec(Config.Width * 0.5f, Config.Height * 0.5f);
        var (start, end, fallbackDir) = ResolveLaserGeometry(direction, center, originAnchor);
        var delta = end - start;
        var length = delta.Length;
        var unitDir = length > 1e-4f ? delta * (1f / length) : fallbackDir;
        var halfWidth = MarblePhysicsConfig.GetLaserHalfWidth(width);

        var targets = new List<MarblePeg>();
        foreach (var peg in _pegs)
        {
            if (float.IsPositiveInfinity(halfWidth))
            {
                targets.Add(peg);
                continue;
            }

            var rel = peg.Position - start;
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
                sourceColor: color,
                deferGrowth: true))
            {
                hitIds.Add(target.Id);
            }
        }

        // 激光属于直接命中来源：与弹珠/投射物一致，可触发 Spawn 钉子的播种效果；
        // 结算/提前结束阶段外由调用方关闭，避免生成的碰撞物立刻被清理并浪费次数。
        ApplyDeferredHitGrowth(hitIds, events, allowSpawn);
        events?.Add(new MarbleLaserFiredEvent(direction, width, color, start, end, hitIds));
        return hitIds;
    }

    private (MarbleVec Start, MarbleVec End, MarbleVec UnitDir) ResolveLaserGeometry(
        EMarbleLaserDirection direction,
        MarbleVec center,
        EMarbleLaserDirection? originAnchor = null)
    {
        var w = Config.Width;
        var h = Config.Height;
        if (originAnchor is { } anchor)
        {
            var anchorX = anchor is EMarbleLaserDirection.Left or EMarbleLaserDirection.TopLeft or EMarbleLaserDirection.BottomLeft
                ? w * 0.25f
                : anchor is EMarbleLaserDirection.Right or EMarbleLaserDirection.TopRight or EMarbleLaserDirection.BottomRight
                    ? w * 0.75f
                    : center.X;
            var anchorY = anchor is EMarbleLaserDirection.Top or EMarbleLaserDirection.TopLeft or EMarbleLaserDirection.TopRight
                ? h * 0.25f
                : anchor is EMarbleLaserDirection.Bottom or EMarbleLaserDirection.BottomLeft or EMarbleLaserDirection.BottomRight
                    ? h * 0.75f
                    : center.Y;
            switch (direction)
            {
                case EMarbleLaserDirection.Bottom:
                    return (new MarbleVec(anchorX, h), new MarbleVec(anchorX, 0f), new MarbleVec(0f, -1f));
                case EMarbleLaserDirection.Top:
                    return (new MarbleVec(anchorX, 0f), new MarbleVec(anchorX, h), new MarbleVec(0f, 1f));
                case EMarbleLaserDirection.Left:
                    return (new MarbleVec(0f, anchorY), new MarbleVec(w, anchorY), new MarbleVec(1f, 0f));
                case EMarbleLaserDirection.Right:
                    return (new MarbleVec(w, anchorY), new MarbleVec(0f, anchorY), new MarbleVec(-1f, 0f));
            }
        }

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
    internal void TriggerChain(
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
            // 颜色筛选是硬条件：没有匹配撞钉时本次连锁不命中任何目标。
            candidates = candidates.Where(p => p.Color == reqColor).ToList();
        }
        else if (chain.Filter == EMarbleChainTargetFilter.SameRowOrNearby)
        {
            var rowTolerance = sourcePeg.Radius + Config.PegRadius;
            var nearbyRadius = sourcePeg.Radius + Config.PegRadius * 3f;
            candidates = candidates
                .Where(p => MathF.Abs(p.Position.Y - sourcePeg.Position.Y) <= rowTolerance ||
                            MarbleVec.Distance(sourcePeg.Position, p.Position) <= nearbyRadius)
                .ToList();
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

        var effectiveMultiplier = SaturateToInt((long)multiplierPoints * chain.CountMultiplier);
        var hitIds = new List<string>(selected.Count);
        foreach (var target in selected)
        {
            if (TryTriggerPegHit(
                target.Id,
                MarblePegHitSourceKind.Chain,
                effectiveMultiplier,
                target.Position,
                sourceId: sourcePeg.Id,
                events: events,
                sourceColor: sourceColor,
                deferGrowth: true))
            {
                hitIds.Add(target.Id);
            }
        }

        ApplyDeferredHitGrowth(hitIds, events);
        events?.Add(new MarbleChainTriggeredEvent(sourcePeg.Id, hitIds, sourceBallId));
        if (hitIds.Count > 0 && _pegHooks.Count > 0)
        {
            var triggerContext = new MarbleChainTriggerContext(this, sourcePeg, hitIds, sourceBallId);
            foreach (var hook in _pegHooks.ToArray())
                hook.OnChainTriggered(in triggerContext);
        }
    }

    /// <summary>
    /// 充能撞钉触发（生产与调试共用）：<paramref name="ball"/> 为 null 表示不要求真实弹珠。
    /// 次数上限按 effect key 共享，与盘面进度显示一致。
    /// </summary>
    private bool TryTriggerChargePeg(
        MarblePeg peg,
        MarblePegEffect effect,
        MarbleBall? ball,
        MarbleVec position,
        List<MarbleEvent>? events)
    {
        var effectKey = string.IsNullOrWhiteSpace(effect.CombatEffectId)
            ? effect.EffectId
            : effect.CombatEffectId;
        var turnTriggers = _chargePegTriggersThisTurn.GetValueOrDefault(effectKey);
        if (effect.MaxTriggersPerTurn > 0 && turnTriggers >= effect.MaxTriggersPerTurn)
            return false;
        if (ball is not null && !ball.TryMarkChargePegTriggered(peg))
            return false;

        _chargePegTriggersThisTurn[effectKey] = turnTriggers + 1;
        ChargePegTriggeredThisTurn = true;
        events?.Add(new MarbleChargePegTriggeredEvent(peg.Id, effectKey, ball?.Id));
        if (_pegHooks.Count > 0)
        {
            var context = new MarbleChargePegTriggerContext(this, ball, peg, effect, position);
            foreach (var hook in _pegHooks.ToArray())
                hook.OnChargePegTriggered(in context);
        }

        return true;
    }

    /// <summary>按撞钉 id 直接触发一次充能撞钉（调试 / 工具入口；不要求真实弹珠）。</summary>
    internal bool TryTriggerChargePeg(string pegId, List<MarbleEvent>? events = null)
    {
        var peg = _pegs.FirstOrDefault(candidate => string.Equals(candidate.Id, pegId, StringComparison.Ordinal));
        if (peg?.AttachedEffect is not { Kind: EMarblePegEffectKind.Charge } effect)
            return false;

        return TryTriggerChargePeg(peg, effect, ball: null, peg.Position, events);
    }

    /// <summary>从指定（缺省首枚）撞钉触发一次连锁（工具入口；使用撞钉自身颜色）。</summary>
    internal bool TryTriggerChain(
        MarbleChainSpec chain,
        string? sourcePegId = null,
        List<MarbleEvent>? events = null)
    {
        var source = sourcePegId is null
            ? _pegs.FirstOrDefault()
            : _pegs.FirstOrDefault(peg => string.Equals(peg.Id, sourcePegId, StringComparison.Ordinal));
        if (source is null)
            return false;

        TriggerChain(source, chain, 1, source.Color, sourceBallId: null, events);
        return true;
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

    /// <summary>只清除所选撞钉的颜色，不命中、不记分、不替换撞钉实例。全吸收不消耗随机数。</summary>
    public int AbsorbPegs(MarbleColor color, int count = int.MaxValue)
    {
        MarbleColorRules.Validate(color, nameof(color));
        if (color == MarbleColor.None || count <= 0)
            return 0;

        var matches = _pegs.Where(peg => peg.Color == color).ToList();
        var selected = count >= matches.Count ? matches : PickRandomPegs(matches, count);
        foreach (var peg in selected)
            peg.Color = MarbleColor.None;
        return selected.Count;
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

    public int ConvertRandomPegsToEffect(int count, MarblePegEffect effect, bool nonSpecialOnly = false, MarbleColor overrideColor = MarbleColor.None)
    {
        ArgumentNullException.ThrowIfNull(effect);
        if (count <= 0 || _pegs.Count == 0)
            return 0;
        var withoutEffect = _pegs.Where(p => p.AttachedEffect is null).ToList();
        // 「特殊以外」：只接受没有任何特殊附加效果的撞钉，不能回落到已带效果的撞钉上覆盖。
        var pool = nonSpecialOnly
            ? withoutEffect
            : withoutEffect.Count >= count ? withoutEffect : _pegs.ToList();
        if (pool.Count == 0)
            return 0;
        var picked = PickRandomPegs(pool, count);
        foreach (var peg in picked)
        {
            peg.AttachedEffect = effect.ChainSpec is { } chainSpec
                ? effect with { ChainSpec = chainSpec.Clone() }
                : effect;
            if (overrideColor != MarbleColor.None)
                peg.Color = overrideColor;
        }
        return picked.Count;
    }

    /// <summary>在盘面固定方位锚点（topleft / topright / bottomleft / bottomright / center）生成或替换撞钉。</summary>
    public int SpawnOrReplacePegsAtAnchors(
        IReadOnlyList<string> anchors,
        MarbleColor color,
        int points,
        MarblePegEffect? effect,
        List<MarbleEvent>? events = null)
    {
        MarbleColorRules.Validate(color, nameof(color));
        if (anchors.Count == 0)
            return 0;

        var slots = MarbleBoardLayout.CreatePresetSlots(Config);
        var cols = MarbleBoardLayout.PresetColumns;
        var rows = MarbleBoardLayout.PresetRows;
        var changed = 0;

        foreach (var rawAnchor in anchors)
        {
            var anchor = (rawAnchor ?? string.Empty).Trim().ToLowerInvariant();
            var slotIndex = anchor switch
            {
                "topleft" or "top_left" or "tl" or "左上" => 0,
                "topright" or "top_right" or "tr" or "右上" => cols - 1,
                "bottomleft" or "bottom_left" or "bl" or "左下" => (rows - 1) * cols,
                "bottomright" or "bottom_right" or "br" or "右下" => rows * cols - 1,
                "center" or "mid" or "中" or "中心" => (rows / 2) * cols + (cols / 2),
                _ => -1,
            };
            if (slotIndex < 0 || slotIndex >= slots.Count)
                continue;

            var slot = slots[slotIndex];
            var clonedEffect = effect?.ChainSpec is { } chainSpec
                ? effect with { ChainSpec = chainSpec.Clone() }
                : effect;
            var existing = _pegs.FirstOrDefault(p =>
                MarbleVec.Distance(p.Position, slot.Position) < p.Radius + slot.Radius - OverlapEpsilon);
            if (existing is not null)
            {
                existing.Points = Math.Max(0, points);
                existing.AttachedEffect = clonedEffect;
                if (color != MarbleColor.None)
                    existing.Color = color;
                changed++;
                continue;
            }

            var resolvedColor = color != MarbleColor.None
                ? color
                : MarbleColorRules.PickRandomPegColor(_nextInt);
            var id = $"anchor-{anchor}-{_nextPegSpawnOrder}";
            if (TryAddPeg(new MarblePegDefinition(id, slot.Position, slot.Radius, Math.Max(0, points), clonedEffect, resolvedColor), events))
                changed++;
        }

        return changed;
    }

    public int CountPegsByColor(MarbleColor color) => _pegs.Count(p => p.Color == color);

    public bool HasChargePeg() => HasChargePeg(null);

    /// <summary>是否存在充能撞钉；<paramref name="combatEffectPrefix"/> 非空时按 CombatEffectId 前缀筛选。</summary>
    public bool HasChargePeg(string? combatEffectPrefix)
    {
        foreach (var peg in _pegs)
        {
            if (peg.AttachedEffect is not { Kind: EMarblePegEffectKind.Charge } effect)
                continue;
            if (string.IsNullOrEmpty(combatEffectPrefix))
                return true;

            var effectKey = string.IsNullOrWhiteSpace(effect.CombatEffectId) ? effect.EffectId : effect.CombatEffectId;
            if (effectKey.StartsWith(combatEffectPrefix, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    /// <summary>充能撞钉当前进度（本回合已触发次数 / 上限）；非充能钉返回 (0, 0)。</summary>
    public (int Current, int Max) GetChargePegProgress(string pegId)
    {
        var peg = _pegs.FirstOrDefault(candidate => string.Equals(candidate.Id, pegId, StringComparison.Ordinal));
        if (peg?.AttachedEffect is not { Kind: EMarblePegEffectKind.Charge, MaxTriggersPerTurn: > 0 } effect)
            return (0, 0);

        var effectKey = string.IsNullOrWhiteSpace(effect.CombatEffectId)
            ? effect.EffectId
            : effect.CombatEffectId;
        return (_chargePegTriggersThisTurn.GetValueOrDefault(effectKey), effect.MaxTriggersPerTurn);
    }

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
                sourceColor: MarbleColor.None,
                countTowardTotals: false);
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

        if (PegPointsGrowthPerTurn > 0 || PegRadiusGrowthPerTurn > 0f)
            ApplyTurnEndPegGrowth(events);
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
}