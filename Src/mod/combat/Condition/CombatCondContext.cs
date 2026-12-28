using KemoCard.Frame.Condition;
using KemoCard.Domain.Condition;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Runtime;

namespace KemoCard.Mod.Combat.Condition;

/// <summary>
/// 战斗条件上下文的实现：把 <see cref="CombatSimulation"/> 在本回合的出牌登记翻译成
/// 条件处理器能读的查询，并携带**条件主体**（身份类条件用）。
/// </summary>
/// <remarks>
/// 三个消费方：
/// <list type="bullet">
/// <item>效果 <c>conditions</c>：主体缺省 = 来源角色（<c>CombatEffectExecutor</c>）；</item>
/// <item>钩子/技能动作的 <c>targetFilter.condition</c>：逐候选把主体设为该候选（<c>CombatTargetSelector</c>）；</item>
/// <item>buff 持有者条件：主体 = 持有者（<c>BuffContainer</c> 走自己的主体上下文）。</item>
/// </list>
/// </remarks>
internal sealed class CombatCondContext : ICombatCondContext
{
    private readonly CombatSimulation _simulation;
    private readonly CombatTargetRef _subject;
    private readonly CombatTargetRef? _target;

    public CombatCondContext(
        CombatSimulation simulation,
        int sourceCharacterIndex,
        int subjectElementFlags = 0,
        int subjectRaceFlags = 0)
        : this(simulation, new CombatTargetRef(ECombatSide.Player, sourceCharacterIndex), subjectElementFlags, subjectRaceFlags)
    {
    }

