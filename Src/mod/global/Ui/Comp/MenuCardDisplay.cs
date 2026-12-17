using Godot;
using KemoCard.Frame.UI;
using KemoCard.Mod.Global.Def;

namespace KemoCard.Mod.Global.Ui.Comp;

/// <summary>
/// 主菜单扇形展示牌：复用全项目唯一的卡牌预制体 <see cref="BaseCardItem"/>，
/// 只通过缩放与排布来适配主菜单，牌面内部比例由预制体自己保证。
/// </summary>
public partial class MenuCardDisplay : Control
{
    [Export] private PackedScene? _cardScene;
    [Export] private Texture2D[] _emblems = [];
    [Export] private float _cardScale = 0.925f;
    [Export] private float _spreadX = 108f;
    [Export] private float _maxAngleRad = 0.26f;
    [Export] private float _arcDropY = 28f;
    [Export] private float _topOffset = 12f;

    private readonly UiNodePool<BaseCardItem> _pool = new();
    private float _floatClock;

    public override void _Ready()
    {
        base._Ready();
        RebuildProps();
    }

    public override void _Process(double delta)
    {
        var count = _pool.ActiveCount;
        if (count == 0 || !IsVisibleInTree())
            return;

        // 借鉴 100bcards.com 主界面轻盈浮动节奏（纯视觉偏移，不改布局）。
        _floatClock += (float)Math.Clamp(delta, 0d, 0.05d);
        for (var i = 0; i < count; i++)
        {
            var card = _pool.Items[i];
            UiJuice.EnsureVisualOffset(card);
            var wave = MathF.Sin(_floatClock * 1.45f + i * 0.72f);
            card.OffsetTransformPosition = new Vector2(0f, wave * 5.5f);
        }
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
        _pool.Configure(this, _cardScene);
        _pool.Sync(_emblems, (card, texture, _) =>
        {
            // 装饰牌：不弹词条、不开详情，但保留悬停倾斜与轻浮，让主菜单也能看到卡面光影。
            card.ClickAction = ECardClickAction.Emit;
            card.EnableHoverTip = false;
            card.EnableLongPress = false;
            card.SetData(null);
            card.SetArt(texture, TextureFilterEnum.Nearest);
            card.Scale = Vector2.One * _cardScale;
            card.PivotOffset = BaseCardItem.DesignSize * 0.5f;
        });
        LayoutProps();
    }

    private void LayoutProps()
    {
        var count = _pool.ActiveCount;
        if (count == 0)
            return;

        var width = Size.X > 0f ? Size.X : CustomMinimumSize.X;
        var half = (count - 1) * 0.5f;
        var drawOrder = new List<(int Index, float Distance)>(count);
        for (var i = 0; i < count; i++)
        {
            var card = _pool.Items[i];
            var normalized = half > 0f ? (i - half) / half : 0f;
            var x = (width - BaseCardItem.DesignSize.X) * 0.5f + normalized * _spreadX;
            var y = _topOffset + normalized * normalized * _arcDropY;
            card.Position = new Vector2(x, y);
            card.Rotation = normalized * _maxAngleRad;
            // 保持 ZIndex = 0，避免主菜单饰牌穿透覆盖后续打开的弹窗或全屏页面。
            card.ZIndex = 0;
            drawOrder.Add((i, MathF.Abs(i - half)));
        }

        // 按距中心由远到近排布子节点顺序，使居中牌自然绘制在最上层。
        drawOrder.Sort(static (a, b) => b.Distance.CompareTo(a.Distance));
        for (var slot = 0; slot < drawOrder.Count; slot++)
        {
            var card = _pool.Items[drawOrder[slot].Index];
            if (card.GetIndex() != slot)
                MoveChild(card, slot);
        }
    }
}