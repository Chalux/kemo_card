namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 战场站位编排辅助：纯函数计算友方舞台从左（最后方）到右（最前方、面向敌方）的槽位顺序。
/// 仅影响界面显示顺序，不改变任何逻辑槽位索引或战斗结算顺序。
/// </summary>
public static class CombatStageFormation
{
    /// <summary>
    /// 返回友方舞台从左（最后方）到右（最前方、面向敌人）的槽位排列顺序：
    /// 当前轮值槽位 <paramref name="frontSlotIndex"/> 位于最右端（索引 <c>n - 1</c>）；
    /// 回合推进时，原最前方角色自动换到最左端（索引 <c>0</c>），其余角色顺次前移。
    /// </summary>
    public static int[] BuildVisualOrder(int characterCount, int frontSlotIndex)
    {
        if (characterCount <= 0)
            return [];

        var front = ((frontSlotIndex % characterCount) + characterCount) % characterCount;
        var order = new int[characterCount];
        for (var pos = 0; pos < characterCount; pos++)
            order[pos] = (front + (characterCount - 1 - pos)) % characterCount;
        return order;
    }
}
