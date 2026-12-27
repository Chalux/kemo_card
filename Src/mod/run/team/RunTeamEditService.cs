using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Combat;

namespace KemoCard.Mod.Run.Team;

/// <summary>队伍编辑的服务层结果：<see cref="MessageKey"/> 是本地化键，界面负责翻译与展示。</summary>
public readonly record struct TeamEditResult(bool Ok, string MessageKey)
{
    public static TeamEditResult Success(string messageKey = "UI_TEAM_OK") => new(true, messageKey);

    public static TeamEditResult Failure(string messageKey) => new(false, messageKey);
}

/// <summary>槽位视图（当前上阵角色；空槽为 null）。</summary>
public readonly record struct TeamSlotView(
    int SlotIndex,
    string? InstanceId,
    string? CharacterId,
    string? DisplayNameId,
    int DeckSize,
    int Stars = 0);

/// <summary>角色池条目视图：<see cref="AssignedSlotIndex"/> 非 null 表示已在其它槽上阵。</summary>
public readonly record struct TeamPoolEntryView(
    string InstanceId,
    string CharacterId,
    string DisplayNameId,
    int? AssignedSlotIndex,
    int DeckSize,
    int Stars = 0);

/// <summary>队伍编辑 / 只读卡组界面的被动展示项。</summary>
public readonly record struct TeamPassiveView(
    string DescId,
    int RequiredStars,
    bool Unlocked);

/// <summary>角色的只读卡组视图（初始专属卡 + 同定位已获得卡池的合并结果）。</summary>
public sealed record CharacterDeckView(
    string InstanceId,
    IReadOnlyList<string> CardIds);

public readonly record struct DeckOverviewEntry(string CardId, CharacterInstance? Owner);

/// <summary>
/// 队伍编辑的语义层（刻意不依赖 Godot）：槽位/角色池视图、上阵与下阵、
/// 只读卡组/属性预览，以及"何时允许编队"的门闩。玩家不再手动编辑卡组，
/// 获得卡牌按定位进入卡池，进入战斗时自动合并进对应定位角色的卡组。
/// </summary>
/// <remarks>
/// 规则要点：
/// <list type="bullet">
/// <item>战斗中（<see cref="ERunPhase.Battle"/> / <see cref="ERunPhase.BattleEnd"/>）与已结束禁止编辑队伍；</item>
/// <item>角色定义池内实例唯一：把已在其它槽上阵的角色迁到当前槽时，原槽自动清空（同一实例不占多槽）；</item>
/// <item>任何写操作都会置 <see cref="IsDirty"/>，由界面在关闭时统一保存。</item>
/// </list>
/// </remarks>
public sealed class RunTeamEditService
{
    private readonly RunController _run;
    private readonly GameDefinitionRegistry _registry;

    public RunTeamEditService(RunController run, GameDefinitionRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(registry);
        _run = run;
        _registry = registry;
    }

    /// <summary>本次编辑会话是否有未保存的改动（界面在关闭时据此决定是否落盘）。</summary>
    public bool IsDirty { get; private set; }

    /// <summary>内容定义只读仓库（供主动技/卡牌文案展开公式占位符）。</summary>
    public GameDefinitionStore DefinitionStore => _registry.Store;

    /// <summary>是否允许编辑队伍（战斗中与结束后禁止）。</summary>
    public bool CanEdit => _run.CanEditTeam;

    /// <summary>禁止编辑时的本地化键（允许编辑时为 null）。</summary>
    public string? EditBlockReasonKey =>
        CanEdit ? null : "UI_TEAM_EDIT_BLOCKED";

    #region 视图

    public IReadOnlyList<TeamSlotView> GetSlots()
    {
        var states = _run.State.PlayerStates;
        var slots = new List<TeamSlotView>(RunConstants.SlotCount);
        for (var i = 0; i < RunConstants.SlotCount; i++)
        {
            var character = states[i].ActiveCharacter;
            slots.Add(character is null
                ? new TeamSlotView(i, null, null, null, 0)
                : new TeamSlotView(
                    i,
                    character.InstanceId,
                    character.DefinitionId,
                    character.Definition?.DisplayNameId,
                    GetDeckSize(character),
                    character.Stars));
        }

        return slots;
    }

