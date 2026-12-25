namespace KemoCard.Frame.UI.Def;

/// <summary>
/// 状态机流转时传递的强类型数据，替代魔法字符串。
/// 用于在 UILoadStateHandler -> UIOpenStateHandler 等链路中传递打开语义。
/// </summary>
public readonly record struct OpenTransitionData
{
    /// <summary>是否为重新打开（复用已实例化的界面，跳过 Create 初始化）。</summary>
    public bool IsReopen { get; init; }

    /// <summary>
    /// 本次重新打开前界面本就处于 <see cref="EUIState.Open"/>（而非从 Cache/Close 重新进入），
    /// 供 <see cref="EAnimType.SkipReOpen"/> 跳过重复入场动画；
    /// 与 <see cref="IsReopen"/>（是否跳过 Create）是两个独立语义。
    /// </summary>
    public bool IsAlreadyOpen { get; init; }

    /// <summary>首次打开</summary>
    public static OpenTransitionData FirstOpen => default;

    /// <summary>从缓存重新打开（复用实例，正常播放入场动画）</summary>
    public static OpenTransitionData Reopen => new() { IsReopen = true };

    /// <summary>关闭后重新打开（复用实例，正常播放入场动画）</summary>
    public static OpenTransitionData CloseOpen => new() { IsReopen = true };

    /// <summary>界面本就处于打开态时再次打开（SkipReOpen 跳过重复动画）</summary>
    public static OpenTransitionData AlreadyOpen => new() { IsReopen = true, IsAlreadyOpen = true };
}
