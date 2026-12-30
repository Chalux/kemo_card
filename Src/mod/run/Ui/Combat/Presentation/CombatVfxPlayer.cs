using Godot;
using KemoCard.Domain.Presentation;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>
/// 统一战斗特效播放器：
/// 普攻 / 追打 / 常规舞台技写入共享 3× <see cref="CombatPixelCanvas"/>；
/// 主动技重型演出等待领域背景稳定后经 <see cref="AttackVfxPlayer"/> 以 3× 连续帧播放，
/// 全部调用均在 Contact 命中帧放行，不阻塞后续受击/伤害飘字。
/// </summary>
public sealed class CombatVfxPlayer
{
    private Node? _screenOwner;
    private AttackVfxPlayer? _screenPlayer;
    private CombatPixelCanvas? _backCanvas;
    private CombatPixelCanvas? _frontCanvas;
    private DomainBackdropController? _domainBackdrop;

    public void Bind(
        Node screenOwner,
        Control? backLayer,
        Control? frontLayer,
        DomainBackdropController? domainBackdrop)
    {
        _screenOwner = screenOwner;
        _domainBackdrop = domainBackdrop;
        _backCanvas = EnsureCanvas(backLayer, "BackPixelCanvas");
        _frontCanvas = EnsureCanvas(frontLayer, "FrontPixelCanvas");
    }

    public void ClearAll()
    {
        if (GodotObject.IsInstanceValid(_screenPlayer))
        {
            _screenPlayer!.Hide();
            _screenPlayer.QueueFree();
        }
        _screenPlayer = null;
        if (GodotObject.IsInstanceValid(_backCanvas))
            _backCanvas!.ClearAll();
        if (GodotObject.IsInstanceValid(_frontCanvas))
            _frontCanvas!.ClearAll();
    }

    public async Task PlayAsync(CombatVfxRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (DisplayServer.GetName() == "headless" || _screenOwner is null || !GodotObject.IsInstanceValid(_screenOwner) || !_screenOwner.IsInsideTree())
            return;

        var spec = CombatVfxCatalog.Resolve(request);
        var speed = PresentationSettings.CombatSpeedScale * spec.Speed;
        var targets = request.TargetGlobals.Count > 0 ? request.TargetGlobals : [request.CasterGlobal];

        if (spec.Style == CombatVfxStyle.ScreenImpact && spec.ScreenEffect is { } screenFx)
        {
            if (PresentationSettings.HighVisualEffectsEnabled)
            {
                if (_domainBackdrop is not null)
                    await _domainBackdrop.WaitForStableAsync(ct);

                ct.ThrowIfCancellationRequested();
                var center = ComputeCentroid(targets);
                var player = AttackVfxPlayer.Play(
                    _screenOwner,
                    screenFx,
                    center,
                    spec.Strength,
                    speed,
                    spec.Flash && PresentationSettings.ScreenShakeEnabled,
                    seed: HashSeed(request.CharacterId, request.SkillId ?? spec.Id),
                    palette: spec.Palette,
                    pixel: AttackVfxPixelSettings.Crisp3x);
                if (player is not null)
                {
                    _screenPlayer = player;
                    await player.WaitForContactAsync(ct);
                    return;
                }
            }

            // 低画质或重型播放器忙碌时，自动降级为 3× 舞台像素爆裂，不丢反馈。
            spec = spec with
            {
                Layer = CombatVfxLayer.Front,
                Style = CombatVfxStyle.ImpactBurst,
                ContactSeconds = 0.16f,
                DurationSeconds = 0.36f,
                PerTarget = true,
                Scale = Math.Max(1.0f, spec.Scale * 1.15f),
            };
        }

        var canvas = spec.Layer == CombatVfxLayer.Back ? (_backCanvas ?? _frontCanvas) : (_frontCanvas ?? _backCanvas);
        if (canvas is null || !GodotObject.IsInstanceValid(canvas) || !canvas.IsInsideTree())
            return;

        var tasks = new List<Task>();
        var casterLocal = canvas.GlobalToCanvasLocal(request.CasterGlobal);
        var playTargets = spec.PerTarget ? targets : [ComputeCentroid(targets)];
        for (var i = 0; i < playTargets.Count; i++)
        {
            var targetLocal = canvas.GlobalToCanvasLocal(playTargets[i]);
            var seed = HashSeed(request.CharacterId, request.SkillId ?? spec.Id) + i * 31;
            var contactTask = SpawnStageFx(canvas, spec, casterLocal, targetLocal, speed, seed, ct);
            if (contactTask is not null)
                tasks.Add(contactTask);
        }

        if (tasks.Count > 0)
            await Task.WhenAll(tasks);
    }

