namespace KemoCard.Frame.Gas;

public sealed class AttributeSet
{
    private readonly Dictionary<string, AttributeValue> _values = new(StringComparer.Ordinal);

    public event EventHandler<AttributeChangedEventArgs>? AttributeChanged;

    /// <summary>初始化/重置属性后通知聚合器重算已有修饰符（无聚合器时由 <see cref="InitAttribute"/> 直接发变更事件）。</summary>
    internal event Action<string>? AttributeInitialized;

    public void InitAttribute(string attributeId, float baseValue)
    {
        if (string.IsNullOrWhiteSpace(attributeId))
            return;

        // 重置前保留上一次发布值，聚合器只比较最终值，避免漏发或发布中间值。
        if (!_values.TryGetValue(attributeId, out var value))
        {
            value = new AttributeValue(0f);
            _values.Add(attributeId, value);
        }
        value.SetBase(baseValue);
        if (AttributeInitialized is not null)
            AttributeInitialized(attributeId);
        else
            SetCurrentValue(attributeId, baseValue);
    }

    public bool HasAttribute(string attributeId) => _values.ContainsKey(attributeId);

    public float GetBaseValue(string attributeId) =>
        _values.TryGetValue(attributeId, out var v) ? v.BaseValue : 0f;

    public float GetCurrentValue(string attributeId) =>
        _values.TryGetValue(attributeId, out var v) ? v.CurrentValue : 0f;

    /// <summary>
    /// 直接写入基础值，并把 <c>CurrentValue</c> 同步为基础值。
    /// </summary>
    /// <remarks>
    /// 这是「无修饰符」语义：它会覆盖掉聚合结果。通过属性聚合器管理的属性
    /// 应当经聚合器的 <c>StageBaseValue</c> / <c>Recalculate</c> 更新基础值；
    /// 只有需要临时搭建「干净工作值」的场景才直接调用本方法，且必须自行恢复 <c>CurrentValue</c>。
    /// </remarks>
    public void SetBaseValue(string attributeId, float baseValue)
    {
        if (!_values.TryGetValue(attributeId, out var value))
        {
            InitAttribute(attributeId, baseValue);
            return;
        }
        value.SetBase(baseValue);
        value.CurrentValue = baseValue;
        RaiseChanged(attributeId);
    }

    internal AttributeValue GetOrCreate(string attributeId, float defaultBase = 0f)
    {
        if (!_values.TryGetValue(attributeId, out var value))
        {
            value = new AttributeValue(defaultBase);
            _values[attributeId] = value;
        }
        return value;
    }

    public void SetCurrentValue(string attributeId, float current)
    {
        var value = GetOrCreate(attributeId);
        if (BitConverter.SingleToInt32Bits(value.CurrentValue) == BitConverter.SingleToInt32Bits(current))
            return;
        value.CurrentValue = current;
        RaiseChanged(attributeId);
    }

    private void RaiseChanged(string attributeId) =>
        AttributeChanged?.Invoke(this, new AttributeChangedEventArgs(attributeId));
}

public sealed class AttributeChangedEventArgs : EventArgs
{
    public string AttributeId { get; }
    public AttributeChangedEventArgs(string attributeId) => AttributeId = attributeId;
}