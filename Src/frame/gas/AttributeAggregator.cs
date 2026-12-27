namespace KemoCard.Frame.Gas;

public sealed class AttributeAggregator
{
    private readonly AttributeSet _set;
    private readonly Dictionary<string, List<AttributeModifier>> _baseModifiers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<AttributeModifier>> _modifiers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<Guid, HandleEntry>> _modifiersByHandle = new(StringComparer.Ordinal);
    private readonly Dictionary<string, float> _consumed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AttributeBounds> _bounds = new(StringComparer.Ordinal);
    // 修饰符集合刚发生变化、尚未重算的属性；空集合被清理后仍能通过它恢复基础值。
    private readonly HashSet<string> _dirtyAttributes = new(StringComparer.Ordinal);
    private long _nextHandleSequence;

    private readonly record struct HandleEntry(long Sequence, List<AttributeModifier> Modifiers);
    private readonly record struct AttributeBounds(bool AllowNegative, float? MinValue, float? MaxValue);

    /// <summary>最终聚合值发布后通知，基础值写入的中间态不通知。</summary>
    public event Action<string>? CurrentValuePublished;

    public AttributeAggregator(AttributeSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        _set = set;
        _set.AttributeInitialized += OnAttributeInitialized;
    }

    private void OnAttributeInitialized(string attributeId)
    {
        // 重新初始化属性时清零已消耗额度，避免新初始值被旧消耗扣减。
        _consumed.Remove(attributeId);
        Recalculate(attributeId);
    }

    /// <summary>批量更新基础值，延迟至 Recalculate 或 RecalculateAll 统一发布最终值。</summary>
    public void StageBaseValue(string attributeId, float value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(attributeId);
        _set.GetOrCreate(attributeId).SetBase(value);
        _dirtyAttributes.Add(attributeId);
    }

    #region 聚合与资源消耗

    public void SetAttributeBounds(string attributeId, bool allowNegative, float? minValue, float? maxValue)
    {
        if (string.IsNullOrWhiteSpace(attributeId))
            return;

        _bounds[attributeId] = new AttributeBounds(allowNegative, minValue, maxValue);
        Recalculate(attributeId);
    }

    public void SetModifiers(string attributeId, IReadOnlyList<AttributeModifier> modifiers)
    {
        ArgumentNullException.ThrowIfNull(modifiers);
        if (string.IsNullOrWhiteSpace(attributeId))
            return;

        if (modifiers.Count == 0)
        {
            _baseModifiers.Remove(attributeId);
        }
        else
        {
            var copy = new List<AttributeModifier>(modifiers);
            SortByOrderStable(copy);
            _baseModifiers[attributeId] = copy;
        }

        RefreshCompositeModifiers(attributeId);
        Recalculate(attributeId);
    }

    /// <summary>
    /// 按修饰符的 <see cref="AttributeModifier.Order"/> 升序分段求值：同一 Order 段内保持历史分桶口径
    /// <c>(current + ΣAdd) * ΠMultiply / ΠDivide</c>（该段存在 Override 时以段内最后一个 Override 覆盖）；
    /// 不同 Order 段按先后顺序作用，保证 Order 跨操作生效且同 Order 行为向后兼容。
    /// </summary>
    public void Recalculate(string attributeId)
    {
        if (string.IsNullOrWhiteSpace(attributeId))
            return;

        _dirtyAttributes.Remove(attributeId);
        var baseValue = _set.GetBaseValue(attributeId);
        if (!float.IsFinite(baseValue))
            baseValue = 0f;

        if (!_modifiers.TryGetValue(attributeId, out var list) || list.Count == 0)
        {
            PublishCurrentValue(attributeId, baseValue);
            return;
        }

        var current = baseValue;
        var index = 0;
        while (index < list.Count)
        {
            var order = list[index].Order;
            var end = index + 1;
            while (end < list.Count && list[end].Order == order)
                end++;

            var add = 0f;
            var mul = 1f;
            AttributeModifier? overrideModifier = null;
            for (var i = index; i < end; i++)
            {
                var modifier = list[i];
                var magnitude = modifier.Magnitude;
                if (!float.IsFinite(magnitude))
                    continue;

                switch (modifier.Op)
                {
                    case EAttributeModifierOp.Add:
                        add += magnitude;
                        break;
                    case EAttributeModifierOp.Multiply:
                        mul *= magnitude;
                        break;
                    case EAttributeModifierOp.Override:
                        overrideModifier = modifier;
                        break;
                }
            }

            if (overrideModifier is not null)
            {
                current = overrideModifier.Magnitude;
            }
            else
            {
                current = (current + add) * mul;
                // 除法按原顺序逐条作用，保持与历史分桶公式一致的浮点舍入。
                for (var i = index; i < end; i++)
                {
                    var modifier = list[i];
                    if (modifier.Op == EAttributeModifierOp.Divide &&
                        float.IsFinite(modifier.Magnitude) &&
                        modifier.Magnitude != 0f)
                    {
                        current /= modifier.Magnitude;
                    }
                }
            }

            if (!float.IsFinite(current))
                current = 0f;

            index = end;
        }

        PublishCurrentValue(attributeId, current);
    }

