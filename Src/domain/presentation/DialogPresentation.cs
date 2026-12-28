using Godot;
using KemoCard.Domain.Audio;
using KemoCard.Frame.Audio;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;

namespace KemoCard.Domain.Presentation;

/// <summary>项目弹窗皮肤。节点路径、材质和动效只在此处约定。</summary>
public sealed class DialogPresentation(BaseDlg view) : IDialogPresentation
{
    private const string ScrimShaderPath = "res://Src/domain/presentation/Shaders/ModalScrim.gdshader";
    private const string SurfaceShaderPath = "res://Src/domain/presentation/Shaders/UiPanelSurface.gdshader";

    private static readonly NodePath OffsetPositionProperty = new(Control.PropertyName.OffsetTransformPosition.ToString());
    private static readonly NodePath OffsetScaleProperty = new(Control.PropertyName.OffsetTransformScale.ToString());
    private static readonly NodePath ModulateProperty = new(CanvasItem.PropertyName.Modulate.ToString());
    private static readonly StringName MouseUvParam = "mouse_uv";
    private static readonly StringName MouseActiveParam = "mouse_active";
    private static readonly StringName BlurAmountParam = "blur_amount";
    private static readonly StringName EnableBlurParam = "enable_blur";
    private static readonly StringName EnableFxParam = "enable_fx";

    private static Shader? _cachedScrimShader;
    private static Shader? _cachedSurfaceShader;

    private Tween? _openAnimTween;
    private Control? _scrimNode;
    private Control? _windowControl;
    private Control? _animatedBody;
    private Control? _surfaceNode;
    private Control? _ribbonNode;
    private ShaderMaterial? _scrimMat;
    private ShaderMaterial? _surfaceMat;
    private Vector2 _mouseUv = new(0.5f, 0.5f);
    private float _mouseActive;

    /// <summary>
    /// 对话框专属订阅账本：不随窗口 <c>InvokeResetBindings()</c> 清空（那会清掉 BaseUI.Binder），
    /// 而由框架级 <see cref="Exit"/> 保证在子类未调 base.OnExitTree() 时也能解绑。
    /// </summary>
    private readonly BindingScope _fxBinder = new();

    public void Enter()
    {
        // 静态门面事件同样经 BindingScope 收口：离场由框架级收尾统一解绑，
        // 不依赖子类是否调用 base.OnExitTree()。
        if (!_fxBinder.HasBindings)
        {
            _fxBinder.Bind(
                () => PresentationSettings.HighVisualEffectsChanged += OnHighVisualEffectsChanged,
                () => PresentationSettings.HighVisualEffectsChanged -= OnHighVisualEffectsChanged);
        }
        EnsureDialogShaders();
        FitDialogWindow();
    }

    public void Ready()
    {
        EnsureDialogShaders();
        FitDialogWindow();
    }

    public void Resize() => FitDialogWindow();

    public void Process(double delta)
    {
        if (!PresentationSettings.HighVisualEffectsEnabled
            || _surfaceMat is null || !GodotObject.IsInstanceValid(_surfaceMat)
            || _surfaceNode is null || !GodotObject.IsInstanceValid(_surfaceNode)
            || !view.IsVisibleInTree())
        {
            return;
        }

        var size = _surfaceNode.Size;
        if (size.X < 1f || size.Y < 1f)
            return;

        var localPos = _surfaceNode.GetLocalMousePosition();
        var inside = localPos.X >= -24f && localPos.Y >= -24f
            && localPos.X <= size.X + 24f && localPos.Y <= size.Y + 24f;

        // 鼠标移出且微光已收敛到 0：不再每帧做指数平滑与重复写 shader 参数。
        if (!inside && _mouseActive <= 0.001f)
        {
            if (_mouseActive != 0f)
            {
                _mouseActive = 0f;
                SetShaderParameter(_surfaceMat, MouseActiveParam, 0f);
            }
            return;
        }

        var targetUv = new Vector2(
            Math.Clamp(localPos.X / size.X, 0f, 1f),
            Math.Clamp(localPos.Y / size.Y, 0f, 1f));
        var targetActive = inside ? 1f : 0f;
        var dt = (float)Math.Clamp(delta, 0d, 0.05d);
        var lerpT = 1f - MathF.Exp(-10f * dt);

        _mouseUv = _mouseUv.Lerp(targetUv, lerpT);
        _mouseActive = Mathf.Lerp(_mouseActive, targetActive, lerpT);
        SetShaderParameter(_surfaceMat, MouseUvParam, _mouseUv);
        SetShaderParameter(_surfaceMat, MouseActiveParam, _mouseActive);
    }

