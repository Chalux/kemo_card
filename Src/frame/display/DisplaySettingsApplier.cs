using Godot;
using KemoCard.Frame.Logging;

namespace KemoCard.Frame.Display;

public static class DisplaySettingsApplier
{
    public static void Apply(Window window, DisplaySettingsState state)
    {
        ArgumentNullException.ThrowIfNull(window);
        ApplyWindowMode(window, state.WindowMode);
        if (!IsFullscreenMode(state.WindowMode))
        {
            ApplyResolution(window, state.ResolutionId);
        }

        DisplayServer.WindowSetVsyncMode(
            state.VSync ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled,
            window.GetWindowId());
        Engine.MaxFps = state.MaxFps;
    }

    private static bool IsFullscreenMode(string modeId) =>
        modeId is WindowModeIds.Fullscreen or WindowModeIds.BorderlessFullscreen;

    public static void ApplyWindowMode(Window window, string modeId)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentException.ThrowIfNullOrWhiteSpace(modeId);

        window.Borderless = modeId is WindowModeIds.BorderlessWindow or WindowModeIds.BorderlessFullscreen;
        window.Mode = modeId switch
        {
            WindowModeIds.Fullscreen => Window.ModeEnum.ExclusiveFullscreen,
            WindowModeIds.BorderlessFullscreen => Window.ModeEnum.Fullscreen,
            WindowModeIds.BorderlessWindow => Window.ModeEnum.Windowed,
            _ => Window.ModeEnum.Windowed,
        };
    }

    public static void ApplyResolution(Window window, string resolutionId)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentException.ThrowIfNullOrWhiteSpace(resolutionId);

        // 全屏 / 最大化由显示模式接管尺寸，不写 window.Size，避免污染窗口化恢复尺寸。
        if (window.Mode is Window.ModeEnum.Fullscreen or Window.ModeEnum.ExclusiveFullscreen or Window.ModeEnum.Maximized)
        {
            return;
        }

        if (!ResolutionRegistry.TryGet(resolutionId, out var entry))
        {
            AppLog.Warning($"未知分辨率 {resolutionId}，回退默认", "DisplaySettings");
            if (!ResolutionRegistry.TryGet(DisplaySettingKeys.DefaultResolutionId, out entry))
                return;
        }
        window.Size = new Vector2I(entry.Width, entry.Height);
    }
}
