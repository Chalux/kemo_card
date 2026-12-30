using System.Threading.Tasks;
using Godot;
using KemoCard.Frame.UI;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>调试面板和独立预览共用；不调用任何战斗服务。</summary>
public partial class AttackVfxPreview : HFlowContainer
{
    [Export] private Control? _panel;
    [Export] private Control? _scrim;
    [Export] private PackedScene? _controlsScene;
    [Export] private PackedScene? _frameInfoScene;
    [Export] private PackedScene? _pickOverlayScene;

    private readonly BindingScope _binder = new();
    private readonly BindingScope _activeBinder = new();
    private readonly BindingScope _pickBinder = new();

    private AttackVfxControlsCmp? _controls;
    private OptionButton _effect = null!;
    private SpinBox _strength = null!;
    private SpinBox _speed = null!;
    private CheckButton _flash = null!;
    private OptionButton _pixelMode = null!;
    private HBoxContainer _colors = null!;
    private OptionButton _preset = null!;
    private ColorPickerButton _edge = null!, _body = null!, _glow = null!;
    private Button _export = null!;
    private LinkButton _result = null!;
    private SlashPalette _custom = SlashPalette.Amber;
    private readonly Dictionary<AttackVfx, (int Preset, SlashPalette Custom)> _colorsByEffect = [];
    private AttackVfx _selected;
    private SlashPalette Palette => new(_edge.Color, _body.Color, _glow.Color);
    private static readonly SlashPalette[] Presets =
        [SlashPalette.Amber, SlashPalette.Frost, SlashPalette.Orchid, SlashPalette.Jade, SlashPalette.VoidNeon];
    private static readonly AttackVfxPixelMode[] PixelModes =
        [AttackVfxPixelMode.Off, AttackVfxPixelMode.Pixel3x, AttackVfxPixelMode.Pixel4x];
    private AttackVfxPixelSettings CurrentPixelSettings
    {
        get
        {
            var idx = Math.Clamp(_pixelMode.Selected, 0, PixelModes.Length - 1);
            var mode = PixelModes[idx];
            if (mode == AttackVfxPixelMode.Off)
                return AttackVfxPixelSettings.Native;
            return new AttackVfxPixelSettings(mode, 0, true);
        }
    }
    private CanvasLayer? _picker;
    private AttackVfxPlayer? _active;
    private Label? _frameInfo;
    private Color _scrimColor;
    private bool _exporting;
    private string? _saved;
    private readonly Dictionary<AttackVfx, (Vector2 Center, int Seed)> _last = [];

    public override void _EnterTree()
    {
        base._EnterTree();
        // 首次进入树时 _controls 尚未创建（AddChild 必须等 _Ready，_EnterTree 传播期不能同步挂子节点）；
        // 缓存/离树重进时控件仍在，补绑被 _ExitTree 解掉的订阅。
        if (_controls is not null)
            BindEvents();
    }

    public sealed override void _ExitTree()
    {
        try
        {
            EndPick();
            _activeBinder.UnbindAll();
        }
        finally
        {
            _binder.UnbindAll();
            _pickBinder.UnbindAll();
            base._ExitTree();
        }
    }

    private void EnsureControls()
    {
        if (_controls is not null || _controlsScene?.Instantiate() is not AttackVfxControlsCmp controls)
            return;

        _controls = controls;
        AddChild(controls);
        _effect = controls.Effect;
        _strength = controls.Strength;
        _speed = controls.Speed;
        _flash = controls.Flash;
        _pixelMode = controls.PixelMode;
        _colors = controls.Colors;
        _preset = controls.Preset;
        _edge = controls.Edge;
        _body = controls.Body;
        _glow = controls.Glow;
        _export = controls.ExportButton;
        _result = controls.Result;
    }

    private void BindEvents()
    {
        if (_controls is null)
            return;

        _binder.OnPressed(_controls.PlayButton, () => Begin(false));
        _binder.OnPressed(_controls.PickButton, () => Begin(true));
        _binder.OnPressed(_controls.StepButton, () => Begin(false, true));
        _binder.OnPressed(_controls.ExportButton, () => _ = ExportGifAsync());
        _binder.OnPressed(_controls.ResetButton, OnResetPressed);
        _binder.OnPressed(_controls.Result, OnShowResultPressed);
        BindSignal(_effect, () => _effect.ItemSelected += OnEffectSelected, () => _effect.ItemSelected -= OnEffectSelected);
        BindSignal(_preset, () => _preset.ItemSelected += OnPresetSelected, () => _preset.ItemSelected -= OnPresetSelected);
        BindSignal(_edge, () => _edge.ColorChanged += OnEdgeColorChanged, () => _edge.ColorChanged -= OnEdgeColorChanged);
        BindSignal(_body, () => _body.ColorChanged += OnBodyColorChanged, () => _body.ColorChanged -= OnBodyColorChanged);
        BindSignal(_glow, () => _glow.ColorChanged += OnGlowColorChanged, () => _glow.ColorChanged -= OnGlowColorChanged);
    }

