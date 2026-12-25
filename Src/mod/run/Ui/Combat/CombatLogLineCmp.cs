using Godot;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>战斗日志 / 统计中的单行文本组件：供 UiNodePool 与 VirtualList 复用。</summary>
public partial class CombatLogLineCmp : PanelContainer
{
    [Export] private Label? _label;

    public string Text => _label?.Text ?? "";

    public void Bind(string text)
    {
        if (_label is null)
            return;

        // 文本已由对话框按当前语言拼好，关闭自动翻译避免再次按文本查键。
        _label.AutoTranslateMode = AutoTranslateModeEnum.Disabled;
        _label.Text = text;
    }
}
