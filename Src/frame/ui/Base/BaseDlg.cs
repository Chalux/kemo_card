using Godot;
using KemoCard.Frame.Audio;
using KemoCard.Frame.UI.Def;

namespace KemoCard.Frame.UI.Base;

/// <summary>
/// 对话框基类：统一提供借鉴 100bcards.com 的 <c>sheet</c> 滑入展开入场动效（不阻塞关闭与非树单测），
/// 并自动为 <c>Scrim</c> 与 <c>Window</c> 挂载毛玻璃景深遮罩与微光面板材质。
/// </summary>
public abstract partial class BaseDlg : BaseWin
{
    private const string ScrimShaderPath = "res://Src/frame/ui/Shaders/ModalScrim.gdshader";
    private const string SurfaceShaderPath = "res://Src/frame/ui/Shaders/UiPanelSurface.gdshader";

    private static Shader? _cachedScrimShader;
    private static Shader? _cachedSurfaceShader;

    public override EUIType UIType => EUIType.Dlg;

    private Tween? _openAnimTween;
    private Control? _scrimNode;
    private Control? _surfaceNode;
    private Control? _ribbonNode;
    private ShaderMaterial? _scrimMat;
    private ShaderMaterial? _surfaceMat;
    private Vector2 _mouseUv = new(0.5f, 0.5f);
    private float _mouseActive;
    private bool _fxSubscribed;

    public override void _EnterTree()
    {
        base._EnterTree();
        if (!_fxSubscribed)
        {
            PresentationSettings.HighVisualEffectsChanged += OnHighVisualEffectsChanged;
            _fxSubscribed = true;
        }
        EnsureDialogShaders();
        FitDialogWindow();
    }

    public override void _Ready()
    {
        base._Ready();
        EnsureDialogShaders();
        FitDialogWindow();
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what == NotificationResized)
            FitDialogWindow();
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (!PresentationSettings.HighVisualEffectsEnabled || _surfaceMat is null || _surfaceNode is null
            || !GodotObject.IsInstanceValid(_surfaceNode) || !IsVisibleInTree())
        {
            return;
        }

        var size = _surfaceNode.Size;
        if (size.X < 1f || size.Y < 1f)
            return;

        var localPos = _surfaceNode.GetLocalMousePosition();
        var inside = localPos.X >= -24f && localPos.Y >= -24f
            && localPos.X <= size.X + 24f && localPos.Y <= size.Y + 24f;
        var targetUv = new Vector2(
            Math.Clamp(localPos.X / size.X, 0f, 1f),
            Math.Clamp(localPos.Y / size.Y, 0f, 1f));
        var targetActive = inside ? 1f : 0f;
        var dt = (float)Math.Clamp(delta, 0d, 0.05d);
        var lerpT = 1f - MathF.Exp(-10f * dt);

