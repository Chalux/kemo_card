using Godot;
using KemoCard.Frame.UI;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 参考 100bcards.com 动效语言（<c>cubic-bezier(.2,.8,.2,1)</c> 脆快起手与丝滑减速、
/// 弹层滑入、数值过冲跳动、微浮悬停与就绪脉冲）的弹珠 UI 动效原语。
/// 位移一律走 Godot 4.7 纯视觉 <see cref="Control.OffsetTransformPosition"/>，不干扰容器布局与点击命中。
/// </summary>
public static class MarbleUiMotion
{
    public static void ResetVisual(Control? node)
    {
        if (node is null || !GodotObject.IsInstanceValid(node))
            return;

        node.OffsetTransformPosition = Vector2.Zero;
        node.OffsetTransformScale = Vector2.One;
        node.Scale = Vector2.One;
        node.Modulate = Colors.White;
        node.SelfModulate = Colors.White;
    }

    /// <summary>弹层 / 主盘入场（类似 100bcards <c>sheet</c>：下方轻滑 + 0.96→1.0 展开 + 遮罩淡入）。</summary>
    public static Tween? PlaySheetEnter(Control panel, Control? scrim = null, float offsetY = 26f, float duration = 0.34f)
    {
        if (!IsReadyForTween(panel))
            return null;

        EnsureOffsetTransform(panel);
        UiJuice.CenterPivot(panel);
        panel.OffsetTransformPosition = new Vector2(0f, offsetY);
        panel.Scale = new Vector2(0.96f, 0.96f);
        panel.Modulate = new Color(1f, 1f, 1f, 0f);

        var tween = panel.CreateTween().SetParallel(true);
        tween.TweenProperty(panel, Control.PropertyName.OffsetTransformPosition.ToString(), Vector2.Zero, duration)
            .SetTrans(Tween.TransitionType.Quint).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(panel, Control.PropertyName.Scale.ToString(), Vector2.One, duration)
            .SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(panel, CanvasItem.PropertyName.Modulate.ToString(), Colors.White, duration * 0.65f)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);

        if (scrim is not null && IsReadyForTween(scrim))
        {
            scrim.Modulate = new Color(1f, 1f, 1f, 0f);
            tween.TweenProperty(scrim, CanvasItem.PropertyName.Modulate.ToString(), Colors.White, duration * 0.68f)
                .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        }

