using Godot;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>调试面板和独立预览共用；不调用任何战斗服务。</summary>
public partial class AttackVfxPreview : HFlowContainer
{
    [Export] private Control _panel = null!;
    [Export] private Control? _scrim;
    private OptionButton _effect = null!;
    private SpinBox _strength = null!;
    private SpinBox _speed = null!;
    private CheckButton _flash = null!;
    private HBoxContainer _colors = null!;
    private OptionButton _preset = null!;
    private ColorPickerButton _edge = null!, _body = null!, _glow = null!;
    private SlashPalette _custom = SlashPalette.Amber;
    private readonly Dictionary<AttackVfx, (int Preset, SlashPalette Custom)> _colorsByEffect = [];
    private AttackVfx _selected;
    private SlashPalette Palette => new(_edge.Color, _body.Color, _glow.Color);
    private static readonly SlashPalette[] Presets =
        [SlashPalette.Amber, SlashPalette.Frost, SlashPalette.Orchid, SlashPalette.Jade];
    private CanvasLayer? _picker;
    private AttackVfxPlayer? _active;
    private Label? _frameInfo;
    private Color _scrimColor;
    private Button _export = null!;
    private LinkButton _result = null!;
    private bool _exporting;
    private string? _saved;
    private readonly Dictionary<AttackVfx, (Vector2 Center, int Seed)> _last = [];

    public override void _Ready()
    {
        _effect = new() { Name = "Effect" };
        _strength = new() { Name = "Strength", MinValue = .25, Step = .25, Value = AttackVfxPlayer.DefaultStrength };
        _speed = new() { Name = "Speed", MinValue = AttackVfxPlayer.MinSpeed, MaxValue = 2, Step = .05, Value = AttackVfxPlayer.DefaultSpeed };
        _flash = new() { Name = "Flash", ButtonPressed = true };
        AddThemeConstantOverride("h_separation", 10);
        AddThemeConstantOverride("v_separation", 6);
        AddChild(new Label { Text = "UI_DEBUG_ATTACK_FX" });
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
        AddChild(_effect);
        AddChild(new Label { Text = "UI_DEBUG_FX_POWER" });
        AddChild(_strength);
        AddChild(new Label { Text = "UI_DEBUG_FX_SPEED" });
        AddChild(_speed);
        _flash.Text = "UI_DEBUG_FX_FLASH";
        AddChild(_flash);
        Button ActionButton(string name, string text)
        {
            var button = new Button { Name = name, Text = text, CustomMinimumSize = new(96,40) };
            AddChild(button);
            return button;
        }
        ActionButton("Play", "UI_DEBUG_FX_PLAY").Pressed += () => Begin(false);
        ActionButton("Pick", "UI_DEBUG_FX_PICK").Pressed += () => Begin(true);
        ActionButton("Step", "UI_DEBUG_FX_STEP").Pressed += () => Begin(false, true);
        _export = ActionButton("ExportGif", "UI_DEBUG_FX_EXPORT");
        _export.Pressed += ExportGif;
        ActionButton("Reset", "UI_DEBUG_FX_RESET").Pressed += () =>
        {
            _effect.Select(0);
            _colorsByEffect.Clear();
            _selected = AttackVfx.DimensionSlash;
            UpdateEffectControls();
            _strength.Value = AttackVfxPlayer.DefaultStrength;
            _speed.Value = AttackVfxPlayer.DefaultSpeed;
            _flash.ButtonPressed = true;
            _last.Clear();
            _result.Hide();
        };
        AddPaletteControls();
        _effect.ItemSelected += _ => UpdateEffectControls();
        UpdateEffectControls();
        _result = new LinkButton { Name = "ExportResult", Visible = false };
        _result.Pressed += () =>
        {
            if (_saved != null) OS.ShellShowInFileManager(_saved);
        };
        AddChild(_result);
        SetProcessInput(false);
    }

    private void UpdateEffectControls()
    {
        var effect = (AttackVfx)_effect.Selected;
        if (_selected != effect)
            _colorsByEffect[_selected] = (_preset.Selected, _custom);
        _selected = effect;
        _colors.Visible = effect != AttackVfx.GlassShatter;
        var (preset, custom) = _colorsByEffect.GetValueOrDefault(effect,
            (Array.IndexOf(Presets,ArcaneImpact.DefaultPalette(effect)), SlashPalette.Amber));
        _custom = custom;
        SetPreset(preset);
        _strength.MaxValue = AttackVfxPlayer.MaxStrength(effect);
    }