    private void EnsureDialogShaders()
    {
        if (!view.IsInsideTree())
            return;

        if (_scrimNode is not null && !GodotObject.IsInstanceValid(_scrimNode))
            _scrimNode = null;
        _scrimNode ??= view.GetNodeOrNull<Control>("Scrim");

        if (_scrimNode is not null && _scrimNode.Material is null)
        {
            _cachedScrimShader = GetOrLoadShader(_cachedScrimShader, ScrimShaderPath);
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

        if (_surfaceNode is not null && !GodotObject.IsInstanceValid(_surfaceNode))
            _surfaceNode = null;
        _surfaceNode ??= view.GetNodeOrNull<Control>("Window") ?? view.GetNodeOrNull<Control>("BaseDlgComp/DlgBg");

        if (_surfaceNode is not null && _surfaceNode.Material is null)
        {
            _cachedSurfaceShader = GetOrLoadShader(_cachedSurfaceShader, SurfaceShaderPath);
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

        if (_ribbonNode is not null && !GodotObject.IsInstanceValid(_ribbonNode))
            _ribbonNode = null;
        _ribbonNode ??= _surfaceNode?.GetNodeOrNull<Control>("Ribbon");
        ApplyHighVisualEffects();
    }

    private static Shader? GetOrLoadShader(Shader? cached, string path)
    {
        if (cached is not null && GodotObject.IsInstanceValid(cached))
            return cached;

        return ResourceLoader.Exists(path) ? ResourceLoader.Load<Shader>(path) : null;
    }

    private static void SetShaderParameter(ShaderMaterial? material, StringName name, Variant value)
    {
        if (material is not null && GodotObject.IsInstanceValid(material))
            material.SetShaderParameter(name, value);
    }

    private void OnHighVisualEffectsChanged() => ApplyHighVisualEffects();

    private void ApplyHighVisualEffects()
    {
        var enabled = PresentationSettings.HighVisualEffectsEnabled;
        SetShaderParameter(_scrimMat, EnableBlurParam, enabled ? 1f : 0f);
        SetShaderParameter(_surfaceMat, EnableFxParam, enabled ? 1f : 0f);
        if (!enabled)
        {
            _mouseActive = 0f;
            SetShaderParameter(_surfaceMat, MouseActiveParam, 0f);
        }

        // 无高特效或无表面材质时关闭 _Process，避免每帧无意义的 C#-Godot 互操作开销。
        view.SetProcess(enabled && _surfaceMat is not null && GodotObject.IsInstanceValid(_surfaceMat));

        if (_ribbonNode is not null && GodotObject.IsInstanceValid(_ribbonNode))
            _ribbonNode.SelfModulate = enabled
                ? new Color(1.32f, 1.08f, 0.78f, 1f)
                : new Color(1.0f, 0.92f, 0.78f, 1f);
    }

    /// <summary>窗口小于固定对话框尺寸时按安全边距等比缩小，避免弹窗裁出屏幕。</summary>
    private void FitDialogWindow()
    {
        if (!view.IsInsideTree())
            return;

        if (_windowControl is not null && !GodotObject.IsInstanceValid(_windowControl))
            _windowControl = null;
        _windowControl ??= view.GetNodeOrNull<Control>("Window");
        var window = _windowControl;
        if (window is null || window.Size.X < 1f || window.Size.Y < 1f || view.Size.X < 1f || view.Size.Y < 1f)
            return;

        var available = new Vector2(MathF.Max(1f, view.Size.X - 24f), MathF.Max(1f, view.Size.Y - 24f));
        var (_, scale) = FitScaleMath.Compute(available, window.Size);
        window.PivotOffset = window.Size * 0.5f;
        var targetScale = new Vector2(scale, scale);
        if (!window.Scale.IsEqualApprox(targetScale))
            window.Scale = targetScale;
    }

    public Action? Open(Action done)
    {
        EnsureDialogShaders();
        if (!UiJuice.CanAnimate(view))
        {
            SetShaderParameter(_scrimMat, BlurAmountParam, 1f);
            done();
            return null;
        }

        Sound.PlayCue(SoundCues.DialogOpen);
        ResetOpenAnimation();

        // DlgBg 只承载材质，卡牌、文字和按钮与它同级。对整个内容根做一次变换，Scrim 始终铺满。
        var body = view.GetNodeOrNull<Control>("Window")
            ?? view.GetNodeOrNull<Control>("BaseDlgComp")
            ?? view.GetNodeOrNull<Control>("Panel");
        if (body is not null && _scrimNode is not null && GodotObject.IsInstanceValid(_scrimNode))
        {
            _animatedBody = body;
            UiJuice.EnsureVisualOffset(body);
            // 窗体内有可交互的文字和按钮，入场时命中区域需要跟随画面一起移动。
            body.OffsetTransformVisualOnly = false;
            body.OffsetTransformPosition = new Vector2(0f, 24f);
            body.OffsetTransformScale = new Vector2(0.96f, 0.96f);
            body.Modulate = new Color(1f, 1f, 1f, 0f);
            SetShaderParameter(_scrimMat, BlurAmountParam, 0f);

            const float duration = 0.26f;
            var tween = view.CreateTween().SetParallel(true).SetPauseMode(Tween.TweenPauseMode.Process);
            tween.TweenProperty(body, OffsetPositionProperty, Vector2.Zero, duration)
                .SetTrans(Tween.TransitionType.Quint).SetEase(Tween.EaseType.Out);
            tween.TweenProperty(body, OffsetScaleProperty, Vector2.One, duration)
                .SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
            tween.TweenProperty(body, ModulateProperty, Colors.White, duration * 0.65f)
                .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            if (_scrimMat is not null)
            {
                var scrimMat = _scrimMat;
                tween.TweenMethod(
                        Callable.From<float>(v => SetShaderParameter(scrimMat, BlurAmountParam, v)),
                        0f, 1f, duration)
                    .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            }

            tween.Chain().TweenCallback(Callable.From(() =>
            {
                _openAnimTween = null;
                _animatedBody = null;
                done();
            }));
            _openAnimTween = tween;

            return ResetOpenAnimation;
        }

        _openAnimTween = UiJuice.PlaySheetEnter(view, offsetY: 24f, startScale: 0.96f, duration: 0.26f, onFinished: () =>
        {
            _openAnimTween = null;
            done();
        });

        return () =>
        {
            ResetOpenAnimation();
            UiJuice.ResetVisual(view);
        };
    }

    private void ResetOpenAnimation()
    {
        if (_openAnimTween is not null && GodotObject.IsInstanceValid(_openAnimTween))
            _openAnimTween.Kill();
        _openAnimTween = null;
        if (_animatedBody is { } body && GodotObject.IsInstanceValid(body))
        {
            // 保留 FitDialogWindow 的布局缩放，取消或缓存重开时只复位入场效果。
            body.OffsetTransformPosition = Vector2.Zero;
            body.OffsetTransformScale = Vector2.One;
            body.Modulate = Colors.White;
        }
        _animatedBody = null;
        SetShaderParameter(_scrimMat, BlurAmountParam, 1f);
    }

    /// <summary>
    /// 框架级收尾：即使子类覆盖 <see cref="BaseUI.OnExitTree"/> 且未调用 base，本方法仍由
    /// <see cref="BaseUI._ExitTree"/> 的 finally 保证执行。
    /// </summary>
    public void Exit()
    {
        _fxBinder.UnbindAll();
        ResetOpenAnimation();
        UiJuice.ResetVisual(view);
    }
}
