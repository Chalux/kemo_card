using Godot;

namespace KemoCard.Frame.Notification;

/// <summary>将纯托管红点图的批处理提交到 Godot 主线程。</summary>
public sealed partial class RedDotUpdateNode : Node
{
    private static RedDotUpdateNode? _current;

    public static void Attach(SceneTree tree)
    {
        Detach();
        var node = new RedDotUpdateNode();
        _current = node;
        Callable.From(() =>
        {
            if (ReferenceEquals(_current, node)
                && IsInstanceValid(node)
                && !node.IsQueuedForDeletion()
                && IsInstanceValid(tree.Root))
            {
                tree.Root.AddChild(node);
            }
        }).CallDeferred();
        RedDotService.SetScheduler(node.RequestFlush);
    }

    public static void Detach()
    {
        RedDotService.SetScheduler(null);
        var node = _current;
        _current = null;
        if (IsInstanceValid(node) && !node!.IsQueuedForDeletion()) node.QueueFree();
    }

    private bool RequestFlush()
    {
        if (!IsInstanceValid(this) || IsQueuedForDeletion()) return false;
        CallDeferred(MethodName.FlushPending);
        return true;
    }

    private void FlushPending()
    {
        if (ReferenceEquals(_current, this)) RedDotService.Flush();
    }
}