    /// <summary>角色池全量条目（含已被其它槽上阵的角色，用 <c>AssignedSlotIndex</c> 标记）。</summary>
    public IReadOnlyList<TeamPoolEntryView> GetPoolEntries()
    {
        var pool = _run.State.CharacterPool;
        var entries = new List<TeamPoolEntryView>(pool.Count);
        foreach (var character in pool)
        {
            entries.Add(new TeamPoolEntryView(
                character.InstanceId,
                character.DefinitionId,
                character.Definition?.DisplayNameId ?? string.Empty,
                FindAssignedSlot(character.InstanceId),
                GetDeckSize(character),
                character.Stars));
        }

        return entries;
    }

    public TeamPoolEntryView? FindPoolEntry(string instanceId)
    {
        foreach (var entry in GetPoolEntries())
        {
            if (string.Equals(entry.InstanceId, instanceId, StringComparison.Ordinal))
                return entry;
        }

        return null;
    }

    /// <summary>只读卡组视图：角色初始专属卡 + 与角色同定位的已获得卡池。</summary>
    public CharacterDeckView? GetDeck(string instanceId)
    {
        if (FindCharacter(instanceId) is not { } character)
            return null;
        return new CharacterDeckView(instanceId, GetDeckCardIds(character));
    }

    /// <summary>角色进入战斗时实际使用的卡组（合并同定位卡池，去重）。</summary>
    public IReadOnlyList<string> GetDeckCardIds(string instanceId) =>
        FindCharacter(instanceId) is { } character ? GetDeckCardIds(character) : [];

    public Dictionary<string, float> ComputeAttributeMap(string instanceId)
    {
        if (FindCharacter(instanceId) is not { } character)
            return new Dictionary<string, float>(StringComparer.Ordinal);
        return character.ComputeAttributeMap(_registry, _run.State.GetRoleCardPool(character.Role));
    }

    /// <summary>按角色池顺序列出专属卡，再按定位列出获得的卡，每个共享池只展示一次。</summary>
    public IReadOnlyList<DeckOverviewEntry> GetDeckOverview()
    {
        var entries = new List<DeckOverviewEntry>();
        foreach (var character in _run.State.CharacterPool)
        {
            foreach (var cardId in character.StarterCardIds)
                entries.Add(new(cardId, character));
        }

        foreach (var pool in _run.State.SnapshotRoleCardPools().OrderBy(pair => pair.Key))
        {
            foreach (var cardId in pool.Value)
                entries.Add(new(cardId, null));
        }

        return entries;
    }

    public CardDto? GetCard(string cardId) =>
        _registry.Store.TryGetCard(cardId, out var card) ? card : null;

    /// <summary>技能定义读取（主动技展示用；界面不直接访问内容注册表）。</summary>
    public SkillDto? GetSkill(string skillId) =>
        _registry.Store.TryGetSkill(skillId, out var skill) ? skill : null;

    public CharacterInstance? FindCharacter(string instanceId) =>
        _run.State.CharacterPool.FirstOrDefault(character =>
            string.Equals(character.InstanceId, instanceId, StringComparison.Ordinal));

    /// <summary>按角色定义顺序列出出战被动的描述键。</summary>
    public IReadOnlyList<string> GetPassives(string instanceId)
    {
        if (FindCharacter(instanceId) is not { Definition: { } definition })
        {
            return [];
        }

        return
        [
            .. definition.Passives.Select(passive => _registry.Store.TryGetBuff(passive.BuffId, out var buff) ? buff.DescId : ""),
        ];
    }

    /// <summary>按角色定义顺序列出出战被动视图（含星级门槛与当前解锁状态）。</summary>
    public IReadOnlyList<TeamPassiveView> GetPassiveViews(string instanceId)
    {
        if (FindCharacter(instanceId) is not { Definition: { } definition } character)
        {
            return [];
        }

        return
        [
            .. definition.Passives.Select(passive => new TeamPassiveView(
                _registry.Store.TryGetBuff(passive.BuffId, out var buff) ? buff.DescId : "",
                passive.RequiredStars,
                character.IsPassiveUnlocked(passive))),
        ];
    }

