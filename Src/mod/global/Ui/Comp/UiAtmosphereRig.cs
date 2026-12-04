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

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        if (_vignette is not null)
            _vignette.MouseFilter = MouseFilterEnum.Ignore;

        ApplyAppearance();
        UpdateRigLayout();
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

        if (_keyLight is not null)
        {
            var breath = 1.0f + 0.08f * (float)Math.Sin(_elapsed * 0.9);
            _keyLight.Energy = KeyLightEnergy * breath;
            _keyLight.Position = _keyBasePos + new Vector2(
                8.0f * (float)Math.Cos(_elapsed * 0.45),
                6.0f * (float)Math.Sin(_elapsed * 0.6));
        }

        if (_rimLight is not null)
        {
            var breath = 1.0f + 0.08f * (float)Math.Sin(_elapsed * 1.15 + 1.8);
            _rimLight.Energy = RimLightEnergy * breath;
            _rimLight.Position = _rimBasePos + new Vector2(
                7.0f * (float)Math.Sin(_elapsed * 0.5 + 1.1),
                6.0f * (float)Math.Cos(_elapsed * 0.4));
        }
    }

    private void ApplyAppearance()
    {
        if (_keyLight is not null)
        {
            _keyLight.Color = KeyLightColor;
            _keyLight.Energy = KeyLightEnergy;
            _keyLight.TextureScale = LightScale;
        }

        if (_rimLight is not null)
        {
            _rimLight.Color = RimLightColor;
            _rimLight.Energy = RimLightEnergy;
            _rimLight.TextureScale = LightScale;
        }

        if (_vignette?.Material is ShaderMaterial shaderMaterial)
        {
            shaderMaterial.SetShaderParameter("strength", VignetteStrength);
        }

        if (_motes is not null)
        {
            _motes.Visible = EnableMotes;
            _motes.Emitting = EnableMotes;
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
