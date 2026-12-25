using System;
using System.Threading.Tasks;
using Godot;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>
/// 充能球入槽的轻量拖尾飞行演出：纯 <see cref="_Draw"/> 绘出核心光球 + 5 枚渐隐尾迹 + 抵达微爆，
/// 不创建子节点树，播完自动 <see cref="Node.QueueFree"/>。
/// </summary>
public partial class OrbFlightFx : Control
{
    private Vector2 _start;
    private Vector2 _control;
    private Vector2 _end;
    private Color _color;
    private float _progress;
    private float _burst;

    public OrbFlightFx()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);
    }

    public async Task PlayAsync(Vector2 fromGlobal, Vector2 toGlobal, Color color, float duration)
    {
        if (!GodotObject.IsInstanceValid(this))
            return;

        if (!IsInsideTree() || duration <= 0f)
        {
            QueueFree();
            return;
        }

        try
        {
            var toLocal = GetGlobalTransform().AffineInverse();
            _start = toLocal * fromGlobal;
            _end = toLocal * toGlobal;
            var mid = (_start + _end) * 0.5f;
            var lift = Math.Clamp(_start.DistanceTo(_end) * 0.25f, 36f, 110f);
            _control = mid + Vector2.Up * lift;
            _color = color;
            _progress = 0f;
            _burst = 0f;

            var tween = CreateTween();
            tween.TweenMethod(Callable.From<float>(t =>
            {
                _progress = t;
                QueueRedraw();
            }), 0f, 1f, duration).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.InOut);
            tween.TweenMethod(Callable.From<float>(t =>
            {
                _burst = t;
                QueueRedraw();
            }), 0f, 1f, 0.14f).SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
            await UnitTweens.AwaitTweenAsync(this, tween);
        }
        finally
        {
            if (GodotObject.IsInstanceValid(this) && !IsQueuedForDeletion())
                QueueFree();
        }
    }

    public override void _Draw()
    {
        if (_burst > 0f)
        {
            var radius = Mathf.Lerp(8f, 30f, _burst);
            var alpha = (1f - _burst) * 0.85f;
            DrawArc(_end, radius, 0f, MathF.Tau, 24, _color with { A = alpha }, 3f, antialiased: true);
            DrawCircle(_end, Mathf.Lerp(10f, 2f, _burst), Colors.White with { A = alpha * 0.9f }, antialiased: true);
            return;
        }

        for (var i = 5; i >= 1; i--)
        {
            var t = MathF.Max(0f, _progress - i * 0.055f);
            var p = Sample(t);
            var fade = 1f - i / 6f;
            DrawCircle(p, Mathf.Lerp(4f, 8.5f, fade), _color with { A = 0.45f * fade }, antialiased: true);
        }

        var head = Sample(_progress);
        DrawCircle(head, 12f, _color with { A = 0.35f }, antialiased: true);
        DrawCircle(head, 7.5f, _color, antialiased: true);
        DrawCircle(head, 3.6f, Colors.White, antialiased: true);
    }

    private Vector2 Sample(float t) =>
        _start.Lerp(_control, t).Lerp(_control.Lerp(_end, t), t);
}
