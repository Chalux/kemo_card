using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Combat.Orbs;
using KemoCard.Mod.Global.Def;
using KemoCard.Mod.Global.Ui.Themes;
using KemoCard.Mod.Run.Ui.CombatUi.Presentation;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 充能球指示器（战斗规格 §11.6）：按队列实例容量动态池化 <see cref="OrbSlotCmp"/>，
/// 按 FIFO 顺序上色 + <c>n / capacity</c> + 提示 + 触发按钮。
/// </summary>
public partial class OrbQueueCmp : BaseCmp
{
    [Export] private Container? _slots;
    [Export] private PackedScene? _orbSlotScene;
    [Export] private Label? _lblCount;
    [Export] private Label? _lblHint;
    [Export] private Button? _btnTrigger;
    [Export] private Control? _margin;

    /// <summary>触发按钮回调。</summary>
    public Action? TriggerRequested { get; set; }

    private readonly UiNodePool<OrbSlotCmp> _slotPool = new();
    private int _capacity = OrbQueue.Capacity;
    private int _triggerThreshold = OrbQueue.ManualTriggerThreshold;
    private bool _inputLocked;

    /// <summary>
    /// 高度跟随内容：右栏是 VBoxContainer，按子节点最小尺寸排版；根是普通 <see cref="Control"/>，
    /// 不聚合子节点最小尺寸，不上报就会拿到 0 高度、内容（grow=both）向上溢出压到暂停按钮上。
    /// </summary>
    public override Vector2 _GetMinimumSize() => _margin?.GetCombinedMinimumSize() ?? base._GetMinimumSize();

    protected override void OnReady()
    {
        _slotPool.Configure(_slots, _orbSlotScene, onReset: slot => slot.Clear());
        RefreshHint();
    }

    protected override void InitEvent()
    {
        if (_btnTrigger != null)
            OnClicks(_btnTrigger, () => TriggerRequested?.Invoke());
    }

    public void Bind(
        OrbQueue queue,
        Func<string, OrbTypeDto?> resolveOrbType,
        Func<int, string> resolveProducerName)
    {
        var capacityChanged = _capacity != queue.MaxCapacity || _triggerThreshold != queue.TriggerThreshold;
        _capacity = Math.Max(queue.MaxCapacity, queue.Count);
        _triggerThreshold = queue.TriggerThreshold;
        if (capacityChanged)
            RefreshHint();

        _slotPool.Configure(_slots, _orbSlotScene, onReset: slot => slot.Clear());
        _slotPool.SyncCount(_capacity, (slot, i) =>
        {
            if (i < queue.Count)
            {
                var orb = queue.Orbs[i];
                ApplyOrb(slot, orb.OrbTypeId, orb.ProducerIndex, orb.IsEternal, resolveOrbType, resolveProducerName);
            }
            else
            {
                slot.Clear();
            }
        });

        if (_lblCount != null)
            _lblCount.Text = $"{queue.Count} / {_capacity}";

        if (_btnTrigger != null)
            _btnTrigger.Disabled = _inputLocked || !queue.CanTriggerManually;
    }

    public void SetInputLocked(bool locked)
    {
        _inputLocked = locked;
        if (_btnTrigger != null && locked)
            _btnTrigger.Disabled = true;
    }

    /// <summary>
    /// 按事件载荷单独上色一格并更新计数（入队事件专用）：满员自动触发会把队列立即清空，
    /// 此时读状态的 <see cref="Bind"/> 只能画出空队列，刚入队的球必须由载荷提供。
    /// 触发 / 批次结束时仍由 <see cref="Bind"/> 全量对账。
    /// </summary>
    public void PaintOrb(
        int index,
        string orbTypeId,
        int producerIndex,
        int count,
        Func<string, OrbTypeDto?> resolveOrbType,
        Func<int, string> resolveProducerName,
        bool? isEternal = null)
    {
        var neededCapacity = Math.Max(_capacity, Math.Max(index + 1, count));
        if (neededCapacity > _slotPool.ActiveCount)
        {
            var capacityChanged = neededCapacity != _capacity;
            _capacity = neededCapacity;
            _slotPool.Configure(_slots, _orbSlotScene, onReset: slot => slot.Clear());
            var previousActive = _slotPool.ActiveCount;
            // 通过 SyncCount 扩容以同步 ActiveCount；只清空新增槽位，保留已有球的颜色。
            _slotPool.SyncCount(_capacity, (slot, i) =>
            {
                if (i >= previousActive)
                    slot.Clear();
            });
            if (capacityChanged)
                RefreshHint();
        }

        if (index >= 0 && index < _slotPool.PoolCount)
        {
            var orbType = resolveOrbType(orbTypeId);
            ApplyOrb(_slotPool.Items[index], orbTypeId, producerIndex, isEternal ?? orbType?.IsEternal ?? false, resolveOrbType, resolveProducerName);
        }

        if (_lblCount != null)
            _lblCount.Text = $"{count} / {_capacity}";
    }

