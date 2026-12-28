using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Gas;

namespace KemoCard.Mod.Combat;

public sealed class CharacterBattleInstance
{
    private TeamCardPiles _piles;
    private int _ownerIndex;
    private readonly HandSlot[] _handSlots;
    private readonly IReadOnlyList<HandSlot> _handView;
    private readonly List<int> _drawModifiers = [];
    private int _extraDrawCount;
    private readonly ActiveSkillTier[] _activeSkillChain;
    private CardRuntimeEntry? _resolvingCard;
    private Func<int, int, bool, int>? _partyCountQuery;
    private Func<float>? _teamMaxHealthQuery;
    private Func<string, int>? _teamBuffStacksQuery;
    private Func<Marble.MarbleColor, int>? _pegColorCountQuery;
    private readonly List<PendingNextCardCostModifier> _pendingCostMods = [];

    public string SourceInstanceId { get; }
    public string DefinitionId { get; }
    /// <summary>组队后指向队伍抽牌堆。按角色检查构筑请使用 OwnedCardIds。</summary>
    public IReadOnlyList<CardRuntimeEntry> DrawPile => _piles.DrawPile;
    /// <summary>组队后指向队伍共用墓地。</summary>
    public IReadOnlyList<CardRuntimeEntry> Graveyard => _piles.Graveyard;
    public IReadOnlyList<HandSlot> HandSlots => _handView;

    /// <summary>
    /// 本场战斗该角色持有的全部卡牌 id（抽牌堆 + 手牌 + 弃牌堆），即"卡组内"的实际口径。
    /// 供"卡组内命中筛选项的卡牌数"这类分档效果使用（元素判定由调用方查内容库）。
    /// </summary>
    public IReadOnlyList<string> OwnedCardIds
    {
        get
        {
            var ids = DrawPile.Where(card => card.CharacterIndex == _ownerIndex).Select(card => card.CardId).ToList();
            foreach (var slot in _handSlots)
            {
                if (!slot.IsEmpty && slot.CardId is not null)
                    ids.Add(slot.CardId);
            }

            ids.AddRange(Graveyard.Where(card => card.CharacterIndex == _ownerIndex).Select(card => card.CardId));
            if (_resolvingCard is { } resolving)
                ids.Add(resolving.CardId);
            return ids;
        }
    }
    public IReadOnlyDictionary<string, float> BaseAttributes { get; }
    public AbilitySystemComponent Asc { get; }

    /// <summary>元素/种族快照（开战从定义读入）：条件 buff 休眠判定与连携统计用。</summary>
    public EElement Element { get; }

    public ERace Race { get; }

    /// <summary>挂在该角色身上的 buff 容器（被动、增益/减益）。</summary>
    public BuffContainer Buffs { get; }

    /// <summary>每回合用来灌入「当前可用能量」的额度，恒被 clamp 在 [0, <see cref="MaxEnergy"/>]。</summary>
    public int CurrentEnergy { get; private set; }

    /// <summary>出牌扣费池，可被技能/效果抬高到超过 <see cref="MaxEnergy"/>。</summary>
    public int AvailableEnergy { get; private set; }

    public int MaxEnergy => ReadAscEnergy(AttributeIds.MaxEnergy);

    /// <summary>规格 §2.5：是否持有约定封印标签 <see cref="CombatConstants.SealedTag"/>（ASC 或非休眠 Buff 任一承载）。</summary>
    public bool IsSealed => Asc.Tags.HasTag(CombatConstants.SealedTag) || Buffs.HasTag(CombatConstants.SealedTag);

    /// <summary>技能计数器 <c>S</c>（规格 §5.2）。</summary>
    public int SkillCounter { get; private set; }

    /// <summary><c>S</c> 的上限 <c>Cap</c> = 主动技链各档 cooldown 之和；无主动链时为 0。</summary>
    public int SkillCounterCap { get; }

    /// <summary>主动技蓄力链快照（规格 §5.1），开战时从角色定义读入，战斗内不再变化。</summary>
    public IReadOnlyList<ActiveSkillTier> ActiveSkillChain => _activeSkillChain;

