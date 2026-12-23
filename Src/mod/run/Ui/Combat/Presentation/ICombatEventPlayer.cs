using KemoCard.Mod.Combat.Presentation;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>
/// 表现事件的播放器：把一条战斗表现事件变成动画（Godot 实现见 <see cref="CombatAnimator"/>）。
/// 未处理的事件类型必须立即完成，不得卡住 <see cref="CombatPresentationDirector"/> 的队列。
/// </summary>
public interface ICombatEventPlayer
{
    Task PlayAsync(CombatPresentationEvent presentationEvent);

    /// <summary>
    /// 批量播放连续的 <see cref="MarbleFxEvent"/>（如一次镭射触发产生的撞钉命中 + 多方向光束）。
    /// 默认按顺序退回逐条 <see cref="PlayAsync"/>，保持既有实现兼容。
    /// </summary>
    async Task PlayMarbleFxBatchAsync(IReadOnlyList<MarbleFxEvent> batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        for (var i = 0; i < batch.Count; i++)
            await PlayAsync(batch[i]);
    }
}