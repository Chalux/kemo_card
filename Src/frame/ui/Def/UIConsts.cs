namespace KemoCard.Frame.UI.Def;

public static class UIConsts
{
    /// <summary>Load / PreLoad 阶段单次加载允许的最长耗时（毫秒）。</summary>
    /// <remarks>资源加载按帧分批异步执行（见 UIResourceLoader），这里兜住的是异步加载或业务 OnPreLoad 未回调 done/fail 的情况。</remarks>
    public const long UI_LOAD_TIMEOUT_MS = 10_000;

    /// <summary>Close 阶段关闭动画允许的最长耗时（毫秒）；超时强制进入 CloseDone，避免界面永久卡在关闭中。</summary>
    public const long UI_CLOSE_TIMEOUT_MS = 5_000;

    /// <summary>嵌套路由向父界面字典载荷写入目标子页面 id 的默认键名。</summary>
    public const string RoutePageIdKey = "pgeId";
}