    /// <summary>专属 C 技能 id（弹珠 CP 结算时按 C-Count 执行）。</summary>
    public string? CSkillId { get; }

    private CharacterBattleInstance(
        string sourceInstanceId,
        string definitionId,
        IReadOnlyDictionary<string, float> baseAttributes,
        IEnumerable<CardRuntimeEntry> drawPile,
        AbilitySystemComponent asc,
        int currentEnergy,
        int skillCounterCap,
        IEnumerable<ActiveSkillTier>? activeSkillChain,
        EElement element = EElement.None,
        ERace race = ERace.None,
        string? cSkillId = null)
    {
        SourceInstanceId = sourceInstanceId;
        DefinitionId = definitionId;
        BaseAttributes = new Dictionary<string, float>(baseAttributes, StringComparer.Ordinal);
        Asc = asc;
        Element = element;
        Race = race;
        CSkillId = cSkillId;
        Buffs = new BuffContainer(
            asc,
            () => Element,
            () => Race,
            ResolveCustomMagnitude,
            CountPartyMembers);
        _piles = new TeamCardPiles([this], drawPile);
        CurrentEnergy = currentEnergy;
        _activeSkillChain = activeSkillChain?.ToArray() ?? [];
        // 有主动链时 Cap 恒为各档 cooldown 之和（规格 §5.1）；无链时才回落到显式传入值（仅测试用）。
        SkillCounterCap = _activeSkillChain.Length > 0
            ? _activeSkillChain.Sum(tier => tier.Cooldown)
            : Math.Max(0, skillCounterCap);
        // 槽号用于稳定寻址；同一角色可以占用全队的所有空位。
        _handSlots = Enumerable.Range(0, CombatConstants.TeamHandLimit)
            .Select(index => new HandSlot(index))
            .ToArray();
        _handView = Array.AsReadOnly(_handSlots);
    }

    internal void JoinTeamPiles(TeamCardPiles piles, int index)
    {
        piles.ImportOwner(_piles, _ownerIndex, index);
        _ownerIndex = index;
        _piles = piles;
    }

    /// <summary>
    /// 绑定"队伍匹配人数"查询（由 <see cref="KemoCard.Mod.Combat.Runtime.PlayerTeamState"/> 在组队时注入）。
    /// 注入前 <c>PartyCountScaled</c> 取 0、<c>partyMinCount</c> 条件恒不满足。
    /// 参数为 (元素掩码, 种族掩码, matchAll)：两个维度都配置时默认取"或"，matchAll 取"且"。
    /// </summary>
    public void BindPartyCountQuery(Func<int, int, bool, int> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _partyCountQuery = query;
    }

    /// <summary>
    /// 绑定"队伍生命上限"查询（同由 <see cref="KemoCard.Mod.Combat.Runtime.PlayerTeamState"/> 注入），
    /// 供 <see cref="EMagnitudeKind.TeamMaxHealthScaled"/> 在 buff 创建时取快照；注入前取 0。
    /// </summary>
    public void BindTeamMaxHealthQuery(Func<float> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _teamMaxHealthQuery = query;
    }

    public void BindPegColorCountQuery(Func<Marble.MarbleColor, int> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _pegColorCountQuery = query;
    }

    /// <summary>
    /// 绑定"全队某 Buff 非休眠层数之和"查询（由 <see cref="KemoCard.Mod.Combat.Runtime.PlayerTeamState"/> 注入），
    /// 供 <see cref="EMagnitudeKind.BuffStacksScaled"/> 在 <c>teamWide: true</c> 时汇总全队层数；注入前取 0。
    /// </summary>
    public void BindTeamBuffStacksQuery(Func<string, int> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _teamBuffStacksQuery = query;
    }

    internal void AddPendingCostModifier(int delta, int elementFlags = 0, int raceFlags = 0, int uses = 1, bool expiresTurnEnd = true)
    {
        if (delta == 0 || uses <= 0)
            return;
        _pendingCostMods.Add(new PendingNextCardCostModifier(delta, elementFlags, raceFlags, uses, expiresTurnEnd));
    }

