using System.Globalization;
using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Global.Ui.Themes;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>
/// 弹珠阶段结算前的 Balatro 风格「Count × 攻击力 = 结果」过场特效：
/// 右上角 Count 飞到屏幕中间偏左落位弹跳，随后「× 攻击力」砸入，
/// 双方内收闪光并炸出金色总伤害结果、冲击波与星芒粒子，定格后收束交棒给角色攻击动作。
/// 2026-12-02 起攻击力为「归属者 + 追打者折算」的总攻击力，且不再区分物攻/魔攻。
/// </summary>
public partial class MarbleSettlementFxCmp : BaseCmp
{
    private static readonly Color ChipBg = new("102645");
    private static readonly Color ChipBorder = new("38bdf8");
    private static readonly Color PhysMultBg = new("461326");
    private static readonly Color PhysMultBorder = new("ff5478");
    private static readonly Color ResultBg = new("1d142b");
    private static readonly Color ResultBorder = new("ffd166");
    private static readonly Color HealChipBg = new("3b1236");
    private static readonly Color HealChipBorder = new("ff6ec7");
    private static readonly Color HealMultBg = new("18382e");
    private static readonly Color HealMultBorder = new("5cf29a");
    private static readonly Color HealResultBg = new("2b1230");
    private static readonly Color HealResultBorder = new("ff8bd6");
    private static readonly Color OutlineColor = new(0.04f, 0.02f, 0.10f, 0.94f);

    private static readonly Vector2 ChipSize = new(148f, 76f);
    private static readonly Vector2 ResultSize = new(276f, 86f);
    private const float HorizontalSpread = 98f;
    private const float TopRowOffsetY = -28f;
    private const float ResultOffsetY = 66f;

    private readonly TaskCompletionSource _completion = new();
    private readonly MarbleAudioSynth _audio = new();
    private readonly List<Spark> _sparks = new(20);
    private readonly StyleBoxFlat _chipBox = CreateCardStyle(ChipBg, ChipBorder);
    private readonly StyleBoxFlat _multBox = CreateCardStyle(PhysMultBg, PhysMultBorder);
    private readonly StyleBoxFlat _resultBox = CreateCardStyle(ResultBg, ResultBorder, borderWidth: 3, cornerRadius: 14);

    private AudioStreamPlayer? _sfx;
    private bool _hasReveal;
    private float _targetResult;
    private Vector2 _fromLocal;
    private Vector2 _anchor;
    private float _elapsed;
    private bool _playing;
    private bool _chipChimePlayed;
    private bool _multChimePlayed;
    private bool _resultBurstPlayed;
    private string _countCaption = "";
    private string _attackCaption = "";
    private string _totalCaption = "";
    private string _countText = "";
    private string _attackText = "";
    private Color _chipBg = ChipBg;
    private Color _chipAccent = ChipBorder;
    private Color _multAccent = PhysMultBorder;
    private Color _resultBg = ResultBg;
    private Color _resultAccent = ResultBorder;

    private static float T1 => CombatAnimationTiming.MarbleSettlementCountFly;
    private static float T2 => T1 + CombatAnimationTiming.MarbleSettlementMultPop;
    private static float T3 => T2 + CombatAnimationTiming.MarbleSettlementBeat;
    private static float T4 => T3 + CombatAnimationTiming.MarbleSettlementResultSlam;
    private static float T5 => T4 + CombatAnimationTiming.MarbleSettlementHold;
    private static float T6 => T5 + CombatAnimationTiming.MarbleSettlementExit;

    /// <summary>数值格式化：整数不带小数，小数保留 1 位。</summary>
    public static string FormatNumber(float value)
    {
        if (!float.IsFinite(value))
            return "0";
        var clamped = MathF.Max(0f, value);
        var rounded = MathF.Round(clamped);
        if (MathF.Abs(clamped - rounded) < 0.05f)
        {
            // float 的整数结果可能超过 int 范围（极大 Count × 攻击力），不能直接强转。
            return rounded < int.MaxValue
                ? ((int)rounded).ToString(CultureInfo.InvariantCulture)
                : clamped.ToString("0", CultureInfo.InvariantCulture);
        }

        return clamped.ToString("0.#", CultureInfo.InvariantCulture);
    }

