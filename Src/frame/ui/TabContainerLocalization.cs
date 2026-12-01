using Godot;

namespace KemoCard.Frame.UI;

/// <summary>
/// 统一本地化 <see cref="TabContainer"/> 页签标题：优先读页签控件的元数据 <c>tab_title_key</c>，
/// 未设置时回退到页签节点自身 <c>Name</c>，避免在代码里维护易错位的位置索引 <c>string[]</c>。
/// </summary>
public static class TabContainerLocalization
{
    public const string TitleKeyMeta = "tab_title_key";

    public static void ApplyTitles(TabContainer? tabs, Func<string, string> translate)
    {
        if (tabs == null)
            return;

        var count = tabs.GetTabCount();
        for (var i = 0; i < count; i++)
        {
            var control = tabs.GetTabControl(i);
            if (control == null)
                continue;

            var key = control.HasMeta(TitleKeyMeta)
                ? control.GetMeta(TitleKeyMeta).AsString()
                : control.Name.ToString();

            if (!string.IsNullOrEmpty(key))
                tabs.SetTabTitle(i, translate(key));
        }
    }
}