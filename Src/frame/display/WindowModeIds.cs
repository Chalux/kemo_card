namespace KemoCard.Frame.Display;

public static class WindowModeIds
{
    public const string Windowed = "windowed";
    public const string BorderlessWindow = "borderless_window";
    public const string BorderlessFullscreen = "borderless_fullscreen";
    public const string Fullscreen = "fullscreen";

    public static bool IsKnown(string modeId) =>
        modeId is Windowed or BorderlessWindow or BorderlessFullscreen or Fullscreen;

    public static bool TryNormalize(string? raw, out string canonical)
    {
        if (!string.IsNullOrWhiteSpace(raw))
        {
            var trimmed = raw.Trim();
            if (string.Equals(trimmed, Windowed, StringComparison.OrdinalIgnoreCase))
            {
                canonical = Windowed;
                return true;
            }
            if (string.Equals(trimmed, Fullscreen, StringComparison.OrdinalIgnoreCase))
            {
                canonical = Fullscreen;
                return true;
            }
            if (string.Equals(trimmed, BorderlessWindow, StringComparison.OrdinalIgnoreCase))
            {
                canonical = BorderlessWindow;
                return true;
            }
            if (string.Equals(trimmed, BorderlessFullscreen, StringComparison.OrdinalIgnoreCase))
            {
                canonical = BorderlessFullscreen;
                return true;
            }
        }

        canonical = Windowed;
        return false;
    }
}