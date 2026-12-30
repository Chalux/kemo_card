using Godot;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>攻击特效的像素网格倍率模式；<see cref="Off"/> 保持原版高清绘制。</summary>
public enum AttackVfxPixelMode
{
    Off = 0,
    Pixel3x = 3,
    Pixel4x = 4,
}

/// <summary>攻击特效像素化参数：低清缓冲倍率、离散帧率（0 = 连续）以及是否启用阶梯色带/量化。</summary>
public readonly record struct AttackVfxPixelSettings(
    AttackVfxPixelMode Mode,
    int StepFps,
    bool SteppedPalette)
{
    public static readonly AttackVfxPixelSettings Native = new(AttackVfxPixelMode.Off, 0, false);
    public static readonly AttackVfxPixelSettings Crisp3x = new(AttackVfxPixelMode.Pixel3x, 0, true);
    public static readonly AttackVfxPixelSettings Crisp4x = new(AttackVfxPixelMode.Pixel4x, 0, true);

    public bool IsPixelated => Mode != AttackVfxPixelMode.Off;
    public int PixelScale => Mode == AttackVfxPixelMode.Off ? 1 : (int)Mode;
}

/// <summary>纯数学工具：低分辨率缓冲尺寸与带 Contact 命中帧保护的离散时间量化。</summary>
public static class AttackVfxPixelMath
{
    private const float ContactProtectWindow = 0.045f;
    private const float ContactProtectEpsilon = 0.001f;

    public static Vector2I ComputeBufferSize(Vector2 viewportSize, int pixelScale)
    {
        if (pixelScale <= 1)
            return new Vector2I(
                Math.Max(2, Mathf.RoundToInt(viewportSize.X)),
                Math.Max(2, Mathf.RoundToInt(viewportSize.Y)));

        return new Vector2I(
            Math.Max(2, Mathf.CeilToInt(viewportSize.X / pixelScale)),
            Math.Max(2, Mathf.CeilToInt(viewportSize.Y / pixelScale)));
    }

    public static float QuantizeTime(
        float continuousTime,
        float previousContinuousTime,
        float contactTime,
        float duration,
        int stepFps)
    {
        var maxDuration = Math.Max(0f, duration);
        var t = Math.Clamp(continuousTime, 0f, maxDuration);
        if (stepFps <= 0)
            return t;

        var stepped = MathF.Floor(t * stepFps) / stepFps;
        if (contactTime > 0f)
        {
            var crossedContact = previousContinuousTime < contactTime && t >= contactTime;
            var insideFlashWindow = t >= contactTime && t < contactTime + ContactProtectWindow && stepped < contactTime;
            if (crossedContact || insideFlashWindow)
                return Math.Min(maxDuration, contactTime + ContactProtectEpsilon);
        }

        return Math.Clamp(stepped, 0f, maxDuration);
    }
}
