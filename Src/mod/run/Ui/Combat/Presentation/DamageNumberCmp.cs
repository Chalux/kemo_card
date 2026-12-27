using KemoCard.Domain.Presentation;
using System;
using System.Threading.Tasks;
using Godot;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

public enum DamageNumberStyle
{
    Normal,
    Heavy,
    Heal,
    Accent,
}

/// <summary>伤害 / 治疗飘字：带描边、防重叠散射、抛物线弹跳缩放后淡出并自毁。</summary>
public partial class DamageNumberCmp : BaseCmp
{
    private static int _scatterCounter;

    [Export] private Label? _label;

    public async Task PlayAsync(
        Vector2 globalCenter,
        string text,
        Color color,
        float duration,
        DamageNumberStyle style = DamageNumberStyle.Normal)
    {
        if (!GodotObject.IsInstanceValid(this))
            return;
        if (!IsInsideTree())
        {
            QueueFree();
            return;
        }

        try
        {
            if (_label != null)
            {
                var hdrBoost = PresentationSettings.HighVisualEffectsEnabled
                    ? style switch
                    {
                        DamageNumberStyle.Heavy => 1.28f,
                        DamageNumberStyle.Accent => 1.22f,
                        DamageNumberStyle.Heal => 1.12f,
                        _ => 1.0f,
                    }
                    : 1.0f;
                _label.Text = style == DamageNumberStyle.Heavy ? $"{text}!" : text;
                _label.SelfModulate = new Color(color.R * hdrBoost, color.G * hdrBoost, color.B * hdrBoost, color.A);
            }

            duration = MathF.Max(0.18f, PresentationSettings.ScaleDuration(duration));

            // 先让 Label 按文字算出尺寸，再居中到目标点。
            await UnitTweens.NextFrameAsync(this, throwOnCancellation: false);
            if (!GodotObject.IsInstanceValid(this) || !IsInsideTree() || CombatPlaybackContext.IsCancelled)
                return;

            // 确定性交错散射，避免连续多段命中完全叠在同一像素上。
            var idx = System.Threading.Interlocked.Increment(ref _scatterCounter);
            var hashA = ((idx * 37) % 17) / 8f - 1f;
            var hashB = ((idx * 53) % 13) / 6f - 1f;
            var scatter = new Vector2(hashA * 18f, hashB * 8f);
            var driftX = hashA * (style == DamageNumberStyle.Heavy ? 22f : 14f);
            var peakLift = style switch
            {
                DamageNumberStyle.Heavy => 58f,
                DamageNumberStyle.Heal => 44f,
                DamageNumberStyle.Accent => 50f,
                _ => 42f,
            };
            var peakScale = style switch
            {
                DamageNumberStyle.Heavy => 1.90f,
                DamageNumberStyle.Accent => 1.54f,
                DamageNumberStyle.Heal => 1.24f,
                _ => 1.35f,
            };
            var settleScale = style == DamageNumberStyle.Heavy ? 1.18f : 1f;
            var endDropRatio = style == DamageNumberStyle.Heal ? 0.92f : 0.68f;

            GlobalPosition = globalCenter - Size / 2f + scatter;
            UiJuice.CenterPivot(this);
            Scale = Vector2.One * peakScale;
            Modulate = Modulate with { A = 1f };

            var startPos = Position;
            var apexPos = startPos + new Vector2(driftX * 0.6f, -peakLift);
            var endPos = startPos + new Vector2(driftX, -peakLift * endDropRatio);

            var tween = CreateTween().SetParallel(true);
            tween.TweenProperty(this, Control.PropertyName.Position.ToString(), apexPos, duration * 0.42f)
                .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            tween.TweenProperty(this, Control.PropertyName.Position.ToString(), endPos, duration * 0.58f)
                .SetDelay(duration * 0.42f)
                .SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.In);
            tween.TweenProperty(this, Control.PropertyName.Scale.ToString(), Vector2.One * settleScale, duration * 0.30f)
                .SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
            tween.TweenProperty(this, CanvasItem.PropertyName.Modulate.ToString(), Modulate with { A = 0f }, duration * 0.35f)
                .SetDelay(duration * 0.65f);
            await UnitTweens.AwaitTweenAsync(this, tween, throwOnCancellation: false);
        }
        finally
        {
            if (GodotObject.IsInstanceValid(this) && !IsQueuedForDeletion())
                QueueFree();
        }
    }
}
