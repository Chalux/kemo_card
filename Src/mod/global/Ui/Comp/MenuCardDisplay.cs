using Godot;
using KemoCard.Frame.UI;

namespace KemoCard.Mod.Global.Ui.Comp;

/// <summary>
/// 主菜单扇形展示牌：按 <see cref="_emblems"/> 配置列表通过 <see cref="UiNodePool{T}"/> 动态实例化
/// <see cref="MenuCardProp"/> 并排布扇形弧度，支持任意张数配置。
/// </summary>
public partial class MenuCardDisplay : Control
{
    [Export] private PackedScene? _propScene;
    [Export] private Texture2D[] _emblems = [];
    [Export] private float _spreadX = 108f;
    [Export] private float _maxAngleRad = 0.26f;
    [Export] private float _arcDropY = 28f;
    [Export] private float _topOffset = 12f;

    private readonly UiNodePool<MenuCardProp> _pool = new();

    public override void _Ready()
    {
        base._Ready();
        RebuildProps();
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what == NotificationResized)
            LayoutProps();
    }

    public void SetEmblems(IReadOnlyList<Texture2D> emblems)
    {
        _emblems = [.. emblems];
        RebuildProps();
    }

    private void RebuildProps()
    {
        _pool.Configure(this, _propScene);
        _pool.Sync(_emblems, (prop, texture, _) => prop.SetEmblem(texture));
        LayoutProps();
    }

    private void LayoutProps()
    {
        var count = _pool.ActiveCount;
        if (count == 0)
            return;

        var width = Size.X > 0f ? Size.X : CustomMinimumSize.X;
        var half = (count - 1) * 0.5f;
        for (var i = 0; i < count; i++)
        {
            var prop = _pool.Items[i];
            var normalized = half > 0f ? (i - half) / half : 0f;
            var cardWidth = prop.Size.X > 0f ? prop.Size.X : 148f;
            var x = (width - cardWidth) * 0.5f + normalized * _spreadX;
            var y = _topOffset + normalized * normalized * _arcDropY;
            prop.Position = new Vector2(x, y);
            prop.Rotation = normalized * _maxAngleRad;
            // 居中牌层级最高，两侧依次靠后。
            prop.ZIndex = count - Math.Abs(i - (count / 2));
        }
    }
}