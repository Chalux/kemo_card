namespace KemoCard.Mod.Combat.Marble;

/// <summary>
/// 单颗弹珠独立维护的物理碰撞计数（总撞击数、CP 进度与 SCP 档位）。
/// </summary>
public struct MarbleStrikeCounters
{
    public int PhysicalStrikeCount { get; private set; }

    public int CpStrikeCounter { get; private set; }

    public int CpTriggerCount { get; private set; }

    public int ScpStrikeCounter { get; private set; }

    public int ScpTierIndex { get; private set; }

    internal void RecordPhysicalStrike()
    {
        PhysicalStrikeCount++;
        CpStrikeCounter++;
        ScpStrikeCounter++;
    }

    internal bool TryConsumeCpTrigger(int threshold, out int triggerCount, out int gainedCCount)
    {
        var effectiveThreshold = Math.Max(1, threshold);
        if (CpStrikeCounter < effectiveThreshold)
        {
            triggerCount = 0;
            gainedCCount = 0;
            return false;
        }

        CpStrikeCounter -= effectiveThreshold;
        CpTriggerCount++;
        triggerCount = CpTriggerCount;
        gainedCCount = CpTriggerCount >= 6
            ? MarblePhysicsConfig.MaxCpGainPerTrigger
            : 1 << (CpTriggerCount - 1);
        return true;
    }

    internal bool TryConsumeScpTrigger(int threshold, out EMarbleBombSize bombSize)
    {
        var effectiveThreshold = Math.Max(1, threshold);
        if (ScpStrikeCounter < effectiveThreshold)
        {
            bombSize = default;
            return false;
        }

        ScpStrikeCounter -= effectiveThreshold;
        bombSize = (EMarbleBombSize)ScpTierIndex;
        if (bombSize == EMarbleBombSize.Intense)
        {
            ScpTierIndex = 0;
            ScpStrikeCounter = 0;
        }
        else
        {
            ScpTierIndex++;
        }

        return true;
    }

    public bool WillTriggerCpOnNextStrike(int threshold) =>
        CpStrikeCounter + 1 >= Math.Max(1, threshold);

    public EMarbleBombSize? PredictScpBombOnNextStrike(int threshold) =>
        ScpStrikeCounter + 1 >= Math.Max(1, threshold)
            ? (EMarbleBombSize)ScpTierIndex
            : null;
}
