using Godot;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Def;

public partial class Smoke : Control
{
    public override void _Ready() => _ = RunAsync();

    private async Task RunAsync()
    {
        try
        {
            var manager = new UIManager();
            AddChild(manager);
            var routes = new UIRuntimeRegistry();
            routes.Register(new UIRuntimeEntry
            {
                Id = "Sample", Dir = "views", OwnerModId = "sample", Type = EUIType.Dlg,
            });
            manager.Init(new UIManagerInitOpt
            {
                Registry = routes, StageRoot = this, Layers = [EUILayer.Dlg], TopLayers = [],
            });
            var opened = await manager.OpenAsync("Sample");
            if (opened?.UI is not Sample window || window.OpenCount != 1)
                throw new InvalidOperationException("Cold open failed");
            manager.Close("Sample");
            var reopened = await manager.OpenAsync("Sample");
            if (!ReferenceEquals(reopened?.UI, window) || window.OpenCount != 2)
                throw new InvalidOperationException("Cached reopen failed");
            RemoveChild(manager);
            manager.QueueFree();
            if (UIManager.Instance is not null)
                throw new InvalidOperationException("Manager retained after exit");
            GD.Print("FRAME_SMOKE_PASS");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PrintErr(e);
            GetTree().Quit(1);
        }
    }
}