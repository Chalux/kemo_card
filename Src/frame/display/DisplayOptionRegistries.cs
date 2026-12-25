using System.Globalization;

namespace KemoCard.Frame.Display;

public readonly record struct WindowModeEntry(string Id, string LabelKey);

public readonly record struct MaxFpsEntry(string Id, int Limit, string? LabelKey)
{
    public string FallbackLabel => Limit.ToString(CultureInfo.InvariantCulture);
}

/// <summary>窗口模式可选项注册表：与 <see cref="ResolutionRegistry"/> 同构，避免 UI 层硬编码显示选项。</summary>
public static class WindowModeRegistry
{
    private static readonly WindowModeEntry[] Builtins =
    [
        new(WindowModeIds.Windowed, "UI_SETTING_WINDOW_MODE_WINDOWED"),
        new(WindowModeIds.BorderlessWindow, "UI_SETTING_WINDOW_MODE_BORDERLESS_WINDOW"),
        new(WindowModeIds.BorderlessFullscreen, "UI_SETTING_WINDOW_MODE_BORDERLESS_FULLSCREEN"),
        new(WindowModeIds.Fullscreen, "UI_SETTING_WINDOW_MODE_FULLSCREEN"),
    ];

    public static IReadOnlyList<WindowModeEntry> All => Builtins;
}

/// <summary>帧率上限可选项注册表：集中管理可选帧率档位（含不限帧率 0）。</summary>
public static class MaxFpsRegistry
{
    private static readonly MaxFpsEntry[] Builtins =
    [
        new("30", 30, null),
        new("60", 60, null),
        new("120", 120, null),
        new("144", 144, null),
        new("165", 165, null),
        new("240", 240, null),
        new("0", 0, "UI_SETTING_FPS_UNLIMITED"),
    ];

    public static IReadOnlyList<MaxFpsEntry> All => Builtins;

    public static bool TryGet(int limit, out MaxFpsEntry entry)
    {
        foreach (var candidate in Builtins)
        {
            if (candidate.Limit == limit)
            {
                entry = candidate;
                return true;
            }
        }

        entry = default;
        return false;
    }
}