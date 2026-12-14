namespace KemoCard.Mod.Combat.Marble;

/// <summary>
/// 某颗活跃弹珠「下一次撞钉碰撞」的预测结果（纯界面提示，不参与任何结算）：
/// 该次碰撞是否会触发 C-Count（CP 计数）与爆弹（SCP 计数 / 弹珠自带 / 撞钉自带）。
/// </summary>
/// <param name="TriggersCCount">本次碰撞是否会让 CP 计数达标并增加 C-Count。</param>
/// <param name="TriggersBomb">本次碰撞是否会引发爆炸。</param>
/// <param name="BombSize">预计爆炸档位；<paramref name="TriggersBomb"/> 为 false 时为 null。</param>
/// <param name="StepsUntilStrike">距离该次碰撞还有多少个物理步。</param>
public readonly record struct MarbleStrikeForecast(
    bool TriggersCCount,
    bool TriggersBomb,
    EMarbleBombSize? BombSize,
    int StepsUntilStrike)
{
    /// <summary>是否有任何值得提示的预警。</summary>
    public bool HasWarning => TriggersCCount || TriggersBomb;

    /// <summary>爆弹预警的逻辑圆心。球自带爆弹在接触点起爆，爆弹钉在钉心起爆。</summary>
    public MarbleVec? BombCenter { get; init; }
}
