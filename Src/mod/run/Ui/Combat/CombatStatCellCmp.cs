using Godot;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>单条战斗属性单元（属性名 + 当前数值），供 <see cref="CombatStatGridCmp"/> 动态池化复用。</summary>
public partial class CombatStatCellCmp : HBoxContainer
{
    [Export] private Label? _lblCaption;
    [Export] private Label? _lblValue;

    public string LabelKey { get; private set; } = "";
    public string ValueText => _lblValue?.Text ?? "";

    public void Bind(string labelKey, string value)
    {
        LabelKey = labelKey;
        if (_lblCaption != null)
        {
            // 保留翻译键交给 Label 自动翻译：设置页可在战斗中切换语言，
            // 自动翻译会响应 NOTIFICATION_TRANSLATION_CHANGED，池化格子无需重新 Bind。
            _lblCaption.AutoTranslateMode = AutoTranslateModeEnum.Inherit;
            _lblCaption.Text = labelKey;
        }

        if (_lblValue != null)
        {
            _lblValue.AutoTranslateMode = AutoTranslateModeEnum.Disabled;
            _lblValue.Text = value;
        }
    }
}