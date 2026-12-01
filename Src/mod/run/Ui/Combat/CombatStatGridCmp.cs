using Godot;
using KemoCard.Frame.Gas;
using KemoCard.Frame.UI;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>单条战斗属性展示描述：将属性名翻译键与取值函数解耦，支持按配置扩展属性展示。</summary>
public sealed record CombatStatDescriptor(string LabelKey, Func<AbilitySystemComponent, string> FormatValue);

/// <summary>
/// 数据驱动的战斗属性网格（<see cref="ActorInfoCmp"/> 与 <see cref="PartyMemberCmp"/> 共用）：
/// 按描述表通过 <see cref="UiNodePool{T}"/> 池化 <see cref="CombatStatCellCmp"/>，不再手摆 12 个固定 Label。
/// </summary>
public partial class CombatStatGridCmp : GridContainer
{
    [Export] private PackedScene? _cellScene;

    public static readonly IReadOnlyList<CombatStatDescriptor> DefaultStats =
    [
        new("UI_COMBAT_STAT_PHYSICAL_ATTACK", CombatUnitFormat.PhysicalAttack),
        new("UI_COMBAT_STAT_MAGIC_ATTACK", CombatUnitFormat.MagicAttack),
        new("UI_COMBAT_STAT_PHYSICAL_DEFENSE", CombatUnitFormat.PhysicalDefense),
        new("UI_COMBAT_STAT_MAGIC_DEFENSE", CombatUnitFormat.MagicDefense),
        new("UI_COMBAT_STAT_HEAL", CombatUnitFormat.Heal),
        new("UI_COMBAT_STAT_SHIELD", CombatUnitFormat.Shield),
    ];

    private readonly UiNodePool<CombatStatCellCmp> _pool = new();

    public void Bind(AbilitySystemComponent asc, IReadOnlyList<CombatStatDescriptor>? descriptors = null)
    {
        var items = descriptors ?? DefaultStats;
        _pool.Configure(this, _cellScene);
        _pool.Sync(items, (cell, descriptor, _) => cell.Bind(descriptor.LabelKey, descriptor.FormatValue(asc)));
    }

    public string? GetStatValue(string labelKey) =>
        _pool.FindActive(cell => string.Equals(cell.LabelKey, labelKey, StringComparison.Ordinal))?.ValueText;
}