using Godot;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>
/// 舞台内共享的 3× 低分辨率透明像素特效画布：
/// 所有舞台级程序绘制、弹道与 Aseprite 静态序列帧均写入同一 <see cref="SubViewport"/>，
/// 再以 Nearest 整数倍率输出，确保与改造后的 <see cref="AttackVfxPlayer"/> 像素颗粒一致且空闲零开销。
/// </summary>
public partial class CombatPixelCanvas : Control
{
    public const int DefaultPixelScale = 3;

    private SubViewport _viewport = null!;
    private Sprite2D _output = null!;
    private Vector2I _lastBufferSize;
    private int _pixelScale = DefaultPixelScale;

    public int PixelScale => _pixelScale;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        ClipContents = true;
        TextureFilter = TextureFilterEnum.Nearest;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _viewport = new SubViewport
        {
            Name = "PixelFxViewport",
            Disable3D = true,
            GuiDisableInput = true,
            TransparentBg = true,
            CanvasItemDefaultTextureFilter = Viewport.DefaultCanvasItemTextureFilter.Nearest,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
        };
        AddChild(_viewport);

        _output = new Sprite2D
        {
            Name = "PixelFxOutput",
            Centered = false,
            Visible = false,
            TextureFilter = TextureFilterEnum.Nearest,
            Scale = new Vector2(_pixelScale, _pixelScale),
            Texture = _viewport.GetTexture(),
        };
        AddChild(_output);

        SyncViewportSize();
        Resized += SyncViewportSize;
        SetProcess(false);
    }

    public override void _ExitTree()
    {
        Resized -= SyncViewportSize;
        base._ExitTree();
    }

    public override void _Process(double delta)
    {
        if (_viewport.GetChildCount() == 0)
            StopRendering();
    }

    private void StopRendering()
    {
        // 禁用更新会保留最后一帧纹理，必须同时隐藏输出。
        _output.Hide();
        _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
        SetProcess(false);
    }

    public void AddFx(Node2D fx)
    {
        ArgumentNullException.ThrowIfNull(fx);
        SyncViewportSize();
        _viewport.AddChild(fx);
        _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
        _output.Show();
        SetProcess(true);
    }

    public void ClearAll()
    {
        if (!IsInstanceValid(_viewport))
            return;
        foreach (var child in _viewport.GetChildren())
        {
            child.QueueFree();
            _viewport.RemoveChild(child);
        }
        StopRendering();
    }

    /// <summary>将屏幕/全局坐标（兼容 <c>FitScaleBox</c> 缩放）转换为画布内 720p 设计坐标。</summary>
    public Vector2 GlobalToCanvasLocal(Vector2 globalPos) =>
        GetGlobalTransformWithCanvas().AffineInverse() * globalPos;

    private void SyncViewportSize()
    {
        var size = Size;
        if (size.X < 2f || size.Y < 2f)
            return;

        var buffer = AttackVfxPixelMath.ComputeBufferSize(size, _pixelScale);
        if (buffer == _lastBufferSize)
            return;

        _lastBufferSize = buffer;
        _viewport.Size = buffer;
        _viewport.CanvasTransform = Transform2D.Identity.Scaled(Vector2.One / _pixelScale);
        _output.Scale = new Vector2(_pixelScale, _pixelScale);
    }
}
