using Godot;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Global.Ui.Themes;

namespace KemoCard.Mod.Run.Ui;

/// <summary>
/// 冒险地图路线连线层：由 <see cref="RunAdventureCmp"/> 注入起点、BOSS、路线容器与当前活跃的
/// <see cref="RunMapBranchCmp"/> 列表，按实际分支数与每条分支内的全部活跃节点动态计算连线与边框，
/// 不再硬编码 <c>Branch0/Branch1</c> 或 <c>Node0/Node2</c> 节点路径。
/// </summary>
public partial class RunMapLinesCmp : BaseCmp
{
    private const float FramePadding = 8f;

    private readonly BindingScope _layoutBinder = new();
    private Control? _start;
    private Control? _boss;
    private Container? _routes;
    private Container? _lanes;
    private IReadOnlyList<RunMapBranchCmp> _branches = [];

    /// <summary>重绘请求次数，供回归测试断言「容器重排确实带动了重绘」。</summary>
    internal int RedrawRequests { get; private set; }

    private int _hoveredBranch = -1;
    private int _selectedBranch = -1;
    private int _activeStep = -1;
    private float _flowPhase;
    private float _veilProgress;
    private float _igniteProgress;
    private float _markerPulse;
    private Tween? _veilTween;
    private Tween? _igniteTween;
    private readonly List<Vector2> _waypoints = new(8);
    private readonly Vector2[] _veilQuad = new Vector2[4];
    private readonly Color[] _veilColors = new Color[4];
    private readonly Vector2[] _markerDiamond = new Vector2[4];
    private readonly Vector2[] _markerPolyline = new Vector2[5];

    public override void _Process(double delta)
    {
        if (_selectedBranch < 0 || !IsInsideTree())
            return;

        var dt = (float)delta;
        _flowPhase = (_flowPhase + dt * 26f) % 18f;
        _markerPulse += dt * 3.6f;
        QueueRedraw();
    }

    /// <summary>路线按钮被悬停/聚焦时指定要铺光幕的分支；-1 表示收起。</summary>
    public void SetHoveredBranch(int branchIndex)
    {
        if (_hoveredBranch == branchIndex)
            return;

        var previous = _hoveredBranch;
        var opening = branchIndex >= 0;
        _hoveredBranch = branchIndex;

        // 换到另一条路线时从零重新展开，视觉上像光束「扑」过去。
        if (opening && previous >= 0)
            _veilProgress = 0f;

        _veilTween?.Kill();
        _veilTween = CreateTween();
        _veilTween
            .TweenMethod(
                Callable.From<float>(value =>
                {
                    _veilProgress = value;
                    QueueRedraw();
                }),
                _veilProgress,
                opening ? 1f : 0f,
                opening ? 0.24f : 0.16f)
            .SetTrans(Tween.TransitionType.Cubic)
            .SetEase(opening ? Tween.EaseType.Out : Tween.EaseType.In);

        QueueRedraw();
    }

    protected override void InitEvent()
    {
        Binder.OnResized(this, RequestRedraw);
        SetProcess(_selectedBranch >= 0);
        RebindLayoutSources();
        RequestRedraw();
    }

    protected override void OnExitTree()
    {
        _veilTween?.Kill();
        _veilTween = null;
        _igniteTween?.Kill();
        _igniteTween = null;
        SetProcess(false);
        _layoutBinder.UnbindAll();
        base.OnExitTree();
    }

    public void Bind(
        Control? start,
        Control? boss,
        Container? routes,
        Container? lanes,
        IReadOnlyList<RunMapBranchCmp> branches,
        int selectedBranch = -1,
        int activeStep = -1)
    {
        var previousSelected = _selectedBranch;
        _start = start;
        _boss = boss;
        _routes = routes;
        _lanes = lanes;
        _branches = branches;
        _selectedBranch = selectedBranch;
        _activeStep = activeStep;
        SetProcess(_selectedBranch >= 0);

        if (previousSelected < 0 && selectedBranch >= 0 && UiJuice.CanAnimate(this))
        {
            _igniteTween?.Kill();
            _igniteProgress = 0.01f;
            _igniteTween = CreateTween();
            _igniteTween.TweenMethod(
                    Callable.From<float>(v =>
                    {
                        _igniteProgress = v;
                        QueueRedraw();
                    }),
                    0f, 1f, 0.55f)
                .SetTrans(Tween.TransitionType.Cubic)
                .SetEase(Tween.EaseType.Out);
            _igniteTween.TweenCallback(Callable.From(() =>
            {
                _igniteTween = null;
                _igniteProgress = 0f;
            }));
        }
        else if (selectedBranch < 0)
        {
            _igniteTween?.Kill();
            _igniteTween = null;
            _igniteProgress = 0f;
        }

        if (IsInsideTree())
            RebindLayoutSources();
        RequestRedraw();
    }