    private static Task? SpawnStageFx(
        CombatPixelCanvas canvas,
        CombatVfxSpec spec,
        Vector2 casterLocal,
        Vector2 targetLocal,
        float speed,
        int seed,
        CancellationToken ct)
    {
        switch (spec.Style)
        {
            case CombatVfxStyle.SpriteClip when !string.IsNullOrWhiteSpace(spec.SpriteFramesPath):
            {
                var clip = new PixelSpriteClipFx();
                if (!clip.Setup(targetLocal, spec.SpriteFramesPath, spec.Scale, speed))
                {
                    clip.QueueFree();
                    goto case CombatVfxStyle.ImpactBurst;
                }
                canvas.AddFx(clip);
                return clip.WaitForContactAsync(ct);
            }
            case CombatVfxStyle.Slash:
            {
                var fx = new PixelSlashFx();
                fx.Setup(targetLocal, spec.Palette, spec.Scale, spec.ContactSeconds, spec.DurationSeconds, speed, seed);
                canvas.AddFx(fx);
                return fx.WaitForContactAsync(ct);
            }
            case CombatVfxStyle.Projectile:
            {
                var fx = new PixelProjectileFx();
                fx.Setup(casterLocal, targetLocal, spec.Palette, spec.Scale, spec.ContactSeconds, spec.DurationSeconds, speed);
                canvas.AddFx(fx);
                return fx.WaitForContactAsync(ct);
            }
            case CombatVfxStyle.BuffAura:
            {
                var fx = new PixelBurstFx();
                fx.Setup(targetLocal, spec.Palette, spec.Scale, spec.ContactSeconds, spec.DurationSeconds, speed, aura: true);
                canvas.AddFx(fx);
                return fx.WaitForContactAsync(ct);
            }
            case CombatVfxStyle.ImpactBurst:
            default:
            {
                var fx = new PixelBurstFx();
                fx.Setup(targetLocal, spec.Palette, spec.Scale, spec.ContactSeconds, spec.DurationSeconds, speed, aura: false);
                canvas.AddFx(fx);
                return fx.WaitForContactAsync(ct);
            }
        }
    }

    private static CombatPixelCanvas? EnsureCanvas(Control? layer, string name)
    {
        if (layer is null || !GodotObject.IsInstanceValid(layer))
            return null;

        if (layer.GetNodeOrNull<CombatPixelCanvas>(name) is { } existing)
            return existing;

        var canvas = new CombatPixelCanvas { Name = name };
        layer.AddChild(canvas);
        return canvas;
    }

    private static Vector2 ComputeCentroid(IReadOnlyList<Vector2> points)
    {
        if (points.Count == 0)
            return Vector2.Zero;
        if (points.Count == 1)
            return points[0];

        var sum = Vector2.Zero;
        for (var i = 0; i < points.Count; i++)
            sum += points[i];
        return sum / points.Count;
    }

    private static int HashSeed(string a, string b)
    {
        unchecked
        {
            var hash = 17;
            foreach (var ch in a)
                hash = hash * 31 + ch;
            foreach (var ch in b)
                hash = hash * 31 + ch;
            return hash;
        }
    }
}