    /// <summary>将被动视图格式化为带星级前缀与锁定样式的 BBCode 文本。</summary>
    public static string FormatPassiveText(TeamPassiveView passive, Func<string, string> translate)
    {
        ArgumentNullException.ThrowIfNull(translate);
        if (string.IsNullOrWhiteSpace(passive.DescId))
            return "";

        var desc = translate(passive.DescId);
        var line = passive.RequiredStars > 0
            ? $"{string.Format(translate("UI_CHARACTER_PASSIVE_STAR_PREFIX"), passive.RequiredStars)} {desc}"
            : desc;
        return passive.Unlocked
            ? line
            : $"[color=#888888]{line}{translate("UI_CHARACTER_PASSIVE_LOCKED_SUFFIX")}[/color]";
    }

    #endregion

    #region 上阵 / 下阵

    /// <summary>
    /// 把角色池中的实例上阵到指定槽位；若它已在其它槽上阵，原槽自动清空（自动迁移）。
    /// </summary>
    public TeamEditResult AssignToSlot(int slotIndex, string instanceId)
    {
        if (!CanEdit)
            return TeamEditResult.Failure("UI_TEAM_EDIT_BLOCKED");
        if (slotIndex < 0 || slotIndex >= RunConstants.SlotCount)
            return TeamEditResult.Failure("UI_TEAM_SLOT_INVALID");

        var character = FindCharacter(instanceId);
        if (character is null)
            return TeamEditResult.Failure("UI_TEAM_CHARACTER_MISSING");

        var currentSlot = FindAssignedSlot(instanceId);
        if (currentSlot == slotIndex)
            return TeamEditResult.Success("UI_TEAM_ALREADY_DEPLOYED");

        var poolIndex = _run.State.CharacterPool.ToList().FindIndex(candidate =>
            string.Equals(candidate.InstanceId, instanceId, StringComparison.Ordinal));
        if (poolIndex < 0 || !_run.SetActiveCharacter(slotIndex, poolIndex))
            return TeamEditResult.Failure("UI_TEAM_DEPLOY_FAILED");

        IsDirty = true;
        return TeamEditResult.Success("UI_TEAM_DEPLOYED");
    }

    /// <summary>清空指定槽位（允许空槽；开战前由 <c>ValidateParty</c> 校验至少有一名上阵角色）。</summary>
    public TeamEditResult UnassignSlot(int slotIndex)
    {
        if (!CanEdit)
            return TeamEditResult.Failure("UI_TEAM_EDIT_BLOCKED");
        if (slotIndex < 0 || slotIndex >= RunConstants.SlotCount)
            return TeamEditResult.Failure("UI_TEAM_SLOT_INVALID");
        if (_run.State.PlayerStates[slotIndex].ActiveCharacter is null)
            return TeamEditResult.Success("UI_TEAM_SLOT_ALREADY_EMPTY");
        if (!_run.UnsetActiveCharacter(slotIndex))
            return TeamEditResult.Failure("UI_TEAM_DEPLOY_FAILED");

        IsDirty = true;
        return TeamEditResult.Success("UI_TEAM_UNASSIGNED");
    }

    #endregion


    #region 卡组

    private IReadOnlyList<string> GetDeckCardIds(CharacterInstance character) =>
        character.BuildDeckCardIds(_run.State.GetRoleCardPool(character.Role));

    #endregion

    private int? FindAssignedSlot(string instanceId)
    {
        var states = _run.State.PlayerStates;
        for (var i = 0; i < RunConstants.SlotCount; i++)
        {
            var character = states[i].ActiveCharacter;
            if (character is not null &&
                string.Equals(character.InstanceId, instanceId, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return null;
    }

    private int GetDeckSize(CharacterInstance character) => GetDeckCardIds(character).Count;
}