        return tween;
    }

    /// <summary>数值增长弹跳闪光（类似 100bcards <c>.cell-pop</c> / <c>.level-num</c>）。</summary>
    public static Tween? PlayScorePop(Control target, Color flashColor, float peakScale = 1.12f, float duration = 0.26f)
    {
        if (!IsReadyForTween(target))
            return null;

        UiJuice.CenterPivot(target);
        var tween = target.CreateTween().SetParallel(true);
        tween.TweenProperty(target, Control.PropertyName.Scale.ToString(), new Vector2(peakScale, peakScale), duration * 0.36f)
            .SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(target, Control.PropertyName.Scale.ToString(), Vector2.One, duration * 0.64f)
            .SetDelay(duration * 0.36f)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);

        var bright = new Color(
            MathF.Min(1.55f, flashColor.R * 1.35f),
            MathF.Min(1.55f, flashColor.G * 1.35f),
            MathF.Min(1.55f, flashColor.B * 1.35f),
            1f);
        tween.TweenProperty(target, CanvasItem.PropertyName.Modulate.ToString(), bright, duration * 0.28f)
            .SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(target, CanvasItem.PropertyName.Modulate.ToString(), Colors.White, duration * 0.72f)
            .SetDelay(duration * 0.28f)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);

        return tween;
    }

    /// <summary>队列入队 / 发射消耗时的轻快位移动弹。</summary>
    public static Tween? PlayQueueNudge(Control target, float deltaY, float duration = 0.22f)
    {
        if (!IsReadyForTween(target))
            return null;

        EnsureOffsetTransform(target);
        target.OffsetTransformPosition = new Vector2(0f, deltaY);
        var tween = target.CreateTween();
        tween.TweenProperty(target, Control.PropertyName.OffsetTransformPosition.ToString(), Vector2.Zero, duration)
            .SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
        return tween;
    }

    /// <summary>缩略卡片悬停轻浮与丝滑回落（类似 100bcards <c>.tray-pack:hover</c> & <c>.card.rest</c>）。</summary>
    public static Tween? PlayHoverLift(Control target, bool hovered, float liftPx = 3f)
    {
        if (!IsReadyForTween(target))
            return null;

        EnsureOffsetTransform(target);
        var dest = hovered ? new Vector2(0f, -liftPx) : Vector2.Zero;
        var duration = hovered ? 0.18f : 0.32f;
        var tween = target.CreateTween();
        tween.TweenProperty(target, Control.PropertyName.OffsetTransformPosition.ToString(), dest, duration)
            .SetTrans(Tween.TransitionType.Quint).SetEase(Tween.EaseType.Out);
        return tween;
    }

    /// <summary>操作按钮就绪 / 切换档位时的脆弹脉冲。只动 OffsetTransformScale 与 SelfModulate，
    /// 不占用 BaseKemoButton 自己管理的 Scale / Modulate（悬停提亮与禁用透明度）。</summary>
    public static Tween? PlayReadyPulse(Control target, Color glowColor, float peakScale = 1.09f)
    {
        if (!IsReadyForTween(target))
            return null;

        EnsureOffsetTransform(target);
        UiJuice.CenterPivot(target);
        var bright = new Color(
            MathF.Max(1.18f, glowColor.R * 1.35f),
            MathF.Max(1.18f, glowColor.G * 1.35f),
            MathF.Max(1.18f, glowColor.B * 1.35f),
            1f);
        var tween = target.CreateTween().SetParallel(true);
        tween.TweenProperty(target, Control.PropertyName.OffsetTransformScale.ToString(), new Vector2(peakScale, peakScale), 0.12f)
            .SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(target, Control.PropertyName.OffsetTransformScale.ToString(), Vector2.One, 0.24f)
            .SetDelay(0.12f)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(target, CanvasItem.PropertyName.SelfModulate.ToString(), bright, 0.1f)
            .SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(target, CanvasItem.PropertyName.SelfModulate.ToString(), Colors.White, 0.26f)
            .SetDelay(0.1f)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        return tween;
    }

    /// <summary>中止就绪脉冲时只归还它占用的视觉通道，不碰按钮自身的 Scale / Modulate。</summary>
    public static void ResetPulseVisual(Control? target)
    {
        if (target is null || !GodotObject.IsInstanceValid(target))
            return;

        target.OffsetTransformScale = Vector2.One;
        target.SelfModulate = Colors.White;
    }

    /// <summary>敌方弹珠聚焦 ◎ 弹入（参考 100bcards <c>.favorite.pop</c>），播完回调可接续呼吸循环。</summary>
    public static Tween? PlayFocusPop(Control target, Action? onFinished = null)
    {
        if (!IsReadyForTween(target))
            return null;

        UiJuice.CenterPivot(target);
        target.Scale = new Vector2(0.55f, 0.55f);

        var tween = target.CreateTween();
        tween.TweenProperty(target, Control.PropertyName.Scale.ToString(), new Vector2(1.32f, 1.32f), 0.14f)
            .SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(target, Control.PropertyName.Scale.ToString(), Vector2.One, 0.18f)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        if (onFinished is not null)
            tween.TweenCallback(Callable.From(onFinished));
        return tween;
    }

    /// <summary>敌方弹珠聚焦 ◎ 呼吸缩放循环；返回的 Tween 由调用方持有并在取消标记 / 离场时 Kill。</summary>
    public static Tween? PlayFocusBreath(Control target)
    {
        if (!IsReadyForTween(target) || !target.Visible)
            return null;

        UiJuice.CenterPivot(target);
        var loop = target.CreateTween().SetLoops();
        loop.TweenProperty(target, Control.PropertyName.Scale.ToString(), new Vector2(1.14f, 1.14f), 0.72f)
            .SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
        loop.TweenProperty(target, Control.PropertyName.Scale.ToString(), Vector2.One, 0.72f)
            .SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
        return loop;
    }

    private static void EnsureOffsetTransform(Control node) => UiJuice.EnsureVisualOffset(node);

    private static bool IsReadyForTween(Control node) =>
        GodotObject.IsInstanceValid(node) && node.IsInsideTree();
}