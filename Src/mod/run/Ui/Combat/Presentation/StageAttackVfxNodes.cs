using Godot;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>舞台 3× 像素特效节点基类：统一 Contact 信号、取消清理与硬边像素绘图。</summary>
internal abstract partial class StagePixelFxNode : Node2D
{
    private readonly TaskCompletionSource _contactTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private float _elapsed;
    private float _contactAt;
    private float _duration;
    private float _speed = 1f;
    private bool _contacted;

    public Task ContactTask => _contactTcs.Task;

    protected float Progress => _duration <= 0.0001f ? 1f : Math.Clamp(_elapsed / _duration, 0f, 1f);
    protected float ContactProgress => _duration <= 0.0001f ? 1f : Math.Clamp(_contactAt / _duration, 0f, 1f);
    protected bool HasContacted => _contacted;

    protected void ConfigureTiming(float contactSeconds, float durationSeconds, float speedScale)
    {
        _speed = Math.Clamp(speedScale, 0.2f, 4f);
        _duration = Math.Max(0.05f, durationSeconds) / _speed;
        _contactAt = Math.Clamp(contactSeconds / _speed, 0f, _duration);
        TextureFilter = TextureFilterEnum.Nearest;
        SetProcess(true);
    }

    public async Task WaitForContactAsync(CancellationToken ct)
    {
        if (_contactTcs.Task.IsCompleted || !ct.CanBeCanceled)
        {
            await _contactTcs.Task;
            return;
        }

        var cancelTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var reg = ct.Register(
            static state =>
            {
                var (node, tcs) = ((StagePixelFxNode, TaskCompletionSource))state!;
                tcs.TrySetCanceled();
                if (IsInstanceValid(node) && !node.IsQueuedForDeletion())
                    node.CallDeferred(Node.MethodName.QueueFree);
            },
            (this, cancelTcs));

        var done = await Task.WhenAny(_contactTcs.Task, cancelTcs.Task);
        if (ReferenceEquals(done, cancelTcs.Task))
            throw new OperationCanceledException(ct);
    }

    protected void MarkContact()
    {
        if (_contacted)
            return;
        _contacted = true;
        _contactTcs.TrySetResult();
    }

    public override void _Process(double delta)
    {
        _elapsed += (float)delta;
        if (_elapsed >= _contactAt)
            MarkContact();
        QueueRedraw();
        if (_elapsed >= _duration)
        {
            MarkContact();
            QueueFree();
        }
    }

    public override void _ExitTree()
    {
        MarkContact();
        base._ExitTree();
    }

    protected void DrawPixelStar(Vector2 center, float radius, float thickness, Color color)
    {
        var r = Math.Max(3f, MathF.Round(radius / 3f) * 3f);
        var t = Math.Max(3f, MathF.Round(thickness / 3f) * 3f);
        DrawRect(new Rect2(center.X - r, center.Y - t * 0.5f, r * 2f, t), color);
        DrawRect(new Rect2(center.X - t * 0.5f, center.Y - r, t, r * 2f), color);
        DrawRect(new Rect2(center.X - t, center.Y - t, t * 2f, t * 2f), color);
    }

    protected static Color Fade(Color c, float alpha) => new(c, Math.Clamp(alpha, 0f, 1f));
}

/// <summary>硬边像素斩击：多段斜向刀光 + 十字星芒 + 像素火星。</summary>
internal sealed partial class PixelSlashFx : StagePixelFxNode
{
    private SlashPalette _palette;
    private float _scale;
    private float _angle;
    private int _cuts;

    public void Setup(Vector2 localTarget, SlashPalette palette, float scale, float contact, float duration, float speed, int seed)
    {
        Position = localTarget;
        _palette = palette;
        _scale = Math.Max(0.45f, scale);
        var rng = new Random(seed);
        _angle = -0.58f + (rng.NextSingle() - 0.5f) * 0.35f;
        _cuts = scale >= 1.1f ? 2 : 1;
        ConfigureTiming(contact, duration, speed);
    }

