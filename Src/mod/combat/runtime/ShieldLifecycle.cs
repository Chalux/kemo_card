using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;

namespace KemoCard.Mod.Combat.Runtime;

/// <summary>
/// 仅观察最终聚合值，从正护盾变为零时触发；初始零与重复零不触发。
/// 在 <see cref="KemoCard.Mod.Combat.Effects.DamagePipeline.Settle"/> 结算命中期间延后触发，
/// 确保表现事件按 <c>EnemyAttackHitEvent → DamageDealtEvent → onShieldDepleted</c> 顺序发射。
/// </summary>
internal sealed class ShieldLifecycle : IDisposable
{
    private readonly CombatSimulation _simulation;
    private readonly List<(AttributeAggregator Aggregator, Action<string> Listener)> _listeners = [];
    private readonly Queue<int> _deferredSlots = new();
    private int _deferDepth;

    public ShieldLifecycle(CombatSimulation simulation)
    {
        _simulation = simulation;
        for (var index = 0; index < simulation.PlayerTeam.Characters.Count; index++)
        {
            var slot = index;
            var asc = simulation.PlayerTeam.Characters[slot].Asc;
            var previous = asc.GetCurrentValue(AttributeIds.Shield);
            void Observe(string attribute)
            {
                if (attribute != AttributeIds.Shield)
                    return;
                var current = asc.GetCurrentValue(AttributeIds.Shield);
                var depleted = previous > 0 && current <= 0;
                previous = current;
                if (!depleted)
                    return;

                if (_deferDepth > 0)
                    _deferredSlots.Enqueue(slot);
                else
                    _simulation.Buffs.FireShieldDepleted(_simulation, slot);
            }
            asc.Aggregator.CurrentValuePublished += Observe;
            _listeners.Add((asc.Aggregator, Observe));
        }
    }

    internal IDisposable EnterDeferScope()
    {
        _deferDepth++;
        return new DeferScope(this);
    }

    internal void FlushDeferred()
    {
        if (_deferDepth > 0)
            return;

        while (_deferredSlots.Count > 0)
        {
            var slot = _deferredSlots.Dequeue();
            _simulation.Buffs.FireShieldDepleted(_simulation, slot);
        }
    }

    public void Dispose()
    {
        foreach (var (aggregator, listener) in _listeners)
            aggregator.CurrentValuePublished -= listener;
        _listeners.Clear();
        _deferredSlots.Clear();
    }

    private sealed class DeferScope(ShieldLifecycle owner) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            owner._deferDepth = Math.Max(0, owner._deferDepth - 1);
        }
    }
}