    public Task PlayAsync(Vector2 fromGlobal, MarbleSettlementRevealEvent evt, AudioStreamPlayer? sfx = null) =>
        PlayCoreAsync(
            fromGlobal,
            evt.TotalCount,
            evt.Attack,
            evt.Result,
            Localization.Tr("UI_MARBLE_CALC_COUNT"),
            Localization.Tr("UI_MARBLE_CALC_ATK"),
            Localization.Tr("UI_MARBLE_CALC_TOTAL"),
            ChipBg,
            ChipBorder,
            PhysMultBg,
            PhysMultBorder,
            ResultBg,
            ResultBorder,
            sfx);

    /// <summary>播放粉色治疗主题的 Balatro 风格「治疗点数 × 回复量 = 总治疗」过场动效。</summary>
    public Task PlayHealAsync(Vector2 fromGlobal, MarbleHealSettlementRevealEvent evt, AudioStreamPlayer? sfx = null) =>
        PlayCoreAsync(
            fromGlobal,
            evt.TotalHealCount,
            evt.HealPower,
            evt.Result,
            Localization.Tr("UI_MARBLE_CALC_HEAL_COUNT"),
            Localization.Tr("UI_MARBLE_CALC_HEAL_POWER"),
            Localization.Tr("UI_MARBLE_CALC_HEAL_TOTAL"),
            HealChipBg,
            HealChipBorder,
            HealMultBg,
            HealMultBorder,
            HealResultBg,
            HealResultBorder,
            sfx);

    private Task PlayCoreAsync(
        Vector2 fromGlobal,
        int totalCount,
        float factor,
        float result,
        string countCaption,
        string factorCaption,
        string totalCaption,
        Color chipBg,
        Color chipAccent,
        Color multBg,
        Color multAccent,
        Color resultBg,
        Color resultAccent,
        AudioStreamPlayer? sfx)
    {
        if (!IsInsideTree())
            return Task.CompletedTask;

        _hasReveal = true;
        _targetResult = result;
        _sfx = sfx;
        _elapsed = 0f;
        _playing = true;
        _chipChimePlayed = false;
        _multChimePlayed = false;
        _resultBurstPlayed = false;
        _sparks.Clear();

        SetAnchorsPreset(LayoutPreset.FullRect);
        SetOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;

        var parent = GetParent() as Control;
        var area = parent is { Size.X: > 1f, Size.Y: > 1f }
            ? parent.Size
            : GetViewportRect().Size;

        var inverse = GetGlobalTransform().AffineInverse();
        _fromLocal = inverse * fromGlobal;
        // 屏幕中间偏左：避开右侧敌方与底部手牌，聚焦在己方与中央交界处。
        _anchor = new Vector2(area.X * 0.36f, area.Y * 0.44f);

        _countCaption = countCaption;
        _attackCaption = factorCaption;
        _totalCaption = totalCaption;
        _countText = totalCount.ToString(CultureInfo.InvariantCulture);
        _attackText = FormatNumber(factor);

        _chipBg = chipBg;
        _chipAccent = chipAccent;
        _multAccent = multAccent;
        _resultBg = resultBg;
        _resultAccent = resultAccent;

        _chipBox.BgColor = _chipBg;
        _chipBox.BorderColor = _chipAccent;
        _multBox.BgColor = multBg;
        _multBox.BorderColor = _multAccent;
        _resultBox.BgColor = _resultBg;
        _resultBox.BorderColor = _resultAccent;

        QueueRedraw();
        return _completion.Task;
    }

    public override void _Process(double delta)
    {
        if (!_playing || !_hasReveal)
            return;

        var dt = (float)Math.Clamp(delta, 0d, 0.1d);
        _elapsed += dt;

        if (!_chipChimePlayed && _elapsed >= T1 * 0.82f)
        {
            _chipChimePlayed = true;
            _audio.PlaySettlementChip(_sfx);
        }

        if (!_multChimePlayed && _elapsed >= T1 + 0.02f)
        {
            _multChimePlayed = true;
            _audio.PlaySettlementMult(_sfx);
        }

        if (!_resultBurstPlayed && _elapsed >= T3)
        {
            _resultBurstPlayed = true;
            _audio.PlaySettlementResult(_sfx);
            SpawnResultSparks(_anchor + new Vector2(0f, ResultOffsetY));
        }

        UpdateSparks(dt);
        QueueRedraw();

        if (_elapsed >= T6)
            Finish();
    }

