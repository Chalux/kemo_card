namespace KemoCard.Frame.Condition;

public sealed class ConditionRegistry<TContext>
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ICondTypeHandler<TContext>> _handlers = new(StringComparer.Ordinal);

    public void Register(ICondTypeHandler<TContext> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (string.IsNullOrWhiteSpace(handler.Id))
        {
            throw new ArgumentException("CondType id 不能为空。", nameof(handler));
        }

        lock (_gate)
        {
            if (!_handlers.TryAdd(handler.Id, handler))
            {
                throw new InvalidOperationException($"CondType '{handler.Id}' 已注册。");
            }
        }
    }

    public bool Contains(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        lock (_gate)
        {
            return _handlers.ContainsKey(id);
        }
    }

    public bool TryGet(string id, out ICondTypeHandler<TContext>? handler)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            handler = null;
            return false;
        }

        lock (_gate)
        {
            if (_handlers.TryGetValue(id, out var found))
            {
                handler = found;
                return true;
            }
        }

        handler = null;
        return false;
    }

    /// <summary>条件是否依赖效果目标（用于效果执行前逐目标过滤）；未注册返回 false。</summary>
    public bool IsTargetScoped(string id) => TryGet(id, out var handler) && handler is { TargetScoped: true };

    public void Clear()
    {
        lock (_gate)
        {
            _handlers.Clear();
        }
    }
}
