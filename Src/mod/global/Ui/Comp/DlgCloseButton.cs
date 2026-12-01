using Godot;
using KemoCard.Frame.Logging;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;

namespace KemoCard.Mod.Global.Ui.Comp;

/// <summary>
/// 独立窗口关闭按钮预制体：点击后沿父链查找所属 <see cref="BaseWin"/> 并关闭。
/// 供全屏页面（如 <c>CodexDlg</c>、<c>SettingDlg</c>）直接放进顶栏，避免为了借一个关闭按钮
/// 而实例化整个 <c>BaseDlgComp</c> 并靠覆盖样式隐藏背景。
/// </summary>
public partial class DlgCloseButton : BaseKemoButton
{
    public override void _EnterTree()
    {
        base._EnterTree();
        Binder.OnPressed(this, OnClosePressed);
    }

    private void OnClosePressed()
    {
        var win = FindOwnerWin();
        if (win == null)
        {
            AppLog.Warning("DlgCloseButton: 未找到父级 BaseWin，无法关闭。", "DlgCloseButton");
            return;
        }

        win.Close();
    }

    private BaseWin? FindOwnerWin()
    {
        Node? node = this;
        while (node != null)
        {
            if (node is BaseWin win)
                return win;
            node = node.GetParent();
        }

        return null;
    }
}