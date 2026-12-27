using System;
using KemoCard.Frame.Logging;

namespace KemoCard.Domain.Presentation;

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
        set => _combatSpeedScale = float.IsFinite(value) ? Math.Clamp(value, MinCombatSpeed, MaxCombatSpeed) : DefaultCombatSpeed;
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
            NotifyHighVisualEffectsChanged();
        }
    }

    public static float ScaleDuration(float seconds) =>
        !float.IsFinite(seconds) || seconds <= 0f ? 0f : seconds / _combatSpeedScale;

    public static void ResetDefaults()
    {
        _combatSpeedScale = DefaultCombatSpeed;
        ScreenShakeEnabled = true;
        HighVisualEffectsEnabled = true;
    }

    /// <summary>
    /// 逐个通知订阅者并隔离异常：单个界面/组件回调失败不应阻断其余订阅者同步视觉状态。
    /// </summary>
    private static void NotifyHighVisualEffectsChanged()
    {
        var handlers = HighVisualEffectsChanged;
        if (handlers is null)
            return;

        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((Action)handler)();
            }
            catch (Exception ex)
            {
                AppLog.Error($"高画质效果变更回调失败（已继续通知其余订阅者）：{ex.Message}", "UI");
            }
        }
    }
}