    private void RebindLayoutSources()
    {
        _layoutBinder.UnbindAll();
        if (_routes is not null)
            _layoutBinder.OnSortChildren(_routes, RequestRedraw);
        if (_lanes is not null)
            _layoutBinder.OnSortChildren(_lanes, RequestRedraw);
        foreach (var branch in _branches)
        {
            _layoutBinder.OnSortChildren(branch, RequestRedraw);
            if (branch.NodesContainer is not null)
                _layoutBinder.OnSortChildren(branch.NodesContainer, RequestRedraw);
        }
    }

    private void RequestRedraw()
    {
        RedrawRequests++;
        QueueRedraw();
    }

    public override void _Draw()
    {
        var pathColor = new Color(0.29f, 0.22f, 0.42f, 0.62f);
        var markColor = new Color(0.11f, 0.08f, 0.18f, 0.85f);
        var dotColor = new Color(KemoPalette.Accent, 0.9f);
        var inverse = GetGlobalTransform().AffineInverse();

        foreach (var branch in _branches)
        {
            if (!TryComputeWiring(branch, out var wiring))
                continue;

            var isSelected = _selectedBranch >= 0 && branch.BranchIndex == _selectedBranch;
            var branchPathColor = isSelected
                ? new Color(KemoPalette.Accent, 0.78f)
                : _selectedBranch >= 0
                    ? pathColor with { A = 0.35f }
                    : pathColor;
            var branchMarkColor = isSelected
                ? new Color(KemoPalette.Accent, 0.95f)
                : _selectedBranch >= 0
                    ? markColor with { A = 0.45f }
                    : markColor;

            if (branch.BranchIndex == _hoveredBranch && _veilProgress > 0.01f)
                DrawHoverVeil(branch, wiring, _veilProgress);

            // 路线自下而上：先接住最低节点，再逐级连到最高节点，最后由顶端接入 BOSS。
            _waypoints.Clear();
            _waypoints.Add(wiring.Start);
            _waypoints.Add(wiring.Select);
            DrawPath(wiring.Start, wiring.Select, branchPathColor, branchMarkColor, isSelected);

            Vector2? bottom = null;
            Vector2? top = null;
            for (var i = branch.ActiveNodeCount - 1; i >= 0; i--)
            {
                var node = branch.GetActiveNodeAt(i);
                if (node is null)
                    continue;
                var center = inverse * (node.GetGlobalTransform() * (node.Size * 0.5f));
                _waypoints.Add(center);
                if (top is { } above)
                    DrawPath(center, above, branchPathColor, branchMarkColor, isSelected);
                top = center;
                bottom ??= center;
            }

            if (bottom is { } lowest)
                DrawPath(wiring.Select, lowest, branchPathColor, branchMarkColor, isSelected);
            if (top is { } highest)
                DrawPath(highest, wiring.Boss, branchPathColor, branchMarkColor, isSelected);
            _waypoints.Add(wiring.Boss);

            if (isSelected && _igniteProgress is > 0.001f and < 0.999f)
                DrawIgnitionSpark(_waypoints, _igniteProgress);

            // 已选路线的当前进驻点标记：帮助玩家一眼定位小队进度。
            if (isSelected)
            {
                Control? markerTarget = _activeStep >= 0 ? branch.FindNodeButton(_activeStep) : null;
                var markerPos = markerTarget is not null
                    ? inverse * (markerTarget.GlobalPosition + new Vector2(-14f, markerTarget.Size.Y * 0.5f))
                    : wiring.Select + new Vector2(-16f, 0f);
                DrawFootholdMarker(markerPos);
            }

            // 起点用像素方块标记，避免圆形的抗锯齿感。
            DrawPixelDot(wiring.Start, dotColor);
        }
    }

