using System.Collections.Generic;
using System.Globalization;
using KemoCard.Frame.Locale;

namespace KemoCard.Frame.Display;

public readonly record struct DisplaySettingsState(
    string WindowMode,
    string ResolutionId,
    bool VSync,
    int MaxFps,
    string LanguageCode);

public static class DisplaySettingsParser
{
    public static DisplaySettingsState Parse(IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new DisplaySettingsState(
            ReadWindowMode(settings),
            ReadResolution(settings),
            ReadVSync(settings),
            ReadMaxFps(settings),
            ReadLanguage(settings));
    }

    private static string ReadWindowMode(IReadOnlyDictionary<string, string> settings)
    {
        if (settings.TryGetValue(DisplaySettingKeys.WindowMode, out var raw)
            && WindowModeIds.TryNormalize(raw, out var canonical))
        {
            return canonical;
        }
        return WindowModeIds.Windowed;
    }

    private static string ReadResolution(IReadOnlyDictionary<string, string> settings)
    {
        if (settings.TryGetValue(DisplaySettingKeys.Resolution, out var raw)
            && !string.IsNullOrWhiteSpace(raw)
            && ResolutionRegistry.TryGet(raw.Trim(), out var entry))
            return entry.Id;
        var configuredDefault = ResolutionRegistry.DefaultId;
        return string.IsNullOrEmpty(configuredDefault)
            ? DisplaySettingKeys.DefaultResolutionId
            : configuredDefault;
    }

    private static bool ReadVSync(IReadOnlyDictionary<string, string> settings)
    {
        if (!settings.TryGetValue(DisplaySettingKeys.VSync, out var raw) || string.IsNullOrWhiteSpace(raw))
            return DisplaySettingKeys.DefaultVSync;
        var trimmed = raw.Trim();
        if (trimmed.Equals("1", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("true", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("yes", StringComparison.OrdinalIgnoreCase))
            return true;
        if (trimmed.Equals("0", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("false", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("no", StringComparison.OrdinalIgnoreCase))
            return false;
        return DisplaySettingKeys.DefaultVSync;
    }

    private static int ReadMaxFps(IReadOnlyDictionary<string, string> settings)
    {
        if (settings.TryGetValue(DisplaySettingKeys.MaxFps, out var raw)
            && int.TryParse(raw?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var fps)
            && fps >= 0
            && MaxFpsRegistry.TryGet(fps, out _))
            return fps;
        return MaxFpsRegistry.All.Count > 0 ? MaxFpsRegistry.DefaultLimit : DisplaySettingKeys.DefaultMaxFps;
    }

    private static string ReadLanguage(IReadOnlyDictionary<string, string> settings)
    {
        if (settings.TryGetValue(LocaleSettingKeys.Language, out var raw)
            && !string.IsNullOrWhiteSpace(raw)
            && LocaleRegistry.TryGet(raw.Trim(), out var entry))
            return entry.Code;
        return LocaleSettingKeys.DefaultLanguage;
    }
}