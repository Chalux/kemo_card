using Godot;
using KemoCard.Mod.Global.Ui.Themes;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 纯 <see cref="_Draw"/> 分段能量条：平时静止（关闭 <c>_Process</c>），
/// 拖拽/待选目标预扣能量时按脉动高光标出预计扣除段或红色不足警告。
/// </summary>
public partial class EnergyBarFillCmp : Control
{
    private const int DiscreteSegmentLimit = 10;

    private EnergyBarState _state = EnergyBarPreviewMath.Compute(0, 1, 0);
    private double _pulseTime;

    public EnergyBarFillCmp()
    {
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public override void _Ready()
    {
        SetProcess(_state.PreviewCost > 0);
    }

    public void SetState(EnergyBarState state)
    {
        if (_state == state)
            return;

        _state = state;
        if (_state.PreviewCost > 0)
            _pulseTime = 0d;
        SetProcess(_state.PreviewCost > 0);
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (_state.PreviewCost <= 0 || !IsVisibleInTree())
            return;

        _pulseTime += delta;
        QueueRedraw();
    }

    public override void _Draw()
    {
        var width = Size.X;
        var height = Size.Y;
        if (width < 2f || height < 2f)
            return;

        var max = Math.Max(1, _state.Max);
        var pulse = 0.5f + 0.5f * (float)Math.Sin(_pulseTime * 9.0);
        var emptyBg = new Color(0.11f, 0.09f, 0.20f, 0.9f);
        var emptyBorder = new Color(0.32f, 0.26f, 0.48f, 0.65f);
        var activeColor = new Color(1.0f, 0.82f, 0.32f, 1.0f);
        var deductColor = new Color("ff6b4a").Lerp(new Color("ffd166"), pulse * 0.7f);
        var insufficientColor = KemoPalette.Danger.Lerp(new Color(1f, 0.78f, 0.82f, 1f), pulse * 0.45f);

        if (max <= DiscreteSegmentLimit)
        {
            const float gap = 2f;
            var segW = MathF.Max(2f, (width - gap * (max - 1)) / max);
            for (var i = 0; i < max; i++)
            {
                var rect = new Rect2(i * (segW + gap), 0f, segW, height);
                Color fill;
                if (_state.Insufficient && i < _state.Available)
                {
                    fill = insufficientColor;
                }
                else if (_state.PreviewCost > 0 && i >= _state.RemainingAfter && i < _state.Available)
                {
                    fill = deductColor;
                }
                else if (i < _state.RemainingAfter)
                {
                    fill = activeColor;
                }
                else
                {
                    fill = emptyBg;
                }

                DrawRect(rect, fill, filled: true);
                var border = (_state.PreviewCost > 0 && i >= _state.RemainingAfter && i < _state.Available)
                    ? Colors.White with { A = 0.65f + pulse * 0.35f }
                    : emptyBorder;
                DrawRect(rect, border, filled: false, width: 1f);
            }

            if (_state.Insufficient && _state.Available == 0)
                DrawRect(new Rect2(Vector2.Zero, Size), insufficientColor, filled: false, width: 1.5f);
            return;
        }

        // 高上限（>10）改用连续条 + 刻度线，避免单格过窄。
        DrawRect(new Rect2(Vector2.Zero, Size), emptyBg, filled: true);
        var availRatio = Math.Clamp(_state.Available / (float)max, 0f, 1f);
        var remainRatio = Math.Clamp(_state.RemainingAfter / (float)max, 0f, 1f);

        if (_state.Insufficient)
        {
            if (availRatio > 0f)
                DrawRect(new Rect2(0f, 0f, width * availRatio, height), insufficientColor, filled: true);
            DrawRect(new Rect2(Vector2.Zero, Size), insufficientColor, filled: false, width: 1.5f);
        }
        else
        {
            if (remainRatio > 0f)
                DrawRect(new Rect2(0f, 0f, width * remainRatio, height), activeColor, filled: true);
            if (_state.PreviewCost > 0 && availRatio > remainRatio)
            {
                DrawRect(
                    new Rect2(width * remainRatio, 0f, width * (availRatio - remainRatio), height),
                    deductColor,
                    filled: true);
            }
            DrawRect(new Rect2(Vector2.Zero, Size), emptyBorder, filled: false, width: 1f);
        }
    }
}
