using KemoCard.Frame.Display;

namespace KemoCard.Domain.Presentation;

/// <summary>项目设置页窗口模式与本地化键。</summary>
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