    internal int PreviewPendingCostDelta(CardDto card)
    {
        var total = 0;
        foreach (var mod in _pendingCostMods)
        {
            if (mod.RemainingUses > 0 && mod.Matches(card, Race))
                total += mod.Delta;
        }
        return total;
    }

    internal int ConsumePendingCostDelta(CardDto card)
    {
        var total = 0;
        for (var i = _pendingCostMods.Count - 1; i >= 0; i--)
        {
            var mod = _pendingCostMods[i];
            if (!mod.Matches(card, Race))
                continue;
            total += mod.Delta;
            mod.RemainingUses--;
            if (mod.RemainingUses <= 0)
                _pendingCostMods.RemoveAt(i);
        }
        return total;
    }

    internal void ClearTurnExpiringCostModifiers()
    {
        _pendingCostMods.RemoveAll(mod => mod.ExpiresTurnEnd);
    }

    private sealed class PendingNextCardCostModifier(int delta, int elementFlags, int raceFlags, int remainingUses, bool expiresTurnEnd)
    {
        public int Delta { get; } = delta;
        public int ElementFlags { get; } = elementFlags;
        public int RaceFlags { get; } = raceFlags;
        public int RemainingUses { get; set; } = remainingUses;
        public bool ExpiresTurnEnd { get; } = expiresTurnEnd;

        public bool Matches(CardDto card, ERace ownerRace)
        {
            if (ElementFlags == 0 && RaceFlags == 0)
                return true;
            var hitElement = ElementFlags != 0 && (card.Element & ElementFlags) != 0;
            var hitRace = RaceFlags != 0 && ((int)ownerRace & RaceFlags) != 0;
            return hitElement || hitRace;
        }
    }

    /// <summary>队伍中命中元素/种族筛选的角色数（未注入查询时为 0）。</summary>
    private int CountPartyMembers(int elementFlags, int raceFlags, bool matchAll) =>
        _partyCountQuery?.Invoke(elementFlags, raceFlags, matchAll) ?? 0;

    /// <summary>
    /// buff 修正的自定义取值：
    /// <list type="bullet">
    /// <item><see cref="EMagnitudeKind.PartyCountScaled"/> = <c>perCount × 队伍中命中元素/种族筛选的角色数</c>（含自己、不封顶；两维度都配时默认取或，<c>matchAll</c> 取且）；</item>
    /// <item><see cref="EMagnitudeKind.TeamMaxHealthScaled"/> = <c>flat + floor(队伍生命上限 × ratio)</c>（向下取整，取快照）。</item>
    /// </list>
    /// </summary>
    private float ResolveCustomMagnitude(MagnitudeDefDto magnitudeDef)
    {
        switch (magnitudeDef.Kind)
        {
            case EMagnitudeKind.PartyCountScaled when _partyCountQuery is not null:
                {
                    var elementFlags = 0;
                    foreach (var element in magnitudeDef.CountElementAny ?? [])
                        elementFlags |= (int)element;

                    var raceFlags = 0;
                    foreach (var race in magnitudeDef.CountRaceAny ?? [])
                        raceFlags |= (int)race;

                    return magnitudeDef.PerCount * _partyCountQuery(elementFlags, raceFlags, magnitudeDef.MatchAll);
                }

            case EMagnitudeKind.TeamMaxHealthScaled:
                return magnitudeDef.Flat + MathF.Floor((_teamMaxHealthQuery?.Invoke() ?? 0f) * magnitudeDef.Ratio);

            case EMagnitudeKind.PegColorCountScaled:
                {
                    if (_pegColorCountQuery is null ||
                        !Enum.TryParse<Marble.MarbleColor>(magnitudeDef.PegColor, ignoreCase: true, out var color))
                        return 0f;
                    var perGroup = magnitudeDef.PerGroup > 0
                        ? magnitudeDef.PerGroup
                        : magnitudeDef.Step > 0f ? Math.Max(1, (int)MathF.Round(magnitudeDef.Step)) : 5;
                    var groups = _pegColorCountQuery(color) / perGroup;
                    var raw = groups * magnitudeDef.ValuePerStep;
                    var cap = magnitudeDef.MaxValue > 0f ? magnitudeDef.MaxValue : magnitudeDef.Cap;
                    return cap > 0f ? MathF.Min(cap, raw) : raw;
                }

            case EMagnitudeKind.TeamMaxHealthStepScaled:
                {
                    var step = magnitudeDef.Step > 0f ? magnitudeDef.Step : 100f;
                    var teamMaxHp = _teamMaxHealthQuery?.Invoke() ?? 0f;
                    var steps = MathF.Floor(MathF.Max(0f, teamMaxHp) / step);
                    return steps * magnitudeDef.ValuePerStep;
                }

            case EMagnitudeKind.BuffStacksScaled:
                {
                    if (string.IsNullOrWhiteSpace(magnitudeDef.BuffId))
                        return 0f;

                    var stacks = 0;
                    if (magnitudeDef.TeamWide)
                    {
                        stacks = _teamBuffStacksQuery?.Invoke(magnitudeDef.BuffId) ?? 0;
                    }
                    else
                    {
                        foreach (var instance in Buffs.All)
                        {
                            if (!instance.IsDormant &&
                                string.Equals(instance.Def.Id, magnitudeDef.BuffId, StringComparison.Ordinal))
                            {
                                stacks += instance.Stacks;
                            }
                        }
                    }

                    var perGroup = magnitudeDef.PerGroup > 0
                        ? magnitudeDef.PerGroup
                        : magnitudeDef.Step > 0f ? Math.Max(1, (int)MathF.Round(magnitudeDef.Step)) : 1;
                    var groups = stacks / perGroup;
                    var unitValue = magnitudeDef.ValuePerStep != 0f ? magnitudeDef.ValuePerStep : magnitudeDef.ValuePerStack;
                    var raw = groups * unitValue;
                    var cap = magnitudeDef.MaxValue > 0f ? magnitudeDef.MaxValue : magnitudeDef.Cap;
                    return cap > 0f ? MathF.Min(cap, raw) : raw;
                }

            default:
                return 0f;
        }
    }

