using KemoCard.Frame.Logging;

namespace KemoCard.Frame.Locale;

public readonly record struct LocaleEntry(string Code, string DisplayNameKey);

public static class LocaleRegistry
{
    private static readonly List<LocaleEntry> Entries = [];
    private static readonly object Gate = new();

    public static string DefaultLanguage
    {
        get { lock (Gate) return Entries.Count > 0 ? Entries[0].Code : string.Empty; }
    }

    public static IReadOnlyList<LocaleEntry> All
    {
        get { lock (Gate) return Entries.ToArray(); }
    }

    public static void Register(LocaleEntry entry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.Code);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.DisplayNameKey);

        var normalizedCode = entry.Code.Trim();
        var normalized = entry with { Code = normalizedCode };
        lock (Gate)
        {
            foreach (var existing in Entries)
            {
                if (string.Equals(existing.Code, normalizedCode, StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.Equals(existing.DisplayNameKey, normalized.DisplayNameKey, StringComparison.Ordinal))
                    {
                        AppLog.Warning(
                            $"重复注册语言 {normalizedCode}：已存在 {existing.DisplayNameKey}，忽略新配置 {normalized.DisplayNameKey}。",
                            "Locale");
                    }
                    return;
                }
            }
            Entries.Add(normalized);
        }
    }

    public static bool TryGet(string code, out LocaleEntry entry)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            entry = default;
            return false;
        }

        var trimmed = code.Trim();
        lock (Gate)
        {
            foreach (var e in Entries)
            {
                if (string.Equals(e.Code, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    entry = e;
                    return true;
                }
            }
        }
        entry = default;
        return false;
    }

    /// <summary>首个条目为回退语言。完整校验后再替换，避免启动失败时只应用半张表。</summary>
    public static void Configure(params LocaleEntry[] locales)
    {
        ArgumentNullException.ThrowIfNull(locales);
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var validated = new List<LocaleEntry>(locales.Length);
        foreach (var entry in locales)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(entry.Code);
            ArgumentException.ThrowIfNullOrWhiteSpace(entry.DisplayNameKey);
            var code = entry.Code.Trim();
            if (!codes.Add(code)) throw new ArgumentException($"重复语言 {code}", nameof(locales));
            validated.Add(entry with { Code = code });
        }
        lock (Gate)
        {
            Entries.Clear();
            Entries.AddRange(validated);
        }
    }
}