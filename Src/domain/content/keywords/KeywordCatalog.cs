using KemoCard.Frame.Content;
namespace KemoCard.Domain.Content.Keywords;

/// <summary>
/// 词条注册表。同 id 后写覆盖，并通过 <see cref="WarningHandler"/> 发出警告。
/// </summary>
public sealed class KeywordCatalog
{
    private static readonly KeywordCatalog SharedInstance = new();

    private readonly object _gate = new();
    private readonly Dictionary<string, KeywordEntry> _entries = new(StringComparer.Ordinal);

    /// <summary>注册顺序（词典按机制引入的先后展示，比字典序可读）。</summary>
    private readonly List<string> _order = [];
    private IReadOnlyList<KeywordEntry>? _entriesSnapshot;

    public static KeywordCatalog Shared => SharedInstance;

    /// <summary>
    /// 全部词条，按注册顺序（词典/图鉴等只读展示用；覆盖注册保持首次出现的位置）。
    /// </summary>
    public IReadOnlyList<KeywordEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return _entriesSnapshot ??= BuildSnapshot();
            }
        }
    }

    private Action<string>? _warningHandler;

    /// <summary>冲突覆盖等警告回调；运行时可接到 AppLog.Warning。</summary>
    public Action<string>? WarningHandler
    {
        get => Volatile.Read(ref _warningHandler);
        set => Volatile.Write(ref _warningHandler, value);
    }

    public void Register(KeywordEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string? warning = null;
        if (string.IsNullOrWhiteSpace(entry.Id))
        {
            warning = "KeywordCatalog: 拒绝注册空 id 的词条。";
        }
        else
        {
            lock (_gate)
            {
                if (!_entries.ContainsKey(entry.Id))
                {
                    _order.Add(entry.Id);
                }
                else
                {
                    warning = $"KeywordCatalog: 词条 id '{entry.Id}' 已存在，将被覆盖。";
                }

                _entries[entry.Id] = entry;
                _entriesSnapshot = null;
            }
        }

        if (warning is not null)
        {
            Volatile.Read(ref _warningHandler)?.Invoke(warning);
        }
    }

    public bool TryRegister(KeywordEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.Id))
        {
            return false;
        }

        lock (_gate)
        {
            if (_entries.ContainsKey(entry.Id))
            {
                return false;
            }

            _order.Add(entry.Id);
            _entries[entry.Id] = entry;
            _entriesSnapshot = null;
            return true;
        }
    }

    public void Unregister(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        lock (_gate)
        {
            if (_entries.Remove(id))
            {
                _order.Remove(id);
                _entriesSnapshot = null;
            }
        }
    }

    public bool TryGet(string id, out KeywordEntry? entry)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            entry = null;
            return false;
        }

        lock (_gate)
        {
            if (_entries.TryGetValue(id, out var found))
            {
                entry = found;
                return true;
            }
        }

        entry = null;
        return false;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _order.Clear();
            _entriesSnapshot = null;
        }
    }

    private IReadOnlyList<KeywordEntry> BuildSnapshot()
    {
        var entries = new KeywordEntry[_order.Count];
        var count = 0;
        foreach (var id in _order)
        {
            if (_entries.TryGetValue(id, out var entry))
            {
                entries[count++] = entry;
            }
        }

        if (count == entries.Length)
        {
            return entries;
        }

        var trimmed = new KeywordEntry[count];
        Array.Copy(entries, trimmed, count);
        return trimmed;
    }
}