    public static CharacterBattleInstance? TryCreate(
        CharacterInstance source,
        GameDefinitionRegistry definitions,
        HostRng rng,
        out string? error,
        IReadOnlyDictionary<ERole, IReadOnlyList<string>>? roleCardPools = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(rng);

        var character = FromLoadout(source, definitions, out error, roleCardPools);
        character?._piles.ShuffleDrawPile(rng);
        return character;
    }

    internal static CharacterBattleInstance? FromLoadout(
        CharacterInstance source,
        GameDefinitionRegistry definitions,
        out string? error,
        IReadOnlyDictionary<ERole, IReadOnlyList<string>>? roleCardPools)
    {
        IReadOnlyList<string> roleCards = roleCardPools is not null &&
            roleCardPools.TryGetValue(source.Role, out var pool) && pool is not null
            ? pool
            : [];
        var deckCardIds = source.BuildDeckCardIds(roleCards);
        if (deckCardIds.Count == 0)
        {
            error = "当前角色没有可用卡组。";
            return null;
        }

        if (source.Definition is not null &&
            !CombatContentValidator.TryValidateActiveSkillChain(source.Definition, out var chainError))
        {
            error = chainError;
            return null;
        }

        var baseAttributes = source.ComputeAttributeMap(definitions, roleCards);
        var ascFactory = new CombatAscFactory();
        var asc = ascFactory.CreateCharacterAsc(definitions.Store.Attributes, baseAttributes);
        var drawPile = deckCardIds
            .Select((cardId, index) => new CardRuntimeEntry(cardId, $"{source.InstanceId}:card:{index}"))
            .ToList();

        error = null;
        return new CharacterBattleInstance(
            source.InstanceId,
            source.DefinitionId,
            baseAttributes,
            drawPile,
            asc,
            currentEnergy: Math.Clamp(
                (int)MathF.Round(asc.GetCurrentValue(AttributeIds.InitialEnergy)),
                0,
                Math.Max(0, (int)MathF.Round(asc.GetCurrentValue(AttributeIds.MaxEnergy)))),
            skillCounterCap: 0,
            activeSkillChain: SnapshotActiveSkillChain(source.Definition),
            element: source.Definition?.Element ?? EElement.None,
            race: source.Definition?.Race ?? ERace.None,
            cSkillId: source.Definition?.CSkillId);
    }