    public override void _Draw()
    {
        if (!_playing || !_hasReveal)
            return;

        var font = GetThemeDefaultFont();
        if (font is null)
            return;

        var exitT = _elapsed > T5 ? Math.Clamp((_elapsed - T5) / MathF.Max(0.001f, T6 - T5), 0f, 1f) : 0f;
        var globalAlpha = 1f - exitT * exitT;
        if (globalAlpha <= 0.01f)
            return;

        var globalScale = 1f - exitT * 0.12f;

        // 合算瞬间的微震（Balatro 砸落质感）。
        var slamElapsed = _elapsed - T3;
        var shake = Vector2.Zero;
        if (slamElapsed is >= 0f and < 0.24f)
        {
            var decay = 1f - slamElapsed / 0.24f;
            var amp = 6.5f * decay * decay;
            shake = new Vector2(MathF.Sin(slamElapsed * 95f) * amp, MathF.Cos(slamElapsed * 112f) * amp * 0.65f);
        }

        var origin = _anchor + shake;
        var countHome = origin + new Vector2(-HorizontalSpread, TopRowOffsetY);
        var timesHome = origin + new Vector2(0f, TopRowOffsetY);
        var atkHome = origin + new Vector2(HorizontalSpread, TopRowOffsetY);
        var resultHome = origin + new Vector2(0f, ResultOffsetY);

        // 合算蓄力与双卡内收脉冲。
        var beatT = _elapsed >= T2 && _elapsed < T3
            ? Math.Clamp((_elapsed - T2) / MathF.Max(0.001f, T3 - T2), 0f, 1f)
            : 0f;
        var slamPunch = slamElapsed is >= 0f and < 0.22f
            ? MathF.Sin(slamElapsed / 0.22f * MathF.PI)
            : 0f;
        var inwardPull = slamPunch * 15f;
        var pairFlash = slamElapsed is >= 0f and < 0.18f ? 1f - slamElapsed / 0.18f : 0f;

        // 1) Count 筹码：从右上角弧线飞向中间偏左。
        var flyT = Math.Clamp(_elapsed / MathF.Max(0.001f, T1), 0f, 1f);
        var flyEase = EaseOutCubic(flyT);
        var arc = Vector2.Up * (MathF.Sin(flyT * MathF.PI) * 42f);
        var countPos = _fromLocal.Lerp(countHome, flyEase) + arc + new Vector2(inwardPull, 0f);
        var countLandT = Math.Clamp((_elapsed - T1 * 0.72f) / 0.24f, 0f, 1f);
        var countPop = countLandT > 0f && countLandT < 1f ? MathF.Sin(countLandT * MathF.PI) * 0.26f : 0f;
        var countScale = (Mathf.Lerp(0.45f, 1f, EaseOutBack(Math.Clamp(flyT * 1.1f, 0f, 1f))) + countPop + beatT * 0.05f + slamPunch * 0.14f) * globalScale;
        var countRot = Mathf.Lerp(0.14f, -0.025f, flyEase) + (countLandT > 0f && countLandT < 1f ? MathF.Sin(countLandT * MathF.Tau) * 0.07f * (1f - countLandT) : 0f);
        var countFlash = MathF.Max(pairFlash, countLandT is > 0f and < 0.6f ? 1f - countLandT / 0.6f : 0f);

        DrawChipCard(font, countPos, ChipSize, _chipBox, _chipAccent, _countCaption, _countText, countScale, countRot, globalAlpha, countFlash);

        // 2) × 乘号与攻击力筹码。
        if (_elapsed >= T1)
        {
            var multT = Math.Clamp((_elapsed - T1) / MathF.Max(0.001f, T2 - T1), 0f, 1f);
            var timesScale = EaseOutBack(Math.Clamp(multT * 1.35f, 0f, 1f)) * (1f + slamPunch * 0.22f) * globalScale;
            var timesRot = (1f - EaseOutCubic(multT)) * -0.45f;
            var timesAlpha = Math.Clamp(multT * 3.5f, 0f, 1f) * globalAlpha;
            DrawTimesGlyph(font, timesHome, timesScale, timesRot, timesAlpha);

            var atkSlide = (1f - EaseOutCubic(multT)) * 54f;
            var atkPos = atkHome + new Vector2(atkSlide - inwardPull, 0f);
            var atkScale = (Mathf.Lerp(0.32f, 1f, EaseOutBack(multT)) + beatT * 0.05f + slamPunch * 0.14f) * globalScale;
            var atkRot = Mathf.Lerp(-0.16f, 0.025f, EaseOutCubic(multT)) + (multT < 0.85f ? MathF.Sin(multT * MathF.Tau) * 0.06f * (1f - multT) : 0f);
            var atkAlpha = Math.Clamp(multT * 3f, 0f, 1f) * globalAlpha;
            var atkFlash = MathF.Max(pairFlash, multT < 0.55f ? 1f - multT / 0.55f : 0f);

            DrawChipCard(font, atkPos, ChipSize, _multBox, _multAccent, _attackCaption, _attackText, atkScale, atkRot, atkAlpha, atkFlash);
        }

        // 3) 最终结果横幅 + 冲击波 + 粒子。
        if (_elapsed >= T3)
        {
            var resT = Math.Clamp(slamElapsed / MathF.Max(0.001f, T4 - T3), 0f, 1f);
            var rollT = EaseOutCubic(Math.Clamp(slamElapsed / MathF.Max(0.001f, (T4 - T3) * 0.78f), 0f, 1f));
            var displayValue = _targetResult * rollT;
            var resultText = FormatNumber(displayValue);

            var holdBreath = _elapsed >= T4 ? 0.03f * MathF.Sin((_elapsed - T4) * 9f) : 0f;
            var resScale = (Mathf.Lerp(0.42f, 1f, EaseOutBack(resT)) + (resT < 0.45f ? MathF.Sin(resT / 0.45f * MathF.PI) * 0.24f : 0f) + holdBreath) * globalScale;
            var resRot = resT < 0.75f ? MathF.Sin(resT * MathF.Tau * 1.2f) * 0.075f * (1f - resT) : 0f;
            var resFlash = resT < 0.45f ? 1f - resT / 0.45f : 0f;

            // 冲击波双环。
            if (slamElapsed < 0.42f)
            {
                var waveT = slamElapsed / 0.42f;
                var waveFade = (1f - waveT) * (1f - waveT) * globalAlpha;
                var outerR = Mathf.Lerp(42f, 195f, EaseOutCubic(waveT));
                var innerR = Mathf.Lerp(26f, 132f, EaseOutCubic(Math.Clamp(waveT * 1.15f, 0f, 1f)));
                DrawArc(resultHome, outerR, 0f, Mathf.Tau, 48, WithAlpha(_resultAccent, waveFade * 0.88f), 4.2f * (1f - waveT * 0.6f), true);
                DrawArc(resultHome, innerR, 0f, Mathf.Tau, 40, WithAlpha(Colors.White, waveFade * 0.75f), 2.4f, true);
            }

            DrawResultCard(font, resultHome, ResultSize, _totalCaption, resultText, resScale, resRot, globalAlpha, resFlash);
            DrawSparks(globalAlpha);
        }
    }

