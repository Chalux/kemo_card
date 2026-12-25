using System;

namespace KemoCard.Frame.UI;

/// <summary>
/// 全局演出舒适度与节奏设置（战斗倍速、画面震动开关），由 <c>MainRoot</c> 启动期与设置界面实时同步。
/// </summary>
public static class PresentationSettings
{
    public const float MinCombatSpeed = 0.5f;
    public const float MaxCombatSpeed = 3.0f;
    public const float DefaultCombatSpeed = 1.0f;

    private static float _combatSpeedScale = DefaultCombatSpeed;
    private static bool _highVisualEffectsEnabled = true;

    public static event Action? HighVisualEffectsChanged;

    public static float CombatSpeedScale
    {
        get => _combatSpeedScale;
        set => _combatSpeedScale = Math.Clamp(value, MinCombatSpeed, MaxCombatSpeed);
    }

    public static bool ScreenShakeEnabled { get; set; } = true;

    public static bool HighVisualEffectsEnabled
    {
        get => _highVisualEffectsEnabled;
        set
        {
            if (_highVisualEffectsEnabled == value)
                return;

            _highVisualEffectsEnabled = value;
            HighVisualEffectsChanged?.Invoke();
        }
    }

    public static float ScaleDuration(float seconds) =>
        seconds <= 0f ? 0f : seconds / _combatSpeedScale;

    public static void ResetDefaults()
    {
        _combatSpeedScale = DefaultCombatSpeed;
        ScreenShakeEnabled = true;
        HighVisualEffectsEnabled = true;
    }
}
