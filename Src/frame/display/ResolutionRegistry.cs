namespace KemoCard.Frame.Display;

public readonly record struct ResolutionEntry(string Id, int Width, int Height)
{
    public string DisplayLabel => $"{Width}x{Height}";
}

public static class ResolutionRegistry
{
    private static readonly List<ResolutionEntry> Entries = [];
    private static readonly object Gate = new();

    static ResolutionRegistry() => ResetToBuiltinsForTests();

    public static IReadOnlyList<ResolutionEntry> All
    {
        get { lock (Gate) return Entries.ToArray(); }
    }

    public static void Register(ResolutionEntry entry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.Id);
        if (entry.Width <= 0)
            throw new ArgumentOutOfRangeException(nameof(entry), entry.Width, "分辨率宽度必须大于 0。");
        if (entry.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(entry), entry.Height, "分辨率高度必须大于 0。");

        lock (Gate)
        {
            if (Entries.Any(e => e.Id == entry.Id))
                return;
            Entries.Add(entry);
        }
    }

    public static bool TryGet(string id, out ResolutionEntry entry)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            entry = default;
            return false;
        }

        lock (Gate)
        {
            foreach (var e in Entries)
            {
                if (e.Id == id)
                {
                    entry = e;
                    return true;
                }
            }
        }
        entry = default;
        return false;
    }

    /// <summary>测试专用：恢复内置分辨率列表（通过 InternalsVisibleTo 暴露给测试程序集）。</summary>
    internal static void ResetToBuiltinsForTests()
    {
        lock (Gate)
        {
            Entries.Clear();
            Entries.Add(new ResolutionEntry("1280x720", 1280, 720));
            Entries.Add(new ResolutionEntry("1920x1080", 1920, 1080));
            Entries.Add(new ResolutionEntry("2560x1440", 2560, 1440));
            Entries.Add(new ResolutionEntry("3840x2160", 3840, 2160));
        }
    }
}