    private void BindSignal(GodotObject target, Action subscribe, Action unsubscribe) =>
        _binder.Bind(
            subscribe,
            () =>
            {
                if (GodotObject.IsInstanceValid(target))
                    unsubscribe();
            });

    public override void _Ready()
    {
        EnsureControls();
        if (_controls is null)
            return;

        BindEvents();
        _effect.Clear();
        _effect.AddItem("UI_DEBUG_FX_SLASH");
        _effect.AddItem("UI_DEBUG_FX_GLASS");
        _effect.AddItem("UI_DEBUG_FX_THUNDER");
        _effect.AddItem("UI_DEBUG_FX_ECLIPSE");
        _effect.AddItem("UI_DEBUG_FX_METEOR");
        _effect.AddItem("UI_DEBUG_FX_PILLAR");
        _effect.AddItem("UI_DEBUG_FX_FANG");
        _effect.AddItem("UI_DEBUG_FX_ICE_TORNADO");
        _effect.AddItem("UI_DEBUG_FX_CHAIN");
        _effect.AddItem("UI_DEBUG_FX_BUTTERFLY");
        _preset.Clear();
        foreach (var key in new[] { "AMBER", "FROST", "ORCHID", "JADE", "VOID_NEON", "CUSTOM" })
            _preset.AddItem("UI_DEBUG_SLASH_" + key);
        _pixelMode.Clear();
        _pixelMode.AddItem("UI_DEBUG_FX_PIXEL_OFF");
        _pixelMode.AddItem("UI_DEBUG_FX_PIXEL_3X");
        _pixelMode.AddItem("UI_DEBUG_FX_PIXEL_4X");
        _pixelMode.Select(1);
        _effect.Select(0);
        _strength.Value = AttackVfxPlayer.DefaultStrength;
        _speed.Value = AttackVfxPlayer.DefaultSpeed;
        _flash.ButtonPressed = true;
        SetPreset(0);
        UpdateEffectControls();
        _result.Hide();
        SetProcessInput(false);
    }

    private void UpdateEffectControls()
    {
        var selected = _effect.Selected;
        if (selected < 0 || selected >= _effect.ItemCount)
        {
            selected = 0;
            _effect.Select(0);
        }

        var effect = (AttackVfx)selected;
        if (_selected != effect)
            _colorsByEffect[_selected] = (_preset.Selected, _custom);
        _selected = effect;
        _colors.Visible = effect != AttackVfx.GlassShatter;
        var (preset, custom) = _colorsByEffect.GetValueOrDefault(effect,
            (Array.IndexOf(Presets, ArcaneImpact.DefaultPalette(effect)), SlashPalette.Amber));
        _custom = custom;
        SetPreset(preset);
        _strength.MaxValue = AttackVfxPlayer.MaxStrength(effect);
    }

    private void OnEffectSelected(long _) => UpdateEffectControls();

    private void OnPresetSelected(long index) => SetPreset((int)index);

    private void OnEdgeColorChanged(Color _) => OnCustomColorChanged();

    private void OnBodyColorChanged(Color _) => OnCustomColorChanged();

    private void OnGlowColorChanged(Color _) => OnCustomColorChanged();

    private void OnCustomColorChanged()
    {
        _custom = Palette;
        _preset.Select(Presets.Length);
    }

    private void SetPreset(int index)
    {
        var palette = index == Presets.Length ? _custom : Presets[index];
        _preset.Select(index);
        _edge.Color = palette.Edge;
        _body.Color = palette.Body;
        _glow.Color = palette.Glow;
    }

    private void Begin(bool pick, bool step = false)
    {
        if (_active != null || _picker != null || _exporting) return;
        HidePanel();
        if (!pick) { ShowEffect(null, step); return; }

        BeginPick();
    }

    private void HidePanel()
    {
        _panel?.Hide();
        if (_scrim != null)
        {
            _scrimColor = _scrim.SelfModulate;
            _scrim.SelfModulate = Colors.Transparent;
        }
    }

    private void BeginPick()
    {
        if (_pickOverlayScene?.Instantiate() is not CanvasLayer picker)
            return;

        // 仅调试选点期间接收鼠标，实际特效只有 Node2D。
        AddChild(picker);
        if (picker.GetNodeOrNull<Control>("Area") is not { } area)
        {
            picker.QueueFree();
            return;
        }

        _picker = picker;
        area.MouseDefaultCursorShape = CursorShape.Cross;
        _pickBinder.Bind(
            () => area.GuiInput += OnPickGuiInput,
            () =>
            {
                if (GodotObject.IsInstanceValid(area))
                    area.GuiInput -= OnPickGuiInput;
            });
        SetProcessInput(true);
    }

