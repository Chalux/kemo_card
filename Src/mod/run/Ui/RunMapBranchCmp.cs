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
    string ThemeVariation);

/// <summary>
/// 冒险地图单条分支预制体：左侧路线选择按钮 + 右侧由 <see cref="UiNodePool{T}"/> 驱动的步骤节点列表，
/// 兼容任意步数，避免在 <see cref="RunAdventureCmp"/> 中静态写死 Branch0/Branch1 与 Node0..Node2。
/// </summary>
public partial class RunMapBranchCmp : HBoxContainer
{
    [Export] private Button? _select;
    [Export] private Container? _nodes;
    [Export] private PackedScene? _nodeScene;

    private readonly BindingScope _binder = new();
    private readonly UiNodePool<BaseKemoButton> _nodePool = new();
    private readonly List<int> _stepByPoolIndex = [];

    public int BranchIndex { get; private set; } = -1;
    public Button? SelectButton => _select;
    public Container? NodesContainer => _nodes;
    public int ActiveNodeCount => _nodePool.ActiveCount;

    public Action<int>? BranchSelected { get; set; }
    public Action<int, int>? NodeOpened { get; set; }

    public override void _EnterTree()
    {
        base._EnterTree();
        if (_select is not null)
            _binder.OnPressed(_select, () =>
            {
                if (BranchIndex >= 0)
                    BranchSelected?.Invoke(BranchIndex);
            });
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
        _nodePool.Sync(nodes, (button, view, index) =>
        {
            EnsureStepSlot(index);
            _stepByPoolIndex[index] = view.Step;
            button.Name = $"Node{view.Step}";
            button.Text = view.Text;
            button.TooltipText = view.Tooltip;
            button.Disabled = view.Disabled;
            button.ThemeTypeVariation = view.ThemeVariation;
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
    }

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