    private void DrawChipCard(
        Font font,
        Vector2 center,
        Vector2 size,
        StyleBoxFlat style,
        Color accent,
        string caption,
        string value,
        float scale,
        float rotation,
        float alpha,
        float flash)
    {
        if (alpha <= 0.01f || scale <= 0.01f)
            return;

        DrawSoftGlow(center, size.X * 0.42f * scale, accent, (0.30f + flash * 0.55f) * alpha);

        DrawSetTransform(center, rotation, new Vector2(scale, scale));
        var rect = new Rect2(-size * 0.5f, size);

        style.BgColor = style.BgColor with { A = 0.94f * alpha };
        style.BorderColor = WithAlpha(accent.Lerp(Colors.White, flash * 0.65f), alpha);
        style.ShadowColor = new Color(0f, 0f, 0f, 0.45f * alpha);
        DrawStyleBox(style, rect);

        if (flash > 0.02f)
            DrawRect(rect.Grow(-3f), WithAlpha(Colors.White, flash * 0.34f * alpha), filled: true);

        const int captionSize = 13;
        var captionPos = new Vector2(rect.Position.X, rect.Position.Y + 20f);
        DrawStringOutline(font, captionPos, caption, HorizontalAlignment.Center, size.X, captionSize, 3, WithAlpha(OutlineColor, alpha));
        DrawString(font, captionPos, caption, HorizontalAlignment.Center, size.X, captionSize, WithAlpha(accent.Lerp(Colors.White, 0.38f), alpha));

        const int valueSize = 32;
        var valuePos = new Vector2(rect.Position.X, rect.Position.Y + 60f);
        DrawStringOutline(font, valuePos, value, HorizontalAlignment.Center, size.X, valueSize, 6, WithAlpha(OutlineColor, alpha));
        DrawString(font, valuePos, value, HorizontalAlignment.Center, size.X, valueSize, WithAlpha(Colors.White, alpha));

        DrawSetTransform(Vector2.Zero);
    }