    private void OnPickGuiInput(InputEvent input)
    {
        if (input is not InputEventMouseButton { Pressed: true } mouse) return;
        if (mouse.ButtonIndex == MouseButton.Left) ShowEffect(mouse.Position);
        else if (mouse.ButtonIndex == MouseButton.Right) Restore();
    }

    public override void _Input(InputEvent input)
    {
        if (_picker != null && input.IsActionPressed("ui_cancel"))
        {
            GetViewport().SetInputAsHandled();
            Restore();
            return;
        }
        if (_active == null || _active.IsQueuedForDeletion() ||
            input is not InputEventKey { Pressed: true } key || key.CtrlPressed || key.AltPressed || key.MetaPressed) return;
        switch (key.Keycode)
        {
            case Key.D:
            case Key.F:
                if (!key.Echo) Step(key.Keycode == Key.D ? -1 : 1);
                break;
            case Key.Space when !key.Echo:
                if (_frameInfo is { Visible: true })
                {
                    _frameInfo.Hide();
                    _active.ResumePreview();
                }
                else Step(0);
                break;
            case Key.Escape:
                _active.QueueFree();
                break;
            default:
                return;
        }
        GetViewport().SetInputAsHandled();
    }

    private void Step(int delta)
    {
        if (_active == null) return;
        int frame = _active.StepFrame(delta);
        if (_frameInfo == null && _frameInfoScene?.Instantiate() is Label info)
        {
            _frameInfo = info;
            _active.AddChild(info);
        }

        if (_frameInfo == null)
            return;

        _frameInfo.Text = $"{frame+1} / {_active.FrameCount}    {Tr("UI_DEBUG_FX_STEP_HINT")}";
        _frameInfo.Show();
    }

    private void EndPick()
    {
        _pickBinder.UnbindAll();
        SetProcessInput(false);
        _picker?.Hide();
        _picker?.QueueFree();
        _picker = null;
    }

    private void ShowEffect(Vector2? center, bool step = false)
    {
        EndPick();
        var effect = (AttackVfx)_effect.Selected;
        var size = GetViewport().GetVisibleRect().Size;
        int seed = new Random().Next();
        if (step && _last.TryGetValue(effect, out var last))
        {
            center = last.Center * size;
            seed = last.Seed;
        }
        _last[effect] = ((center ?? size*.5f)/size, seed);
        _active = AttackVfxPlayer.Play(this, effect, center,
            (float)_strength.Value, (float)_speed.Value, _flash.ButtonPressed, seed, Palette, CurrentPixelSettings);
        if (_active == null) { Restore(); return; }
        _activeBinder.UnbindAll();
        var active = _active;
        _activeBinder.Bind(
            () => active.TreeExited += Restore,
            () =>
            {
                if (!GodotObject.IsInstanceValid(active))
                    return;
                try
                {
                    active.TreeExited -= Restore;
                }
                catch (ObjectDisposedException)
                {
                    // 节点已释放：无需再解绑。
                }
            });
        SetProcessInput(true);
        if (step) Step(0);
    }

    private async Task ExportGifAsync()
    {
        if (_active != null || _picker != null || _exporting) return;
        _exporting = true;
        _export.Disabled = true;
        _result.Hide();
        _saved = null;
        bool hidden = false;
        try
        {
            var effect = (AttackVfx)_effect.Selected;
            float strength = Mathf.Clamp((float)_strength.Value, .25f, AttackVfxPlayer.MaxStrength(effect));
            float speed = Mathf.Clamp((float)_speed.Value, AttackVfxPlayer.MinSpeed, 2);
            bool flash = _flash.ButtonPressed;
            var palette = Palette;
            var pixel = CurrentPixelSettings;
            if (!_last.ContainsKey(effect)) _last[effect] = (Vector2.One*.5f, new Random().Next());
            var (center, seed) = _last[effect];
            HidePanel();
            hidden = true;
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            if (!GodotObject.IsInstanceValid(this) || !IsInsideTree()) return;
            var size = GetViewport().GetVisibleRect().Size;
            using var background = AttackVfxPlayer.Snapshot(GetViewport());
            Restore();
            hidden = false;
            var gif = await RenderGif(background, size, center*size, effect, seed, strength, speed, flash, palette, pixel);
            if (gif == null || !GodotObject.IsInstanceValid(this) || !IsInsideTree()) return;
            _export.Text = "UI_DEBUG_FX_ENCODING";
            string path = ProjectSettings.GlobalizePath($"user://AttackVfx/{effect}_{DateTime.Now:yyyyMMdd_HHmmss_fff}.gif");
            await Task.Run(() => gif.Save(path));
            GD.Print($"GIF: {path}");
            if (!GodotObject.IsInstanceValid(this) || !IsInsideTree()) return;
            _saved = path;
            _result.Text = "UI_DEBUG_FX_SAVED";
            _result.TooltipText = path;
        }
        catch (Exception e)
        {
            GD.PushError($"GIF export: {e}");
            if (!GodotObject.IsInstanceValid(this) || !IsInsideTree()) return;
            _result.Text = "UI_DEBUG_FX_FAILED";
            _result.TooltipText = e.Message;
        }
        finally
        {
            _exporting = false;
            if (GodotObject.IsInstanceValid(this) && IsInsideTree())
            {
                if (hidden) Restore();
                _export.Disabled = false;
                _export.Text = "UI_DEBUG_FX_EXPORT";
                _result.Show();
            }
        }
    }