    /// <summary>在最终聚合值之后记录实际消耗；重算与 Override 都不能补回已消耗的余量。</summary>
    public float ConsumeCurrentValue(string attributeId, float amount)
    {
        if (!float.IsFinite(amount) || amount <= 0f)
            return 0f;
        var current = _set.GetCurrentValue(attributeId);
        if (!float.IsFinite(current) || current <= 0f)
            return 0f;
        var available = current;
        if (_bounds.TryGetValue(attributeId, out var bounds) && bounds.MinValue is { } min && min > 0f)
        {
            // 若存在正下限，仅允许扣除超出下限的余量，防止每次被钳回 MinValue 后无限扣除。
            available = MathF.Max(0f, current - min);
        }
        if (available <= 0f)
            return 0f;
        var consumed = MathF.Min(available, amount);
        _consumed[attributeId] = _consumed.GetValueOrDefault(attributeId) + consumed;
        Recalculate(attributeId);
        return consumed;
    }

    private void PublishCurrentValue(string attributeId, float aggregated)
    {
        aggregated = ClampToBounds(attributeId, aggregated);
        if (_consumed.TryGetValue(attributeId, out var consumed))
        {
            if (consumed <= 0f)
            {
                _consumed.Remove(attributeId);
            }
            else
            {
                // 临时修饰被移除时抹掉不再有额度承载的消耗，避免形成后续授予的债务。
                var capacity = MathF.Max(0f, aggregated);
                consumed = MathF.Min(consumed, capacity);
                if (consumed <= 0f)
                {
                    // 容量归零即不再有承载中的消耗：清键释放，避免以后永久把负值/新授予夹成 0。
                    _consumed.Remove(attributeId);
                }
                else
                {
                    _consumed[attributeId] = consumed;
                    aggregated = ClampToBounds(attributeId, capacity - consumed);
                }
            }
        }

        _set.SetCurrentValue(attributeId, aggregated);
        CurrentValuePublished?.Invoke(attributeId);
    }

    private float ClampToBounds(string attributeId, float value)
    {
        if (!_bounds.TryGetValue(attributeId, out var bounds) || !float.IsFinite(value))
            return value;

        if (!bounds.AllowNegative && value < 0f)
            value = 0f;
        if (bounds.MinValue is { } min && value < min)
            value = min;
        if (bounds.MaxValue is { } max && value > max)
            value = max;
        return value;
    }

    public void RecalculateAll()
    {
        if (_modifiers.Count == 0 && _dirtyAttributes.Count == 0)
            return;

        var attributes = new List<string>(_modifiers.Count + _dirtyAttributes.Count);
        foreach (var attributeId in _modifiers.Keys)
            attributes.Add(attributeId);
        foreach (var attributeId in _dirtyAttributes)
        {
            if (!_modifiers.ContainsKey(attributeId))
                attributes.Add(attributeId);
        }

        // 先清脏集合：重算回调里新增的脏属性留到下一轮，不遗漏本轮已收集的属性。
        _dirtyAttributes.Clear();
        foreach (var attributeId in attributes)
            Recalculate(attributeId);
    }

    #endregion

    #region 修正句柄