    private void DrawTimesGlyph(Font font, Vector2 center, float scale, float rotation, float alpha)
    {
        if (alpha <= 0.01f || scale <= 0.01f)
            return;

        DrawSoftGlow(center, 22f * scale, _resultAccent, 0.35f * alpha);
        DrawSetTransform(center, rotation, new Vector2(scale, scale));
        const int glyphSize = 36;
        const string glyph = "×";
        var textSize = font.GetStringSize(glyph, HorizontalAlignment.Left, -1f, glyphSize);
        var baseline = new Vector2(-textSize.X * 0.5f, glyphSize * 0.34f);
        DrawStringOutline(font, baseline, glyph, HorizontalAlignment.Left, -1f, glyphSize, 7, WithAlpha(OutlineColor, alpha));
        DrawString(font, baseline, glyph, HorizontalAlignment.Left, -1f, glyphSize, WithAlpha(_resultAccent, alpha));
        DrawSetTransform(Vector2.Zero);
    }

    private void DrawResultCard(
        Font font,
        Vector2 center,
        Vector2 size,
        string caption,
        string value,
        float scale,
        float rotation,
        float alpha,
        float flash)
    {
        if (alpha <= 0.01f || scale <= 0.01f)
            return;

        DrawSoftGlow(center, size.X * 0.48f * scale, _resultAccent, (0.48f + flash * 0.65f) * alpha);

        DrawSetTransform(center, rotation, new Vector2(scale, scale));
        var rect = new Rect2(-size * 0.5f, size);

        _resultBox.BgColor = _resultBg with { A = 0.96f * alpha };
        _resultBox.BorderColor = WithAlpha(_resultAccent.Lerp(Colors.White, flash * 0.7f), alpha);
        _resultBox.ShadowColor = new Color(0f, 0f, 0f, 0.55f * alpha);
        DrawStyleBox(_resultBox, rect);

        if (flash > 0.02f)
            DrawRect(rect.Grow(-4f), WithAlpha(_resultAccent.Lerp(Colors.White, 0.6f), flash * 0.42f * alpha), filled: true);

        const int captionSize = 13;
        var captionPos = new Vector2(rect.Position.X, rect.Position.Y + 21f);
        DrawStringOutline(font, captionPos, caption, HorizontalAlignment.Center, size.X, captionSize, 3, WithAlpha(OutlineColor, alpha));
        DrawString(font, captionPos, caption, HorizontalAlignment.Center, size.X, captionSize, WithAlpha(_resultAccent.Lerp(Colors.White, 0.35f), alpha));

        const int valueSize = 46;
        var valuePos = new Vector2(rect.Position.X, rect.Position.Y + 71f);
        DrawStringOutline(font, valuePos + new Vector2(0f, 3f), value, HorizontalAlignment.Center, size.X, valueSize, 9, WithAlpha(OutlineColor, alpha * 0.65f));
        DrawStringOutline(font, valuePos, value, HorizontalAlignment.Center, size.X, valueSize, 7, WithAlpha(OutlineColor, alpha));
        DrawString(font, valuePos, value, HorizontalAlignment.Center, size.X, valueSize, WithAlpha(_resultAccent.Lerp(Colors.White, 0.25f + flash * 0.6f), alpha));

        DrawSetTransform(Vector2.Zero);
    }

    private void SpawnResultSparks(Vector2 center)
    {
        _sparks.Clear();
        const int count = 18;
        for (var i = 0; i < count; i++)
        {
            var angle = i * (MathF.Tau / count) + (i % 2 == 0 ? 0.09f : -0.07f);
            var speed = 150f + (i % 4) * 55f;
            var color = (i % 3) switch
            {
                0 => _resultAccent,
                1 => _chipAccent,
                _ => _multAccent,
            };
            _sparks.Add(new Spark
            {
                X = center.X + MathF.Cos(angle) * 28f,
                Y = center.Y + MathF.Sin(angle) * 14f,
                Vx = MathF.Cos(angle) * speed,
                Vy = MathF.Sin(angle) * speed - 40f,
                Age = 0f,
                Duration = 0.36f + (i % 3) * 0.11f,
                Size = 3.2f + (i % 3) * 1.4f,
                Color = color,
                IsStar = i % 2 == 0,
            });
        }
    }

