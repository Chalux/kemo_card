using KemoCard.Frame.UI.Def;

namespace KemoCard.Frame.UI.Base;

/// <summary>每个对话框独立持有的可选表现组件。缓存重入会再次调用 Enter。</summary>
public interface IDialogPresentation
{
    void Enter();
    void Ready();
    void Resize();
    void Process(double delta);
    Action? Open(Action done);
    void Exit();
}

public abstract partial class BaseDlg : BaseWin
{
    private IDialogPresentation? _presentation;
    public override EUIType UIType => EUIType.Dlg;

    public override void _EnterTree()
    {
        base._EnterTree();
        _presentation ??= UIVo?.Manager.DialogPresentationFactory?.Invoke(this);
        _presentation?.Enter();
    }

    public override void _Ready()
    {
        base._Ready();
        _presentation?.Ready();
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what == NotificationResized) _presentation?.Resize();
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        _presentation?.Process(delta);
    }

    protected override Action? OnOpenAnim(Action done) =>
        _presentation is null ? base.OnOpenAnim(done) : _presentation.Open(done);

    protected override void OnExitTreeComplete()
    {
        try { _presentation?.Exit(); }
        finally { base.OnExitTreeComplete(); }
    }
}