    /// <summary>
    /// 路线光幕：以两条路线之间的对称中轴为光源，朝被悬停路线所在的一侧横向铺开。
    /// 中轴处最亮，越往路线外侧越淡；无边框、无扫描线。
    /// </summary>
    private void DrawHoverVeil(RunMapBranchCmp branch, Wiring wiring, float progress)
    {
        // 以分支容器自身矩形为准，左右两条路线的范围天然对称。
        var inverse = GetGlobalTransform().AffineInverse();
        var branchTopLeft = inverse * branch.GlobalPosition;
        var branchBottomRight = inverse * (branch.GetGlobalTransform() * branch.Size);
        var branchRect = new Rect2(branchTopLeft, branchBottomRight - branchTopLeft);
        var area = branchRect.Merge(wiring.Frame).Grow(6f);

        // 地图区水平中轴即两条路线之间的对称中心。
        var axisX = Size.X * 0.5f;
        var toRight = area.GetCenter().X >= axisX;
        var dir = toRight ? 1f : -1f;
        var outerX = toRight ? area.End.X : area.Position.X;

        // 峰值严格贴在中轴上，泛光只朝路线一侧衰减，不越过中线。
        var span = Mathf.Abs(outerX - axisX) * progress;
        var startX = axisX;
        var endX = axisX + dir * span;

        var top = area.Position.Y;
        var bottom = area.End.Y;
        var alpha = progress;

        // 上下亮度完全一致，不做任何垂直淡出。
        // 从路线外侧向中轴递增：t=0 在中轴最亮，t=1 在外缘化开。
        const int segments = 12;
        var coreStrength = 0.17f * alpha;

        static float Weight(float t) => Mathf.Pow(1f - Mathf.Clamp(t, 0f, 1f), 1.7f);

        for (var i = 0; i < segments; i++)
        {
            var t0 = i / (float)segments;
            var t1 = (i + 1) / (float)segments;
            var xa = Mathf.Lerp(startX, endX, t0);
            var xb = Mathf.Lerp(startX, endX, t1);
            var wa = Weight(t0);
            var wb = Weight(t1);

            var colorA = new Color(1f, 1f, 1f, coreStrength * wa);
            var colorB = new Color(1f, 1f, 1f, coreStrength * wb);

            _veilQuad[0] = new Vector2(xa, top);
            _veilQuad[1] = new Vector2(xb, top);
            _veilQuad[2] = new Vector2(xb, bottom);
            _veilQuad[3] = new Vector2(xa, bottom);
            _veilColors[0] = colorA;
            _veilColors[1] = colorB;
            _veilColors[2] = colorB;
            _veilColors[3] = colorA;
            DrawPolygon(_veilQuad, _veilColors);
        }
    }

    private void DrawPath(Vector2 from, Vector2 to, Color baseColor, Color markColor, bool flowing = false)
    {
        var length = from.DistanceTo(to);
        if (length < 1f)
            return;

        DrawLine(from, to, baseColor, flowing ? 3.5f : 3f, true);
        if (length < 12f)
            return;

        var dir = (to - from) / length;
        if (flowing)
        {
            DrawLine(from, to, new Color(1.22f, 0.92f, 0.42f, 0.16f), 9f, true);
            const float step = 18f;
            const float dashLen = 8f;
            for (var d = _flowPhase; d < length - 2f; d += step)
            {
                var end = MathF.Min(d + dashLen, length);
                DrawLine(from + dir * d, from + dir * end, new Color(1.32f, 1.08f, 0.58f, 0.95f), 2.5f, true);
            }
            return;
        }

        var normal = new Vector2(-dir.Y, dir.X);
        for (var distance = 9f; distance < length - 5f; distance += 15f)
        {
            var point = from + dir * distance;
            DrawLine(point - normal * 3.5f, point + normal * 3.5f, markColor, 1.5f, true);
        }
    }

    private void DrawPixelDot(Vector2 center, Color color) =>
        DrawRect(new Rect2(center - new Vector2(2f, 2f), new Vector2(4f, 4f)), color, true);

