using Godot;
using KemoCard.Frame.UI;
using KemoCard.Mod.Global.Ui.Comp;

namespace KemoCard.Mod.Run.Ui;

/// <summary>单条路线节点展示数据，供 <see cref="RunMapBranchCmp"/> 动态池化步骤按钮。</summary>
public readonly record struct RunMapNodeView(
    int Step,
    string Text,
    string Tooltip,
    bool Disabled,
    string ThemeVariation,
    Texture2D? Icon = null,
    bool Completed = false,
    bool IsActive = false,
    Color? AccentColor = null);

/// <summary>
/// 冒险地图单条分支预制体：左侧路线选择按钮 + 右侧由 <see cref="UiNodePool{T}"/> 驱动的步骤节点列表，
/// 兼容任意步数，避免在 <see cref="RunAdventureCmp"/> 中静态写死 Branch0/Branch1 与 Node0..Node2。
/// </summary>
public partial class RunMapBranchCmp : VBoxContainer
{
    [Export] private Button? _select;
    [Export] private Container? _nodes;
    [Export] private PackedScene? _nodeScene;

    private readonly BindingScope _binder = new();
    private readonly UiNodePool<BaseKemoButton> _nodePool = new();
    private readonly List<int> _stepByPoolIndex = [];
    private bool _hovered;
    private bool _focused;

    public int BranchIndex { get; private set; } = -1;
    public Button? SelectButton => _select;
    public Container? NodesContainer => _nodes;
    public int ActiveNodeCount => _nodePool.ActiveCount;

    public Action<int>? BranchSelected { get; set; }
    public Action<int, int>? NodeOpened { get; set; }

    /// <summary>路线按钮被悬停或获得焦点时上报，用于在地图底层叠加该路线的光幕。</summary>
    public Action<int, bool>? HoverChanged { get; set; }

    /// <summary>悬停某节点时上报其主题强调色，供地图提灯联动变色。</summary>
    public Action<Color?>? NodeHoverTintChanged { get; set; }

    public override void _EnterTree()
    {
        base._EnterTree();
        if (_select is not null)
        {
            _binder.OnPressed(_select, () =>
            {
                if (BranchIndex >= 0)
                    BranchSelected?.Invoke(BranchIndex);
            });
            _binder.OnMouseEnterExit(
                _select,
                () => SetHovered(true),
                () => SetHovered(false));
            _binder.OnFocusChanged(_select, SetFocused);
        }
        for (var i = 0; i < _nodePool.PoolCount; i++)
            BindButtonSignal(_nodePool.Items[i], i);
    }

    public override void _ExitTree()
    {
        _binder.UnbindAll();
        base._ExitTree();
    }

    public void Bind(
        int branchIndex,
        string selectText,
        bool selectDisabled,
        string selectThemeVariation,
        IReadOnlyList<RunMapNodeView> nodes)
    {
        BranchIndex = branchIndex;
        Name = $"Branch{branchIndex}";

        if (_select is not null)
        {
            _select.Text = selectText;
            _select.Disabled = selectDisabled;
            _select.ThemeTypeVariation = selectThemeVariation;
        }

        _nodePool.Configure(_nodes, _nodeScene, onCreated: OnNodeCreated);
        // 纵向路线自下而上推进：Step 0 落在底部，Boss 在顶部，因此按倒序摆放。
        var ordered = new List<RunMapNodeView>(nodes.Count);
        for (var i = nodes.Count - 1; i >= 0; i--)
            ordered.Add(nodes[i]);

        _nodePool.Sync(ordered, (button, view, index) =>
        {
            EnsureStepSlot(index);
            _stepByPoolIndex[index] = view.Step;
            button.Name = $"Node{view.Step}";
            button.TooltipText = view.Tooltip;
            button.Disabled = view.Disabled;
            button.ThemeTypeVariation = view.ThemeVariation;
            if (button is RunMapNodeBtn badge)
            {
                var visualState = view.IsActive ? EMapNodeVisualState.Active
                    : view.Completed ? EMapNodeVisualState.Completed
                    : !view.Disabled ? EMapNodeVisualState.Available
                    : EMapNodeVisualState.Locked;
                badge.BindVisual(view.Icon, view.Text, view.Disabled, visualState, view.AccentColor);
                var tint = view.AccentColor;
                badge.HoverChanged = hovered => NodeHoverTintChanged?.Invoke(hovered ? tint : null);
            }
            else
            {
                button.Text = view.Text;
            }
        });
    }

    public BaseKemoButton? GetActiveNodeAt(int index) => _nodePool.GetActive(index);

    public BaseKemoButton? FindNodeButton(int step)
    {
        var limit = Math.Min(_nodePool.ActiveCount, _stepByPoolIndex.Count);
        for (var i = 0; i < limit; i++)
        {
            if (_stepByPoolIndex[i] == step)
                return _nodePool.Items[i];
        }

        return null;
    }

    public void ClearCallbacks()
    {
        BranchSelected = null;
        NodeOpened = null;
        HoverChanged = null;
        NodeHoverTintChanged = null;
        _hovered = false;
        _focused = false;
    }

    private void SetHovered(bool value)
    {
        _hovered = value;
        PublishHoverState();
    }

    private void SetFocused(bool value)
    {
        _focused = value;
        PublishHoverState();
    }

    /// <summary>悬停与键盘焦点分开记录，任一成立即点亮；避免移开鼠标时误关仍处于焦点中的路线。</summary>
    private void PublishHoverState() => HoverChanged?.Invoke(BranchIndex, _hovered || _focused);

    private void OnNodeCreated(BaseKemoButton button)
    {
        var poolIndex = _nodePool.PoolCount - 1;
        EnsureStepSlot(poolIndex);
        if (IsInsideTree())
            BindButtonSignal(button, poolIndex);
    }

    private void BindButtonSignal(BaseKemoButton button, int poolIndex)
    {
        _binder.OnPressed(button, () =>
        {
            if (BranchIndex >= 0 && poolIndex < _stepByPoolIndex.Count)
                NodeOpened?.Invoke(BranchIndex, _stepByPoolIndex[poolIndex]);
        });
    }

    private void EnsureStepSlot(int index)
    {
        while (_stepByPoolIndex.Count <= index)
            _stepByPoolIndex.Add(-1);
    }
}