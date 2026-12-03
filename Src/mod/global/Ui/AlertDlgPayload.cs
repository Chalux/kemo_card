namespace KemoCard.Mod.Global.Ui;

public enum AlertClosePolicy
{
    Cancel = 0,
    Ok = 1,
    None = 2,
}

public sealed class AlertDlgPayload
{
    public string TitleKey { get; init; } = "UI_ALERT_TITLE";
    public string DescKey { get; init; } = "UI_ALERT_DESC";
    public string OkTextKey { get; init; } = "UI_ALERT_OK";
    public string CancelTextKey { get; init; } = "UI_ALERT_CANCEL";
    public Action? OkCallback { get; init; }
    public Action? CancelCallback { get; init; }

    /// <summary>
    /// 可选的附加勾选项文案键（如“本局不再提醒”）；非空时在按钮行左侧显示勾选框，
    /// 确认时把勾选状态传给 <see cref="OkCallbackWithCheckbox"/>（不再调用 <see cref="OkCallback"/>）。
    /// </summary>
    public string? CheckboxTextKey { get; init; }

    public bool CheckboxDefaultChecked { get; init; }

    /// <summary>带勾选状态确认回调；与 <see cref="OkCallback"/> 二选一。</summary>
    public Action<bool>? OkCallbackWithCheckbox { get; init; }
    public AlertClosePolicy CallbackWhenClose { get; init; } = AlertClosePolicy.Cancel;
    /// <summary>秒；≤0 表示无倒计时自动关闭。</summary>
    public double Time { get; init; } = 10;

    /// <summary>
    /// 正文格式参数（2026-09-27）：非空时 <see cref="DescKey"/> 走 <c>string.Format</c> 注入角色名 / 技能名等，
    /// 文案自行承担已翻译文本（不再走节点自动翻译）。倒计时文案不使用本参数。
    /// </summary>
    public object[]? DescArgs { get; init; }
}