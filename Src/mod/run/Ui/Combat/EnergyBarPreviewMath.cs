namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>角色头顶能量条的纯计算模型（便于单测与拖拽预扣显示一致）。</summary>
public readonly record struct EnergyBarState(
    int Available,
    int Max,
    int PreviewCost,
    int RemainingAfter,
    bool Insufficient);

public static class EnergyBarPreviewMath
{
    public static EnergyBarState Compute(int available, int max, int previewCost)
    {
        var safeMax = Math.Max(1, max);
        var safeAvailable = Math.Max(0, available);
        var safePreview = Math.Max(0, previewCost);
        var insufficient = safePreview > 0 && safeAvailable < safePreview;
        var remainingAfter = safePreview > 0
            ? Math.Max(0, safeAvailable - safePreview)
            : safeAvailable;
        return new EnergyBarState(safeAvailable, safeMax, safePreview, remainingAfter, insufficient);
    }

    public static string FormatLabel(EnergyBarState state) =>
        state.PreviewCost > 0
            ? $"{state.Available}→{state.RemainingAfter}/{state.Max}"
            : $"{state.Available}/{state.Max}";
}
