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

        var windowId = window.GetWindowId();
        if (windowId != DisplayServer.InvalidWindowId)
        {
            DisplayServer.WindowSetVsyncMode(
                state.VSync ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled,
                windowId);
        }
        Engine.MaxFps = state.MaxFps;
    }

    private static bool IsFullscreenMode(string modeId) =>
        modeId is WindowModeIds.Fullscreen or WindowModeIds.BorderlessFullscreen;

    public static void ApplyWindowMode(Window window, string modeId)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentException.ThrowIfNullOrWhiteSpace(modeId);

        if (!WindowModeIds.IsKnown(modeId))
        {
            AppLog.Warning($"未知窗口模式 {modeId}，回退为窗口模式", "DisplaySettings");
            modeId = WindowModeIds.Windowed;
        }

        // 先切 Mode 再设 Borderless：避免 Godot 4 从全屏切回窗口时重置无边框标记。
        window.Mode = modeId switch
        {
            WindowModeIds.Fullscreen => Window.ModeEnum.ExclusiveFullscreen,
            WindowModeIds.BorderlessFullscreen => Window.ModeEnum.Fullscreen,
            WindowModeIds.BorderlessWindow => Window.ModeEnum.Windowed,
            _ => Window.ModeEnum.Windowed,
        };
        window.Borderless = modeId is WindowModeIds.BorderlessWindow or WindowModeIds.BorderlessFullscreen;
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
            var fallbackId = ResolutionRegistry.DefaultId;
            if (string.IsNullOrEmpty(fallbackId))
                fallbackId = DisplaySettingKeys.DefaultResolutionId;
            if (!ResolutionRegistry.TryGet(fallbackId, out entry))
                return;
        }

        var targetSize = new Vector2I(entry.Width, entry.Height);
        var usable = DisplayServer.ScreenGetUsableRect(window.CurrentScreen);
        if (usable.Size.X > 0 && usable.Size.Y > 0)
        {
            targetSize = new Vector2I(
                Math.Min(targetSize.X, usable.Size.X),
                Math.Min(targetSize.Y, usable.Size.Y));
        }

        window.Size = targetSize;
        window.MoveToCenter();
    }
}
