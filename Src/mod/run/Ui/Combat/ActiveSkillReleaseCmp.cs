using Godot;
using KemoCard.Frame.UI;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Global.Ui.Themes;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>主动技充能点 + 常驻释放按钮（<see cref="ActorInfoCmp"/> 与 <see cref="PartyMemberCmp"/> 共用）。</summary>
public partial class ActiveSkillReleaseCmp : VBoxContainer
{
    [Export] private Label? _lblCharges;
    [Export] private Button? _btnRelease;
    [Export] private Vector2 _buttonMinSize = new(52, 22);

    private readonly BindingScope _binder = new();

    public Action? ReleaseRequested { get; set; }

    public override void _Ready()
    {
        if (_btnRelease != null && _buttonMinSize != Vector2.Zero)
            _btnRelease.CustomMinimumSize = _buttonMinSize;
    }

    public override void _EnterTree()
    {
        base._EnterTree();
        if (_btnRelease != null)
            _binder.OnPressed(_btnRelease, () => ReleaseRequested?.Invoke());
    }

    public override void _ExitTree()
    {
        _binder.UnbindAll();
        base._ExitTree();
    }

    public void BindCharges(CharacterBattleInstance character)
    {
        if (_lblCharges == null)
            return;

        _lblCharges.Text = CombatActiveSkillTips.ChargeDots(character);
        _lblCharges.Visible = _lblCharges.Text.Length > 0;
    }

    public void SetEnabled(bool enabled)
    {
        if (_btnRelease == null)
            return;

        _btnRelease.Visible = true;
        _btnRelease.Disabled = !enabled;
        _btnRelease.ThemeTypeVariation = enabled ? KemoTheme.PrimaryVariation : "Compact";
    }
}