    public CombatCondContext(
        CombatSimulation simulation,
        CombatTargetRef source,
        int subjectElementFlags = 0,
        int subjectRaceFlags = 0,
        CombatTargetRef? subject = null,
        CombatTargetRef? target = null)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        _simulation = simulation;
        SourceCharacterIndex = source.Side == ECombatSide.Player ? source.Index : -1;
        _subject = subject ?? source;
        _target = target;
        SubjectElementFlags = subjectElementFlags;
        SubjectRaceFlags = subjectRaceFlags;
    }

    public int TurnNumber => _simulation.TurnNumber;

    public int TurnsIntoWave => _simulation.TurnsIntoWave;

    public int SourceCharacterIndex { get; }

    public int SubjectElementFlags { get; }

    public int SubjectRaceFlags { get; }

    /// <summary>结算期间记录尚未被取走（<c>TakePlayedThisTurn</c> 在回合结束产球时才清空），此处只读。</summary>
    public int CountCardsPlayedThisTurn(int characterIndex, int elementFlags) =>
        characterIndex >= 0 ? _simulation.CountCardsPlayedThisTurn(characterIndex, elementFlags) : 0;

    /// <summary>本回合连携定档的参与人数：<paramref name="elementFlags"/> 为 0 时取当前结算卡牌的属性。</summary>
    public int CountChainParticipants(int elementFlags) =>
        _simulation.CountChainParticipants(elementFlags);

    public int CountPartyIdentityMatches(int elementFlags, int raceFlags, bool matchAll) =>
        _simulation.PlayerTeam.CountMatchingMembers(elementFlags, raceFlags, matchAll);

    /// <summary>充能球触发批次（区间由 <c>OrbRuntime.Trigger</c> 在 onOrbTriggered 钩子前后开关）。</summary>
    public bool OrbTriggeredInBatch(int elementMask, string? orbTypeId) =>
        _simulation.OrbBatchMatches(elementMask, orbTypeId);

    /// <summary>上一回合的受击账（回合边界由 <c>CombatTurnCoordinator.BeginNext</c> 滚动）。</summary>
    public bool SubjectTookDamageLastTurn() =>
        _subject.Side == ECombatSide.Player && _simulation.TookDamageLastTurn(_subject.Index);

    public bool AnyLivingEnemyHasBuffTag(string tag) =>
        (_simulation.CurrentKilledEnemyTags is not null
            ? _simulation.CurrentKilledEnemyTags.Contains(tag)
            : _simulation.EnemyTeam.Enemies.Any(enemy => enemy.IsAlive && enemy.Buffs.HasTag(tag)));

    public int CountCardsPlayedThisTurn(
        int characterIndex,
        int elementFlags,
        int raceFlags,
        bool teamWide,
        bool distinctActors,
        bool matchAll = false)
    {
        var count = 0;
        HashSet<int>? actors = distinctActors ? [] : null;
        foreach (var record in _simulation.PlayedThisTurn)
        {
            if (!teamWide && record.CharacterIndex != characterIndex)
                continue;
            if (record.CharacterIndex < 0 || record.CharacterIndex >= _simulation.PlayerTeam.Characters.Count)
                continue;

            var hasRace = raceFlags == 0 || ((int)_simulation.PlayerTeam.Characters[record.CharacterIndex].Race & raceFlags) != 0;
            var hasElement = elementFlags == 0 ||
                (_simulation.Definitions.Store.TryGetCard(record.CardId, out var card) && (card.Element & elementFlags) != 0);

            var matched = raceFlags != 0 && elementFlags != 0
                ? (matchAll ? (hasRace && hasElement) : (hasRace || hasElement))
                : (hasRace && hasElement);
            if (!matched)
                continue;

            if (actors is not null)
                actors.Add(record.CharacterIndex);
            else
                count++;
        }

        return actors?.Count ?? count;
    }

    public int CrescendoLevel => _simulation.CrescendoLevel;

    public int DecrescendoLevel => _simulation.DecrescendoLevel;

    public int? LastPlayedCardCost => _simulation.LastPlayedCardCost;

    public int? PreviousCardPaidCostThisTurn => _simulation.PreviousCardPaidCostThisTurn;

    public int CurrentCardPaidCost => _simulation.CurrentCardPaidCost;

    public bool CurrentCardHasMirror => _simulation.CurrentCardHasMirror;

    public int MarbleCount => MarbleBoard.FloorCount(_simulation.Marble.Count);

    public float TeamHpRatio
    {
        get
        {
            var maxHp = _simulation.PlayerTeam.Asc.GetCurrentValue(KemoCard.Domain.Gas.AttributeIds.MaxHealth);
            return maxHp > 0f ? _simulation.PlayerTeam.SharedHpExact / maxHp : 0f;
        }
    }

    public int OrbQueueCount => _simulation.Orbs.Queue.Count;

    public bool HasChargePeg => _simulation.Marble.HasChargePeg();

    public bool HasChargePegMatching(string? combatEffectPrefix) =>
        _simulation.Marble.HasChargePeg(combatEffectPrefix);

    public bool ChargePegTriggeredLastTurn => _simulation.ChargePegTriggeredLastTurn;

    public bool SubjectHasShieldOrTaunt()
    {
        if (_subject.Side != ECombatSide.Player ||
            _subject.Index < 0 ||
            _subject.Index >= _simulation.PlayerTeam.Characters.Count)
        {
            return false;
        }

        var character = _simulation.PlayerTeam.Characters[_subject.Index];
        return character.Asc.GetCurrentValue(KemoCard.Domain.Gas.AttributeIds.Shield) > 0f ||
               character.Asc.GetCurrentValue(KemoCard.Domain.Gas.AttributeIds.Taunt) > 0f;
    }

    public bool SubjectHasTaunt()
    {
        if (_subject.Side != ECombatSide.Player ||
            _subject.Index < 0 ||
            _subject.Index >= _simulation.PlayerTeam.Characters.Count)
        {
            return false;
        }

        return _simulation.PlayerTeam.Characters[_subject.Index].Asc
            .GetCurrentValue(KemoCard.Domain.Gas.AttributeIds.Taunt) > 0f;
    }

    public bool ActiveSkillCastThisTurn(bool selfOnly) =>
        _simulation.HasActiveSkillCastThisTurn(SourceCharacterIndex, selfOnly);

    public int GetBuffStacks(string buffId, bool teamWide)
    {
        if (string.IsNullOrWhiteSpace(buffId))
            return 0;

        if (teamWide)
        {
            // 与 BuffStacksScaled teamWide 同口径：全队所有角色身上该 Buff 的生效（非休眠）层数之和。
            var total = 0;
            foreach (var ch in _simulation.PlayerTeam.Characters)
                total += CountActiveStacks(ch.Buffs, buffId);
            return total;
        }

        if (_subject.Side == ECombatSide.Player &&
            _subject.Index >= 0 &&
            _subject.Index < _simulation.PlayerTeam.Characters.Count)
        {
            return CountActiveStacks(_simulation.PlayerTeam.Characters[_subject.Index].Buffs, buffId);
        }

        if (_subject.Side == ECombatSide.Enemy &&
            _subject.Index >= 0 &&
            _subject.Index < _simulation.EnemyTeam.Enemies.Count)
        {
            return CountActiveStacks(_simulation.EnemyTeam.Enemies[_subject.Index].Buffs, buffId);
        }

        return 0;
    }

    private static int CountActiveStacks(BuffContainer container, string buffId)
    {
        var total = 0;
        foreach (var instance in container.All)
        {
            if (!instance.IsDormant && string.Equals(instance.Def.Id, buffId, StringComparison.Ordinal))
                total += instance.Stacks;
        }

        return total;
    }

    public int MaxLivingEnemyDebuffCount
    {
        get
        {
            var max = 0;
            foreach (var enemy in _simulation.EnemyTeam.Enemies)
            {
                if (!enemy.IsAlive)
                    continue;
                max = Math.Max(max, CountEnemyDebuffs(enemy));
            }

            return max;
        }
    }

    public bool CounteredLastTurn => _simulation.CounteredLastTurn;

    public int CurrentCCount => _simulation.CurrentCCount;

    public bool SubjectHasFollowUp()
    {
        if (_subject.Side != ECombatSide.Player ||
            _subject.Index < 0 ||
            _subject.Index >= _simulation.PlayerTeam.Characters.Count)
        {
            return false;
        }

        return _simulation.PlayerTeam.Characters[_subject.Index].Buffs
            .HasTag(KemoCard.Domain.Content.Definitions.BuiltinBuffTags.TraitFollowUp);
    }

    public bool TargetEnemyHasDebuffCountAtLeast(int minCount)
    {
        if (_subject.Side != ECombatSide.Enemy ||
            _subject.Index < 0 ||
            _subject.Index >= _simulation.EnemyTeam.Enemies.Count)
        {
            return MaxLivingEnemyDebuffCount >= minCount;
        }

        var enemy = _simulation.EnemyTeam.Enemies[_subject.Index];
        return enemy.IsAlive && CountEnemyDebuffs(enemy) >= minCount;
    }

    public bool TargetHasBuffTag(string tag, bool expected = true)
    {
        if (string.IsNullOrWhiteSpace(tag) || _target is not { } target)
            return false;

        var has = target.Side switch
        {
            ECombatSide.Player when target.Index >= 0 && target.Index < _simulation.PlayerTeam.Characters.Count =>
                _simulation.PlayerTeam.Characters[target.Index].Buffs.HasTag(tag),
            ECombatSide.Enemy when target.Index >= 0 && target.Index < _simulation.EnemyTeam.Enemies.Count =>
                _simulation.EnemyTeam.Enemies[target.Index].IsAlive &&
                _simulation.EnemyTeam.Enemies[target.Index].Buffs.HasTag(tag),
            _ => false,
        };
        return has == expected;
    }

    public int TargetDebuffCount
    {
        get
        {
            if (_target is not { } target)
                return 0;

            return target.Side switch
            {
                ECombatSide.Player when target.Index >= 0 && target.Index < _simulation.PlayerTeam.Characters.Count =>
                    CountDebuffs(_simulation.PlayerTeam.Characters[target.Index].Buffs.All),
                ECombatSide.Enemy when target.Index >= 0 && target.Index < _simulation.EnemyTeam.Enemies.Count &&
                    _simulation.EnemyTeam.Enemies[target.Index].IsAlive =>
                    CountEnemyDebuffs(_simulation.EnemyTeam.Enemies[target.Index]),
                _ => 0,
            };
        }
    }

    public bool LastSettledCardMatches(int elementFlags, int raceFlags, IReadOnlyCollection<string>? cardTypeNames)
    {
        var card = _simulation.LastSettledCard;
        if (card is null)
            return false;

        if (cardTypeNames is { Count: > 0 } && !cardTypeNames.Contains(card.CardType.ToString()))
            return false;

        if (elementFlags == 0 && raceFlags == 0)
            return true;

        var elementMatched = elementFlags != 0 && (card.Element & elementFlags) != 0;
        var ownerIdx = _simulation.LastSettledCardOwnerIndex;
        var raceMatched = false;
        if (raceFlags != 0 && ownerIdx >= 0 && ownerIdx < _simulation.PlayerTeam.Characters.Count)
            raceMatched = ((int)_simulation.PlayerTeam.Characters[ownerIdx].Race & raceFlags) != 0;

        return elementMatched || raceMatched;
    }

    private static int CountEnemyDebuffs(EnemyUnit enemy) => CountDebuffs(enemy.Buffs.All);

    private static int CountDebuffs(IEnumerable<BuffInstance> buffs)
    {
        var count = 0;
        foreach (var inst in buffs)
        {
            if (!inst.IsDormant && inst.Def.EffectiveTags.Any(KemoCard.Domain.Content.Definitions.BuiltinBuffTags.IsDebuffTag))
                count++;
        }

        return count;
    }
}