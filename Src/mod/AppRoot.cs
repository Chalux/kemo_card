using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;

namespace KemoCard.Mod;

/// <summary>
/// 全局应用根：提供对 ModFactory.Bootstrap() 初始化结果的静态全局访问入口。
/// 调用方通过 <c>AppRoot.Services.XXX</c> 即可获取各核心服务的运行时实例。
/// 仅在 MainRoot._Ready() 完成 Bootstrap 后可用；过早访问会抛出 InvalidOperationException。
/// </summary>
public static class AppRoot
{
    private static readonly object UnloadHookGate = new();
    private static ModStartupResult? _services;
    private static int _ownerThreadId;
    private static bool _unloadHookRegistered;

    /// <summary>
    /// 获取引导完成的全局服务集合。在 Bootstrap 调用后始终非 null。
    /// </summary>
    /// <exception cref="InvalidOperationException">在 Bootstrap 尚未执行时访问。</exception>
    public static ModStartupResult Services =>
        Volatile.Read(ref _services) ?? throw new InvalidOperationException(
            "AppRoot.Services 尚未初始化，请确保 MainRoot 已调用 ModFactory.Bootstrap()。");

    /// <summary>Bootstrap 是否已完成；无界面测试等场景可在访问 <see cref="Services"/> 前先判断。</summary>
    public static bool IsInitialized => Volatile.Read(ref _services) is not null;

    internal static void Initialize(ModStartupResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (Volatile.Read(ref _services) is not null)
        {
            Shutdown();
        }

        _ownerThreadId = Environment.CurrentManagedThreadId;
        Volatile.Write(ref _services, result);
        EnsureUnloadHook();
    }

    /// <summary>
    /// 释放 Bootstrap 持有的原生/静态资源（尤其是 Puerts ScriptEnv），避免编辑器热重载时 ALC 无法卸载。
    /// 同时清理已注册的 Mod 翻译，避免旧 Translation 对象在重载后残留于 TranslationServer。
    /// </summary>
    public static void Shutdown() => ShutdownCore(disposeScriptRuntime: true);

    private static void ShutdownCore(bool disposeScriptRuntime)
    {
        var services = Interlocked.Exchange(ref _services, null);
        if (services == null)
        {
            return;
        }

        try
        {
            KemoCard.Mod.Run.RunRuntime.ClearCurrent();
        }
        catch (Exception)
        {
            // 退出/热重载路径上忽略会话清理异常
        }

        try
        {
            services.TranslationLoader?.ClearRegistered();
        }
        catch (Exception)
        {
            // 退出/热重载路径上忽略翻译清理异常
        }

        if (!disposeScriptRuntime)
        {
            return;
        }

        try
        {
            services.ScriptRuntime.Dispose();
        }
        catch (Exception)
        {
            // 退出/热重载路径上忽略二次释放异常
        }
    }

    private static void EnsureUnloadHook()
    {
        lock (UnloadHookGate)
        {
            if (_unloadHookRegistered)
            {
                return;
            }

            var alc = AssemblyLoadContext.GetLoadContext(typeof(AppRoot).Assembly);
            if (alc == null)
            {
                return;
            }

            alc.Unloading += OnAssemblyUnloading;
            _unloadHookRegistered = true;
        }
    }

    private static void OnAssemblyUnloading(AssemblyLoadContext _)
    {
        // Puerts/V8 的 ScriptEnv 有线程亲和性：ALC 卸载回调可能运行在非创建线程上，
        // 此时只清空托管引用与翻译，不在错误线程销毁原生运行时（由创建线程上的 Shutdown 负责）。
        var onOwnerThread = Environment.CurrentManagedThreadId == Volatile.Read(ref _ownerThreadId);
        ShutdownCore(disposeScriptRuntime: onOwnerThread);
        ClearSystemTextJsonCache();
    }

    /// <summary>
    /// System.Text.Json 会缓存程序集相关元数据，阻止 ALC 卸载（见 godot#78513）。
    /// </summary>
    private static void ClearSystemTextJsonCache()
    {
        try
        {
            var assembly = typeof(JsonSerializerOptions).Assembly;
            var updateHandlerType = assembly.GetType("System.Text.Json.JsonSerializerOptionsUpdateHandler");
            var clearCacheMethod = updateHandlerType?.GetMethod(
                "ClearCache",
                BindingFlags.Static | BindingFlags.Public);
            clearCacheMethod?.Invoke(null, [null]);
        }
        catch (Exception)
        {
            // 清理失败不应阻断卸载流程
        }
    }
}
