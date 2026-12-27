using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Mvc;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Def;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Run.Events;
using KemoCard.Mod.Run.Ui;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Run.Adventure;

namespace KemoCard.Mod.Run;

public sealed partial class RunMod : BaseMod
{
    /// <summary>
    /// 本功能 Mod 的 id。静态的界面声明需要它，故提为常量并传给 <see cref="BaseMod.ModId"/>，避免两处漂移。
    /// </summary>
    public const string FeatureId = "run";

    private readonly List<CharacterInstance> _characterPool = [];
    private readonly Dictionary<ERole, List<string>> _roleCardPools = new();
    private readonly HashSet<string> _cardCollection = new(StringComparer.Ordinal);
    private readonly List<BattleRecordDto> _battleHistory = [];
    private readonly List<RunSharedModifierDto> _sharedModifiers = [];

    /// <summary><see cref="Phase"/> 的存储；变化时广播 <c>RunPhaseChanged</c>。</summary>
    private ERunPhase _phase = ERunPhase.Event;

    public RunMod() : base(FeatureId)
    {
        RunId = Guid.NewGuid().ToString("N");
        CurrentRing = 1;
        MaxRing = RunConstants.DefaultMaxRings;
    }

    public string RunId { get; set; } = "";
    public string StoryId { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public int CurrentRing { get; set; }
    public int MaxRing { get; set; }

    /// <summary>
    /// 当前流程阶段。写入且**真的发生变化**时广播 <see cref="RunPhaseChangedPayload"/>。
    /// </summary>
    /// <remarks>
    /// <para><b>只读外露：</b>正常流程只能经 <see cref="RunController"/> 的流程命令
    /// （<c>EnterExploration</c> / <c>StartBattle</c> / <c>EndBattle</c> / <c>NextRing</c> / <c>AbandonRun</c>）
    /// 迁移阶段，避免调用点各自写 <c>Phase = ...</c> 绕过前置校验。调试与读档恢复分别走
    /// <c>ForceSetPhase</c> 和 <see cref="RestoreFrom"/>。</para>
    /// <para>此前 <c>Phase</c> 是裸自动属性、事件表里的 <c>RunPhaseChanged</c> 全仓无人发送也无人订阅，
    /// 于是 <c>RunMainWin</c> 只在 <c>OnOpen</c> 刷过一次视图：调试面板开战后，相位标签仍停在旧阶段、
    /// 右上角充能球面板也不出现——「进了战斗但界面毫无变化」，看上去就像进不去战斗。</para>
    /// <para>比较后再广播：重复赋值同一阶段不应产生多余事件。</para>
    /// </remarks>
    public ERunPhase Phase
    {
        get => _phase;
        internal set
        {
            if (_phase == value)
            {
                return;
            }

            var previous = _phase;
            _phase = value;
            NotifyRunPhaseChanged(new RunPhaseChangedPayload
            {
                PreviousPhase = previous,
                CurrentPhase = value,
            });
        }
    }

    public int RunSeed { get; set; }

    /// <summary>本局已勾选“弹珠提前结束提示不再提醒”。随 Run 存档保存，开新局 / 换档重置。</summary>
    public bool MarbleEndPromptSuppressed { get; set; }

    public IReadOnlyList<CharacterInstance> CharacterPool => _characterPool;
    /// <summary>已获得卡牌总集（升级链判定/调试展示用）；按定位的实际存放见 <see cref="GetRoleCardPool"/>。</summary>
    public IReadOnlySet<string> CardCollection => _cardCollection;
    public int SharedGold { get; set; }
    public CombatItemInventory Items { get; } = new();
    public RunMapState? Map { get; set; }
    public HashSet<string> ReservedEventIds { get; } = new(StringComparer.Ordinal);
    public HashSet<string> ExperiencedBattles { get; } = new(StringComparer.Ordinal);
    public IReadOnlyList<RunSharedModifierDto> SharedModifiers => _sharedModifiers;

    public IReadOnlyList<BattleRecordDto> BattleHistory => _battleHistory;

    public PlayerRunState[] PlayerStates { get; } = Enumerable.Range(0, RunConstants.SlotCount)
        .Select(_ => new PlayerRunState())
        .ToArray();

    public CharacterInstance?[] ActiveParty => PlayerStates.Select(ps => ps.ActiveCharacter).ToArray();

    public void AddToCharacterPool(CharacterInstance character)
    {
        ArgumentNullException.ThrowIfNull(character);
        _characterPool.Add(character);
    }

    public bool RemoveFromCharacterPool(string instanceId)
    {
        var index = _characterPool.FindIndex(c => c.InstanceId == instanceId);
        if (index < 0)
            return false;

        var removed = _characterPool[index];
        _characterPool.RemoveAt(index);
        // 被移出角色池的上阵角色必须同步清槽并广播下阵事件，否则界面仍保留悬空槽位引用。
        for (var slot = 0; slot < RunConstants.SlotCount; slot++)
        {
            if (!ReferenceEquals(PlayerStates[slot].ActiveCharacter, removed))
                continue;
            PlayerStates[slot].SetActiveCharacter(null);
            NotifyRunCharacterAssigned(new RunCharacterAssignedPayload
            {
                SlotIndex = slot,
                PreviousInstanceId = instanceId,
                CurrentInstanceId = null,
            });
        }

        return true;
    }

    public bool CanUseCard(string cardId)
    {
        return _cardCollection.Contains(cardId);
    }

    /// <summary>按定位读取已获得卡牌（不含角色自带初始卡）；进入战斗时合并进同定位角色卡组。</summary>
    public IReadOnlyList<string> GetRoleCardPool(ERole role) =>
        _roleCardPools.TryGetValue(role, out var cards) ? cards : [];

    /// <summary>战斗构建用的角色卡池快照。</summary>
    public IReadOnlyDictionary<ERole, IReadOnlyList<string>> SnapshotRoleCardPools() =>
        _roleCardPools.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<string>)pair.Value.ToArray(),
            EqualityComparer<ERole>.Default);

    public void AddCard(string cardId, ERole role)
    {
        if (string.IsNullOrWhiteSpace(cardId) || !_cardCollection.Add(cardId))
            return;

        if (!_roleCardPools.TryGetValue(role, out var cards))
        {
            cards = [];
            _roleCardPools[role] = cards;
        }
        cards.Add(cardId);
    }

    public bool RemoveCard(string cardId)
    {
        if (!_cardCollection.Remove(cardId))
            return false;

        foreach (var cards in _roleCardPools.Values)
            cards.Remove(cardId);
        return true;
    }

    /// <summary>至少上阵一名角色即可进入战斗（允许其余槽位为空）。</summary>
    public bool ValidateParty()
    {
        return PlayerStates.Any(state => state.ActiveCharacter is not null);
    }

    public void AddBattleRecord(BattleRecordDto record)
    {
        _battleHistory.Add(record);
    }

    public void AddSharedModifier(RunSharedModifierDto modifier)
    {
        ArgumentNullException.ThrowIfNull(modifier);
        if (string.IsNullOrWhiteSpace(modifier.SkillId))
            throw new ArgumentException("共享修饰 SkillId 不能为空。", nameof(modifier));

        _sharedModifiers.Add(CloneSharedModifier(modifier));
    }

    public void ClearSharedModifiers() => _sharedModifiers.Clear();

    /// <summary>不可逆胜利结算：消耗型修饰（Charges ≥ 1）减 1 并在归零后移除；常驻修饰（≤ 0）保持不变。</summary>
    internal void ConsumeSharedModifiersOnVictory()
    {
        for (var i = _sharedModifiers.Count - 1; i >= 0; i--)
        {
            var current = _sharedModifiers[i];
            if (current.Charges <= 0)
                continue;

            var remaining = current.Charges - 1;
            if (remaining < 1)
                _sharedModifiers.RemoveAt(i);
            else
                _sharedModifiers[i] = current with { Charges = remaining };
        }
    }

    private static RunSharedModifierDto CloneSharedModifier(RunSharedModifierDto modifier) => new()
    {
        SkillId = modifier.SkillId,
        Params = modifier.Params is null
            ? null
            : new Dictionary<string, object>(modifier.Params, StringComparer.Ordinal),
        Charges = modifier.Charges,
    };

    /// <summary>
    /// 声明式注册 run 模块所有 UI。
    /// </summary>
    /// <remarks>
    /// 决策 1：<c>RunMain</c> 生命周期与 Run 会话一致（<c>CacheTime = 0</c>，关闭即销毁），
    /// 避免 Run 结束后残留旧会话的界面实例；<c>StorySelect</c> 是从菜单反复进出的短生命周期弹窗，保留缓存。
    /// <c>RunDebug</c> 是开发期工具，固定挂在 <see cref="EUILayer.Debug"/> 顶层且不留缓存
    /// （每次打开都要重新读一遍当前 Run 状态）。
    /// </remarks>
    public static IEnumerable<UIRegistration> GetUIRegistrations()
    {
        yield return UIRegistration.Dialog(FeatureId, RunUiIds.StorySelect, "Src/mod/run/Ui");
        yield return UIRegistration.Dialog(FeatureId, RunUiIds.Consumable, "Src/mod/run/Ui/Items")
            with
        { OpenOpt = new UIOpenOpt { CacheTime = 0 } };
        yield return UIRegistration.Dialog(FeatureId, RunUiIds.NodeDialog, "Src/mod/run/Ui")
            with
        { OpenOpt = new UIOpenOpt { CacheTime = 0 } };
        yield return UIRegistration.Window(FeatureId, RunUiIds.RunMain, "Src/mod/run/Ui")
            with
        { OpenOpt = new UIOpenOpt { CacheTime = 0 } };

        yield return UIRegistration.Dialog(FeatureId, RunUiIds.RunDebug, "Src/mod/run/Ui")
            with
        { OpenOpt = new UIOpenOpt { Layer = EUILayer.Debug, CacheTime = 0 } };

        // 队伍编辑：每次打开都要重读当前 Run 状态（槽位/角色池/卡组都可能在别处变化）。
        yield return UIRegistration.Dialog(FeatureId, RunUiIds.TeamEdit, "Src/mod/run/Ui")
            with
        { OpenOpt = new UIOpenOpt { CacheTime = 0 } };
        yield return UIRegistration.Dialog(FeatureId, RunUiIds.DeckOverview, "Src/mod/run/Ui")
            with { OpenOpt = new UIOpenOpt { CacheTime = 0 } };
        yield return UIRegistration.Dialog(FeatureId, RunUiIds.CharacterDeck, "Src/mod/run/Ui")
            with
        { OpenOpt = new UIOpenOpt { CacheTime = 0 } };

        // ESC 系统菜单：每次打开都重读当前阶段（战斗中要禁用"保存并退出"），因此不留缓存。
        yield return UIRegistration.Dialog(FeatureId, RunUiIds.PauseMenu, "Src/mod/run/Ui")
            with
        { OpenOpt = new UIOpenOpt { CacheTime = 0 } };

        // 战斗界面：随一场战斗存亡（敌人节点按当场战斗动态生成），关闭即销毁。
        yield return UIRegistration.Window(FeatureId, RunUiIds.Combat, "Src/mod/run/Ui/Combat")
            with
        { OpenOpt = new UIOpenOpt { CacheTime = 0 } };

        // 战斗日志浮层：每次打开都重新读取当前模拟器的日志与统计。
        yield return UIRegistration.Dialog(FeatureId, RunUiIds.CombatLog, "Src/mod/run/Ui/Combat")
            with
        { OpenOpt = new UIOpenOpt { CacheTime = 0 } };
    }

    public RunDto ToDto()
    {
        var characterPoolDtos = _characterPool.Select(c => new CharacterPoolEntryDto
        {
            DefinitionId = c.DefinitionId,
            InstanceId = c.InstanceId,
            DefinitionCardIds = c.Definition?.Cards.ToList() ?? [],
            Stars = c.Stars,
        }).ToList();

        var playerStateDtos = new List<PlayerRunStateDto>();
        for (var i = 0; i < RunConstants.SlotCount; i++)
        {
            var state = PlayerStates[i];
            var dto = state.ToDto();
            if (state.ActiveCharacter != null)
            {
                var poolIndex = _characterPool.IndexOf(state.ActiveCharacter);
                dto = dto with { ActiveCharacterIndex = poolIndex >= 0 ? poolIndex : null };
            }
            playerStateDtos.Add(dto);
        }

        return new RunDto
        {
            RunId = RunId,
            StoryId = StoryId,
            SchemaVersion = RunDto.CurrentSchemaVersion,
            CreatedAt = CreatedAt == default ? DateTime.UtcNow : CreatedAt,
            UpdatedAt = DateTime.UtcNow,
            CurrentRing = CurrentRing,
            MaxRing = MaxRing,
            Phase = Phase,
            RunSeed = RunSeed,
            MarbleEndPromptSuppressed = MarbleEndPromptSuppressed,
            CharacterPool = characterPoolDtos,
            CardPools = _roleCardPools
                .Where(pair => pair.Value.Count > 0)
                .OrderBy(pair => pair.Key)
                .Select(pair => new RoleCardPoolDto { Role = pair.Key, CardIds = pair.Value.ToList() })
                .ToList(),
            SharedGold = SharedGold,
            Relics = Items.Relics.ToList(),
            Consumables = Items.Consumables.ToList(),
            Map = Map?.Copy(),
            ReservedEventIds = ReservedEventIds.ToList(),
            SharedModifiers = _sharedModifiers.Select(CloneSharedModifier).ToList(),
            ExperiencedBattles = ExperiencedBattles.ToList(),
            PlayerStates = playerStateDtos,
            BattleHistory = _battleHistory.ToList(),
        };
    }

    public void RestoreFrom(
        RunDto dto,
        IReadOnlyDictionary<string, CharacterInstance>? instanceLookup = null,
        Func<string, CharacterDto?>? definitionResolver = null)
    {
        ArgumentNullException.ThrowIfNull(dto);

        RunId = dto.RunId;
        StoryId = dto.StoryId;
        CreatedAt = dto.CreatedAt == default ? DateTime.UtcNow : dto.CreatedAt;
        CurrentRing = dto.CurrentRing;
        MaxRing = dto.MaxRing;
        RunSeed = dto.RunSeed;
        MarbleEndPromptSuppressed = dto.MarbleEndPromptSuppressed;
        SharedGold = dto.SharedGold;
        Items.Restore(dto.Relics, dto.Consumables);
        Map = dto.Map?.Copy();
        ReservedEventIds.Clear();
        ReservedEventIds.UnionWith(dto.ReservedEventIds ?? []);
        ExperiencedBattles.Clear();
        ExperiencedBattles.UnionWith(dto.ExperiencedBattles ?? []);
        _sharedModifiers.Clear();
        foreach (var modifier in dto.SharedModifiers ?? [])
            _sharedModifiers.Add(CloneSharedModifier(modifier));

        _cardCollection.Clear();
        _roleCardPools.Clear();
        foreach (var pool in dto.CardPools ?? [])
        {
            if (pool?.CardIds is null)
                continue;
            foreach (var cardId in pool.CardIds)
            {
                if (string.IsNullOrWhiteSpace(cardId) || !_cardCollection.Add(cardId))
                    continue;
                if (!_roleCardPools.TryGetValue(pool.Role, out var cards))
                {
                    cards = [];
                    _roleCardPools[pool.Role] = cards;
                }
                cards.Add(cardId);
            }
        }

        _characterPool.Clear();
        instanceLookup ??= new Dictionary<string, CharacterInstance>(StringComparer.Ordinal);
        foreach (var entry in dto.CharacterPool ?? [])
        {
            if (instanceLookup.TryGetValue(entry.InstanceId, out var existing))
            {
                existing.RestoreStars(entry.Stars);
                _characterPool.Add(existing);
                continue;
            }

            // 存档只记录 definitionId / definitionCardIds，重新取回完整定义才能保住
            // 显示名、元素、种族、能量与被动（否则读档后角色在界面上是"无名无元素"的空壳，
            // 角色级能量保底也会丢失）。取不到定义时才回落到存档内的最小快照。
            var definition = definitionResolver?.Invoke(entry.DefinitionId)
                ?? new CharacterDto { Id = entry.DefinitionId, Cards = entry.DefinitionCardIds };
            var instance = new CharacterInstance(definition, entry.InstanceId);
            instance.RestoreStars(entry.Stars);
            _characterPool.Add(instance);
        }

        _battleHistory.Clear();
        if (dto.BattleHistory is not null)
            _battleHistory.AddRange(dto.BattleHistory);

        var playerStates = dto.PlayerStates ?? [];
        for (var i = 0; i < RunConstants.SlotCount; i++)
        {
            var state = PlayerStates[i];
            state.Modifiers.Clear();
            state.EventFlags.Clear();
            state.SetActiveCharacter(null);
            if (i >= playerStates.Count)
                continue;

            var stateDto = playerStates[i];
            state.Modifiers.AddRange(stateDto.Modifiers);
            foreach (var (k, v) in stateDto.EventFlags)
                state.EventFlags[k] = v;

            if (stateDto.ActiveCharacterIndex.HasValue
                && stateDto.ActiveCharacterIndex.Value >= 0
                && stateDto.ActiveCharacterIndex.Value < _characterPool.Count)
            {
                state.SetActiveCharacter(_characterPool[stateDto.ActiveCharacterIndex.Value]);
            }
        }

        // Phase 必须最后写：setter 会广播 RunPhaseChanged，订阅方（RunMainWin 等）在回调里直接读
        // 背包 / 金币 / 角色。若先写 Phase 再恢复 Items，战败回滚的广播会读到"战斗中使用过消耗品"
        // 的半恢复状态。EndBattle 回滚时会把快照阶段归一为 Event，因此这里只广播一次最终阶段。
        Phase = dto.Phase;
    }
}
