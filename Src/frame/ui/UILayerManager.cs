using Godot;
using KemoCard.Frame.UI.Base;
using KemoCard.Frame.UI.Def;

namespace KemoCard.Frame.UI;

/// <summary>
/// UI 层级管理器：负责层级创建、查找、可见性刷新。
/// 从 UIManager 中拆分出的独立组件。
/// </summary>
public sealed class UILayerManager
{
    /// <summary>
    /// 层级基准 z 间隔：界面内部会用 z_index 做局部叠放（例如局部覆层/过场节点），
    /// 层级必须整体压过这些局部值，否则后开的弹窗、Toast 会被下层窗口的局部 z_index 盖住。
    /// </summary>
    private const int LayerZStep = 20;

    private readonly Dictionary<EUILayer, UILayer> _layerMap = [];
    private EUILayer[] _layers = [];
    private EUILayer[] _topLayers = [];
    private EUILayer[] _allLayers = [];
    private int _visibilityVersion;

    public IReadOnlyDictionary<EUILayer, UILayer> LayerMap => _layerMap;

    public void Init(Control uiRoot, Control uiTopRoot, EUILayer[] layers, EUILayer[] topLayers,
        Dictionary<EUILayer, UIOpenOpt>? layerOpenOpts)
    {
        Clear();

        _layers = layers;
        _topLayers = topLayers;
        _allLayers = [.. _layers, .. _topLayers];

        BuildLayers(uiRoot, _layers, layerOpenOpts, false);
        BuildLayers(uiTopRoot, _topLayers, layerOpenOpts, true);

        for (int i = 0; i < _allLayers.Length; i++)
        {
            if (_layerMap.TryGetValue(_allLayers[i], out var layer))
                layer.ZIndex = i * LayerZStep;
        }
    }

    /// <summary>销毁并移除本管理器创建的层级节点，供管理器重建或退出清理。</summary>
    public void Clear()
    {
        foreach (var layer in _layerMap.Values)
        {
            if (!GodotObject.IsInstanceValid(layer))
            {
                continue;
            }
            layer.HideBool.Destroy();
            layer.GetParent()?.RemoveChild(layer);
            if (!layer.IsQueuedForDeletion())
            {
                layer.QueueFree();
            }
        }
        _layerMap.Clear();
        _layers = [];
        _topLayers = [];
        _allLayers = [];
        _visibilityVersion++;
    }

    public UILayer? GetLayer(EUILayer id)
    {
        return _layerMap.TryGetValue(id, out var layer) ? layer : null;
    }

    public EUILayer[] GetAllLayers() => _allLayers;
    public EUILayer[] GetLayers() => _layers;

    public void UpdateLayers()
    {
        int version = ++_visibilityVersion;
        bool hide = false;
        const string hideKey = "hideBelow";

        for (int i = _allLayers.Length - 1; i >= 0; i--)
        {
            UILayer? layer = GetLayer(_allLayers[i]);
            if (layer == null || !GodotObject.IsInstanceValid(layer)) continue;

            layer.HideBool.Set(hideKey, hide);
            if (version != _visibilityVersion) return;
            if (layer.UISort.Count == 0) continue;

            // 可见性 hook 可以关闭或重开界面；当前遍历不能持有可变列表。
            IReadOnlyList<BaseWin> uis = [.. layer.UISort];
            for (int j = uis.Count - 1; j >= 0; j--)
            {
                BaseWin? ui = uis[j];
                if (ui == null || !GodotObject.IsInstanceValid(ui)) continue;
                UIVo? vo = ui.UIVo;
                if (vo == null || vo.Runtime.Layer != layer) continue;

                vo.Runtime.HideBool.Set(hideKey, hide);
                // 重入刷新已按最新层级完成，旧轮次不能再覆盖它。
                if (version != _visibilityVersion) return;
                if (vo.Runtime.Layer != layer) continue;
                if (!hide)
                {
                    hide = vo.OpenOpt.EffectiveHideBelow;
                }
            }
        }
    }

    public static UILayer? FindLayerForNode(Node node)
    {
        Node? cur = node;
        while (cur != null)
        {
            if (cur is UILayer layer) return layer;
            cur = cur.GetParent();
        }
        return null;
    }

    private void BuildLayers(Control root, EUILayer[] layers,
        Dictionary<EUILayer, UIOpenOpt>? openOpts, bool isTop)
    {
        foreach (EUILayer l in layers)
        {
            UIOpenOpt? opt = null;
            openOpts?.TryGetValue(l, out opt);
            // 层级参数是显式覆盖；完整默认值仅在最终合并的基线中使用。
            UILayer layer = new(l.ToString(), l, opt?.Clone() ?? new UIOpenOpt(), isTop);
            _layerMap[l] = layer;
            root.AddChild(layer);
            // SetAnchorsPreset 只改锚点；需同时清零 offset 才能铺满父节点
            layer.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        }
    }
}
