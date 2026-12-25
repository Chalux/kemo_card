using System;
using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.Logging;

namespace KemoCard.Mod.Global.Ui.Toast;

/// <summary>
/// Toast 静态门面：将显示请求转发至存盘场景预制体 <see cref="ToastLayer"/>。
/// 挂载于 Notice 层（TopLayer，不受 hideBelow 影响）。
/// </summary>
public static class ToastService
{
    public const string DefaultLayerScenePath = "res://Src/mod/global/Ui/Toast/ToastLayer.tscn";

    /// <summary>
    /// 启动时将 <see cref="ToastLayer"/> 预制体挂入 Notice 层；重复调用幂等。
    /// </summary>
    public static void Configure(Control? noticeLayer, PackedScene? layerScene = null)
    {
        if (noticeLayer == null)
            return;

        if (ToastLayer.Current != null && GodotObject.IsInstanceValid(ToastLayer.Current) && ToastLayer.Current.IsInsideTree())
            return;

        var packed = layerScene ?? (ResourceLoader.Exists(DefaultLayerScenePath)
            ? ResourceLoader.Load<PackedScene>(DefaultLayerScenePath)
            : null);

        var node = packed?.Instantiate();
        if (node is not ToastLayer layer)
        {
            if (node is not null)
                node.Free();
            AppLog.Warning($"ToastService: 无法加载 ToastLayer 预制体 ({DefaultLayerScenePath})。", "Toast");
            return;
        }

        noticeLayer.AddChild(layer);
    }

    /// <summary>
    /// 拉起一条 Toast。文案为翻译键（内部 <see cref="Localization.Tr"/>）；
    /// <paramref name="args"/> 传入时用 <see cref="string.Format(string, object?[])"/> 格式化占位符。
    /// </summary>
    public static void Show(string textKey, params string?[]? args)
    {
        var layer = ToastLayer.Current;
        if (layer == null || !GodotObject.IsInstanceValid(layer))
            return;

        var text = Localization.Tr(textKey);
        if (args is { Length: > 0 })
        {
            try
            {
                text = string.Format(text, args);
            }
            catch (FormatException)
            {
                // 文案与参数不匹配时回退到未格式化模板，避免运行期崩溃。
            }
        }

        layer.ShowFormatted(text);
    }
}