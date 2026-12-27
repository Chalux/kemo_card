using System.Text.Json;
using Puerts;

namespace KemoCard.Frame.Scripting;

/// <summary>
/// PuerTS V8 脚本运行时宿主（与业务解耦）。
/// </summary>
/// <remarks>
/// <para>线程亲和性：V8 isolate 绑定创建线程，跨线程调用会被显式拒绝。</para>
/// <para>沙箱隔离：环境初始化时捕获原生 <c>JSON.stringify</c> 与 <c>Object.freeze</c> 闭包，
/// 并封堵 <c>CS</c>/<c>puer</c>/<c>puerts</c>/<c>require</c>/<c>scriptEnv</c>/底层 <c>__tgjs*</c> 全局符号，
/// 防止第三方 Mod 绕过 <see cref="ScriptContextFacade"/> 任意调用 .NET API 或篡改序列化器。</para>
/// <para>句柄安全：JS 返回的对象在锁内经捕获的原生 <c>JSON.stringify</c> 物化为托管字典/列表/基元并释放句柄。</para>
/// </remarks>
public sealed class ModScriptRuntime : IScriptRuntimeResetter, IDisposable
{
    private const string SandboxInitScript = """
        (function() {
            const g = globalThis;
            const nativeStringify = JSON.stringify;
            const nativeFreeze = Object.freeze;
            const nativeParse = JSON.parse;
            const nativeCreate = Object.create;
            const nativeKeys = Object.keys;
            const nativeIsArray = Array.isArray;
            const nativeGetProto = Object.getPrototypeOf;
            const nativeObjProto = Object.prototype;

            // 先拷贝到无原型容器并剔除函数/符号，再交给 nativeStringify：
            // 防止对象自身或原型上的 toJSON 劫持序列化结果，并限制数组长度/键数/总节点数防止 DoS。
            const MAX_DEPTH = 128;
            const MAX_ARRAY_LENGTH = 4096;
            const MAX_OBJECT_KEYS = 512;
            const MAX_TOTAL_NODES = 16384;
            const toPlain = (value, depth, seen, state) => {
                if (depth > MAX_DEPTH) {
                    throw new Error('[Sandbox] Script return value exceeded maximum nesting depth.');
                }
                if (value === null || typeof value === 'boolean' || typeof value === 'number' || typeof value === 'string') {
                    return value;
                }
                if (typeof value !== 'object') {
                    return undefined;
                }
                if (++state.nodes > MAX_TOTAL_NODES) {
                    throw new Error('[Sandbox] Script return value exceeded maximum node count.');
                }
                for (let i = 0; i < seen.length; i++) {
                    if (seen[i] === value) {
                        throw new Error('[Sandbox] Script return value contains a circular reference.');
                    }
                }
                const prevLen = seen.length;
                seen[prevLen] = value;
                try {
                    if (nativeIsArray(value)) {
                        if (value.length > MAX_ARRAY_LENGTH) {
                            throw new Error('[Sandbox] Script return value array exceeded maximum length.');
                        }
                        const out = [];
                        for (let i = 0; i < value.length; i++) {
                            const item = toPlain(value[i], depth + 1, seen, state);
                            out[i] = item === undefined ? null : item;
                        }
                        return out;
                    }
                    const proto = nativeGetProto(value);
                    if (proto !== nativeObjProto && proto !== null) {
                        return nativeCreate(null);
                    }
                    const out = nativeCreate(null);
                    const keys = nativeKeys(value);
                    if (keys.length > MAX_OBJECT_KEYS) {
                        throw new Error('[Sandbox] Script return value object exceeded maximum key count.');
                    }
                    for (let i = 0; i < keys.length; i++) {
                        const k = keys[i];
                        const v = toPlain(value[k], depth + 1, seen, state);
                        if (v !== undefined) {
                            out[k] = v;
                        }
                    }
                    return out;
                } finally {
                    seen.length = prevLen;
                }
            };

            const stringify = (value) => nativeStringify(toPlain(value, 0, [], { nodes: 0 }));
            const wrapContext = (ctx) => nativeFreeze({
                ...nativeParse(ctx.IntegerFieldsJson || '{}'),
                contains: (category, id) => ctx.Contains(category, id),
                nextInt: (minInclusive, maxExclusive) => ctx.NextInt(minInclusive, maxExclusive),
                log: message => ctx.Log(message),
                get seed() { return ctx.Seed; },
                get streamKey() { return ctx.StreamKey; },
                get callerId() { return ctx.CallerId; },
                Contains: (category, id) => ctx.Contains(category, id),
                NextInt: (minInclusive, maxExclusive) => ctx.NextInt(minInclusive, maxExclusive),
                Log: message => ctx.Log(message),
                get Seed() { return ctx.Seed; },
                get StreamKey() { return ctx.StreamKey; },
                get CallerId() { return ctx.CallerId; }
            });

            // 包装并锁定模块解析器：阻止 Mod 脚本跨 Mod import 或导入内置 puerts/ 运行时模块。
            if (typeof g.__puer_resolve_module_url__ === 'function') {
                const origResolve = g.__puer_resolve_module_url__;
                const guardedResolve = function(specifier, referer) {
                    const resolved = origResolve(specifier, referer);
                    if (typeof referer === 'string' && referer.length > 0 && !referer.startsWith('puerts/')) {
                        const refSlash = referer.indexOf('/');
                        if (refSlash > 0) {
                            const refMod = referer.slice(0, refSlash);
                            if (typeof resolved !== 'string'
                                || resolved.startsWith('puerts/')
                                || !resolved.startsWith(refMod + '/')) {
                                throw new Error('[Sandbox] Cross-mod or runtime import blocked: ' + specifier);
                            }
                        }
                    }
                    return resolved;
                };
                try {
                    Object.defineProperty(g, '__puer_resolve_module_url__', {
                        value: guardedResolve,
                        writable: false,
                        configurable: false,
                        enumerable: false
                    });
                } catch (_) {}
            }
            const lockedHelpers = ['__puer_resolve_module_content__', '__puer_path__'];
            for (let i = 0; i < lockedHelpers.length; i++) {
                const name = lockedHelpers[i];
                if (name in g) {
                    try {
                        Object.defineProperty(g, name, {
                            value: g[name],
                            writable: false,
                            configurable: false,
                            enumerable: false
                        });
                    } catch (_) {}
                }
            }

            // 封堵一切通往 .NET / PuerTS 底层桥接的全局入口（不可写、不可配置）。
            // esm_bootstrap.cjs 已在引导阶段缓存 __loader 闭包，删除这些全局符号不影响模块加载。
            const lockedHelperSet = {
                __puer_resolve_module_url__: true,
                __puer_resolve_module_content__: true,
                __puer_path__: true
            };
            const blockGlobal = (name) => {
                try {
                    Object.defineProperty(g, name, {
                        value: undefined,
                        writable: false,
                        configurable: false,
                        enumerable: false
                    });
                } catch (_) {
                    try { delete g[name]; } catch (_) {}
                }
            };
            const blockedGlobals = [
                'CS',
                'puer',
                'puerts',
                'require',
                'scriptEnv',
                '__tgjsLoadType',
                '__tgjsGetNestedTypes',
                '__tgjsGetGenericMethod',
                '__tgjsEvalScript',
                '__tgjsGetLoader',
                '__puertsGetLastException',
                'createFunction'
            ];
            for (let i = 0; i < blockedGlobals.length; i++) {
                const name = blockedGlobals[i];
                if (name in g) {
                    blockGlobal(name);
                }
            }
            // 动态封堵任何未来版本新增的 __tgjs* / __puer* 桥接全局（保留已锁定的模块解析辅助）。
            const allGlobalNames = Object.getOwnPropertyNames(g);
            for (let i = 0; i < allGlobalNames.length; i++) {
                const name = allGlobalNames[i];
                if ((name.startsWith('__tgjs') || name.startsWith('__puer')) && !lockedHelperSet[name]) {
                    blockGlobal(name);
                }
            }

            // 冻结内建原型，阻断原型污染（各 Mod 拥有独立 ScriptEnv，JSON 不冻结以兼容覆写防御语义）。
            const frozenProtos = [
                Object.prototype,
                Array.prototype,
                String.prototype,
                Number.prototype,
                Boolean.prototype,
                RegExp.prototype,
                Function.prototype,
                Error.prototype,
                TypeError.prototype,
                RangeError.prototype,
                Promise.prototype,
                Map.prototype,
                Set.prototype,
                Date.prototype
            ];
            for (let i = 0; i < frozenProtos.length; i++) {
                try { nativeFreeze(frozenProtos[i]); } catch (_) {}
            }

            return { stringify, wrapContext };
        })()
        """;

