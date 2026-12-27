using Godot;
using KemoCard.Frame.UI.Base;
using KemoCard.Frame.UI.Def;
using KemoCard.Frame.Util;
using KemoCard.Frame.Logging;

namespace KemoCard.Frame.UI;

/// <summary>
/// UI 运行时引用数据（Node、遮罩、层级），从 UIVo 中拆出的组合对象。
/// </summary>
public sealed class UIRuntimeData
{
    private readonly UIVo _owner;

    public UIRuntimeData(UIVo owner)
    {
        _owner = owner;
        HideBool.OnChange = UpdateVisible;
    }

    public BaseWin? UI { get; set; }
    public BaseMask? Mask { get; set; }
    public string? LoadedMaskPath { get; set; }
    public UILayer? Layer { get; set; }
    public BoolVal HideBool { get; } = new();

    public void AddToNode()
    {
        if (UI == null || !GodotObject.IsInstanceValid(UI))
        {
            if (UI != null)
            {
                UI = null;
            }
            return;
        }

        UILayer? layer = _owner.Manager.GetLayer(_owner.OpenOpt.Layer ?? EUILayer.Dlg);
        Control? parent = _owner.OpenOpt.Parent ?? layer;

        if (parent == null || !GodotObject.IsInstanceValid(parent))
        {
            AppLog.Error($"界面<{_owner.Id}>挂载失败：无有效父节点", "UI");
            return;
        }

        if (UI.GetParent() == parent)
        {
            // 已挂载又被重开（如被上层 HideBelow 窗口压住的界面再次 Open）：必须提顶，不能直接早退。
            if (parent is UILayer parentLayer && parentLayer.HasUI(UI))
            {
                parentLayer.BringToTop(_owner.Id);
            }
            else if (UI.GetIndex() != parent.GetChildCount() - 1)
            {
                parent.MoveChild(UI, parent.GetChildCount() - 1);
            }
            MountMask(parent);
            return;
        }

        if (UI.GetParent() is UILayer oldLayer)
        {
            oldLayer.RemoveUI(_owner.Id);
        }
        else
        {
            UI.GetParent()?.RemoveChild(UI);
        }

        if (_owner.OpenOpt.Parent != null || layer == null)
        {
            parent.AddChild(UI);
        }
        else
        {
            layer.AddUI(UI);
        }

        MountMask(parent);
    }

    /// <summary>
    /// 遮罩统一在这里挂载（<see cref="UILayer.AddUI"/> 不再处理），且始终紧邻排在界面之前，
    /// 保证遮罩绘制在界面下方。已挂在同一父节点时只校正顺序，不重复 AddChild。
    /// </summary>
    private void MountMask(Control parent)
    {
        BaseMask? mask = Mask;
        if (mask == null || !GodotObject.IsInstanceValid(mask)
            || UI == null || !GodotObject.IsInstanceValid(UI) || UI.GetParent() != parent)
        {
            return;
        }

        if (mask.GetParent() != parent)
        {
            mask.GetParent()?.RemoveChild(mask);
            parent.AddChild(mask);
        }

        int uiIndex = UI.GetIndex();
        int maskIndex = mask.GetIndex();
        if (uiIndex < 0 || maskIndex < 0)
        {
            return;
        }

        if (maskIndex > uiIndex)
        {
            parent.MoveChild(mask, uiIndex);
        }
        else if (maskIndex < uiIndex - 1)
        {
            // 中间夹着其他兄弟节点时把遮罩移到紧邻界面之前，避免兄弟节点落在遮罩与界面之间。
            parent.MoveChild(mask, uiIndex - 1);
        }
    }

    public void UpdateVisible()
    {
        var ui = UI;
        if (ui == null || !GodotObject.IsInstanceValid(ui)) return;

        ui.Visible = !HideBool.Value;
        var mask = Mask;
        if (mask != null && GodotObject.IsInstanceValid(mask))
        {
            mask.Visible = ui.Visible;
        }

        UIManager.InvokeCallback(() => ((IWindowLifecycleInvoker)ui).InvokeLayerVisibleUpdate(), _owner.Id, "可见性回调");
    }

    public void RemoveFromNode()
    {
        if (Layer is not null && GodotObject.IsInstanceValid(Layer))
        {
            Layer.RemoveUI(_owner.Id);
        }
        if (GodotObject.IsInstanceValid(Mask)) Mask!.GetParent()?.RemoveChild(Mask);
        if (GodotObject.IsInstanceValid(UI)) UI!.GetParent()?.RemoveChild(UI);
    }
}