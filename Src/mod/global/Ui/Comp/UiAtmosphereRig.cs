using KemoCard.Domain.Presentation;
using System;
using Godot;
using KemoCard.Frame.UI;

namespace KemoCard.Mod.Global.Ui.Comp;

/// <summary>
/// 通用 UI 氛围光影与粒子组件：
/// 在背景与前景之间提供双色 <see cref="PointLight2D"/>（仅作用于 light_mask=2 的背景层）、
/// 边缘暗角（Vignette）与微弱 HDR 漂浮光尘（配合 <c>WorldEnvironment</c> 产生柔和辉光）。
/// </summary>
public partial class UiAtmosphereRig : Control
{
    [Export] public Color KeyLightColor { get; set; } = new(1.0f, 0.72f, 0.36f, 1.0f);
    [Export] public float KeyLightEnergy { get; set; } = 1.15f;
    [Export] public Vector2 KeyLightAnchor { get; set; } = new(0.68f, 0.38f);

    [Export] public Color RimLightColor { get; set; } = new(0.46f, 0.42f, 1.0f, 1.0f);
    [Export] public float RimLightEnergy { get; set; } = 0.85f;
    [Export] public Vector2 RimLightAnchor { get; set; } = new(0.22f, 0.72f);

    [Export] public float LightScale { get; set; } = 3.2f;
    [Export] public float VignetteStrength { get; set; } = 0.38f;
    [Export] public bool EnableMotes { get; set; } = true;
    [Export] public Color MoteColor { get; set; } = new(1.35f, 1.12f, 0.72f, 0.55f);

    [Export] private PointLight2D? _keyLight;
    [Export] private PointLight2D? _rimLight;
    [Export] private ColorRect? _vignette;
    [Export] private CpuParticles2D? _motes;

    private double _elapsed;
    private Vector2 _keyBasePos;
    private Vector2 _rimBasePos;
    private Tween? _moodTween;
    private readonly BindingScope _binder = new();
    private float _lightFactor = 1f;
    private float _heatTarget;
    private float _heatCurrent;

    public override void _EnterTree()
    {
        base._EnterTree();
        _binder.Bind(
            () => PresentationSettings.HighVisualEffectsChanged += OnHighVisualEffectsChanged,
            () => PresentationSettings.HighVisualEffectsChanged -= OnHighVisualEffectsChanged);
        ApplyAppearance();
    }

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        if (_vignette is not null)
            _vignette.MouseFilter = MouseFilterEnum.Ignore;

