using Godot;
using KemoCard.Frame.UI;

namespace KemoCard.Mod.Global.Ui.Toast;

/// <summary>
/// Toast 场景层（存盘预制体 <c>ToastLayer.tscn</c>）：负责纵向堆叠容器、动画参数与
/// <see cref="UiNodePool{T}"/> 复用，所有回收节点保持挂树并置 <c>Visible = false</c>，
/// 避免纯代码拼装容器与离树孤儿节点泄漏。
/// </summary>
public partial class ToastLayer : Control
{
    public static ToastLayer? Current { get; private set; }

    [Export] private VBoxContainer? _container;
    [Export] private PackedScene? _itemScene;
    [Export] private float _stayMs = 1000f;
    [Export] private float _fadeMs = 2000f;
    [Export] private float _risePx = 100f;

    private readonly UiNodePool<ToastItem> _pool = new();

    public override void _EnterTree()
    {
        base._EnterTree();
        Current = this;
        _pool.Configure(_container, _itemScene, onReset: item => item.StopAndReset());
    }

    public override void _ExitTree()
    {
        _pool.HideAll();
        if (Current == this)
            Current = null;
        base._ExitTree();
    }

    public void ShowFormatted(string text)
    {
        _pool.Configure(_container, _itemScene, onReset: item => item.StopAndReset());
        var item = _pool.Acquire();
        if (item == null)
            return;

        // 移至容器末尾保证新提示总是排在最下方。
        _container?.MoveChild(item, -1);
        item.ShowText(text);
        item.PlayRecycle(_stayMs, _fadeMs, _risePx, () => Recycle(item));
    }

    private static void Recycle(ToastItem item)
    {
        if (!GodotObject.IsInstanceValid(item))
            return;

        item.StopAndReset();
        item.Visible = false;
    }
}