using System.Text.Json;
using KemoCard.Frame.Content;
using Puerts;

namespace KemoCard.Frame.Scripting;

/// <summary>
/// Mod 脚本运行时（PuerTS / V8 宿主）。
/// </summary>
/// <remarks>
/// <para><b>线程模型：</b><c>ScriptEnv</c> 不是线程安全的，因此所有进入 JS 的路径
/// （<see cref="Invoke"/>、<see cref="TryLoadModule"/>）与生命周期操作（<see cref="Recreate"/>、
/// <see cref="Dispose"/>）共用同一把互斥锁串行执行。</para>
/// <para>此前用的是 <c>ReaderWriterLockSlim</c> 读锁：读锁之间不互斥，等于允许多个线程并发进入同一个
/// <c>ScriptEnv</c>；同时 <c>ConcurrentDictionary.GetOrAdd</c> 的工厂在并发下可能被多次执行，
/// 使同一模块被 <c>ExecuteModule</c> 跑两遍、模块级状态分裂。锁本身也无法表达「本类仅主线程调用」
/// 这一约定，所以改为普通互斥锁（<c>Monitor</c> 可重入，不会因脚本回调再次进入而抛
/// <c>LockRecursionException</c>）。</para>
/// <para><b>返回值所有权：</b>JS 返回的 <see cref="ScriptObject"/> 只在锁内存在；返回前经
/// <c>JSON.stringify</c> 物化为托管字典 / 列表 / 基元并释放句柄，避免把活的 V8 句柄泄漏到锁外。</para>
/// </remarks>
public sealed class ModScriptRuntime : IScriptRuntimeResetter, IDisposable
{
    private const string StringifyScript =
        "(function(value) { return JSON.stringify(value); })";

    private const string ContextWrapperScript = """
        (function(ctx) {
            return {
                contains: (category, id) => ctx.Contains(category, id),
                nextInt: (minInclusive, maxExclusive) => ctx.NextInt(minInclusive, maxExclusive),
                log: message => ctx.Log(message),
                runSeed: ctx.RunSeed,
                streamKey: ctx.StreamKey,
                layer: ctx.Layer,
                callerId: ctx.CallerId,
                Contains: (category, id) => ctx.Contains(category, id),
                NextInt: (minInclusive, maxExclusive) => ctx.NextInt(minInclusive, maxExclusive),
                Log: message => ctx.Log(message),
                RunSeed: ctx.RunSeed,
                StreamKey: ctx.StreamKey,
                Layer: ctx.Layer,
                CallerId: ctx.CallerId
            };
        })
        """;

    private readonly IModScriptLogger _logger;
    private readonly ModScriptLoader _loader;
    private readonly Dictionary<(string ModId, string ScriptPath, string Entry), Func<object, object>> _entryCache = [];
    private readonly object _gate = new();

    /// <summary>
    /// 创建本运行时的线程 id。PuerTS 的 V8 isolate 与创建线程绑定，跨线程进入会以
    /// 难以诊断的方式失败（实测为 V8 的 <c>RangeError: Maximum call stack size exceeded</c>）。
    /// 因此互斥锁只负责「同线程重入 / 串行化」，真正的跨线程调用必须显式拒绝。
    /// </summary>
    private readonly int _ownerThreadId = Environment.CurrentManagedThreadId;

    private ScriptEnv? _env;
    private Func<ScriptObject, string>? _stringify;
    private Func<ScriptContextFacade, object>? _contextWrapper;
    private bool _rebuildGate;
    private bool _disposed;

