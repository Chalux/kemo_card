using System.Globalization;

namespace KemoCard.Frame.Display;

public readonly record struct WindowModeEntry(string Id, string LabelKey);

public readonly record struct MaxFpsEntry(string Id, int Limit, string? LabelKey)
{
    public string FallbackLabel => Limit.ToString(CultureInfo.InvariantCulture);
}

/// <summary>帧率上限可选项注册表：由宿主注入可选帧率档位（含不限帧率 0）。</summary>
public static class MaxFpsRegistry
{
    private static readonly List<MaxFpsEntry> Entries = [];
    private static readonly object Gate = new();
    private static int _defaultLimit;

    public static int DefaultLimit
    {
        get { lock (Gate) return _defaultLimit; }
    }

    public static IReadOnlyList<MaxFpsEntry> All
    {
        get { lock (Gate) return Entries.ToArray(); }
    }

    /// <summary>由宿主配置可用帧率档位及默认值；完整校验后再替换。</summary>
    public static void Configure(IEnumerable<MaxFpsEntry> entries, int? defaultLimit = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var seen = new HashSet<int>();
        var validated = new List<MaxFpsEntry>();
        foreach (var entry in entries)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(entry.Id);
            if (entry.Limit < 0)
                throw new ArgumentOutOfRangeException(nameof(entries), entry.Limit, "帧率上限不能为负数。");
            if (!seen.Add(entry.Limit))
                throw new ArgumentException($"重复帧率上限 {entry.Limit}", nameof(entries));
            validated.Add(entry with { Id = entry.Id.Trim() });
        }

        int resolvedDefault = 0;
        if (validated.Count > 0)
        {
            if (defaultLimit is { } preferred)
            {
                if (!seen.Contains(preferred))
                    throw new ArgumentException($"默认帧率上限 {preferred} 未在配置列表中。", nameof(defaultLimit));
                resolvedDefault = preferred;
            }
            else
            {
                resolvedDefault = validated[0].Limit;
            }
        }

        lock (Gate)
        {
            Entries.Clear();
            Entries.AddRange(validated);
            _defaultLimit = resolvedDefault;
        }
    }

    public static bool TryGet(int limit, out MaxFpsEntry entry)
    {
        lock (Gate)
        {
            foreach (var candidate in Entries)
            {
                if (candidate.Limit == limit)
                {
                    entry = candidate;
                    return true;
                }
            }
        }

        entry = default;
        return false;
    }
}