    /// <summary>
    /// 读取角色定义的主动链。内容校验（<see cref="CombatContentValidator"/>）已保证各档 cooldown ≥ 1，
    /// 这里仍对非法档位做兜底：跳过空 skillId，并把 cooldown 抬到至少 1 以保持累计阈值单调递增。
    /// </summary>
    private static IEnumerable<ActiveSkillTier> SnapshotActiveSkillChain(CharacterDto? definition)
    {
        if (definition is null)
            return [];

        return definition.ActiveSkillChain
            .Where(entry => !string.IsNullOrWhiteSpace(entry.SkillId))
            .Select(entry => new ActiveSkillTier(entry.SkillId, Math.Max(1, entry.Cooldown)))
            .ToArray();
    }


    #region 能量（当前能量 / 当前可用能量）

    public void RegenCurrentEnergy() => CurrentEnergy = Math.Min(CurrentEnergy + 1, MaxEnergy);

    public void ReduceCurrentEnergy(int amount)
    {
        CurrentEnergy = (int)Math.Max(0, (long)CurrentEnergy - Math.Max(0, amount));
        AvailableEnergy = (int)Math.Max(0, (long)AvailableEnergy - Math.Max(0, amount));
    }

    public void RefillAvailableEnergy() => AvailableEnergy = CurrentEnergy;

    public bool TryConsumeAvailableEnergy(int amount)
    {
        if (amount <= 0)
            return true;
        if (AvailableEnergy < amount)
            return false;
        AvailableEnergy -= amount;
        return true;
    }

    public void RefundAvailableEnergy(int amount)
    {
        if (amount <= 0)
            return;
        AvailableEnergy += amount;
    }

    public void GainAvailableEnergy(int amount)
    {
        if (amount <= 0)
            return;
        AvailableEnergy += amount;
    }

    #endregion

    #region 技能计数器（S）与主动链档位

    public void TickSkillCounter() => SkillCounter = Math.Min(SkillCounter + 1, SkillCounterCap);

    /// <summary>技能效果显式加 <c>S</c>（规格 §5.3 连发），上限仍为 <c>Cap</c>。</summary>
    public void GainSkillCounter(int amount)
    {
        if (amount <= 0)
            return;
        SkillCounter = Math.Min(SkillCounter + amount, SkillCounterCap);
    }

    /// <summary>释放第 k 档后扣除累计阈值 <c>T_k</c>；溢出资保留（规格 §5.3）。</summary>
    public void PaySkillCounter(int threshold)
    {
        if (threshold <= 0)
            return;
        SkillCounter = Math.Max(0, SkillCounter - threshold);
    }

    /// <summary>累计阈值 <c>T_k = C_0 + … + C_k</c>；k 越界返回 0。</summary>
    public int GetTierThreshold(int tierIndex)
    {
        if (tierIndex < 0 || tierIndex >= _activeSkillChain.Length)
            return 0;

        var threshold = 0;
        for (var i = 0; i <= tierIndex; i++)
            threshold += _activeSkillChain[i].Cooldown;
        return threshold;
    }

    /// <summary>
    /// 当前 <c>S</c> 达标的最高档（规格 §5.3，玩家不可故意降档）；不可释放时返回 <c>-1</c>。
    /// </summary>
    public int ResolveCastableTier()
    {
        var resolved = -1;
        var threshold = 0;
        for (var i = 0; i < _activeSkillChain.Length; i++)
        {
            threshold += _activeSkillChain[i].Cooldown;
            if (SkillCounter < threshold)
                break;
            resolved = i;
        }

        return resolved;
    }

    #endregion

    #region 抽牌数量修正与洗牌抽牌

    /// <summary>投放一次抽牌数量修正（正=增益，负=减益）。修正在本玩家阶段的抽牌步骤后失效。</summary>
    public void AddDrawModifier(int delta)
    {
        if (delta != 0)
            _drawModifiers.Add(delta);
    }

