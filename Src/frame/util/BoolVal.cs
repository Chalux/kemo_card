namespace KemoCard.Frame.Util;

public sealed class BoolVal
{
    // 仅记录值为 true 的来源：false 来源无需常驻（避免键永久驻留字典）。
    private readonly HashSet<object> _trueSources = [];
    private bool _value;

    public bool Value => _value;
    public Action? OnChange { get; set; }

    public void Set(object from, bool value)
    {
        bool changed = value ? _trueSources.Add(from) : _trueSources.Remove(from);
        if (!changed)
        {
            return;
        }
        UpdateValue();
    }

    public void Remove(object from)
    {
        if (!_trueSources.Remove(from))
        {
            return;
        }
        UpdateValue();
    }

    /// <summary>清空全部来源、复位当前值并解除变更回调。</summary>
    public void Destroy()
    {
        _trueSources.Clear();
        _value = false;
        OnChange = null;
    }

    private void UpdateValue()
    {
        bool next = _trueSources.Count > 0;
        if (_value == next)
        {
            return;
        }
        _value = next;
        OnChange?.Invoke();
    }
}
