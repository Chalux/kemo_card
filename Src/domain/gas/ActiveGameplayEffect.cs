using KemoCard.Frame.Gas;
using KemoCard.Domain.Content.Definitions;

namespace KemoCard.Domain.Gas;

public sealed class ActiveGameplayEffect
{
    private int _periodCounter;

    public Guid Handle { get; }
    public GameplayEffectSpec Spec { get; private set; }
    public GameplayEffectDefDto Def { get; private set; }
    public int Stacks { get; private set; }
    public int RemainingTurns { get; private set; }
    public bool IsExpired { get; private set; }
    public bool IsSuspended { get; set; }

    /// <summary>是否曾以活跃状态触发过 onApply；onRemove 与之配对，避免挂起状态让生命周期钩子只触发一半。</summary>
    internal bool HasAppliedHooks { get; set; }

    public int PeriodCounter => _periodCounter;

    public ActiveGameplayEffect(GameplayEffectSpec spec, int initialStacks = 1)
    {
        Spec = spec ?? throw new ArgumentNullException(nameof(spec));
        Def = spec.Def;
        Handle = spec.Handle ?? Guid.NewGuid();
        Stacks = Math.Max(1, Math.Min(initialStacks, GetMaxStacks()));
        RemainingTurns = Def.DurationPolicy == EDurationPolicy.HasDuration ? Math.Max(0, Def.DurationTurns) : 0;
        IsExpired = Def.DurationPolicy == EDurationPolicy.HasDuration && RemainingTurns == 0;
        // Suspension is managed by AbilitySystemComponent based on OngoingRequiredTags only.
        IsSuspended = false;
    }

    public bool AddStack()
    {
        var maxStacks = GetMaxStacks();
        if (Stacks >= maxStacks)
        {
            // 满层重施仍需续期（AggregateByTarget/Source 与 MaxStacks=1 的刷新语义）。
            RefreshDurationIfNeeded();
            return false;
        }

        Stacks++;
        RefreshDurationIfNeeded();
        return true;
    }

    /// <summary>叠层刷新时采用新投放的 Spec（含 SetByCaller 参数），保留既有句柄与层数。</summary>
    internal void RefreshSpec(GameplayEffectSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        Spec = spec;
        Def = spec.Def;
    }

    public bool OnTurnStart()
    {
        if (IsExpired || Def.PeriodTurns <= 0)
            return false;

        _periodCounter++;
        if (_periodCounter < Def.PeriodTurns)
            return false;

        _periodCounter = 0;
        return true;
    }

    public void OnTurnEnd()
    {
        if (IsExpired)
            return;

        if (Def.DurationPolicy == EDurationPolicy.HasDuration && RemainingTurns > 0)
        {
            RemainingTurns--;
            if (RemainingTurns <= 0)
                IsExpired = true;
        }
    }

    private int GetMaxStacks() => Math.Max(1, Def.MaxStacks);

    private void RefreshDurationIfNeeded()
    {
        if (Def.DurationPolicy != EDurationPolicy.HasDuration)
            return;
        RemainingTurns = Math.Max(0, Def.DurationTurns);
        IsExpired = RemainingTurns == 0;
    }
}
