using Godot;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Combat.Buffs;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// buff 图标列（角色 / 敌人 / 手牌槽共用）：按 <see cref="BuffContainer.Visible"/> 通过
/// <see cref="UiNodePool{T}"/> 池化复用 <see cref="BuffIconCmp"/>。
/// </summary>
public partial class BuffListCmp : BaseCmp
{
    [Export] private Container? _row;
    [Export] private PackedScene? _iconScene;

    private readonly UiNodePool<BuffIconCmp> _pool = new();

    public void Bind(IReadOnlyList<BuffInstance> instances)
    {
        _pool.Configure(_row, _iconScene);
        _pool.Sync(instances, (icon, instance, _) =>
            icon.Bind(instance.Def, instance.Stacks, instance.RemainingTurns));
    }

    /// <summary>按 buffId 找到当前显示的图标（动画高亮用）；不存在返回 null。</summary>
    public BuffIconCmp? FindIcon(string buffId) =>
        _pool.FindActive(icon => string.Equals(icon.BuffId, buffId, StringComparison.Ordinal));
}