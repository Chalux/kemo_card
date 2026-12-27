using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Mvc;

namespace KemoCard.Mod.Run.Events;

public enum ERunEvent
{
    [EventPayload(typeof(RunAdventureChangedPayload))]
    RunAdventureChanged,
    [EventPayload(typeof(RunPhaseChangedPayload))]
    RunPhaseChanged,

    [EventPayload(typeof(RunGoldChangedPayload))]
    RunGoldChanged,

    [EventPayload(typeof(RunCharacterAssignedPayload))]
    RunCharacterAssigned,

    [EventPayload(typeof(RunDeckChangedPayload))]
    RunDeckChanged,
}

public readonly struct RunAdventureChangedPayload { }

public readonly struct RunPhaseChangedPayload
{
    public ERunPhase PreviousPhase { get; init; }
    public ERunPhase CurrentPhase { get; init; }
}

/// <summary>
/// 槽位上阵角色发生变化。
/// </summary>
public readonly struct RunCharacterAssignedPayload
{
    public int SlotIndex { get; init; }
    public string? PreviousInstanceId { get; init; }
    public string? CurrentInstanceId { get; init; }
}

/// <summary>
/// 某一定位的已获得卡牌池发生变化（领取卡包 / 升级链替换 / 调试增减）。
/// </summary>
/// <remarks>进入战斗时该定位的卡池会合并进对应定位角色的卡组。</remarks>
public readonly struct RunDeckChangedPayload
{
    public ERole Role { get; init; }
}

public readonly struct RunGoldChangedPayload
{
    public int? SlotIndex { get; init; }
    public int PreviousAmount { get; init; }
    public int CurrentAmount { get; init; }
}

[EventTable(typeof(ERunEvent), typeof(RunMod))]
public static partial class RunModEventTable
{
}