using Godot;
using KemoCard.Frame.UI;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>
/// 单位节点通用的 Tween 小动作（位移 / 抖动 / 缩放脉冲 / 淡出 / 闪光）。
/// 全部以 <c>await</c> 形式返回，供 <see cref="CombatAnimator"/> 顺序编排；节点已失效时立即返回。
/// </summary>
public static class UnitTweens
{
    /// <summary>
    /// 移动到全局坐标：走 Godot 4.7 的 offset transform，位移记在布局之外的视觉偏移上，
    /// 容器重排（排序 / 尺寸变化）不会覆盖或重置位移（直接 tween position / global_position 会）。
    /// 目标按「目标全局坐标 − 布局原位」换算；无偏移时 <see cref="Control.GlobalPosition"/> 即布局原位。
    /// </summary>
    public static async Task MoveToAsync(Control node, Vector2 globalPosition, float duration)
    {
        if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
            return;

        EnsureOffsetTransform(node);
        // OffsetTransformPosition 处于节点局部坐标系；在 FitScaleBox 缩放 < 1 时需把全局位移差折算回局部尺度。
        var globalDelta = globalPosition - node.GlobalPosition;
        var canvasScale = node.GetGlobalTransformWithCanvas().Scale;
        var scaleX = MathF.Abs(canvasScale.X) > 1e-4f ? canvasScale.X : 1f;
        var scaleY = MathF.Abs(canvasScale.Y) > 1e-4f ? canvasScale.Y : 1f;
        var targetOffset = new Vector2(globalDelta.X / scaleX, globalDelta.Y / scaleY);
        var tween = node.CreateTween().SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(node, Control.PropertyName.OffsetTransformPosition.ToString(), targetOffset, duration);
        await node.ToSignal(tween, Tween.SignalName.Finished);
    }

    /// <summary>把视觉偏移收回 0（回到布局原位）；偏移已为 0 时立即返回。</summary>
    public static async Task ReturnHomeAsync(Control node, float duration)
    {
        if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
            return;

        if (node.OffsetTransformPosition == Vector2.Zero)
            return;

        var tween = node.CreateTween().SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(node, Control.PropertyName.OffsetTransformPosition.ToString(), Vector2.Zero, duration);
        await node.ToSignal(tween, Tween.SignalName.Finished);
    }

    /// <summary>
    /// 开启 offset transform 并选择「纯视觉」：只影响绘制，不动布局、不移点击判定区域。
    /// 容器子节点的位移 / 抖动都应走这里，否则会被容器的重排冲掉。
    /// </summary>
    private static void EnsureOffsetTransform(Control node)
    {
        node.OffsetTransformVisualOnly = true;
        node.OffsetTransformEnabled = true;
    }

    public static async Task PulseAsync(Control node, float scale, float duration)
    {
        if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
            return;

        var origin = node.Scale;
        node.PivotOffset = node.Size / 2f;
        var tween = node.CreateTween().SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(node, Control.PropertyName.Scale.ToString(), origin * scale, duration / 2f);
        tween.TweenProperty(node, Control.PropertyName.Scale.ToString(), origin, duration / 2f);
        await node.ToSignal(tween, Tween.SignalName.Finished);
    }

    public static async Task ShakeAsync(Control node, float amplitude, float duration)
    {
        if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
            return;

        EnsureOffsetTransform(node);
        var origin = node.OffsetTransformPosition;
        var tween = node.CreateTween();
        const int steps = 4;
        for (var i = 0; i < steps; i++)
        {
            var sign = i % 2 == 0 ? 1f : -1f;
            var falloff = 1f - (i / (float)steps);
            tween.TweenProperty(
                node,
                Control.PropertyName.OffsetTransformPosition.ToString(),
                origin + new Vector2(sign * amplitude * falloff, 0f),
                duration / (steps + 1));
        }

        tween.TweenProperty(node, Control.PropertyName.OffsetTransformPosition.ToString(), origin, duration / (steps + 1));
        await node.ToSignal(tween, Tween.SignalName.Finished);
    }

    /// <summary>受击挤压拉伸 + 2D 衰减抖动（纯视觉 OffsetTransform，不干扰容器排版）。</summary>
    public static async Task HitSquashAndShakeAsync(Control node, float amplitude, float duration)
    {
        if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree() || duration <= 0f)
            return;

