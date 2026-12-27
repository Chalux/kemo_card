using KemoCard.Domain.Presentation;
using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Global.Ui.Themes;
using KemoCard.Mod.Run.Ui.CombatUi.Presentation;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 血条：进度条 + 「当前 / 最大」文字。<see cref="SetValue"/> 立即写入（对账用），
/// <see cref="AnimateToAsync"/> 由动画驱动过渡到目标值。
/// </summary>
public partial class HpBarCmp : BaseCmp
{
    private static readonly StyleBoxEmpty TransparentBackground = new();

    [Export] private ProgressBar? _bar;
    [Export] private ColorRect? _trailOverlay;
    [Export] private Label? _lblValue;

    private struct BreakShard
    {
        public Vector2 Pos;
        public Vector2 Vel;
        public float Size;
        public float Age;
        public float Duration;
        public Color Color;
    }

    private const int ShardCount = 12;
    private readonly BreakShard[] _shards = new BreakShard[ShardCount];
    private bool _shardsActive;

    private int _current;
    private int _max;
    private double _trailValue;
    private int _lastForecastHp = -1;
    private Color? _fillColor;
    private Color? _underlayColor;
    private Tween? _forecastTween;
    private Tween? _trailTween;

    public int Current => _current;
    public int Max => _max;

    protected override void OnReady()
    {
        UpdateTrailRect();
        SetProcess(false);
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what == NotificationResized)
            UpdateTrailRect();
    }

    protected override void OnExitTree()
    {
        _forecastTween?.Kill();
        _forecastTween = null;
        _trailTween?.Kill();
        _trailTween = null;
        _shardsActive = false;
        SetProcess(false);
    }

    #region 血条颜色与数值

    /// <summary>当前管覆盖下一管的满血底色；最后一管的底层完全透明。</summary>
    public void SetLifeBarColors(int index, int count)
    {
        SetFillColor(LifeBarColor(index, count));
        var underlayColor = count - index > 1 ? LifeBarColor(index + 1, count) : Colors.Transparent;
        if (_bar is null || _underlayColor == underlayColor)
            return;

        _underlayColor = underlayColor;
        StyleBox background = underlayColor.A == 0f
            ? TransparentBackground
            : CreateColoredFill(_bar, underlayColor);
        _bar.AddThemeStyleboxOverride("background", background);
    }

    /// <summary>基于主题样式改色，避免影响共用此血条的队伍和其他敌人。</summary>
    public void SetFillColor(Color color)
    {
        if (_bar is null || _fillColor == color)
            return;

        _fillColor = color;
        _bar.AddThemeStyleboxOverride("fill", CreateColoredFill(_bar, color));
    }

    /// <summary>多层血条色阶：最后一管为白色，其余从 <see cref="KemoPalette.LifeBarTiers"/> 依次映射。</summary>
    public static Color LifeBarColor(int index, int count)
    {
        var remainingBelow = Math.Max(0, count - index - 1);
        if (remainingBelow == 0)
            return Colors.White;

        var tiers = KemoPalette.LifeBarTiers;
        var tierIndex = Math.Min(remainingBelow - 1, tiers.Length - 1);
        return tiers[tierIndex];
    }

    private static StyleBox CreateColoredFill(ProgressBar bar, Color color)
    {
        var fill = bar.GetThemeStylebox("fill").Duplicate() as StyleBoxFlat ?? new StyleBoxFlat();
        fill.BgColor = color;
        return fill;
    }

    public void SetValue(int current, int max)
    {
        _trailTween?.Kill();
        _trailTween = null;
        _current = Math.Max(0, current);
        _max = Math.Max(1, max);
        _trailValue = _current;
        if (_bar != null)
        {
            _bar.MaxValue = _max;
            _bar.Value = _current;
        }

        UpdateTrailRect();
        RefreshLabel();
    }

    public void SetMarbleForecast(float remainingHealth)
    {
        if (_lblValue == null)
            return;

        // 与 EnemyUnit.CurrentHp（Ceiling 整型）同口径，避免出现 "15 → 14.8 / 15" 混用取整与浮点。
        var predicted = float.IsFinite(remainingHealth)
            ? Math.Max(0, (int)MathF.Ceiling(MathF.Max(0f, remainingHealth)))
            : 0;
        RefreshLabel(predicted);

        var lethal = predicted == 0 && _current > 0;
        var damaged = predicted < _current;
        _lblValue.SelfModulate = lethal
            ? KemoPalette.TextDanger
            : damaged ? KemoPalette.Accent : Colors.White;

        if (_lastForecastHp != predicted && damaged && IsInsideTree())
        {
            _forecastTween?.Kill();
            _forecastTween = MarbleUiMotion.PlayScorePop(
                _lblValue,
                lethal ? KemoPalette.Danger : KemoPalette.Accent,
                peakScale: lethal ? 1.16f : 1.09f,
                duration: 0.24f);
        }

        _lastForecastHp = predicted;
    }

    /// <summary>在共享血条上预览弹珠治疗后的预计血量（<c>当前 → 预计 / 最大</c>）。</summary>
    public void SetMarbleHealForecast(int predictedHealth)
    {
        if (_lblValue == null)
            return;

        var predicted = Math.Clamp(predictedHealth, 0, _max);
        var healed = predicted > _current;
        RefreshLabel(predicted);
        _lblValue.SelfModulate = healed ? new Color("ff8bd6") : new Color("7cf2a6");

        if (_lastForecastHp != predicted && IsInsideTree())
        {
            _forecastTween?.Kill();
            _forecastTween = MarbleUiMotion.PlayScorePop(
                _lblValue,
                new Color("ff6ec7"),
                peakScale: healed ? 1.10f : 1.06f,
                duration: 0.24f);
        }

        _lastForecastHp = predicted;
    }

    /// <summary>清除弹珠预计伤害预览，恢复为「当前 / 最大」。</summary>
    public void ClearMarbleForecast()
    {
        _forecastTween?.Kill();
        _forecastTween = null;
        _lastForecastHp = -1;
        if (_lblValue != null)
        {
            _lblValue.SelfModulate = Colors.White;
            _lblValue.Scale = Vector2.One;
            _lblValue.Modulate = Colors.White;
        }

        RefreshLabel();
    }

    public Task PlayLifeBarBreakFlashAsync(Color? brokenColor = null)
    {
        if (!IsInsideTree())
            return Task.CompletedTask;

        UiJuice.PlayPop(this, 1.09f, PresentationSettings.ScaleDuration(0.22f), new Color(1.6f, 1.4f, 0.9f, 1f));
        SpawnBreakShards(brokenColor ?? _fillColor ?? KemoPalette.Accent);
        return Task.CompletedTask;
    }

    private void SpawnBreakShards(Color color)
    {
        var w = MathF.Max(24f, Size.X);
        var h = MathF.Max(10f, Size.Y);
        var shardCol = PresentationSettings.HighVisualEffectsEnabled
            ? new Color(color.R * 1.25f, color.G * 1.25f, color.B * 1.25f, 1f)
            : color;
        for (var i = 0; i < ShardCount; i++)
        {
            var t = (i + 0.5f) / ShardCount;
            var spread = (t - 0.5f) * 2f;
            var pseudo = ((i * 73 + 17) % 11) / 10f;
            _shards[i] = new BreakShard
            {
                Pos = new Vector2(t * w, h * (0.25f + pseudo * 0.5f)),
                Vel = new Vector2(spread * (75f + pseudo * 65f), -90f - pseudo * 110f),
                Size = 4f + (i % 3) * 2f,
                Age = 0f,
                Duration = 0.34f + pseudo * 0.14f,
                Color = shardCol,
            };
        }

        _shardsActive = true;
        SetProcess(true);
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (!_shardsActive)
        {
            SetProcess(false);
            return;
        }

        var dt = (float)Math.Clamp(delta, 0d, 0.05d);
        var anyAlive = false;
        for (var i = 0; i < ShardCount; i++)
        {
            if (_shards[i].Age >= _shards[i].Duration)
                continue;

            _shards[i].Age += dt;
            _shards[i].Vel.Y += 460f * dt;
            _shards[i].Pos += _shards[i].Vel * dt;
            if (_shards[i].Age < _shards[i].Duration)
                anyAlive = true;
        }

        QueueRedraw();
        if (!anyAlive)
        {
            _shardsActive = false;
            SetProcess(false);
        }
    }

    public override void _Draw()
    {
        if (!_shardsActive)
            return;

        for (var i = 0; i < ShardCount; i++)
        {
            var s = _shards[i];
            if (s.Age >= s.Duration)
                continue;

            var life = 1f - s.Age / s.Duration;
            var sz = s.Size * (0.45f + 0.55f * life);
            DrawRect(
                new Rect2(s.Pos.X - sz * 0.5f, s.Pos.Y - sz * 0.5f, sz, sz),
                new Color(s.Color.R, s.Color.G, s.Color.B, life * life),
                true);
        }
    }

    public async Task AnimateToAsync(int current, int max, float duration)
    {
        var previous = _bar?.Value ?? _current;
        _current = Math.Max(0, current);
        _max = Math.Max(1, max);
        RefreshLabel();
        duration = PresentationSettings.ScaleDuration(duration);
        if (_bar == null || !IsInsideTree() || duration <= 0f)
        {
            SetValue(_current, _max);
            return;
        }

        _bar.MaxValue = _max;
        var barDuration = _current < previous ? duration * 0.48f : duration;
        if (_trailOverlay is not null)
        {
            _trailTween?.Kill();
            if (_current < previous)
            {
                // 扣血：实血瞬减，暖亮残影条延迟滑落覆盖 [current, trail]。
                _trailOverlay.Color = new Color(1f, 0.94f, 0.78f, 0.9f);
                if (_trailValue < previous)
                    _trailValue = previous;
                UpdateTrailRect();
                _trailTween = CreateTween();
                _trailTween.TweenMethod(Callable.From<double>(v =>
                {
                    _trailValue = v;
                    UpdateTrailRect();
                }), _trailValue, (double)_current, duration * 1.15f)
                    .SetDelay(PresentationSettings.ScaleDuration(0.14f))
                    .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            }
            else
            {
                _trailValue = _current;
                UpdateTrailRect();
            }
        }

        var tween = CreateTween()
            .SetTrans(_current < previous ? Tween.TransitionType.Quint : Tween.TransitionType.Quad)
            .SetEase(Tween.EaseType.Out);
        tween.TweenMethod(Callable.From<double>(v =>
        {
            if (_bar is not null && GodotObject.IsInstanceValid(_bar))
                _bar.Value = v;
            UpdateTrailRect();
        }), previous, (double)_current, barDuration);
        await UnitTweens.AwaitTweenAsync(this, tween);
    }

    private void UpdateTrailRect()
    {
        if (_trailOverlay is null || _bar is null)
            return;

        var max = Math.Max(1.0, _max);
        var from = Math.Clamp(_bar.Value / max, 0.0, 1.0);
        var to = Math.Clamp(_trailValue / max, 0.0, 1.0);
        if (to - from <= 0.002 || Size.X <= 1f || Size.Y <= 1f)
        {
            _trailOverlay.Visible = false;
            return;
        }

        _trailOverlay.Visible = true;
        _trailOverlay.Position = new Vector2((float)(Size.X * from), 0f);
        _trailOverlay.Size = new Vector2((float)(Size.X * (to - from)), Size.Y);
    }

    private void RefreshLabel(int? prediction = null)
    {
        if (_lblValue == null)
            return;
        var current = Localization.FormatNumber(_current);
        var max = Localization.FormatNumber(_max);
        _lblValue.Text = prediction is { } next
            ? $"{current} → {Localization.FormatNumber(next)} / {max}"
            : $"{current} / {max}";
    }

    #endregion
}