    public override void _Draw()
    {
        var p = Progress;
        var alpha = p < 0.55f ? 1f : 1f - (p - 0.55f) / 0.45f;
        var sweep = Math.Clamp(p / Math.Max(0.05f, ContactProgress), 0f, 1f);
        var fade = alpha <= 0.15f ? 0f : alpha <= 0.5f ? 0.55f : 1f;
        if (fade <= 0f)
            return;

        for (var i = 0; i < _cuts; i++)
        {
            var angle = _angle + (i == 0 ? 0f : 1.05f);
            var dir = Vector2.FromAngle(angle);
            var n = dir.Orthogonal();
            var half = 76f * _scale;
            var start = -dir * half;
            var end = start.Lerp(dir * half, sweep);
            var mid = start.Lerp(end, 0.5f) + n * (18f * _scale * (i == 0 ? 1f : -1f));
            var w = (10f - p * 6f) * _scale;

            DrawLine(start, mid, Fade(_palette.Glow, fade * 0.9f), Math.Max(3f, w * 1.9f), false);
            DrawLine(mid, end, Fade(_palette.Glow, fade * 0.9f), Math.Max(3f, w * 1.9f), false);
            DrawLine(start, mid, Fade(_palette.Body, fade), Math.Max(3f, w * 1.15f), false);
            DrawLine(mid, end, Fade(_palette.Body, fade), Math.Max(3f, w * 1.15f), false);
            DrawLine(start, mid, Fade(_palette.Edge, fade), Math.Max(3f, w * 0.45f), false);
            DrawLine(mid, end, Fade(_palette.Edge, fade), Math.Max(3f, w * 0.45f), false);
        }

        if (HasContacted && p < 0.78f)
        {
            var starPower = 1f - (p - ContactProgress) / Math.Max(0.08f, 0.78f - ContactProgress);
            DrawPixelStar(Vector2.Zero, 34f * _scale * Math.Max(0.3f, starPower), 3f, Fade(_palette.Edge, fade));
            for (var i = 0; i < 6; i++)
            {
                var d = Vector2.FromAngle(i * Mathf.Tau / 6f + 0.25f);
                var sp = d * ((18f + 56f * (1f - starPower)) * _scale);
                DrawRect(new Rect2(sp - new Vector2(3f, 3f), new Vector2(6f, 6f)), Fade(i % 2 == 0 ? _palette.Edge : _palette.Body, fade));
            }
        }
    }
}

/// <summary>弧线像素弹道：飞行拖尾 → 到达目标触发 Contact → 爆散星芒。</summary>
internal sealed partial class PixelProjectileFx : StagePixelFxNode
{
    private Vector2 _start;
    private Vector2 _end;
    private SlashPalette _palette;
    private float _scale;
    private float _arcHeight;

    public void Setup(Vector2 localStart, Vector2 localEnd, SlashPalette palette, float scale, float contact, float duration, float speed)
    {
        _start = localStart;
        _end = localEnd;
        _palette = palette;
        _scale = Math.Max(0.45f, scale);
        _arcHeight = MathF.Min(54f, localStart.DistanceTo(localEnd) * 0.14f);
        Position = Vector2.Zero;
        ConfigureTiming(contact, duration, speed);
    }

    private Vector2 PointAt(float u)
    {
        var clamped = Math.Clamp(u, 0f, 1f);
        return _start.Lerp(_end, clamped) + Vector2.Up * (MathF.Sin(clamped * Mathf.Pi) * _arcHeight);
    }

    public override void _Draw()
    {
        var cp = Math.Max(0.05f, ContactProgress);
        var p = Progress;
        if (p < cp)
        {
            var u = p / cp;
            var head = PointAt(u);
            for (var i = 4; i >= 1; i--)
            {
                var tailPos = PointAt(u - i * 0.07f);
                var sz = Math.Max(3f, (11f - i * 2f) * _scale);
                DrawRect(new Rect2(tailPos - new Vector2(sz, sz) * 0.5f, new Vector2(sz, sz)),
                    Fade(i >= 3 ? _palette.Glow : _palette.Body, i >= 3 ? 0.55f : 0.85f));
            }
            var core = Math.Max(6f, 14f * _scale);
            DrawRect(new Rect2(head - new Vector2(core, core) * 0.5f, new Vector2(core, core)), _palette.Body);
            DrawPixelStar(head, 16f * _scale, 3f, _palette.Edge);
            return;
        }

        var burst = Math.Clamp((p - cp) / Math.Max(0.05f, 1f - cp), 0f, 1f);
        var fade = burst < 0.55f ? 1f : 0.55f;
        var radius = (12f + 42f * burst) * _scale;
        DrawArc(_end, radius, 0f, Mathf.Tau, 12, Fade(_palette.Body, fade), Math.Max(3f, 6f * (1f - burst) * _scale), false);
        if (burst < 0.5f)
            DrawPixelStar(_end, 28f * _scale * (1f - burst), 3f, _palette.Edge);

        for (var i = 0; i < 6; i++)
        {
            var d = Vector2.FromAngle(i * Mathf.Tau / 6f);
            var sp = _end + d * (radius * 1.15f);
            DrawRect(new Rect2(sp - new Vector2(3f, 3f), new Vector2(6f, 6f)), Fade(i % 2 == 0 ? _palette.Edge : _palette.Glow, fade));
        }
    }
}

/// <summary>定点像素光环 / 护盾 / 治疗 / 低画质兜底爆裂。</summary>
internal sealed partial class PixelBurstFx : StagePixelFxNode
{
    private SlashPalette _palette;
    private float _scale;
    private bool _aura;

    public void Setup(Vector2 localCenter, SlashPalette palette, float scale, float contact, float duration, float speed, bool aura)
    {
        Position = localCenter;
        _palette = palette;
        _scale = Math.Max(0.45f, scale);
        _aura = aura;
        ConfigureTiming(contact, duration, speed);
    }

