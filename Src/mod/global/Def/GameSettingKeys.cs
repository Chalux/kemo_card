using KemoCard.Domain.Presentation;
using System;
using System.Collections.Generic;
using System.Globalization;
using KemoCard.Frame.UI;

namespace KemoCard.Mod.Global.Def;

/// <summary>游戏内行为类设置键（非显示 / 音频 / 语言）。</summary>
public static class GameSettingKeys
{
    /// <summary>不弹出“未发射弹珠即提前结束”的确认提示；默认关闭（即默认弹出）。</summary>
    public const string SuppressMarbleEndPrompt = "game.suppress_marble_end_prompt";

    public const bool DefaultSuppressMarbleEndPrompt = false;

    /// <summary>战斗演出倍速。</summary>
    public const string CombatSpeed = "game.combat_speed";

    public const string DefaultCombatSpeed = "1";

    public static readonly (string Id, string LabelKey, float Scale)[] CombatSpeedOptions =
    [
        ("1", "UI_SETTING_COMBAT_SPEED_1X", 1.0f),
        ("1.5", "UI_SETTING_COMBAT_SPEED_1_5X", 1.5f),
        ("2", "UI_SETTING_COMBAT_SPEED_2X", 2.0f),
    ];

    /// <summary>战斗画面震动开关；默认开启。</summary>
    public const string ScreenShake = "game.screen_shake";

    public const bool DefaultScreenShake = true;

    /// <summary>高阶光影、毛玻璃模糊与氛围着色器开关；默认开启。</summary>
    public const string HighVisualEffects = "game.high_visual_effects";

    public const bool DefaultHighVisualEffects = true;
}

/// <summary>解析并将游戏行为/演出设置同步到 <see cref="PresentationSettings"/>。</summary>
public static class GameSettingsApplier
{
    public static float ParseCombatSpeed(IReadOnlyDictionary<string, string> settings)
    {
        if (settings.TryGetValue(GameSettingKeys.CombatSpeed, out var raw)
            && !string.IsNullOrWhiteSpace(raw)
            && float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && float.IsFinite(parsed))
        {
            return Math.Clamp(parsed, PresentationSettings.MinCombatSpeed, PresentationSettings.MaxCombatSpeed);
        }

        return PresentationSettings.DefaultCombatSpeed;
    }

    public static string ParseCombatSpeedId(IReadOnlyDictionary<string, string> settings)
    {
        var speed = ParseCombatSpeed(settings);
        foreach (var option in GameSettingKeys.CombatSpeedOptions)
        {
            if (MathF.Abs(option.Scale - speed) < 0.01f)
                return option.Id;
        }

        return GameSettingKeys.DefaultCombatSpeed;
    }

    public static bool ParseScreenShake(IReadOnlyDictionary<string, string> settings) =>
        ParseBoolSetting(settings, GameSettingKeys.ScreenShake, GameSettingKeys.DefaultScreenShake);

    public static bool ParseHighVisualEffects(IReadOnlyDictionary<string, string> settings) =>
        ParseBoolSetting(settings, GameSettingKeys.HighVisualEffects, GameSettingKeys.DefaultHighVisualEffects);

    private static bool ParseBoolSetting(
        IReadOnlyDictionary<string, string> settings,
        string key,
        bool defaultValue)
    {
        if (!settings.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
            return defaultValue;

        var trimmed = raw.Trim();
        if (bool.TryParse(trimmed, out var parsedBool))
            return parsedBool;

        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedInt))
            return parsedInt != 0;

        return defaultValue;
    }

    public static void Apply(IReadOnlyDictionary<string, string> settings)
    {
        PresentationSettings.CombatSpeedScale = ParseCombatSpeed(settings);
        PresentationSettings.ScreenShakeEnabled = ParseScreenShake(settings);
        PresentationSettings.HighVisualEffectsEnabled = ParseHighVisualEffects(settings);
    }
}
