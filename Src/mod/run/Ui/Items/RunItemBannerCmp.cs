using Godot;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Combat.Runtime;

namespace KemoCard.Mod.Run.Ui.Items;

/// <summary>
/// 消耗品栏横幅：按库存实际容量（<c>inventory.Consumables.Count</c>）通过
/// <see cref="UiNodePool{T}"/> 动态池化 <see cref="RunItemSlotCmp"/>，不再硬编码 5 个静态槽位。
/// </summary>
public partial class RunItemBannerCmp : BaseCmp
{
    [Export] private Container? _consumables;
    [Export] private PackedScene? _slotScene;

    private readonly UiNodePool<RunItemSlotCmp> _slotPool = new();

    public Action<int>? ConsumableRequested { get; set; }

    protected override void OnReady()
    {
        _slotPool.Configure(_consumables, _slotScene, onReset: slot => slot.Clicked = null);
    }

    protected override void OnExitTree()
    {
        _slotPool.ForEach(slot => slot.Clicked = null);
    }

    public void Bind(CombatItemInventory inventory, GameDefinitionStore store, bool enabled)
    {
        _slotPool.Configure(_consumables, _slotScene, onReset: slot => slot.Clicked = null);
        _slotPool.SyncCount(inventory.Consumables.Count, (slotCmp, i) =>
        {
            var slotIndex = i;
            var id = inventory.Consumables[i];
            slotCmp.Bind(id, id is not null && store.TryGetItem(id, out var item) ? item : null, enabled);
            slotCmp.Clicked = () => ConsumableRequested?.Invoke(slotIndex);
        });
    }

    public void SetEnabled(bool enabled)
    {
        for (var i = 0; i < _slotPool.ActiveCount; i++)
            _slotPool.Items[i].SetEnabled(enabled);
    }
}