        EnsureOffsetTransform(node);
        node.OffsetTransformPivot = Vector2.Zero;
        node.OffsetTransformPivotRatio = new Vector2(0.5f, 0.85f);
        var origin = node.OffsetTransformPosition;
        var tween = node.CreateTween().SetParallel(true);

        const int steps = 4;
        var stepDur = duration / (steps + 1);
        for (var i = 0; i < steps; i++)
        {
            var sign = i % 2 == 0 ? 1f : -1f;
            var falloff = 1f - (i / (float)steps);
            var target = origin + new Vector2(sign * amplitude * falloff, (i % 2 == 0 ? -1f : 1f) * amplitude * 0.22f * falloff);
            tween.TweenProperty(node, Control.PropertyName.OffsetTransformPosition.ToString(), target, stepDur)
                .SetDelay(i * stepDur);
        }
        tween.TweenProperty(node, Control.PropertyName.OffsetTransformPosition.ToString(), origin, stepDur)
            .SetDelay(steps * stepDur);

        tween.TweenProperty(node, Control.PropertyName.OffsetTransformScale.ToString(), new Vector2(1.12f, 0.88f), duration * 0.22f)
            .SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(node, Control.PropertyName.OffsetTransformScale.ToString(), new Vector2(0.96f, 1.04f), duration * 0.34f)
            .SetDelay(duration * 0.22f)
            .SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(node, Control.PropertyName.OffsetTransformScale.ToString(), Vector2.One, duration * 0.44f)
            .SetDelay(duration * 0.56f)
            .SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);

        await node.ToSignal(tween, Tween.SignalName.Finished);
    }

    /// <summary>舞台震动：受设置项 <see cref="PresentationSettings.ScreenShakeEnabled"/> 控制。</summary>
    public static async Task StageShakeAsync(Control? node, float amplitude, float duration)
    {
        if (!PresentationSettings.ScreenShakeEnabled || node is null
            || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree() || duration <= 0f)
        {
            return;
        }

        EnsureOffsetTransform(node);
        var tween = node.CreateTween();
        const int steps = 6;
        var stepDur = duration / (steps + 1);
        for (var i = 0; i < steps; i++)
        {
            var falloff = 1f - (i / (float)steps);
            var sx = i % 2 == 0 ? 1f : -1f;
            var sy = (i % 3 == 0 ? -1f : 1f) * 0.55f;
            tween.TweenProperty(
                node,
                Control.PropertyName.OffsetTransformPosition.ToString(),
                new Vector2(sx * amplitude * falloff, sy * amplitude * falloff),
                stepDur);
        }
        tween.TweenProperty(node, Control.PropertyName.OffsetTransformPosition.ToString(), Vector2.Zero, stepDur);
        await node.ToSignal(tween, Tween.SignalName.Finished);
    }

    /// <summary>短顿帧停顿（按演出倍速缩放）。</summary>
    public static Task HitStopAsync(Node node, float seconds) =>
        WaitAsync(node, PresentationSettings.ScaleDuration(seconds));

    public static async Task FadeAsync(CanvasItem node, float targetAlpha, float duration)
    {
        if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
            return;

        var target = node.Modulate with { A = targetAlpha };
        var tween = node.CreateTween();
        tween.TweenProperty(node, CanvasItem.PropertyName.Modulate.ToString(), target, duration);
        await node.ToSignal(tween, Tween.SignalName.Finished);
    }

    /// <summary>短暂提亮再复原（受击 / 球亮起 / 图标弹入的通用高亮）。</summary>
    public static async Task FlashAsync(CanvasItem node, Color flashColor, float duration)
    {
        if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
            return;

        var origin = node.Modulate;
        var tween = node.CreateTween();
        tween.TweenProperty(node, CanvasItem.PropertyName.Modulate.ToString(), flashColor, duration / 2f);
        tween.TweenProperty(node, CanvasItem.PropertyName.Modulate.ToString(), origin, duration / 2f);
        await node.ToSignal(tween, Tween.SignalName.Finished);
    }

    /// <summary>等待一段时间（走场景树计时器，暂停时随之暂停）。</summary>
    public static async Task WaitAsync(Node node, float seconds)
    {
        if (seconds <= 0f || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
            return;

        await node.ToSignal(node.GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);
    }
}