    private void DrawIgnitionSpark(List<Vector2> waypoints, float t)
    {
        if (waypoints.Count < 2)
            return;

        var totalLen = 0f;
        for (var i = 0; i < waypoints.Count - 1; i++)
            totalLen += waypoints[i].DistanceTo(waypoints[i + 1]);
        if (totalLen < 1f)
            return;

        var targetDist = totalLen * Math.Clamp(t, 0f, 1f);
        var acc = 0f;
        var pos = waypoints[^1];
        for (var i = 0; i < waypoints.Count - 1; i++)
        {
            var segLen = waypoints[i].DistanceTo(waypoints[i + 1]);
            if (acc + segLen >= targetDist && segLen > 0.001f)
            {
                pos = waypoints[i].Lerp(waypoints[i + 1], (targetDist - acc) / segLen);
                break;
            }
            acc += segLen;
        }

        var fade = MathF.Sin(t * MathF.PI);
        DrawCircle(pos, 14f, new Color(1.38f, 1.04f, 0.46f, 0.28f * fade));
        DrawCircle(pos, 6f, new Color(1.5f, 1.32f, 0.85f, 0.85f * fade));
    }

    private void DrawFootholdMarker(Vector2 pos)
    {
        var wave = 0.5f + 0.5f * Mathf.Sin(_markerPulse);
        var r = 6f + 1.5f * wave;
        _markerDiamond[0] = pos + new Vector2(0f, -r);
        _markerDiamond[1] = pos + new Vector2(r, 0f);
        _markerDiamond[2] = pos + new Vector2(0f, r);
        _markerDiamond[3] = pos + new Vector2(-r, 0f);
        DrawColoredPolygon(_markerDiamond, new Color(1.32f, 1.02f, 0.42f, 0.78f + 0.2f * wave));
        _markerPolyline[0] = _markerDiamond[0];
        _markerPolyline[1] = _markerDiamond[1];
        _markerPolyline[2] = _markerDiamond[2];
        _markerPolyline[3] = _markerDiamond[3];
        _markerPolyline[4] = _markerDiamond[0];
        DrawPolyline(_markerPolyline, new Color(1.4f, 1.28f, 0.9f, 0.95f), 1.2f);
    }

    /// <summary>一条路线的连线：起点 → 选择按钮 → 该路线的节点框 → BOSS（均为本节点局部坐标）。</summary>
    internal readonly record struct Wiring(
        Vector2 Start,
        Vector2 Select,
        Rect2 Frame,
        Vector2 FrameLeft,
        Vector2 FrameRight,
        Vector2 Boss);

    /// <summary>按当前布局算出指定分支的连线几何；<see cref="_Draw"/> 与回归测试共用同一份来源。</summary>
    internal Wiring ComputeWiring(int branchIndex, Control? _ = null)
    {
        foreach (var branch in _branches)
        {
            if (branch.BranchIndex == branchIndex && TryComputeWiring(branch, out var wiring))
                return wiring;
        }

        return default;
    }

    private bool TryComputeWiring(RunMapBranchCmp branch, out Wiring wiring)
    {
        wiring = default;
        if (_start is null || _boss is null || branch.SelectButton is not { } selectButton || branch.ActiveNodeCount == 0)
            return false;

        var inverse = GetGlobalTransform().AffineInverse();

        var hasBounds = false;
        var min = Vector2.Zero;
        var max = Vector2.Zero;
        for (var i = 0; i < branch.ActiveNodeCount; i++)
        {
            var node = branch.GetActiveNodeAt(i);
            if (node is null)
                continue;

            var nodeTopLeft = inverse * node.GlobalPosition;
            var nodeBottomRight = inverse * (node.GetGlobalTransform() * node.Size);
            if (!hasBounds)
            {
                min = nodeTopLeft;
                max = nodeBottomRight;
                hasBounds = true;
            }
            else
            {
                min = new Vector2(Mathf.Min(min.X, nodeTopLeft.X), Mathf.Min(min.Y, nodeTopLeft.Y));
                max = new Vector2(Mathf.Max(max.X, nodeBottomRight.X), Mathf.Max(max.Y, nodeBottomRight.Y));
            }
        }

        if (!hasBounds)
            return false;

        var padding = new Vector2(FramePadding, FramePadding);
        var topLeft = min - padding;
        var bottomRight = max + padding;
        var frame = new Rect2(topLeft, bottomRight - topLeft);

        wiring = new Wiring(
            CenterOf(inverse, _start),
            CenterOf(inverse, selectButton),
            frame,
            new Vector2(frame.Position.X, frame.GetCenter().Y),
            new Vector2(frame.End.X, frame.GetCenter().Y),
            CenterOf(inverse, _boss));
        return true;
    }

    private static Vector2 CenterOf(Transform2D inverse, Control control) =>
        inverse * (control.GetGlobalTransform() * (control.Size / 2f));
}