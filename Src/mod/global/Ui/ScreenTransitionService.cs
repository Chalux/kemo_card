using Godot;
using KemoCard.Frame.Logging;
using KemoCard.Mod.Global.Ui.Comp;

namespace KemoCard.Mod.Global.Ui;

/// <summary>
/// 全局屏幕 Shader 转场服务（结构与 <c>ToastService</c> 一致）：挂载在 Notice 顶层，非阻塞揭幕演出。
/// </summary>
public static class ScreenTransitionService
{
    public const string DefaultLayerScenePath = "res://Src/mod/global/Ui/Comp/ScreenTransitionLayer.tscn";

    public static void Configure(Control? noticeLayer, PackedScene? layerScene = null)
    {
        if (noticeLayer == null)
            return;

        if (ScreenTransitionLayer.Current != null
            && GodotObject.IsInstanceValid(ScreenTransitionLayer.Current)
            && ScreenTransitionLayer.Current.IsInsideTree())
        {
            return;
        }

        var packed = layerScene ?? (ResourceLoader.Exists(DefaultLayerScenePath)
            ? ResourceLoader.Load<PackedScene>(DefaultLayerScenePath)
            : null);

        var node = packed?.Instantiate();
        if (node is not ScreenTransitionLayer layer)
        {
            if (node is not null)
                node.Free();
            AppLog.Warning($"ScreenTransitionService: 无法加载预制体 ({DefaultLayerScenePath})。", "ScreenTransition");
            return;
        }

        noticeLayer.AddChild(layer);
    }

    public static void PlayReveal(EScreenTransitionStyle style, float duration = 0.38f)
    {
        var layer = ScreenTransitionLayer.Current;
        if (layer == null || !GodotObject.IsInstanceValid(layer))
            return;

        layer.PlayReveal(style, duration);
    }
}