        _mouseUv = _mouseUv.Lerp(targetUv, lerpT);
        _mouseActive = Mathf.Lerp(_mouseActive, targetActive, lerpT);
        _surfaceMat.SetShaderParameter("mouse_uv", _mouseUv);
        _surfaceMat.SetShaderParameter("mouse_active", _mouseActive);
    }

    private void EnsureDialogShaders()
    {
        if (!IsInsideTree())
            return;

        _scrimNode ??= GetNodeOrNull<Control>("Scrim");
        if (_scrimNode is not null && _scrimNode.Material is null)
        {
            _cachedScrimShader ??= LoadShaderIfExists(ScrimShaderPath);
            if (_cachedScrimShader is not null)
            {
                _scrimMat = new ShaderMaterial
                {
                    ResourceLocalToScene = true,
                    Shader = _cachedScrimShader,
                };
                _scrimNode.Material = _scrimMat;
            }
        }
        else if (_scrimMat is null && _scrimNode?.Material is ShaderMaterial existingScrimMat)
        {
            _scrimMat = existingScrimMat;
        }

        _surfaceNode ??= GetNodeOrNull<Control>("Window") ?? GetNodeOrNull<Control>("BaseDlgComp/DlgBg");
        if (_surfaceNode is not null && _surfaceNode.Material is null)
        {
            _cachedSurfaceShader ??= LoadShaderIfExists(SurfaceShaderPath);
            if (_cachedSurfaceShader is not null)
            {
                _surfaceMat = new ShaderMaterial
                {
                    ResourceLocalToScene = true,
                    Shader = _cachedSurfaceShader,
                };
                _surfaceNode.Material = _surfaceMat;
            }
        }
        else if (_surfaceMat is null && _surfaceNode?.Material is ShaderMaterial existingSurfaceMat)
        {
            _surfaceMat = existingSurfaceMat;
        }

        _ribbonNode ??= _surfaceNode?.GetNodeOrNull<Control>("Ribbon");
        ApplyHighVisualEffects();
    }

    private static Shader? LoadShaderIfExists(string path) =>
        ResourceLoader.Exists(path) ? ResourceLoader.Load<Shader>(path) : null;

    private void OnHighVisualEffectsChanged() => ApplyHighVisualEffects();

    private void ApplyHighVisualEffects()
    {
        var enabled = PresentationSettings.HighVisualEffectsEnabled;
        _scrimMat?.SetShaderParameter("enable_blur", enabled ? 1f : 0f);
        _surfaceMat?.SetShaderParameter("enable_fx", enabled ? 1f : 0f);
        if (!enabled)
        {
            _mouseActive = 0f;
            _surfaceMat?.SetShaderParameter("mouse_active", 0f);
        }

        if (_ribbonNode is not null && GodotObject.IsInstanceValid(_ribbonNode))
            _ribbonNode.SelfModulate = enabled
                ? new Color(1.32f, 1.08f, 0.78f, 1f)
                : new Color(1.0f, 0.92f, 0.78f, 1f);
    }

    /// <summary>窗口小于固定对话框尺寸时按安全边距等比缩小，避免弹窗裁出屏幕。</summary>
    private void FitDialogWindow()
    {
        if (!IsInsideTree())
            return;

        var window = GetNodeOrNull<Control>("Window");
        if (window is null || window.Size.X < 1f || window.Size.Y < 1f || Size.X < 1f || Size.Y < 1f)
            return;

        var available = new Vector2(MathF.Max(1f, Size.X - 24f), MathF.Max(1f, Size.Y - 24f));
        var (_, scale) = FitScaleMath.Compute(available, window.Size);
        window.PivotOffset = window.Size * 0.5f;
        var targetScale = new Vector2(scale, scale);
        if (!window.Scale.IsEqualApprox(targetScale))
            window.Scale = targetScale;
    }

    protected override Action? OnOpenAnim(Action done)
    {
        EnsureDialogShaders();
        if (!UiJuice.CanAnimate(this))
        {
            _scrimMat?.SetShaderParameter("blur_amount", 1f);
            done();
            return null;
        }

        Sound.PlayCue(SoundCues.DialogOpen);
        _openAnimTween?.Kill();

        if (_surfaceNode is not null && GodotObject.IsInstanceValid(_surfaceNode) && _scrimNode is not null)
        {
            // 仅对 Window/DlgBg 做纯视觉位移与缩放，保持 Scrim 全屏不动以免毛玻璃遮罩边缘露出缝隙。
            UiJuice.EnsureVisualOffset(_surfaceNode);
            _surfaceNode.OffsetTransformPosition = new Vector2(0f, 24f);
            _surfaceNode.OffsetTransformScale = new Vector2(0.96f, 0.96f);
            _surfaceNode.Modulate = new Color(1f, 1f, 1f, 0f);
            _scrimMat?.SetShaderParameter("blur_amount", 0f);

            const float duration = 0.26f;
            var tween = CreateTween().SetParallel(true);
            tween.TweenProperty(_surfaceNode, Control.PropertyName.OffsetTransformPosition.ToString(), Vector2.Zero, duration)
                .SetTrans(Tween.TransitionType.Quint).SetEase(Tween.EaseType.Out);
            tween.TweenProperty(_surfaceNode, Control.PropertyName.OffsetTransformScale.ToString(), Vector2.One, duration)
                .SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
            tween.TweenProperty(_surfaceNode, CanvasItem.PropertyName.Modulate.ToString(), Colors.White, duration * 0.65f)
                .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            if (_scrimMat is not null)
            {
                var scrimMat = _scrimMat;
                tween.TweenMethod(
                        Callable.From<float>(v =>
                        {
                            if (GodotObject.IsInstanceValid(scrimMat))
                                scrimMat.SetShaderParameter("blur_amount", v);
                        }),
                        0f, 1f, duration)
                    .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            }

            tween.Chain().TweenCallback(Callable.From(() =>
            {
                _openAnimTween = null;
                done();
            }));
            _openAnimTween = tween;

            return () =>
            {
                _openAnimTween?.Kill();
                _openAnimTween = null;
                _scrimMat?.SetShaderParameter("blur_amount", 1f);
                if (_surfaceNode is not null && GodotObject.IsInstanceValid(_surfaceNode))
                {
                    _surfaceNode.OffsetTransformPosition = Vector2.Zero;
                    _surfaceNode.OffsetTransformScale = Vector2.One;
                    _surfaceNode.Modulate = Colors.White;
                }
            };
        }

        _openAnimTween = UiJuice.PlaySheetEnter(this, offsetY: 24f, startScale: 0.96f, duration: 0.26f, onFinished: () =>
        {
            _openAnimTween = null;
            done();
        });

        return () =>
        {
            _openAnimTween?.Kill();
            _openAnimTween = null;
            UiJuice.ResetVisual(this);
        };
    }

    protected override void OnExitTree()
    {
        if (_fxSubscribed)
        {
            PresentationSettings.HighVisualEffectsChanged -= OnHighVisualEffectsChanged;
            _fxSubscribed = false;
        }
        _openAnimTween?.Kill();
        _openAnimTween = null;
        if (_surfaceNode is not null && GodotObject.IsInstanceValid(_surfaceNode))
        {
            _surfaceNode.OffsetTransformPosition = Vector2.Zero;
            _surfaceNode.OffsetTransformScale = Vector2.One;
            _surfaceNode.Modulate = Colors.White;
        }
        UiJuice.ResetVisual(this);
        base.OnExitTree();
    }
}