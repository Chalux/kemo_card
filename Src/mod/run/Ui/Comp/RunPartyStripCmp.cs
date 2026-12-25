using Godot;
using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Combat;

namespace KemoCard.Mod.Run.Ui.Comp;

/// <summary>
/// <c>RunMainWin</c> 迷你出战小队条：展示当前 3 名上阵角色，点击任一槽位打开队伍编辑。
/// </summary>
public partial class RunPartyStripCmp : BaseCmp
{
    [Export] private Control? _bar;
    [Export] private Container? _slots;
    [Export] private PackedScene? _slotScene;

    private readonly UiNodePool<RunPartySlotCmp> _pool = new();
    private ShaderMaterial? _surfaceMat;
    private bool _fxSubscribed;

    public Action? EditRequested { get; set; }

    protected override void InitEvent()
    {
        _surfaceMat = _bar?.Material as ShaderMaterial;
        if (!_fxSubscribed)
        {
            PresentationSettings.HighVisualEffectsChanged += OnHighVisualEffectsChanged;
            _fxSubscribed = true;
        }
        ApplyHighVisualEffects();
        _pool.Configure(_slots, _slotScene, onCreated: WireSlot, onReset: slot => slot.Clicked = null);
        _pool.ForEach(WireSlot);
    }

    protected override void OnExitTree()
    {
        if (_fxSubscribed)
        {
            PresentationSettings.HighVisualEffectsChanged -= OnHighVisualEffectsChanged;
            _fxSubscribed = false;
        }
        _pool.ForEach(slot => slot.Clicked = null);
        EditRequested = null;
    }

    private void OnHighVisualEffectsChanged() => ApplyHighVisualEffects();

    private void ApplyHighVisualEffects()
    {
        _surfaceMat?.SetShaderParameter("enable_fx", PresentationSettings.HighVisualEffectsEnabled ? 1f : 0f);
    }

    public void Bind(IReadOnlyList<CharacterInstance?> party, GameDefinitionStore? store)
    {
        _pool.Configure(_slots, _slotScene, onCreated: WireSlot, onReset: slot => slot.Clicked = null);
        _pool.Sync(party, (slotCmp, instance, index) =>
        {
            WireSlot(slotCmp);
            CharacterDto? def = instance?.Definition;
            if (def is null && instance is not null && store is not null)
                store.TryGetCharacter(instance.DefinitionId, out def);
            slotCmp.Bind(index, instance, def);
        });
    }

    private void WireSlot(RunPartySlotCmp slot)
    {
        slot.Clicked = _ => EditRequested?.Invoke();
    }
}