    public void SetModifiersForHandle(string attributeId, Guid handle, IReadOnlyList<AttributeModifier> modifiers, bool recalculate = true)
    {
        ArgumentNullException.ThrowIfNull(modifiers);
        if (string.IsNullOrWhiteSpace(attributeId))
            return;

        if (modifiers.Count == 0)
        {
            if (_modifiersByHandle.TryGetValue(attributeId, out var existingByHandle)
                && existingByHandle.Remove(handle))
            {
                if (existingByHandle.Count == 0)
                    _modifiersByHandle.Remove(attributeId);
                RefreshCompositeModifiers(attributeId);
                if (recalculate)
                    Recalculate(attributeId);
            }
            return;
        }

        if (!_modifiersByHandle.TryGetValue(attributeId, out var byHandle))
        {
            byHandle = new Dictionary<Guid, HandleEntry>();
            _modifiersByHandle[attributeId] = byHandle;
        }

        // 每次刷新都推进单调序号：同 Order 下后注册/后刷新的句柄排在后面（后发覆盖）。
        var sequence = ++_nextHandleSequence;
        byHandle[handle] = new HandleEntry(sequence, new List<AttributeModifier>(modifiers));
        RefreshCompositeModifiers(attributeId);
        if (recalculate)
            Recalculate(attributeId);
    }

    public bool RemoveModifiersForHandle(Guid handle, bool recalculate = true)
    {
        var removed = false;
        List<string>? impactedAttributes = null;
        foreach (var pair in _modifiersByHandle)
        {
            if (!pair.Value.Remove(handle))
                continue;
            removed = true;
            (impactedAttributes ??= new List<string>()).Add(pair.Key);
        }

        if (impactedAttributes is not null)
        {
            foreach (var attributeId in impactedAttributes)
            {
                if (_modifiersByHandle.TryGetValue(attributeId, out var byHandle) && byHandle.Count == 0)
                    _modifiersByHandle.Remove(attributeId);
                RefreshCompositeModifiers(attributeId);
                if (recalculate)
                    Recalculate(attributeId);
            }
        }

        return removed;
    }

    public bool RemoveModifiersForHandleExcept(
        Guid handle,
        IEnumerable<string> keepAttributes,
        bool recalculate = true)
    {
        var keep = keepAttributes as ICollection<string> ?? [.. keepAttributes];
        var removed = false;
        List<string>? impactedAttributes = null;
        foreach (var pair in _modifiersByHandle)
        {
            if (keep.Contains(pair.Key) || !pair.Value.Remove(handle))
                continue;
            removed = true;
            (impactedAttributes ??= []).Add(pair.Key);
        }

        if (impactedAttributes is not null)
        {
            foreach (var attributeId in impactedAttributes)
            {
                if (_modifiersByHandle.TryGetValue(attributeId, out var byHandle) && byHandle.Count == 0)
                    _modifiersByHandle.Remove(attributeId);
                RefreshCompositeModifiers(attributeId);
                if (recalculate)
                    Recalculate(attributeId);
            }
        }

        return removed;
    }

    private void RefreshCompositeModifiers(string attributeId)
    {
        var combined = new List<AttributeModifier>();

        if (_baseModifiers.TryGetValue(attributeId, out var staticModifiers))
            combined.AddRange(staticModifiers);

        if (_modifiersByHandle.TryGetValue(attributeId, out var byHandle) && byHandle.Count > 0)
        {
            // 句柄按注册序号排序，保证同 Order 下后注册/后刷新者稳定排在后面。
            var entries = new List<HandleEntry>(byHandle.Count);
            foreach (var entry in byHandle.Values)
                entries.Add(entry);
            entries.Sort(static (left, right) => left.Sequence.CompareTo(right.Sequence));
            foreach (var entry in entries)
                combined.AddRange(entry.Modifiers);
        }

        if (combined.Count == 0)
        {
            // 清理空集合，避免 RecalculateAll 持续空转过期属性。
            _modifiers.Remove(attributeId);
        }
        else
        {
            SortByOrderStable(combined);
            _modifiers[attributeId] = combined;
        }

        _dirtyAttributes.Add(attributeId);
    }

    /// <summary>稳定按 Order 升序排序（同 Order 保留原有组合顺序）。</summary>
    private static void SortByOrderStable(List<AttributeModifier> modifiers)
    {
        for (var i = 1; i < modifiers.Count; i++)
        {
            var current = modifiers[i];
            var j = i - 1;
            while (j >= 0 && modifiers[j].Order > current.Order)
            {
                modifiers[j + 1] = modifiers[j];
                j--;
            }

            modifiers[j + 1] = current;
        }
    }

    #endregion
}