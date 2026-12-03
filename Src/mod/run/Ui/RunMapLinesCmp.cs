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
        var fogColor = new Color(0.06f, 0.045f, 0.12f, 0.28f);
        var lineColor = new Color(KemoPalette.TextSecondary, 0.65f);
        var dotColor = new Color(KemoPalette.Accent, 0.75f);
        var inverse = GetGlobalTransform().AffineInverse();

        foreach (var branch in _branches)
        {
            if (!TryComputeWiring(branch, out var wiring))
                continue;

            // 用柔和暗色底衬代替硬边方框，保持像素风景通透。
            DrawRect(wiring.Frame, fogColor, true);
            DrawDashedLine(wiring.Start, wiring.Select, lineColor, 2f, 5f);
            DrawDashedLine(wiring.Select, wiring.FrameLeft, lineColor, 2f, 5f);

            Vector2? lastCenter = null;
            for (var i = 0; i < branch.ActiveNodeCount; i++)
            {
                var node = branch.GetActiveNodeAt(i);
                if (node is null)
                    continue;
                var center = inverse * (node.GetGlobalTransform() * (node.Size * 0.5f));
                if (lastCenter is { } prev)
                    DrawDashedLine(prev, center, lineColor, 2f, 5f);
                lastCenter = center;
            }

            DrawDashedLine(lastCenter ?? wiring.FrameRight, wiring.Boss, lineColor, 2f, 5f);
            DrawCircle(wiring.Start, 3f, dotColor);
            DrawCircle(wiring.FrameLeft, 3f, dotColor);
            DrawCircle(wiring.FrameRight, 3f, dotColor);
        }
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