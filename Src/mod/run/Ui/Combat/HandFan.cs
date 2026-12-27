using Godot;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>仅排列有牌的槽位，子节点顺序始终对应角色与战斗槽位。</summary>
public partial class HandFan : Container
{
    [Export] private float _maxFanAngleDeg = 10f;
    [Export] private float _angleStepDeg = 3.5f;
    [Export] private float _maxOverlapRatio = 0.86f;
    [Export] private float _arcDropFactor = 1.1f;

    private readonly List<HandSlotCmp> _visibleCards = [];
    private HandSlotCmp? _hoveredSlot;
    private int _lastVisibleCount;
    private Vector2 _lastSize;

    /// <summary>由手牌槽悬停状态通知，让两侧邻牌轻柔让位，降低拥挤扇形的遮挡。</summary>
    public void SetHoveredSlot(HandSlotCmp? slot)
    {
        if (ReferenceEquals(_hoveredSlot, slot))
            return;

        _hoveredSlot = slot;
        ApplySpreadOffsets();
    }

    private void ApplySpreadOffsets()
    {
        var count = _visibleCards.Count;
        if (count == 0)
            return;

        var hoveredIndex = _hoveredSlot is null ? -1 : _visibleCards.IndexOf(_hoveredSlot);
        for (var i = 0; i < count; i++)
        {
            if (hoveredIndex < 0 || i == hoveredIndex)
            {
                _visibleCards[i].SetFanSpreadOffset(0f);
                continue;
            }

            var dir = i < hoveredIndex ? -1f : 1f;
            var dist = Math.Abs(i - hoveredIndex);
            var push = dist == 1 ? 22f : dist == 2 ? 10f : 4f;
            _visibleCards[i].SetFanSpreadOffset(dir * push);
        }
    }

    public override void _Notification(int what)
    {
        if (what != NotificationSortChildren)
            return;

        _visibleCards.Clear();
        var childCount = GetChildCount();
        for (var i = 0; i < childCount; i++)
        {
            if (GetChild(i) is HandSlotCmp slot && slot.Visible)
                _visibleCards.Add(slot);
        }

        if (_visibleCards.Count == 0)
        {
            _hoveredSlot = null;
            _lastVisibleCount = 0;
            _lastSize = Size;
            return;
        }

        var count = _visibleCards.Count;
        // 仅在手牌数量增减（抽牌/出牌/弃牌）且容器尺寸未突变时平滑补位；窗口缩放立即贴合，避免拖拽失准。
        var animate = _lastVisibleCount > 0 && count != _lastVisibleCount && Size.IsEqualApprox(_lastSize);
        _lastVisibleCount = count;
        _lastSize = Size;

        var size = _visibleCards[0].GetCombinedMinimumSize();
        var half = (count - 1) * 0.5f;
        var angle = Mathf.Min(_maxFanAngleDeg, half * _angleStepDeg);
        var edgeWidth = size.X + size.Y * Mathf.Sin(Mathf.DegToRad(angle));
        var step = Mathf.Clamp((Size.X - edgeWidth) / Math.Max(1, count - 1), 0f, size.X * _maxOverlapRatio);
        for (var i = 0; i < count; i++)
        {
            var side = half > 0f ? (i - half) / half : 0f;
            var x = (Size.X - size.X) * 0.5f + (i - half) * step;
            var y = Size.Y - size.Y + side * side * angle * _arcDropFactor;
            _visibleCards[i].Size = size;
            _visibleCards[i].SetFanPose(new Vector2(x, y), Mathf.DegToRad(side * angle), animate);
        }

        ApplySpreadOffsets();
    }
}