        ApplyAppearance();
        UpdateRigLayout();
    }

    public override void _ExitTree()
    {
        _binder.UnbindAll();
        _moodTween?.Kill();
        _moodTween = null;
        base._ExitTree();
    }

    public void SetMoteColor(Color color)
    {
        MoteColor = color;
        if (_motes is not null && GodotObject.IsInstanceValid(_motes))
            _motes.Color = color;
    }

    /// <summary>弹珠高热度联动：温和提升主光/轮廓光能量并略微收亮暗角（范围 0..1）。</summary>
    public void SetHeatBoost(float heat)
    {
        _heatTarget = Mathf.Clamp(heat, 0f, 1f);
        if (!UiJuice.CanAnimate(this))
            _heatCurrent = _heatTarget;
    }

    private void OnHighVisualEffectsChanged() => ApplyAppearance();

    /// <summary>平滑切换氛围主光、轮廓光与暗角强度（例如随玩家/敌方/弹珠/胜负回合过渡）。</summary>
    public void TransitionMood(
        Color keyColor,
        float keyEnergy,
        Color rimColor,
        float rimEnergy,
        float vignetteStrength,
        float duration = 0.45f)
    {
        _moodTween?.Kill();
        if (!UiJuice.CanAnimate(this) || duration <= 0f)
        {
            KeyLightColor = keyColor;
            KeyLightEnergy = keyEnergy;
            RimLightColor = rimColor;
            RimLightEnergy = rimEnergy;
            VignetteStrength = vignetteStrength;
            ApplyAppearance();
            return;
        }

        var startKeyColor = KeyLightColor;
        var startKeyEnergy = KeyLightEnergy;
        var startRimColor = RimLightColor;
        var startRimEnergy = RimLightEnergy;
        var startVignette = VignetteStrength;

        _moodTween = CreateTween();
        _moodTween.TweenMethod(Callable.From<float>(t =>
        {
            KeyLightColor = startKeyColor.Lerp(keyColor, t);
            KeyLightEnergy = Mathf.Lerp(startKeyEnergy, keyEnergy, t);
            RimLightColor = startRimColor.Lerp(rimColor, t);
            RimLightEnergy = Mathf.Lerp(startRimEnergy, rimEnergy, t);
            VignetteStrength = Mathf.Lerp(startVignette, vignetteStrength, t);
            ApplyAppearance();
        }), 0f, 1f, duration).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationResized)
            UpdateRigLayout();
    }

    public override void _Process(double delta)
    {
        if (Engine.IsEditorHint() || !UiJuice.CanAnimate(this))
            return;

        _elapsed += delta;
        var dt = (float)Math.Clamp(delta, 0d, 0.05d);
        _heatCurrent = Mathf.Lerp(_heatCurrent, _heatTarget, 1f - MathF.Exp(-dt * 6f));
        var heatEnergyMult = 1f + _heatCurrent * 0.35f;

        if (_keyLight is not null)
        {
            var breath = 1.0f + 0.08f * (float)Math.Sin(_elapsed * 0.9);
            _keyLight.Energy = KeyLightEnergy * _lightFactor * heatEnergyMult * breath;
            _keyLight.Position = _keyBasePos + new Vector2(
                8.0f * (float)Math.Cos(_elapsed * 0.45),
                6.0f * (float)Math.Sin(_elapsed * 0.6));
        }

        if (_rimLight is not null)
        {
            var breath = 1.0f + 0.08f * (float)Math.Sin(_elapsed * 1.15 + 1.8);
            _rimLight.Energy = RimLightEnergy * _lightFactor * heatEnergyMult * breath;
            _rimLight.Position = _rimBasePos + new Vector2(
                7.0f * (float)Math.Sin(_elapsed * 0.5 + 1.1),
                6.0f * (float)Math.Cos(_elapsed * 0.4));
        }

        if (_vignette?.Material is ShaderMaterial vMat && _heatCurrent > 0.005f)
        {
            var highFx = PresentationSettings.HighVisualEffectsEnabled;
            var baseStrength = highFx ? VignetteStrength : VignetteStrength * 0.55f;
            vMat.SetShaderParameter("strength", MathF.Max(0.08f, baseStrength - _heatCurrent * 0.06f));
        }
    }

    private void ApplyAppearance()
    {
        var highFx = PresentationSettings.HighVisualEffectsEnabled;
        _lightFactor = highFx ? 1f : 0.45f;

        if (_keyLight is not null)
        {
            _keyLight.Color = KeyLightColor;
            _keyLight.Energy = KeyLightEnergy * _lightFactor;
            _keyLight.TextureScale = LightScale;
        }

        if (_rimLight is not null)
        {
            _rimLight.Color = RimLightColor;
            _rimLight.Energy = RimLightEnergy * _lightFactor;
            _rimLight.TextureScale = LightScale;
        }

        if (_vignette?.Material is ShaderMaterial shaderMaterial)
        {
            shaderMaterial.SetShaderParameter("strength", highFx ? VignetteStrength : VignetteStrength * 0.55f);
        }

        if (_motes is not null)
        {
            var motesOn = EnableMotes && highFx;
            _motes.Visible = motesOn;
            _motes.Emitting = motesOn;
            _motes.Color = MoteColor;
        }
    }

    private void UpdateRigLayout()
    {
        var size = Size;
        if (size.X <= 0f || size.Y <= 0f)
            return;

        _keyBasePos = new Vector2(size.X * KeyLightAnchor.X, size.Y * KeyLightAnchor.Y);
        _rimBasePos = new Vector2(size.X * RimLightAnchor.X, size.Y * RimLightAnchor.Y);

        if (_keyLight is not null)
            _keyLight.Position = _keyBasePos;

        if (_rimLight is not null)
            _rimLight.Position = _rimBasePos;

        if (_motes is not null)
        {
            _motes.Position = size * 0.5f;
            _motes.EmissionRectExtents = size * 0.5f;
        }
    }
}
