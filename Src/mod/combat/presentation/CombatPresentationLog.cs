using KemoCard.Mod.Combat.Marble;

namespace KemoCard.Mod.Combat.Presentation;

/// <summary>
/// 表现事件日志（战斗规格 §16.1）：逻辑侧 <see cref="Emit"/> 追加，界面侧 <see cref="Drain"/> 取走。
/// 挂在 <c>CombatSimulation.Presentation</c> 上始终存在；不是调试日志，调试面板仍用 InspectBattle 快照。
/// </summary>
public sealed class CombatPresentationLog
{
    private readonly List<CombatPresentationEvent> _events = [];
    private readonly IReadOnlyList<CombatPresentationEvent> _pendingView;
    private readonly Action<CombatPresentationEvent>? _observer;

    public CombatPresentationLog() : this(null)
    {
    }

    /// <param name="observer">
    /// 同步观察者（如战斗日志 / 统计器）：在事件入队时立即收到规范化后的事件，
    /// 不受 <see cref="Drain"/> / <see cref="Clear"/> 影响。缺省为 null。
    /// </param>
    public CombatPresentationLog(Action<CombatPresentationEvent>? observer)
    {
        _observer = observer;
        _pendingView = _events.AsReadOnly();
    }

    public int Count => _events.Count;

    /// <summary>尚未取走的事件只读视图（测试与界面对账用）。</summary>
    public IReadOnlyList<CombatPresentationEvent> Pending => _pendingView;

    public void Emit(CombatPresentationEvent presentationEvent)
    {
        ArgumentNullException.ThrowIfNull(presentationEvent);
        var normalized = presentationEvent switch
        {
            CardsDrawnEvent drawn => drawn with { Cards = Array.AsReadOnly(drawn.Cards.ToArray()) },
            CardSettleStartedEvent card => card with { Targets = Array.AsReadOnly(card.Targets.ToArray()) },
            NormalAttackStrikeEvent strike => strike with { Targets = Array.AsReadOnly(strike.Targets.ToArray()) },
            OrbsTriggeredEvent orbs => orbs with { OrbTypeIds = Array.AsReadOnly(orbs.OrbTypeIds.ToArray()) },
            _ => presentationEvent,
        };
        _observer?.Invoke(normalized);
        _events.Add(normalized);
    }

    /// <summary>取走全部待播放事件并清空。</summary>
    public IReadOnlyList<CombatPresentationEvent> Drain()
    {
        if (_events.Count == 0)
            return [];

        var drained = _events.ToArray();
        _events.Clear();
        return Array.AsReadOnly(drained);
    }

    /// <summary>把技能动作直接产生的弹珠事件转成表现事件入队（不经过物理步进）。</summary>
    public void EmitMarbleFx(IReadOnlyList<MarbleEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        for (var i = 0; i < events.Count; i++)
            Emit(new MarbleFxEvent(events[i]));
    }

    public void Clear() => _events.Clear();
}