    /// <summary>下次抽牌的额外张数，与普通抽牌修正及其他额外张数累加。</summary>
    public void AddExtraDrawModifier(int amount)
    {
        if (amount > 0)
            _extraDrawCount = (int)Math.Min(int.MaxValue, (long)_extraDrawCount + amount);
    }

    public void ClearDrawModifiers()
    {
        _drawModifiers.Clear();
        _extraDrawCount = 0;
    }

    /// <summary>规格 §4.2：<c>max(0, 1 + 最大增益 − 最大减益 + 额外张数之和)</c>。</summary>
    public int ComputeDrawCount()
    {
        var largestBonus = 0;
        var largestPenalty = 0L;
        foreach (var modifier in _drawModifiers)
        {
            if (modifier > largestBonus)
                largestBonus = modifier;
            else if (-(long)modifier > largestPenalty)
                largestPenalty = -(long)modifier;
        }

        return (int)Math.Clamp(1L + largestBonus - largestPenalty + _extraDrawCount, 0, int.MaxValue);
    }


    /// <summary>
    /// 抽牌堆为空时洗回弃牌堆，直到抽够、手牌已满或无牌可抽。
    /// </summary>
    /// <returns>实际抽到的张数。</returns>
    public int DrawWithReshuffle(int count, HostRng rng)
    {
        ArgumentNullException.ThrowIfNull(rng);
        return _piles.Draw(count, rng, requiredOwner: _ownerIndex);
    }

    #endregion

    internal void BeginResolvingCard(HandSlot slot)
    {
        _resolvingCard = new CardRuntimeEntry(slot.CardId!, slot.RuntimeInstanceId!, _ownerIndex);
        slot.ClearCard();
    }

    internal void FinishResolvingCard()
    {
        if (_resolvingCard is { } card)
            _piles.Discard(card);
        _resolvingCard = null;
    }

    /// <summary>
    /// 规格 §2.1：卡牌结算完毕（含空放）后从手牌槽移入弃牌堆并空出槽位。
    /// </summary>
    /// <returns>找到并移动了对应手牌时返回 <c>true</c>。</returns>
    public bool MoveHandCardToGraveyard(string runtimeInstanceId)
    {
        if (string.IsNullOrWhiteSpace(runtimeInstanceId))
            return false;

        foreach (var slot in _handSlots)
        {
            if (slot.IsEmpty || slot.CardId is null ||
                !string.Equals(slot.RuntimeInstanceId, runtimeInstanceId, StringComparison.Ordinal))
            {
                continue;
            }

            _piles.Discard(new CardRuntimeEntry(slot.CardId, runtimeInstanceId, _ownerIndex));
            slot.ClearCard();
            return true;
        }

        return false;
    }

    public void MoveTopDrawToGraveyard() => _piles.DiscardTop();

    public int DrawCards(int count) => _piles.Draw(count, rng: null, requiredOwner: _ownerIndex);

    /// <summary>从该角色的手牌中随机弃置最多指定张数。</summary>
    /// <remarks>
    /// 传入 <paramref name="simulation"/> 时，被弃置的 [跃迁]（<c>kw.leap</c>）卡牌在全部弃牌移除完毕后
    /// 免费自动打出（与 <c>SkillActionExecutor.DiscardFromPool</c> 同口径）；不传时仅弃置。
    /// </remarks>
    public int DiscardRandomCards(int count, HostRng rng, Runtime.CombatSimulation? simulation = null)
    {
        ArgumentNullException.ThrowIfNull(rng);
        if (count <= 0)
            return 0;

        var discarded = 0;
        var leapPlays = simulation is null ? null : new List<(string CardId, int SlotIndex, string? RuntimeInstanceId)>();
        while (discarded < count)
        {
            var occupied = CollectOccupiedSlots();
            if (occupied.Count == 0)
                break;

            var pick = occupied[rng.NextInt(0, occupied.Count)];
            if (leapPlays is not null)
                leapPlays.Add((pick.CardId!, pick.SlotIndex, pick.RuntimeInstanceId));
            _piles.Discard(new CardRuntimeEntry(pick.CardId!, pick.RuntimeInstanceId!, _ownerIndex));
            pick.ClearCard();
            discarded++;
        }

        if (simulation is not null && leapPlays is not null)
        {
            foreach (var play in leapPlays)
            {
                if (simulation.Definitions.Store.TryGetCard(play.CardId, out var card) &&
                    KemoCard.Mod.Combat.Effects.SkillActionExecutor.IsLeapCard(card))
                {
                    simulation.EnqueueLeapPlay(_ownerIndex, card, play.SlotIndex, play.RuntimeInstanceId);
                }
                else if (play.RuntimeInstanceId is not null)
                {
                    simulation.TakeMirror(play.RuntimeInstanceId);
                }
            }
            simulation.FlushLeapPlays();
        }

        return discarded;
    }

