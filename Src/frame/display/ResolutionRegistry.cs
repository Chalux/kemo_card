using KemoCard.Frame.Logging;

namespace KemoCard.Frame.Display;

public readonly record struct ResolutionEntry(string Id, int Width, int Height)
{
    public string DisplayLabel => $"{Width}x{Height}";
}

public static class ResolutionRegistry
{
    private static readonly List<ResolutionEntry> Entries = [];
    private static readonly object Gate = new();
    private static string _defaultId = string.Empty;

    public static string DefaultId
    {
        get { lock (Gate) return _defaultId; }
    }

    public static IReadOnlyList<ResolutionEntry> All
    {
        get { lock (Gate) return Entries.ToArray(); }
    }

    /// <summary>由宿主配置可用分辨率列表；完整校验后再替换，避免半成品状态。</summary>
    public static void Configure(IEnumerable<ResolutionEntry> entries, string? defaultId = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var validated = new List<ResolutionEntry>();
        foreach (var entry in entries)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(entry.Id);
            if (entry.Width <= 0)
                throw new ArgumentOutOfRangeException(nameof(entries), entry.Width, "分辨率宽度必须大于 0。");
            if (entry.Height <= 0)
                throw new ArgumentOutOfRangeException(nameof(entries), entry.Height, "分辨率高度必须大于 0。");
            var normalizedId = entry.Id.Trim();
            if (!seen.Add(normalizedId))
                throw new ArgumentException($"重复分辨率 {normalizedId}", nameof(entries));
            validated.Add(entry with { Id = normalizedId });
        }

        string resolvedDefault = string.Empty;
        if (validated.Count > 0)
        {
            if (!string.IsNullOrWhiteSpace(defaultId))
            {
                var trimmedDefault = defaultId.Trim();
                resolvedDefault = validated.FirstOrDefault(
                    e => string.Equals(e.Id, trimmedDefault, StringComparison.OrdinalIgnoreCase)).Id
                    ?? throw new ArgumentException($"默认分辨率 {trimmedDefault} 未在配置列表中。", nameof(defaultId));
            }
            else
            {
                resolvedDefault = validated[0].Id;
            }
        }

        lock (Gate)
        {
            Entries.Clear();
            Entries.AddRange(validated);
            _defaultId = resolvedDefault;
        }
    }

    public static void Register(ResolutionEntry entry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.Id);
        var normalizedId = entry.Id.Trim();
        if (entry.Width <= 0)
            throw new ArgumentOutOfRangeException(nameof(entry), entry.Width, "分辨率宽度必须大于 0。");
        if (entry.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(entry), entry.Height, "分辨率高度必须大于 0。");

        var normalized = entry with { Id = normalizedId };
        lock (Gate)
        {
            foreach (var existing in Entries)
            {
                if (string.Equals(existing.Id, normalizedId, StringComparison.OrdinalIgnoreCase))
                {
                    if (existing.Width != normalized.Width || existing.Height != normalized.Height)
                    {
                        AppLog.Warning(
                            $"重复注册分辨率 {normalizedId}：已存在 {existing.DisplayLabel}，忽略新配置 {normalized.DisplayLabel}。",
                            "DisplaySettings");
                    }
                    return;
                }
            }
            Entries.Add(normalized);
            if (string.IsNullOrEmpty(_defaultId))
                _defaultId = normalizedId;
        }
    }

    public static bool TryGet(string id, out ResolutionEntry entry)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            entry = default;
            return false;
        }

        var trimmed = id.Trim();
        lock (Gate)
        {
            foreach (var e in Entries)
            {
                if (string.Equals(e.Id, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    entry = e;
                    return true;
                }
            }
        }
        entry = default;
        return false;
    }
}