    private void UpdateSparks(float dt)
    {
        for (var i = _sparks.Count - 1; i >= 0; i--)
        {
            var spark = _sparks[i];
            spark.Age += dt;
            if (spark.Age >= spark.Duration)
            {
                _sparks.RemoveAt(i);
                continue;
            }

            spark.Vy += 380f * dt;
            spark.X += spark.Vx * dt;
            spark.Y += spark.Vy * dt;
            _sparks[i] = spark;
        }
    }

    private void DrawSparks(float globalAlpha)
    {
        for (var i = 0; i < _sparks.Count; i++)
        {
            var spark = _sparks[i];
            var t = Math.Clamp(spark.Age / spark.Duration, 0f, 1f);
            var fade = (1f - t * t) * globalAlpha;
            if (fade <= 0.01f)
                continue;

            var pos = new Vector2(spark.X, spark.Y);
            var size = spark.Size * (1f - t * 0.45f);
            var col = WithAlpha(spark.Color.Lerp(Colors.White, (1f - t) * 0.45f), fade);
            if (spark.IsStar)
            {
                var rot = spark.Age * 8f + i;
                var axis = new Vector2(MathF.Cos(rot), MathF.Sin(rot)) * (size * 2.4f);
                var perp = new Vector2(-axis.Y, axis.X);
                DrawLine(pos - axis, pos + axis, col, MathF.Max(1.2f, size * 0.42f), true);
                DrawLine(pos - perp, pos + perp, col, MathF.Max(1.2f, size * 0.42f), true);
                DrawCircle(pos, size * 0.5f, WithAlpha(Colors.White, fade), true);
            }
            else
            {
                DrawCircle(pos, size, col, true);
            }
        }
    }

    private void DrawSoftGlow(Vector2 center, float radius, Color color, float strength)
    {
        if (strength <= 0.01f || radius <= 1f)
            return;

        const int layers = 4;
        for (var i = layers; i >= 1; i--)
        {
            var k = i / (float)layers;
            DrawCircle(center, radius * (1f + k * 0.9f), WithAlpha(color, strength * 0.14f * (1.15f - k)), true);
        }
    }

    private void Finish()
    {
        _playing = false;
        _completion.TrySetResult();
        QueueFree();
    }

    protected override void OnExitTree()
    {
        _playing = false;
        _completion.TrySetResult();
        base.OnExitTree();
    }

    private static StyleBoxFlat CreateCardStyle(Color bg, Color border, int borderWidth = 2, int cornerRadius = 12) => new()
    {
        BgColor = bg,
        BorderColor = border,
        BorderWidthLeft = borderWidth,
        BorderWidthTop = borderWidth,
        BorderWidthRight = borderWidth,
        BorderWidthBottom = borderWidth,
        CornerRadiusTopLeft = cornerRadius,
        CornerRadiusTopRight = cornerRadius,
        CornerRadiusBottomRight = cornerRadius,
        CornerRadiusBottomLeft = cornerRadius,
        ShadowSize = 8,
        ShadowOffset = new Vector2(0f, 4f),
        ShadowColor = new Color(0f, 0f, 0f, 0.45f),
    };

    private static float EaseOutCubic(float t)
    {
        var inv = 1f - Math.Clamp(t, 0f, 1f);
        return 1f - inv * inv * inv;
    }

    private static float EaseOutBack(float t)
    {
        const float c1 = 1.70158f;
        const float c3 = c1 + 1f;
        var p = Math.Clamp(t, 0f, 1f) - 1f;
        return 1f + c3 * p * p * p + c1 * p * p;
    }

    private static Color WithAlpha(Color color, float alpha) => new(color.R, color.G, color.B, Math.Clamp(alpha, 0f, 1f));

    private struct Spark
    {
        public float X;
        public float Y;
        public float Vx;
        public float Vy;
        public float Age;
        public float Duration;
        public float Size;
        public Color Color;
        public bool IsStar;
    }
}