    public ModScriptRuntime(
        ModScriptCatalog catalog,
        GameDefinitionRegistry registry,
        IModScriptLogger logger)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        _loader = new ModScriptLoader(catalog);
        // 不在这里创建 ScriptEnv：组合根紧接着就会触发 ContentModPipeline.Rebuild() ->
        // Recreate()，提前创建只会白白构造并销毁一个 V8 环境。首个真正需要执行的
        // Invoke / TryLoadModule（或显式 Recreate）再按需初始化。
    }

    internal IModScriptLogger Logger => _logger;

    public void BeginRebuild()
    {
        lock (_gate)
        {
            _rebuildGate = true;
        }
    }

    public void Recreate()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            EnsureOwnerThread();
            var previous = _env;
            // 先摘下旧环境：旧 Dispose 或新 ScriptEnv 构造抛异常时，_env 保持 null，
            // 后续 EnsureEnv 会明确报错，而不是让 _env 指向已释放的实例。
            _env = null;
            _entryCache.Clear();
            _stringify = null;
            _contextWrapper = null;
            previous?.Dispose();
            _env = new ScriptEnv(new BackendV8(_loader));
        }
    }

    public void EndRebuild()
    {
        lock (_gate)
        {
            _rebuildGate = false;
        }
    }

    /// <summary>
    /// 仅 import 指定模块（不执行入口），供预热在 Rebuild 窗口内调用。
    /// 预热是 Rebuild 内部步骤（Recreate 之后、EndRebuild 之前）执行，因此不做 _rebuildGate 拦截；
    /// 并发访问由 <see cref="_gate"/> 串行保护，与 <see cref="Invoke"/> 共用同一把锁。
    /// </summary>
    public bool TryLoadModule(string modId, string scriptPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modId);
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptPath);

        try
        {
            lock (_gate)
            {
                EnsureOwnerThread();
                EnsureEnv();
                try
                {
                    using var module = _env!.ExecuteModule(BuildSpecifier(modId, scriptPath));
                }
                finally
                {
                    TickEnv();
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            _logger.Log($"TryLoadModule failed: {modId}/{scriptPath}: {ex.Message}");
            return false;
        }
    }

    public ModScriptInvokeResult Invoke(
        string modId,
        string scriptPath,
        string entry,
        ScriptCallContext callContext)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modId);
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry);
        ArgumentNullException.ThrowIfNull(callContext);

        try
        {
            lock (_gate)
            {
                if (_rebuildGate)
                {
                    return new ModScriptInvokeResult { Success = false, Error = "Script runtime is rebuilding." };
                }

                EnsureOwnerThread();
                EnsureEnv();

                try
                {
                    var cacheKey = (modId, scriptPath, entry);
                    if (!_entryCache.TryGetValue(cacheKey, out var fn))
                    {
                        var specifier = BuildSpecifier(modId, scriptPath);
                        using var module = _env!.ExecuteModule(specifier);
                        fn = module.Get<Func<object, object>>(entry);
                        if (fn is null)
                        {
                            var missingError =
                                $"Script entry '{entry}' was not found or is not a function in mod '{modId}' "
                                + $"script '{scriptPath}'.";
                            _logger.Log("Invoke failed: " + missingError);
                            return new ModScriptInvokeResult { Success = false, Error = missingError };
                        }

                        _entryCache[cacheKey] = fn;
                    }

                    _contextWrapper ??= CreateContextWrapper();
                    var facade = new ScriptContextFacade(callContext, _logger);
                    var jsContext = _contextWrapper(facade);
                    object? rawReturn = null;
                    object? materialized;
                    try
                    {
                        rawReturn = fn(jsContext);
                        materialized = MaterializeReturn(rawReturn);
                    }
                    finally
                    {
                        // 清理本次 Call 产生的 V8 句柄（包括脚本直接返回上下文对象的情况）。
                        if (rawReturn is ScriptObject resultObject && !ReferenceEquals(resultObject, jsContext))
                        {
                            resultObject.Dispose();
                        }

                        if (jsContext is ScriptObject contextObject)
                        {
                            contextObject.Dispose();
                        }
                    }

                    return new ModScriptInvokeResult { Success = true, RawReturn = materialized };
                }
                finally
                {
                    TickEnv();
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Log($"Invoke failed: {modId}/{scriptPath}#{entry}: {ex.Message}");
            return new ModScriptInvokeResult { Success = false, Error = ex.Message };
        }
    }

    /// <summary>
    /// 幂等释放：重复调用、以及在释放后调用 <see cref="Recreate"/> 都安全。
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _entryCache.Clear();
            _stringify = null;
            _contextWrapper = null;
            if (_env is null)
            {
                return;
            }

            if (Environment.CurrentManagedThreadId != _ownerThreadId)
            {
                // AppRoot.OnAssemblyUnloading 可能运行在 ALC 卸载线程；V8 isolate 只能在创建线程销毁。
                // 跳过原生释放并丢弃托管引用，避免在错误线程进入 V8 造成崩溃。
                _logger.Log(
                    "ModScriptRuntime.Dispose called from non-owner thread "
                    + $"(owner={_ownerThreadId}, current={Environment.CurrentManagedThreadId}); "
                    + "native ScriptEnv disposal skipped.");
                _env = null;
                return;
            }

            var env = _env;
            _env = null;
            env.Dispose();
        }
    }

    private void EnsureEnv()
    {
        if (_disposed)
        {
            throw new InvalidOperationException("ModScriptRuntime is disposed.");
        }

        _env ??= new ScriptEnv(new BackendV8(_loader));
    }

    private Func<ScriptObject, string> CreateStringify()
    {
        var stringify = _env!.Eval<Func<ScriptObject, string>>(StringifyScript, "kemo_script_result_stringify.js");
        return stringify ?? throw new InvalidOperationException("Failed to initialize script result serializer.");
    }

    private Func<ScriptContextFacade, object> CreateContextWrapper()
    {
        var wrapper = _env!.Eval<Func<ScriptContextFacade, object>>(
            ContextWrapperScript,
            "kemo_script_context_wrapper.js");
        return wrapper ?? throw new InvalidOperationException("Failed to initialize script context wrapper.");
    }

    private object? MaterializeReturn(object? rawReturn)
    {
        if (rawReturn is not ScriptObject scriptObject)
        {
            return rawReturn;
        }

        // 调用方在 finally 中释放句柄；这里只负责在锁内完成到托管结构的转换。
        _stringify ??= CreateStringify();
        var json = _stringify(scriptObject);
        if (string.IsNullOrEmpty(json))
        {
            throw new InvalidOperationException("Script returned a value that cannot be serialized as JSON.");
        }

        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 128 });
        return MaterializeJsonValue(document.RootElement);
    }

    private static object? MaterializeJsonValue(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var dictionary = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                {
                    dictionary[property.Name] = MaterializeJsonValue(property.Value)!;
                }

                return dictionary;

            case JsonValueKind.Array:
                var list = new List<object?>();
                foreach (var item in element.EnumerateArray())
                {
                    list.Add(MaterializeJsonValue(item));
                }

                return list;

            case JsonValueKind.String:
                return element.GetString()!;

            case JsonValueKind.Number:
                if (element.TryGetInt32(out var intValue))
                {
                    return intValue;
                }

                if (element.TryGetInt64(out var longValue))
                {
                    return longValue;
                }

                if (element.TryGetDouble(out var doubleValue) && double.IsFinite(doubleValue))
                {
                    return doubleValue;
                }

                throw new InvalidOperationException(
                    $"Script returned a number outside the supported range: {element.GetRawText()}");

            case JsonValueKind.True:
                return true;

            case JsonValueKind.False:
                return false;

            case JsonValueKind.Null:
                return null;

            default:
                throw new InvalidOperationException($"Unsupported script return value kind: {element.ValueKind}.");
        }
    }

    private void TickEnv()
    {
        if (_env is null)
        {
            return;
        }

        try
        {
            _env.Tick();
        }
        catch (Exception ex)
        {
            _logger.Log($"ScriptEnv.Tick failed: {ex.Message}");
        }
    }

    /// <summary>
    /// 拒绝跨线程进入 JS。互斥锁无法让 V8 isolate 变得线程安全，只会把
    /// 「并发进入」变成「串行但仍在错误的线程上执行」，故障现象依旧隐蔽。
    /// </summary>
    private void EnsureOwnerThread()
    {
        if (Environment.CurrentManagedThreadId != _ownerThreadId)
        {
            throw new InvalidOperationException(
                $"ModScriptRuntime 只能在创建它的线程（id={_ownerThreadId}）上调用；"
                + $"当前线程 id={Environment.CurrentManagedThreadId}。PuerTS/V8 isolate 非线程安全。");
        }
    }

    private static string BuildSpecifier(string modId, string scriptPath) =>
        $"{modId}/{scriptPath.Replace('\\', '/')}";
}
