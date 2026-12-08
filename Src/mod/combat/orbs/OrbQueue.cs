namespace KemoCard.Mod.Combat.Orbs;

/// <summary>
/// 全队共享的充能球队列（FIFO）：记录入队顺序与每个球的产球者。
/// 容量与主动触发门槛是系统常量；触发时一次清空全部球。
/// </summary>
public sealed class OrbQueue
{
    /// <summary>队列默认长度上限；达到上限时"获得即触发"（自动触发）。</summary>
    public const int Capacity = 7;

    /// <summary>出牌阶段可主动触发的默认最小球数。</summary>
    public const int ManualTriggerThreshold = 4;

    /// <summary>队列中同时存在的「永恒」充能球数量上限。</summary>
    public const int MaxEternalOrbs = 3;

    private readonly List<OrbInstance> _orbs = [];

    public OrbQueue(int maxCapacity = Capacity, int triggerThreshold = ManualTriggerThreshold)
    {
        if (maxCapacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxCapacity));
        if (triggerThreshold <= 0)
            throw new ArgumentOutOfRangeException(nameof(triggerThreshold));

        MaxCapacity = maxCapacity;
        TriggerThreshold = Math.Min(triggerThreshold, maxCapacity);
    }

    public int MaxCapacity { get; }

    public int TriggerThreshold { get; }

    public int Count => _orbs.Count;

    /// <summary>当前队列中带有「永恒」词条的充能球数量。</summary>
    public int EternalCount
    {
        get
        {
            var count = 0;
            foreach (var orb in _orbs)
            {
                if (orb.IsEternal)
                    count++;
            }

            return count;
        }
    }

    /// <summary>是否还能接纳新的「永恒」充能球。</summary>
    public bool CanAcceptEternal => EternalCount < MaxEternalOrbs;

    public bool IsEmpty => _orbs.Count == 0;

    public bool IsFull => _orbs.Count >= MaxCapacity;

    public bool CanTriggerManually => _orbs.Count >= TriggerThreshold;

    /// <summary>按入队顺序的只读视图（UI / 调试输出用）。</summary>
    public IReadOnlyList<OrbInstance> Orbs => _orbs;

    /// <summary>入队一个球；队列已满或永恒球已达上限时返回 false。</summary>
    public bool TryEnqueue(OrbInstance orb)
    {
        if (IsFull)
            return false;
        if (orb.IsEternal && !CanAcceptEternal)
            return false;

        _orbs.Add(orb);
        return true;
    }

    /// <summary>
    /// 触发结算弹出：返回本次触发队列的完整 FIFO 快照，并仅移除非永恒球，
    /// 带有「永恒」词条的充能球按原相对顺序继续保留在队列中。
    /// </summary>
    public List<OrbInstance> DrainForTrigger()
    {
        var snapshot = new List<OrbInstance>(_orbs);
        _orbs.RemoveAll(orb => !orb.IsEternal);
        return snapshot;
    }

    /// <summary>清空并返回全部球（强制全清用）。</summary>
    public List<OrbInstance> DrainAll()
    {
        var drained = new List<OrbInstance>(_orbs);
        _orbs.Clear();
        return drained;
    }

    public int CountOf(string orbTypeId)
    {
        var count = 0;
        foreach (var orb in _orbs)
        {
            if (string.Equals(orb.OrbTypeId, orbTypeId, StringComparison.Ordinal))
                count++;
        }

        return count;
    }

    public void Clear() => _orbs.Clear();
}