    private void AddPaletteControls()
    {
        _colors = new HBoxContainer { Name = "SlashColors" };
        _colors.AddThemeConstantOverride("separation", 10);
        AddChild(_colors);
        _colors.AddChild(new Label { Text = "UI_DEBUG_SLASH_PALETTE" });
        _preset = new OptionButton { Name = "Preset" };
        foreach (var key in new[] { "AMBER", "FROST", "ORCHID", "JADE", "CUSTOM" })
            _preset.AddItem("UI_DEBUG_SLASH_" + key);
        _colors.AddChild(_preset);
        ColorPickerButton Picker(string name, string text)
        {
            var picker = new ColorPickerButton
            {
                Name = name, EditAlpha = false, CustomMinimumSize = new(58,34), TooltipText = text
            };
            _colors.AddChild(new Label { Text = text });
            _colors.AddChild(picker);
            picker.ColorChanged += _ =>
            {
                _custom = Palette;
                _preset.Select(Presets.Length);
            };
            return picker;
        }
        _edge = Picker("Edge","UI_DEBUG_SLASH_EDGE");
        _body = Picker("Body","UI_DEBUG_SLASH_BODY");
        _glow = Picker("Glow","UI_DEBUG_SLASH_GLOW");
        _preset.ItemSelected += index => SetPreset((int)index);
        SetPreset(0);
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
        _panel.Hide();
        if (_scrim != null)
        {
            _scrimColor = _scrim.SelfModulate;
            _scrim.SelfModulate = Colors.Transparent;
        }
    }

    private void BeginPick()
    {
        // 仅调试选点期间接收鼠标，实际特效只有 Node2D。
        _picker = new CanvasLayer { Layer = 111 };
        AddChild(_picker);
        var area = new Control { MouseDefaultCursorShape = CursorShape.Cross };
        _picker.AddChild(area);
        area.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        area.AddChild(new Label { Text = "UI_DEBUG_FX_HINT", Position = new(22,18),
            MouseFilter = MouseFilterEnum.Ignore });
        area.GuiInput += input =>
        {
            if (input is not InputEventMouseButton { Pressed: true } mouse) return;
            if (mouse.ButtonIndex == MouseButton.Left) ShowEffect(mouse.Position);
            else if (mouse.ButtonIndex == MouseButton.Right) Restore();
        };
        SetProcessInput(true);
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
        if (_frameInfo == null)
        {
            _frameInfo = new Label { Name = "FrameInfo", Position = new(16,14), MouseFilter = MouseFilterEnum.Ignore };
            _frameInfo.AddThemeColorOverride("font_color", Colors.White);
            _frameInfo.AddThemeStyleboxOverride("normal", new StyleBoxFlat
            {
                BgColor = new Color("0a1022dc"), ContentMarginLeft = 12, ContentMarginRight = 12,
                ContentMarginTop = 6, ContentMarginBottom = 6
            });
            _active.AddChild(_frameInfo);
        }
        _frameInfo.Text = $"{frame+1} / {_active.FrameCount}    {Tr("UI_DEBUG_FX_STEP_HINT")}";
        _frameInfo.Show();
    }

    private void EndPick()
    {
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
            (float)_strength.Value, (float)_speed.Value, _flash.ButtonPressed, seed, Palette);
        if (_active == null) { Restore(); return; }
        _active.TreeExited += Restore;
        SetProcessInput(true);
        if (step) Step(0);
    }

    private async void ExportGif()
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
            if (!_last.ContainsKey(effect)) _last[effect] = (Vector2.One*.5f, new Random().Next());
            var (center, seed) = _last[effect];
            HidePanel();
            hidden = true;
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            var size = GetViewport().GetVisibleRect().Size;
            using var background = AttackVfxPlayer.Snapshot(GetViewport());
            Restore();
            hidden = false;
            var gif = await RenderGif(background, size, center*size, effect, seed, strength, speed, flash, palette);
            if (gif == null || !IsInstanceValid(this) || !IsInsideTree()) return;
            _export.Text = "UI_DEBUG_FX_ENCODING";
            string path = ProjectSettings.GlobalizePath($"user://AttackVfx/{effect}_{DateTime.Now:yyyyMMdd_HHmmss_fff}.gif");
            await Task.Run(() => gif.Save(path));
            GD.Print($"GIF: {path}");
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            _saved = path;
            _result.Text = "UI_DEBUG_FX_SAVED";
            _result.TooltipText = path;
        }
        catch (Exception e)
        {
            GD.PushError($"GIF export: {e}");
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            _result.Text = "UI_DEBUG_FX_FAILED";
            _result.TooltipText = e.Message;
        }
        finally
        {
            _exporting = false;
            if (IsInstanceValid(this) && IsInsideTree())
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
        AttackVfx effect, int seed, float strength, float speed, bool flash, SlashPalette palette)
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
            view.AddChild(surface);
            surface.Prepare(size,hit,effect,strength,flash,seed,palette);
            surface.Start(background);
            int count = Mathf.CeilToInt(surface.Duration*AttackGif.Fps/speed);
            for (int i = 0; i < count; i++)
            {
                _export.Text = $"{Tr("UI_DEBUG_FX_EXPORTING")} {i*100/count}%";
                surface.Advance(i*speed/AttackGif.Fps);
                view.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                if (!IsInstanceValid(view) || !view.IsInsideTree()) return null;
                using var image = view.GetTexture().GetImage();
                if (image == null || image.IsEmpty()) throw new InvalidOperationException("Empty GIF frame");
                image.Convert(Image.Format.Rgb8);
                gif.AddFrame(image.GetData());
            }
            return gif;
        }
        finally
        {
            if (IsInstanceValid(view)) view.QueueFree();
        }
    }

    private void Restore()
    {
        EndPick();
        _active = null;
        _frameInfo = null;
        if (!IsInsideTree() || IsQueuedForDeletion()) return;
        if (_scrim != null) _scrim.SelfModulate = _scrimColor;
        _panel.Show();
    }
}
