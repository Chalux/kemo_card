using Godot;

namespace KemoCard.Frame.UI;

/// <summary>
/// 全项目通用的轻量 UI 动效原语（借鉴 100bcards.com 的 <c>cubic-bezier(.2,.8,.2,1)</c> 脆快起手与丝滑减速、
/// 弹层滑入、数值跳动与卡片/按钮按压微动）。
/// 位移与旋转一律走 Godot 4.7 纯视觉 <see cref="Control.OffsetTransformPosition"/>，
/// 不干扰容器排版与点击命中区域。
/// </summary>
public static class UiJuice
{
    private static readonly string OffsetPositionProperty = Control.PropertyName.OffsetTransformPosition.ToString();
    private static readonly string OffsetScaleProperty = Control.PropertyName.OffsetTransformScale.ToString();
    private static readonly string ScaleProperty = Control.PropertyName.Scale.ToString();
    private static readonly string ModulateProperty = CanvasItem.PropertyName.Modulate.ToString();

    public static bool CanAnimate(Node? node) =>
        node is not null && GodotObject.IsInstanceValid(node) && node.IsInsideTree();

    public static void EnsureVisualOffset(Control node)
    {
        node.OffsetTransformVisualOnly = true;
        node.OffsetTransformEnabled = true;
        node.OffsetTransformPivot = Vector2.Zero;
        node.OffsetTransformPivotRatio = new Vector2(0.5f, 0.5f);
    }

    public static void CenterPivot(Control node)
    {
        node.PivotOffset = Vector2.Zero;
        node.PivotOffsetRatio = new Vector2(0.5f, 0.5f);
        node.OffsetTransformPivot = Vector2.Zero;
        node.OffsetTransformPivotRatio = new Vector2(0.5f, 0.5f);
    }

    public static void ResetVisual(Control? node)
    {
        if (node is null || !GodotObject.IsInstanceValid(node))
            return;

        node.OffsetTransformPosition = Vector2.Zero;
        node.OffsetTransformRotation = 0f;
        node.OffsetTransformScale = Vector2.One;
        node.Scale = Vector2.One;
        node.Modulate = Colors.White;
    }

    /// <summary>弹窗 / 面板入场（下方轻滑 + 0.96→1.0 展开 + 渐显）。</summary>
    public static Tween? PlaySheetEnter(
        Control panel,
        float offsetY = 24f,
        float startScale = 0.96f,
        float duration = 0.26f,
        Action? onFinished = null)
    {
        if (!CanAnimate(panel))
        {
            onFinished?.Invoke();
            return null;
        }

        EnsureVisualOffset(panel);
        CenterPivot(panel);
        panel.OffsetTransformPosition = new Vector2(0f, offsetY);
        panel.Scale = new Vector2(startScale, startScale);
        panel.Modulate = new Color(1f, 1f, 1f, 0f);

        var tween = panel.CreateTween().SetParallel(true).SetPauseMode(Tween.TweenPauseMode.Process);
        tween.TweenProperty(panel, OffsetPositionProperty, Vector2.Zero, duration)
            .SetTrans(Tween.TransitionType.Quint).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(panel, ScaleProperty, Vector2.One, duration)
            .SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(panel, ModulateProperty, Colors.White, duration * 0.65f)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);

        if (onFinished is not null)
            tween.Chain().TweenCallback(Callable.From(onFinished));

        return tween;
    }

    /// <summary>遮罩 / 面板柔和淡入。</summary>
    public static Tween? PlayFadeIn(CanvasItem target, float duration = 0.20f, Action? onFinished = null)
    {
        if (!CanAnimate(target))
        {
            onFinished?.Invoke();
            return null;
        }

        var finalColor = target.Modulate with { A = 1f };
        target.Modulate = finalColor with { A = 0f };
        var tween = target.CreateTween().SetPauseMode(Tween.TweenPauseMode.Process);
        tween.TweenProperty(target, ModulateProperty, finalColor, duration)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        if (onFinished is not null)
            tween.TweenCallback(Callable.From(onFinished));
        return tween;
    }

    /// <summary>短促过冲弹跳（适合计数变化、徽章、充能球入队等反馈）。</summary>
    public static Tween? PlayPop(
        Control target,
        float peakScale = 1.15f,
        float duration = 0.24f,
        Color? flashColor = null)
    {
        if (!CanAnimate(target))
            return null;

        CenterPivot(target);
        var tween = target.CreateTween().SetParallel(true);
        tween.TweenProperty(target, ScaleProperty, new Vector2(peakScale, peakScale), duration * 0.36f)
            .SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(target, ScaleProperty, Vector2.One, duration * 0.64f)
            .SetDelay(duration * 0.36f)
            .SetTrans(Tween.TransitionType.Quint).SetEase(Tween.EaseType.Out);

        if (flashColor is { } flash)
        {
            tween.TweenProperty(target, ModulateProperty, flash, duration * 0.28f)
                .SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
            tween.TweenProperty(target, ModulateProperty, Colors.White, duration * 0.72f)
                .SetDelay(duration * 0.28f)
                .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        }

        return tween;
    }

    /// <summary>卡片 / 槽位通用的悬停轻浮与按压压缩反馈（纯视觉变换，不改布局）。</summary>
    public static Tween? PlayInteractiveState(
        Control target,
        bool hovered,
        bool pressed,
        float liftY = -4f,
        float hoverScale = 1.04f,
        float pressScale = 0.95f,
        float hoverBright = 1.07f,
        bool animateModulate = true)
    {
        if (!CanAnimate(target))
            return null;

        EnsureVisualOffset(target);
        CenterPivot(target);

        Vector2 destOffset;
        Vector2 destScale;
        Color destModulate;
        float duration;
        Tween.TransitionType scaleTrans;
        Tween.EaseType scaleEase;

        if (pressed)
        {
            destOffset = new Vector2(0f, 2f);
            destScale = new Vector2(pressScale, pressScale);
            destModulate = new Color(0.95f, 0.95f, 0.98f, target.Modulate.A);
            duration = 0.06f;
            scaleTrans = Tween.TransitionType.Quad;
            scaleEase = Tween.EaseType.In;
        }
        else if (hovered)
        {
            destOffset = new Vector2(0f, liftY);
            destScale = new Vector2(hoverScale, hoverScale);
            destModulate = new Color(hoverBright, hoverBright, hoverBright, target.Modulate.A);
            duration = 0.18f;
            scaleTrans = Tween.TransitionType.Back;
            scaleEase = Tween.EaseType.Out;
        }
        else
        {
            destOffset = Vector2.Zero;
            destScale = Vector2.One;
            destModulate = new Color(1f, 1f, 1f, target.Modulate.A);
            duration = 0.24f;
            scaleTrans = Tween.TransitionType.Quint;
            scaleEase = Tween.EaseType.Out;
        }

        var tween = target.CreateTween().SetParallel(true);
        tween.TweenProperty(target, OffsetPositionProperty, destOffset, duration)
            .SetTrans(Tween.TransitionType.Quint).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(target, OffsetScaleProperty, destScale, duration)
            .SetTrans(scaleTrans).SetEase(scaleEase);
        // 宿主另有 Modulate 动画（如充能球触发闪光）时关闭提亮，避免两条 tween 抢同一通道。
        if (animateModulate)
        {
            tween.TweenProperty(target, ModulateProperty, destModulate, duration)
                .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        }

        return tween;
    }
}
