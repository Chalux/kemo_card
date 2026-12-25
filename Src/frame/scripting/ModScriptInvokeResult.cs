namespace KemoCard.Frame.Scripting;

public sealed class ModScriptInvokeResult
{
    public bool Success { get; init; }

    /// <summary>成功时的脚本返回值，已在锁内物化为托管字典 / 列表 / 基元，不持有 V8 句柄。</summary>
    public object? RawReturn { get; init; }

    public string? Error { get; init; }
}