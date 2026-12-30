using Godot;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>
/// AttackVfxPreview 的场景化控件模板：只暴露节点引用，不承载业务逻辑
/// （根布局与所有子节点均在 <c>AttackVfxControls.tscn</c> 中配置，禁止业务 C# 拼 Control）。
/// </summary>
public partial class AttackVfxControlsCmp : HFlowContainer
{
    [Export] private OptionButton? _effect;
    [Export] private SpinBox? _strength;
    [Export] private SpinBox? _speed;
    [Export] private CheckButton? _flash;
    [Export] private OptionButton? _pixelMode;
    [Export] private HBoxContainer? _colors;
    [Export] private OptionButton? _preset;
    [Export] private ColorPickerButton? _edge;
    [Export] private ColorPickerButton? _body;
    [Export] private ColorPickerButton? _glow;
    [Export] private Button? _play;
    [Export] private Button? _pick;
    [Export] private Button? _step;
    [Export] private Button? _export;
    [Export] private Button? _reset;
    [Export] private LinkButton? _result;

    public OptionButton Effect => _effect!;
    public SpinBox Strength => _strength!;
    public SpinBox Speed => _speed!;
    public CheckButton Flash => _flash!;
    public OptionButton PixelMode => _pixelMode!;
    public HBoxContainer Colors => _colors!;
    public OptionButton Preset => _preset!;
    public ColorPickerButton Edge => _edge!;
    public ColorPickerButton Body => _body!;
    public ColorPickerButton Glow => _glow!;
    public Button PlayButton => _play!;
    public Button PickButton => _pick!;
    public Button StepButton => _step!;
    public Button ExportButton => _export!;
    public Button ResetButton => _reset!;
    public LinkButton Result => _result!;
}
