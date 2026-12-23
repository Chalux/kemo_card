using Godot;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

public enum AttackVfx
{
    DimensionSlash, GlassShatter, ThunderSeal, Eclipse, Meteor, SolarPillar, PhantomFang,
    IceTornado, ChainRupture, ButterflyRequiem
}

/// <summary>一次性演出层。坐标为 viewport 逻辑像素；无需等待完成，随调用方离树释放。</summary>
public partial class AttackVfxPlayer : CanvasLayer
{
    public const float DefaultStrength = 1.5f;
    internal static float MaxStrength(AttackVfx effect) => effect == AttackVfx.DimensionSlash ? 4 : 2;
    public const float DefaultSpeed = .5f;
    public const float MinSpeed = .1f;
    private const int PreviewFps = 60;

    public static AttackVfxPlayer? Play(Node owner, AttackVfx effect, Vector2? center = null,
        float strength = DefaultStrength, float speed = DefaultSpeed, bool flash = true, int? seed = null,
        SlashPalette? palette = null)
    {
        if (!IsInstanceValid(owner) || !owner.IsInsideTree() || owner.IsQueuedForDeletion()
            || DisplayServer.GetName() == "headless") return null;
        var viewport = owner.GetViewport();
        // 同一视口只容纳一张快照，连击期间不重复捕获旧碎片。
        foreach (var node in owner.GetTree().GetNodesInGroup(Group))
            if (node.GetViewport() == viewport) return null;

        var size = viewport.GetVisibleRect().Size;
        if (size.X < 2 || size.Y < 2) return null;
        var player = new AttackVfxPlayer { Layer = 110, Name = "AttackVfx" };
        player.Hide(); // 首帧快照不包含逐帧提示。
        owner.AddChild(player);
        player.AddToGroup(Group);
        player._surface = new FractureSurface();
        player.AddChild(player._surface);
        player._surface.Prepare(size, (center ?? size * .5f).Clamp(Vector2.Zero, size),
            effect, Mathf.Clamp(strength, .25f, MaxStrength(effect)), flash, seed, palette);
        player._speed = Mathf.Clamp(speed, MinSpeed, 2);
        player._waiting = true;
        RenderingServer.FramePostDraw += player.Capture;
        return player;
    }

    private const string Group = "kemo_attack_vfx";
    private FractureSurface _surface = null!;
    private float _speed;
    private float _age;
    private bool _captured;
    private bool _waiting;
    private int? _previewFrame;
    private ImageTexture? _snapshot;
    private Sprite2D? _still;
    internal int FrameCount => Mathf.CeilToInt(_surface.Duration * PreviewFps);

    // 逐帧使用原始演出时间，倍速只影响自动播放。回退时复用同一张快照和切割几何。
    internal int StepFrame(int delta)
    {
        int current = _previewFrame ?? Mathf.FloorToInt(_age * _speed * PreviewFps);
        int frame = Math.Clamp(current + delta, 0, FrameCount - 1);
        _previewFrame = frame;
        if (_captured) ShowFrame(frame);
        return frame;
    }

    private void ShowFrame(int frame)
    {
        if (_still == null)
        {
            _still = new Sprite2D { Texture = _snapshot, Centered = false,
                Scale = _surface.SizeAtCapture / _snapshot!.GetSize() };
            AddChild(_still);
            MoveChild(_still, 0);
        }
        _still.Show();
        _surface.Advance((float)frame / PreviewFps);
    }

    internal void ResumePreview()
    {
        if (_previewFrame is not int frame) return;
        _age = frame / (PreviewFps * _speed);
        _previewFrame = null;
        _still?.Hide();
    }

    internal static ImageTexture Snapshot(Viewport viewport)
    {
        using var frame = viewport.GetTexture().GetImage();
        if (frame == null || frame.IsEmpty()) throw new InvalidOperationException("Empty viewport");
        if (frame.GetFormat() is Image.Format.Rgbaf or Image.Format.Rgbah)
        {
            frame.Convert(Image.Format.Rgba8);
            frame.LinearToSrgb();
        }
        return ImageTexture.CreateFromImage(frame);
    }

    private void Capture()
    {
        RenderingServer.FramePostDraw -= Capture;
        _waiting = false;
        if (!IsInsideTree() || IsQueuedForDeletion()) return;
        try
        {
            // 仅在首帧取一次已完成的 RT，之后所有碎片共享这张不可变纹理。
            _snapshot = Snapshot(GetViewport());
            _surface.Start(_snapshot);
            _captured = true;
            _age = 0;
            if (_previewFrame is int frame) ShowFrame(frame);
            Show();
        }
        catch (Exception e)
        {
            GD.PushWarning($"Attack VFX capture: {e.Message}");
            QueueFree();
        }
    }

    public override void _Process(double delta)
    {
        if (!_captured || !_previewFrame.HasValue) _age += (float)delta;
        if (_surface.SizeAtCapture != GetViewport().GetVisibleRect().Size ||
            (!_captured && _age > 1) || (_captured && !_previewFrame.HasValue && !_surface.Advance(_age * _speed)))
            QueueFree();
    }

    public override void _ExitTree()
    {
        if (_waiting) RenderingServer.FramePostDraw -= Capture;
    }
}
