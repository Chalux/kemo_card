using Godot;

namespace KemoCard.Mod.Global.Ui.Comp;

/// <summary>主菜单展示牌预制体：通过显式接口设置徽章纹理，不再依赖外部场景 <c>[editable path]</c> 与 <c>index="1"</c> 覆写。</summary>
public partial class MenuCardProp : Panel
{
    [Export] private TextureRect? _emblem;

    public void SetEmblem(Texture2D? texture)
    {
        if (_emblem != null)
            _emblem.Texture = texture;
    }
}