    private sealed class ModEnvState(
        ScriptEnv env,
        Func<ScriptObject, string> stringify,
        Func<ScriptContextFacade, object> contextWrapper)
    {
        public ScriptEnv Env { get; } = env;
        public Func<ScriptObject, string> Stringify { get; } = stringify;
        public Func<ScriptContextFacade, object> ContextWrapper { get; } = contextWrapper;
    }

    private readonly IModScriptLogger _logger;
    private readonly ModScriptLoader _loader;
    private readonly Dictionary<(string ModId, string ScriptPath, string Entry), Func<object, object>> _entryCache = [];
    private readonly Dictionary<string, ModEnvState> _envs = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly int _ownerThreadId = Environment.CurrentManagedThreadId;

    private ModEnvState? _standbyEnv;
    private int _invocationDepth;
    private bool _rebuildGate;
    private bool _disposed;
    private bool _disposePending;
    private readonly SynchronizationContext? _ownerContext = SynchronizationContext.Current;
    internal bool HasEnvironment => _envs.Count > 0 || _standbyEnv is not null;

    public ModScriptRuntime(
        ModScriptCatalog catalog,
        IModScriptLogger logger)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        _loader = new ModScriptLoader(catalog);
    }

    public IModScriptLogger Logger => _logger;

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
            if (_disposed || _disposePending)
            {
                return;
            }

            EnsureOwnerThread();
            if (_invocationDepth > 0)
            {
                throw new InvalidOperationException(
                    "Cannot recreate ModScriptRuntime while a JS invocation is active on the current thread.");
            }

            DisposeAllEnvs();
            _loader.InvalidateCache();
            _standbyEnv = CreateSandboxedEnv();
        }
    }

    public void EndRebuild()
    {
        lock (_gate)
        {
            _rebuildGate = false;
        }
    }

    /// <summary>周期性泵送 V8/PuerTS 事件与已终结原生句柄释放（仅创建线程且非执行中有效）。</summary>
    public void Tick()
    {
        lock (_gate)
        {
            if (_disposePending)
            {
                TryFinishDispose();
                return;
            }
            if (_disposed || !HasEnvironment || _invocationDepth > 0
                || Environment.CurrentManagedThreadId != _ownerThreadId)
            {
                return;
            }

            TickEnv();
        }
    }

    public bool TryLoadModule(string modId, string scriptPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modId);
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptPath);

        try
        {
            lock (_gate)
            {
                EnsureOwnerThread();
                var modEnv = EnsureModEnv(modId);
                _invocationDepth++;
                try
                {
                    using var module = modEnv.Env.ExecuteModule(BuildSpecifier(modId, scriptPath));
                }
                finally
                {
                    EndInvocation();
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
                var modEnv = EnsureModEnv(modId);

                _invocationDepth++;
                try
                {
                    var normalizedPath = NormalizeScriptPath(scriptPath);
                    var cacheKey = (modId, normalizedPath, entry);
                    if (!_entryCache.TryGetValue(cacheKey, out var fn))
                    {
                        var specifier = $"{modId}/{normalizedPath}";
                        using var module = modEnv.Env.ExecuteModule(specifier);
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

                    var facade = new ScriptContextFacade(callContext, _logger);
                    var jsContext = modEnv.ContextWrapper(facade);
                    object? rawReturn = null;
                    object? materialized;
                    try
                    {
                        rawReturn = fn(jsContext);
                        materialized = MaterializeReturn(modEnv, rawReturn);
                    }
                    finally
                    {
                        facade.Revoke();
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
                    EndInvocation();
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Log($"Invoke failed: {modId}/{scriptPath}#{entry}: {ex.Message}");
            return new ModScriptInvokeResult { Success = false, Error = ex.Message };
        }
    }

    private void EndInvocation()
    {
        if (--_invocationDepth != 0) return;
        if (_disposePending)
            DisposeOnOwner();
        else
            TickEnv();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (!HasEnvironment)
            {
                _disposed = true;
                return;
            }
            if (Environment.CurrentManagedThreadId == _ownerThreadId)
            {
                DisposeOnOwner();
                return;
            }
            if (_disposePending) return;
            // 不能从工作线程释放 V8。无可用主线程调度器时由下一次 Tick/Dispose 收尾。
            _disposePending = true;
        }
        _ownerContext?.Post(static state => ((ModScriptRuntime)state!).TryFinishDispose(), this);
    }

    private void TryFinishDispose()
    {
        lock (_gate)
        {
            if (_disposePending && Environment.CurrentManagedThreadId == _ownerThreadId)
                DisposeOnOwner();
        }
    }

    private void DisposeOnOwner()
    {
        if (_invocationDepth != 0)
        {
            _disposePending = true;
            return;
        }

        _disposed = true;
        _disposePending = false;
        DisposeAllEnvs();
    }

    private void DisposeAllEnvs()
    {
        _entryCache.Clear();
        var standby = _standbyEnv;
        _standbyEnv = null;
        if (_envs.Count > 0)
        {
            var envsToDispose = _envs.Values.ToArray();
            _envs.Clear();
            foreach (var state in envsToDispose)
            {
                state.Env.Dispose();
            }
        }

        standby?.Env.Dispose();
    }

    private ModEnvState EnsureModEnv(string modId)
    {
        if (_disposed || _disposePending)
        {
            throw new InvalidOperationException("ModScriptRuntime is disposed.");
        }

        if (_envs.TryGetValue(modId, out var existing))
        {
            return existing;
        }

        ModEnvState created;
        if (_standbyEnv is not null)
        {
            created = _standbyEnv;
            _standbyEnv = null;
        }
        else
        {
            created = CreateSandboxedEnv();
        }

        _envs[modId] = created;
        return created;
    }

    private ModEnvState CreateSandboxedEnv()
    {
        var env = new ScriptEnv(new BackendV8(_loader));
        try
        {
            // 先触发一次内置空副作用模块加载，确保 esm_bootstrap.cjs 闭包已缓存 __loader，
            // 随后才能安全移除 globalThis.scriptEnv / __tgjsGetLoader。
            using (env.ExecuteModule("puerts/polyfill.mjs"))
            {
            }

            using var handles = env.Eval<ScriptObject>(SandboxInitScript, "mod_script_sandbox.js")
                ?? throw new InvalidOperationException("Failed to initialize script sandbox.");

            var stringify = handles.Get<Func<ScriptObject, string>>("stringify")
                ?? throw new InvalidOperationException("Failed to capture native JSON.stringify.");
            var wrapper = handles.Get<Func<ScriptContextFacade, object>>("wrapContext")
                ?? throw new InvalidOperationException("Failed to initialize script context wrapper.");

            return new ModEnvState(env, stringify, wrapper);
        }
        catch
        {
            env.Dispose();
            throw;
        }
    }

    private static object? MaterializeReturn(ModEnvState modEnv, object? rawReturn)
    {
        if (rawReturn is not ScriptObject scriptObject)
        {
            return rawReturn;
        }

        var json = modEnv.Stringify(scriptObject);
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
        if (!HasEnvironment)
        {
            return;
        }

        try
        {
            _invocationDepth++;
            try
            {
                foreach (var state in _envs.Values)
                {
                    state.Env.Tick();
                }
                _standbyEnv?.Env.Tick();
            }
            finally
            {
                if (--_invocationDepth == 0 && _disposePending)
                    DisposeOnOwner();
            }
        }
        catch (Exception ex)
        {
            _logger.Log($"ScriptEnv.Tick failed: {ex.Message}");
        }
    }

    private void EnsureOwnerThread()
    {
        if (Environment.CurrentManagedThreadId != _ownerThreadId)
        {
            throw new InvalidOperationException(
                $"ModScriptRuntime 只能在创建它的线程（id={_ownerThreadId}）上调用；"
                + $"当前线程 id={Environment.CurrentManagedThreadId}。PuerTS/V8 isolate 非线程安全。");
        }
    }

    private static string NormalizeScriptPath(string scriptPath) =>
        scriptPath.Replace('\\', '/');

    private static string BuildSpecifier(string modId, string scriptPath) =>
        $"{modId}/{NormalizeScriptPath(scriptPath)}";
}