    // 独立视口按固定时间步重绘，不受实时帧率影响，也不会把进度按钮录入 GIF。
    private async Task<AttackGif?> RenderGif(Texture2D background, Vector2 size, Vector2 hit,
        AttackVfx effect, int seed, float strength, float speed, bool flash, SlashPalette palette,
        AttackVfxPixelSettings pixel)
    {
        float scale = Math.Min(1, 800/Math.Max(size.X,size.Y));
        var output = (Vector2I)(size*scale).Round();
        var gif = new AttackGif(output.X,output.Y);
        var view = new SubViewport
        {
            Size = output, Disable3D = true, GuiDisableInput = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled
        };
        AddChild(view);
        try
        {
            view.CanvasTransform = Transform2D.Identity.Scaled((Vector2)output/size);
            view.AddChild(new Sprite2D { Texture = background, Centered = false, Scale = size/background.GetSize() });
            var surface = new FractureSurface();
            SubViewport? pixelView = null;
            if (pixel.IsPixelated)
            {
                var pixelScale = pixel.PixelScale;
                pixelView = new SubViewport
                {
                    Size = AttackVfxPixelMath.ComputeBufferSize(size, pixelScale),
                    Disable3D = true,
                    GuiDisableInput = true,
                    TransparentBg = true,
                    CanvasItemDefaultTextureFilter = Viewport.DefaultCanvasItemTextureFilter.Nearest,
                    CanvasTransform = Transform2D.Identity.Scaled(Vector2.One / pixelScale),
                    RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
                };
                view.AddChild(pixelView);
                pixelView.AddChild(surface);
                view.AddChild(new Sprite2D
                {
                    Texture = pixelView.GetTexture(),
                    Centered = false,
                    TextureFilter = CanvasItem.TextureFilterEnum.Nearest,
                    Scale = new Vector2(pixelScale, pixelScale),
                });
            }
            else
            {
                view.AddChild(surface);
            }
            surface.Prepare(size,hit,effect,strength,flash,seed,palette,pixel);
            surface.Start(background);
            int count = Mathf.CeilToInt(surface.Duration*AttackGif.Fps/speed);
            float prevRaw = 0f;
            for (int i = 0; i < count; i++)
            {
                _export.Text = $"{Tr("UI_DEBUG_FX_EXPORTING")} {i*100/count}%";
                float raw = i*speed/AttackGif.Fps;
                float eval = AttackVfxPixelMath.QuantizeTime(raw, prevRaw, surface.ContactTime, surface.Duration, pixel.StepFps);
                prevRaw = raw;
                surface.Advance(eval);
                if (pixelView != null)
                    pixelView.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
                view.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                if (!GodotObject.IsInstanceValid(view) || !view.IsInsideTree()) return null;
                using var image = view.GetTexture().GetImage();
                if (image == null || image.IsEmpty()) throw new InvalidOperationException("Empty GIF frame");
                image.Convert(Image.Format.Rgb8);
                gif.AddFrame(image.GetData());
            }
            return gif;
        }
        finally
        {
            if (GodotObject.IsInstanceValid(view)) view.QueueFree();
        }
    }

    private void OnResetPressed()
    {
        _effect.Select(0);
        _colorsByEffect.Clear();
        _selected = AttackVfx.DimensionSlash;
        UpdateEffectControls();
        _strength.Value = AttackVfxPlayer.DefaultStrength;
        _speed.Value = AttackVfxPlayer.DefaultSpeed;
        _flash.ButtonPressed = true;
        _pixelMode.Select(1);
        _last.Clear();
        _result.Hide();
    }

    private void OnShowResultPressed()
    {
        if (_saved != null) OS.ShellShowInFileManager(_saved);
    }

    private void Restore()
    {
        EndPick();
        _activeBinder.UnbindAll();
        _active = null;
        _frameInfo = null;
        if (!IsInsideTree() || IsQueuedForDeletion()) return;
        if (_scrim != null) _scrim.SelfModulate = _scrimColor;
        _panel?.Show();
    }
}