    /// <summary>清空全部球位显示（<c>OrbsTriggeredEvent</c> 动画专用，不读模拟终态）。</summary>
    public void Clear()
    {
        for (var i = 0; i < _slotPool.ActiveCount; i++)
            _slotPool.Items[i].Clear();

        if (_lblCount != null)
            _lblCount.Text = $"0 / {_capacity}";
        if (_btnTrigger != null)
            _btnTrigger.Disabled = true;
    }

    /// <summary>第 <paramref name="index"/> 个球位亮起（入队）。</summary>
    public Vector2 GetSlotGlobalCenter(int index)
    {
        if (index >= 0 && index < _slotPool.ActiveCount)
        {
            var slot = _slotPool.Items[index];
            return slot.GetGlobalTransform() * (slot.Size * 0.5f);
        }

        return GetGlobalTransform() * (Size * 0.5f);
    }

    public Task FlashSlotAsync(int index, float duration)
    {
        if (index < 0 || index >= _slotPool.ActiveCount)
            return Task.CompletedTask;

        var slot = _slotPool.Items[index];
        return AnimateAsync(duration, t => slot.SetFlash(t, release: false));
    }

    /// <summary>在原有播放窗口内按队列顺序释放，结束后由动画器重绘保留球。</summary>
    public Task FlashAllAsync(float duration)
    {
        var count = 0;
        while (count < _slotPool.ActiveCount && _slotPool.Items[count].Occupied)
            count++;
        return AnimateAsync(duration, t =>
        {
            for (var i = 0; i < count && i < _slotPool.ActiveCount; i++)
            {
                var delay = count > 1 ? 0.48f * i / (count - 1) : 0f;
                var progress = Math.Clamp((t - delay) / (count > 1 ? 0.52f : 1f), 0f, 1f);
                _slotPool.Items[i].SetFlash(progress, release: true);
            }
        });
    }

    private async Task AnimateAsync(float duration, Action<float> draw)
    {
        if (!IsInsideTree() || duration <= 0f)
            return;
        var tween = CreateTween();
        tween.TweenMethod(Callable.From(draw), 0f, 1f, duration);
        await UnitTweens.AwaitTweenAsync(this, tween);
    }

    private void RefreshHint()
    {
        var text = string.Format(
            Localization.Tr("UI_ORB_HINT"),
            _capacity,
            _triggerThreshold);
        if (_lblHint != null)
            _lblHint.Text = text;
        if (_margin != null)
            _margin.TooltipText = text;
    }

    private static void ApplyOrb(
        OrbSlotCmp slot,
        string orbTypeId,
        int producerIndex,
        bool isEternal,
        Func<string, OrbTypeDto?> resolveOrbType,
        Func<int, string> resolveProducerName)
    {
        var orbType = resolveOrbType(orbTypeId);
        var tip = CombatOrbTips.Build(orbType, orbTypeId, producerIndex, resolveProducerName, Localization.Tr, isEternal);
        slot.Bind(ResolveColor(orbType), tip, isEternal);
    }

    private static Color ResolveColor(OrbTypeDto? orbType)
    {
        if (orbType is null)
            return KemoPalette.TextDisabled;

        if (orbType.Element != EElement.None && CardUiDefinitions.TryGetElementColor(orbType.Element, out var color))
            return color;

        return KemoPalette.PanelBorder;
    }
}