    public override void _Draw()
    {
        var p = Progress;
        var fade = p < 0.6f ? 1f : 0.55f;
        var r = (18f + 68f * (1f - MathF.Pow(1f - p, 2f))) * _scale;
        var w = Math.Max(3f, (9f - p * 6f) * _scale);

        if (_aura)
        {
            DrawArc(new Vector2(0f, 18f * _scale), r * 0.9f, 0f, Mathf.Tau, 16, Fade(_palette.Glow, fade * 0.7f), w * 1.3f, false);
            DrawArc(new Vector2(0f, 18f * _scale), r * 0.72f, 0f, Mathf.Tau, 16, Fade(_palette.Body, fade), Math.Max(3f, w * 0.8f), false);
            for (var i = 0; i < 8; i++)
            {
                var angle = i * Mathf.Tau / 8f + p * 2.2f;
                var px = new Vector2(MathF.Cos(angle) * r * 0.8f, 18f * _scale + MathF.Sin(angle) * r * 0.3f - p * 46f * _scale);
                DrawPixelStar(px, (i % 2 == 0 ? 10f : 6f) * _scale, 3f, Fade(_palette.Edge, fade));
            }
            return;
        }

        DrawArc(Vector2.Zero, r, 0f, Mathf.Tau, 16, Fade(_palette.Glow, fade * 0.8f), w * 1.4f, false);
        DrawArc(Vector2.Zero, r * 0.82f, 0f, Mathf.Tau, 16, Fade(_palette.Body, fade), Math.Max(3f, w * 0.8f), false);
        if (p < 0.55f)
            DrawPixelStar(Vector2.Zero, 42f * _scale * (1f - p), 3f, _palette.Edge);
        for (var i = 0; i < 8; i++)
        {
            var d = Vector2.FromAngle(i * Mathf.Tau / 8f);
            var sp = d * (r * 1.08f);
            DrawRect(new Rect2(sp - new Vector2(3f, 3f), new Vector2(6f, 6f)), Fade(i % 2 == 0 ? _palette.Edge : _palette.Body, fade));
        }
    }
}

/// <summary>Aseprite 导出的 <see cref="SpriteFrames"/> 静态序列帧播放器（P2–P5 直接接入）。</summary>
internal sealed partial class PixelSpriteClipFx : Node2D
{
    private readonly TaskCompletionSource _contactTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private AnimatedSprite2D _sprite = null!;
    private float _contactAt;
    private float _elapsed;
    private bool _contacted;

    public Task ContactTask => _contactTcs.Task;

    public bool Setup(Vector2 localPos, string resourcePath, float scale, float speedScale, string animName = "default")
    {
        if (!ResourceLoader.Exists(resourcePath) || ResourceLoader.Load<SpriteFrames>(resourcePath) is not { } frames)
            return false;

        var anim = frames.HasAnimation(animName)
            ? animName
            : frames.GetAnimationNames().FirstOrDefault();
        if (string.IsNullOrEmpty(anim) || frames.GetFrameCount(anim) == 0 || frames.GetAnimationSpeed(anim) <= 0)
            return false;

        Position = localPos;
        TextureFilter = TextureFilterEnum.Nearest;
        var count = frames.GetFrameCount(anim);
        var contactFrame = Math.Clamp(frames.GetMeta("contact_frame", count / 2).AsInt32(), 0, count - 1);
        var duration = 0d;
        for (var i = 0; i < contactFrame; i++)
            duration += frames.GetFrameDuration(anim, i);
        _contactAt = (float)(duration / (frames.GetAnimationSpeed(anim) * Math.Max(0.2f, speedScale)));

        _sprite = new AnimatedSprite2D
        {
            SpriteFrames = frames,
            TextureFilter = TextureFilterEnum.Nearest,
            Scale = new Vector2(scale, scale),
            SpeedScale = Math.Max(0.2f, speedScale),
        };
        _sprite.AnimationFinished += OnFinished;
        _sprite.AnimationLooped += OnFinished;
        AddChild(_sprite);
        _sprite.Play(anim);
        SetProcess(true);
        return true;
    }

    public async Task WaitForContactAsync(CancellationToken ct)
    {
        if (_contactTcs.Task.IsCompleted || !ct.CanBeCanceled)
        {
            await _contactTcs.Task;
            return;
        }

        var cancelTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var reg = ct.Register(
            static state =>
            {
                var (node, tcs) = ((PixelSpriteClipFx, TaskCompletionSource))state!;
                tcs.TrySetCanceled();
                if (IsInstanceValid(node) && !node.IsQueuedForDeletion())
                    node.CallDeferred(Node.MethodName.QueueFree);
            },
            (this, cancelTcs));

        var done = await Task.WhenAny(_contactTcs.Task, cancelTcs.Task);
        if (ReferenceEquals(done, cancelTcs.Task))
            throw new OperationCanceledException(ct);
    }

    public override void _Process(double delta)
    {
        _elapsed += (float)delta;
        if (!_contacted && _elapsed >= _contactAt)
        {
            _contacted = true;
            _contactTcs.TrySetResult();
        }
    }

    private void OnFinished()
    {
        _contactTcs.TrySetResult();
        QueueFree();
    }

    public override void _ExitTree()
    {
        _contactTcs.TrySetResult();
        base._ExitTree();
    }
}
