using KemoCard.Domain.Presentation;
using System.Threading;
using System.Threading.Tasks;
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
    /// 等待一个 Godot <see cref="Tween"/> 结束：同时监听 <c>Finished</c>、节点离树与表现取消令牌。
    /// Godot 4 中 <c>Tween.Kill()</c> 或节点释放不会发 <c>Finished</c>，直接 <c>await ToSignal</c> 会永久挂起。
    /// </summary>
    public static async Task AwaitTweenAsync(Node node, Tween tween, bool throwOnCancellation = true)
    {
        var token = CombatPlaybackContext.Token;
        var nodeValid = GodotObject.IsInstanceValid(node) && node.IsInsideTree();
        var tweenValid = GodotObject.IsInstanceValid(tween);
        if (!nodeValid || !tweenValid || token.IsCancellationRequested)
        {
            if (tweenValid)
                tween.Kill();
            if (token.IsCancellationRequested && throwOnCancellation)
                token.ThrowIfCancellationRequested();
            return;
        }

        var completion = new TaskCompletionSource();
        var finished = false;
        Action onFinished = () =>
        {
            finished = true;
            completion.TrySetResult();
        };
        Action onNodeExited = () => completion.TrySetResult();
        tween.Finished += onFinished;
        node.TreeExited += onNodeExited;
        var registration = RegisterToken(token, completion);
        try
        {
            await completion.Task;
        }
        finally
        {
            // 取消回调内联恢复时不要在同回调里 Dispose 注册（避免自等待）；令牌源随后会释放。
            if (!token.IsCancellationRequested)
                registration.Dispose();
            if (GodotObject.IsInstanceValid(node))
                node.TreeExited -= onNodeExited;
            if (GodotObject.IsInstanceValid(tween))
            {
                try
                {
                    tween.Finished -= onFinished;
                }
                catch (ObjectDisposedException)
                {
                    // Tween 已随节点释放：无需再解绑。
                }
            }
        }

        if (finished)
            return;

        if (GodotObject.IsInstanceValid(tween))
            tween.Kill();
        // 节点离树且令牌未取消（例如特效自毁）时由调用方自行检查有效性；只有令牌取消才抛以中止播放链。
        if (token.IsCancellationRequested && throwOnCancellation)
            token.ThrowIfCancellationRequested();
    }

    /// <summary>等待一帧（<c>ProcessFrame</c>），同样可被节点离树或播放取消唤醒。</summary>
    public static async Task NextFrameAsync(Node node, bool throwOnCancellation = true)
    {
        var token = CombatPlaybackContext.Token;
        if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree() || token.IsCancellationRequested)
        {
            if (token.IsCancellationRequested && throwOnCancellation)
                token.ThrowIfCancellationRequested();
            return;
        }

        var tree = node.GetTree();
        if (tree is null)
            return;

        var completion = new TaskCompletionSource();
        Action onFrame = () => completion.TrySetResult();
        Action onNodeExited = () => completion.TrySetResult();
        tree.ProcessFrame += onFrame;
        node.TreeExited += onNodeExited;
        var registration = RegisterToken(token, completion);
        try
        {
            await completion.Task;
        }
        finally
        {
            if (!token.IsCancellationRequested)
                registration.Dispose();
            if (GodotObject.IsInstanceValid(tree))
                tree.ProcessFrame -= onFrame;
            if (GodotObject.IsInstanceValid(node))
                node.TreeExited -= onNodeExited;
        }

        if (token.IsCancellationRequested && throwOnCancellation)
            token.ThrowIfCancellationRequested();
    }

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
        var origin = node.OffsetTransformPosition;
        var tween = node.CreateTween().SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(node, Control.PropertyName.OffsetTransformPosition.ToString(), targetOffset, duration);
        try
        {
            await AwaitTweenAsync(node, tween);
        }
        catch
        {
            if (GodotObject.IsInstanceValid(node))
                node.OffsetTransformPosition = origin;
            throw;
        }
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
        try
        {
            await AwaitTweenAsync(node, tween);
        }
        finally
        {
            if (GodotObject.IsInstanceValid(node))
                node.OffsetTransformPosition = Vector2.Zero;
        }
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

    public static async Task PulseAsync(Control node, float scale, float duration, bool throwOnCancellation = true)
    {
        if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
            return;

        var origin = node.Scale;
        node.PivotOffset = node.Size / 2f;
        var tween = node.CreateTween().SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(node, Control.PropertyName.Scale.ToString(), origin * scale, duration / 2f);
        tween.TweenProperty(node, Control.PropertyName.Scale.ToString(), origin, duration / 2f);
        try
        {
            await AwaitTweenAsync(node, tween, throwOnCancellation);
        }
        finally
        {
            if (GodotObject.IsInstanceValid(node))
                node.Scale = origin;
        }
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
        try
        {
            await AwaitTweenAsync(node, tween);
        }
        finally
        {
            if (GodotObject.IsInstanceValid(node))
                node.OffsetTransformPosition = origin;
        }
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

        try
        {
            await AwaitTweenAsync(node, tween);
        }
        finally
        {
            if (GodotObject.IsInstanceValid(node))
            {
                node.OffsetTransformPosition = origin;
                node.OffsetTransformScale = Vector2.One;
            }
        }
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
        // 舞台震动为即发即忘：重开/取消时静默停止，不向无人观察的任务抛取消异常；终态/取消都收回原位。
        try
        {
            await AwaitTweenAsync(node, tween, throwOnCancellation: false);
        }
        finally
        {
            if (GodotObject.IsInstanceValid(node))
                node.OffsetTransformPosition = Vector2.Zero;
        }
    }

    /// <summary>短顿帧停顿（按演出倍速缩放）。</summary>
    public static Task HitStopAsync(Node node, float seconds) =>
        WaitAsync(node, PresentationSettings.ScaleDuration(seconds));

    public static async Task FadeAsync(CanvasItem node, float targetAlpha, float duration)
    {
        if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
            return;

        var target = node.Modulate with { A = targetAlpha };
        var origin = node.Modulate;
        var tween = node.CreateTween();
        tween.TweenProperty(node, CanvasItem.PropertyName.Modulate.ToString(), target, duration);
        try
        {
            await AwaitTweenAsync(node, tween);
        }
        catch
        {
            if (GodotObject.IsInstanceValid(node))
                node.Modulate = origin;
            throw;
        }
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
        try
        {
            await AwaitTweenAsync(node, tween);
        }
        finally
        {
            if (GodotObject.IsInstanceValid(node))
                node.Modulate = origin;
        }
    }

    /// <summary>等待一段时间（走场景树计时器，暂停时随之暂停；节点离树 / 播放取消时立即唤醒）。</summary>
    public static async Task WaitAsync(Node node, float seconds, bool throwOnCancellation = true)
    {
        var token = CombatPlaybackContext.Token;
        if (seconds <= 0f)
            return;
        if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree() || token.IsCancellationRequested)
        {
            if (token.IsCancellationRequested && throwOnCancellation)
                token.ThrowIfCancellationRequested();
            return;
        }

        var tree = node.GetTree();
        if (tree is null)
            return;

        var timer = tree.CreateTimer(seconds);
        var completion = new TaskCompletionSource();
        Action onTimeout = () => completion.TrySetResult();
        Action onNodeExited = () => completion.TrySetResult();
        timer.Timeout += onTimeout;
        node.TreeExited += onNodeExited;
        var registration = RegisterToken(token, completion);
        try
        {
            await completion.Task;
        }
        finally
        {
            if (!token.IsCancellationRequested)
                registration.Dispose();
            if (GodotObject.IsInstanceValid(timer))
            {
                try
                {
                    timer.Timeout -= onTimeout;
                }
                catch (ObjectDisposedException)
                {
                    // 计时器已自动释放：无需再解绑。
                }
            }
            if (GodotObject.IsInstanceValid(node))
                node.TreeExited -= onNodeExited;
        }

        if (token.IsCancellationRequested && throwOnCancellation)
            token.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// 登记取消回调；令牌源已在正常播放结束后释放时（即发即忘的飘字/尾迹仍可能继续等待），
    /// 视为无取消上下文而不是抛 <see cref="ObjectDisposedException"/>。
    /// </summary>
    private static CancellationTokenRegistration RegisterToken(CancellationToken token, TaskCompletionSource completion)
    {
        if (!token.CanBeCanceled)
            return default;

        try
        {
            return token.Register(static state => ((TaskCompletionSource)state!).TrySetResult(), completion);
        }
        catch (ObjectDisposedException)
        {
            return default;
        }
    }
}
