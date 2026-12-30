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
    private List<CombatPresentationEvent>? _capture;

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
            ActiveSkillCastEvent active => active with { Targets = Array.AsReadOnly(active.Targets.ToArray()) },
            OrbsTriggeredEvent orbs => orbs with
            {
                OrbTypeIds = Array.AsReadOnly(orbs.OrbTypeIds.ToArray()),
                RetainedOrbs = orbs.RetainedOrbs is null
                    ? null
                    : Array.AsReadOnly(orbs.RetainedOrbs.ToArray()),
            },
            MarbleFxEvent fx => fx with { Event = FreezeMarbleEvent(fx.Event) },
            _ => presentationEvent,
        };
        if (_capture is not null)
        {
            _capture.Add(normalized);
            return;
        }

        _observer?.Invoke(normalized);
        _events.Add(normalized);
    }

    /// <summary>是否正处于事件捕获窗口（见 <see cref="BeginCapture"/>）。</summary>
    public bool IsCapturing => _capture is not null;

    /// <summary>
    /// 暂存随后发出的事件（不通知观察者、不入待播队列），由调用方调整顺序后经
    /// <see cref="EmitCaptured"/> 统一放出。用于“先发揭示事件、后补同批结算事件”的顺序修正。
    /// </summary>
    public void BeginCapture()
    {
        if (_capture is not null)
            throw new InvalidOperationException("Nested presentation capture is not supported.");
        _capture = [];
    }

    /// <summary>结束捕获并返回按原顺序暂存的事件；未在捕获时返回空列表。</summary>
    public IReadOnlyList<CombatPresentationEvent> EndCapture()
    {
        var capture = _capture;
        _capture = null;
        return capture is null ? [] : Array.AsReadOnly(capture.ToArray());
    }

    /// <summary>按给定顺序放出已规范化的事件（通知观察者并入队）。</summary>
    public void EmitCaptured(IReadOnlyList<CombatPresentationEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        for (var i = 0; i < events.Count; i++)
        {
            var evt = events[i];
            _observer?.Invoke(evt);
            _events.Add(evt);
        }
    }

    /// <summary>弹珠表现事件内的列表字段按值冻结，避免调用方后续修改原可变列表污染已入队事件。</summary>
    private static MarbleEvent FreezeMarbleEvent(MarbleEvent marbleEvent) => marbleEvent switch
    {
        MarblePegMergedEvent merged => merged with
        {
            SourcePegIds = Array.AsReadOnly(merged.SourcePegIds.ToArray()),
        },
        MarbleBombExplodedEvent bomb => bomb with
        {
            HitPegIds = Array.AsReadOnly(bomb.HitPegIds.ToArray()),
        },
        MarbleLaserFiredEvent laser => laser with
        {
            HitPegIds = Array.AsReadOnly(laser.HitPegIds.ToArray()),
        },
        MarbleChainTriggeredEvent chain => chain with
        {
            TargetPegIds = Array.AsReadOnly(chain.TargetPegIds.ToArray()),
        },
        _ => marbleEvent,
    };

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