    /// <summary>
    /// 规格 §4.6 显式随机 ActiveSkill 通道：从全部非空手牌均匀随机选一张，返回被弃槽位；池空返回 <c>null</c>。
    /// </summary>
    public HandSlot? PickRandomOccupiedSlot(HostRng rng)
    {
        ArgumentNullException.ThrowIfNull(rng);
        var occupied = new List<HandSlot>();
        foreach (var slot in _handSlots)
        {
            if (!slot.IsEmpty)
                occupied.Add(slot);
        }

        if (occupied.Count == 0)
            return null;

        return occupied[rng.NextInt(0, occupied.Count)];
    }

    private List<HandSlot> CollectOccupiedSlots()
    {
        var occupied = new List<HandSlot>();
        foreach (var slot in _handSlots)
        {
            if (!slot.IsEmpty)
                occupied.Add(slot);
        }

        return occupied;
    }

    private int ReadAscEnergy(string attributeId) =>
        Math.Max(0, (int)MathF.Round(Asc.GetCurrentValue(attributeId)));

    internal static CharacterBattleInstance CreateForTests(
        string definitionId,
        IReadOnlyDictionary<string, float> baseAttributes,
        IEnumerable<CardRuntimeEntry>? drawPile = null,
        int skillCounterCap = 0,
        IReadOnlyList<ActiveSkillChainEntryDto>? activeSkillChain = null,
        EElement element = EElement.None,
        ERace race = ERace.None,
        string? cSkillId = null)
    {
        ArgumentNullException.ThrowIfNull(baseAttributes);
        var copiedAttributes = new Dictionary<string, float>(baseAttributes, StringComparer.Ordinal);
        var asc = new CombatAscFactory().CreateCharacterAsc(
            new Dictionary<string, AttributeDefDto>(StringComparer.Ordinal),
            copiedAttributes);
        var initialEnergy = copiedAttributes.TryGetValue(AttributeIds.InitialEnergy, out var initial)
            ? (int)MathF.Round(initial)
            : 0;
        var energyCap = copiedAttributes.TryGetValue(AttributeIds.MaxEnergy, out var maxEnergy)
            ? (int)MathF.Round(maxEnergy)
            : 0;

        return new CharacterBattleInstance(
            sourceInstanceId: Guid.NewGuid().ToString("N"),
            definitionId,
            copiedAttributes,
            drawPile: drawPile ?? [],
            asc: asc,
            currentEnergy: Math.Clamp(initialEnergy, 0, Math.Max(0, energyCap)),
            skillCounterCap: skillCounterCap,
            activeSkillChain: SnapshotActiveSkillChain(new CharacterDto
            {
                Id = definitionId,
                ActiveSkillChain = [.. activeSkillChain ?? []],
            }),
            element: element,
            race: race,
            cSkillId: cSkillId);
    }

    internal static CharacterBattleInstance CreateForTests(
        string definitionId,
        CharacterAttributes baseAttributes,
        IEnumerable<CardRuntimeEntry>? drawPile = null,
        int skillCounterCap = 0,
        IReadOnlyList<ActiveSkillChainEntryDto>? activeSkillChain = null) =>
        CreateForTests(definitionId, baseAttributes.Values, drawPile, skillCounterCap, activeSkillChain);
}