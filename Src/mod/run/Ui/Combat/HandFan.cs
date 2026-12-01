using Godot;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>仅排列有牌的槽位，子节点顺序始终对应角色与战斗槽位。</summary>
public partial class HandFan : Container
{
    [Export] private float _maxFanAngleDeg = 14f;
    [Export] private float _angleStepDeg = 4.5f;
    [Export] private float _maxOverlapRatio = 0.86f;
    [Export] private float _arcDropFactor = 1.35f;

    private readonly List<HandSlotCmp> _visibleCards = [];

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
            return;

        var count = _visibleCards.Count;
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
            _visibleCards[i].SetFanPose(new Vector2(x, y), Mathf.DegToRad(side * angle));
        }
    }
}