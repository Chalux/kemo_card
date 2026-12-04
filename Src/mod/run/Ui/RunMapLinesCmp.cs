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
    private float _veilProgress;
    private Tween? _veilTween;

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
        RebindLayoutSources();
        RequestRedraw();
    }

    protected override void OnExitTree()
    {
        _layoutBinder.UnbindAll();
    }

    public void Bind(
        Control? start,
        Control? boss,
        Container? routes,
        Container? lanes,
        IReadOnlyList<RunMapBranchCmp> branches)
    {
        _start = start;
        _boss = boss;
        _routes = routes;
        _lanes = lanes;
        _branches = branches;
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

            if (branch.BranchIndex == _hoveredBranch && _veilProgress > 0.01f)
                DrawHoverVeil(branch, wiring, _veilProgress);

            // 路线自下而上：先接住最低节点，再逐级连到最高节点，最后由顶端接入 BOSS。
            DrawPath(wiring.Start, wiring.Select, pathColor, markColor);

            Vector2? bottom = null;
            Vector2? top = null;
            for (var i = branch.ActiveNodeCount - 1; i >= 0; i--)
            {
                var node = branch.GetActiveNodeAt(i);
                if (node is null)
                    continue;
                var center = inverse * (node.GetGlobalTransform() * (node.Size * 0.5f));
                if (top is { } above)
                    DrawPath(center, above, pathColor, markColor);
                top = center;
                bottom ??= center;
            }

            if (bottom is { } lowest)
                DrawPath(wiring.Select, lowest, pathColor, markColor);
            if (top is { } highest)
                DrawPath(highest, wiring.Boss, pathColor, markColor);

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

            DrawPolygon(
                [new Vector2(xa, top), new Vector2(xb, top), new Vector2(xb, bottom), new Vector2(xa, bottom)],
                [colorA, colorB, colorB, colorA]);
        }
    }

    private void DrawPath(Vector2 from, Vector2 to, Color baseColor, Color markColor)
    {
        var length = from.DistanceTo(to);
        if (length < 1f)
            return;

        DrawLine(from, to, baseColor, 3f, true);
        if (length < 12f)
            return;

        var dir = (to - from) / length;
        var normal = new Vector2(-dir.Y, dir.X);
        for (var distance = 9f; distance < length - 5f; distance += 15f)
        {
            var point = from + dir * distance;
            DrawLine(point - normal * 3.5f, point + normal * 3.5f, markColor, 1.5f, true);
        }
    }

    private void DrawPixelDot(Vector2 center, Color color) =>
        DrawRect(new Rect2(center - new Vector2(2f, 2f), new Vector2(4f, 4f)), color, true);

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
        Vector2 Center(Control control) =>
            inverse * (control.GetGlobalTransform() * (control.Size / 2f));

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
            Center(_start),
            Center(selectButton),
            frame,
            new Vector2(frame.Position.X, frame.GetCenter().Y),
            new Vector2(frame.End.X, frame.GetCenter().Y),
            Center(_boss));
        return true;
    }
}