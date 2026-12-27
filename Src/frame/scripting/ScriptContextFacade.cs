namespace KemoCard.Frame.Scripting;

public sealed class ScriptContextFacade
{
    private ScriptCallContext? _call;
    private readonly HostRng _rng;
    private readonly IModScriptLogger _logger;
    private string? _integerFieldsJson;
    private bool _integerFieldsJsonCached;
    private volatile bool _revoked;

    public ScriptContextFacade(ScriptCallContext call, IModScriptLogger logger)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(logger);
        _call = call;
        _rng = new HostRng(call.Seed, call.StreamKey);
        _logger = logger;
    }

    public int Seed => RequireActive().Seed;

    public string StreamKey => RequireActive().StreamKey;

    public string? IntegerFieldsJson
    {
        get
        {
            var call = RequireActive();
            if (_integerFieldsJsonCached)
            {
                return _integerFieldsJson;
            }

            _integerFieldsJson = call.IntegerFieldsJson
                ?? (call.IntegerFields is { } fields ? System.Text.Json.JsonSerializer.Serialize(fields) : null);
            _integerFieldsJsonCached = true;
            return _integerFieldsJson;
        }
    }

    public string? CallerId => RequireActive().CallerId;

    public bool Contains(string category, string id)
    {
        var call = RequireActive();
        if (string.IsNullOrWhiteSpace(category) || string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        return call.Registry.Contains(category, id);
    }

    public int NextInt(int minInclusive, int maxExclusive)
    {
        RequireActive();
        return _rng.NextInt(minInclusive, maxExclusive);
    }

    public void Log(string message)
    {
        RequireActive();
        _logger.Log(message ?? string.Empty);
    }

    /// <summary>
    /// 撤销本次调用上下文：阻止脚本把 <c>ctx</c> 缓存在模块全局后越权调用或钉住宿主引用。
    /// </summary>
    internal void Revoke()
    {
        _revoked = true;
        _call = null;
        _integerFieldsJson = null;
        _integerFieldsJsonCached = false;
    }

    private ScriptCallContext RequireActive()
    {
        var call = _call;
        if (_revoked || call is null)
        {
            throw new ObjectDisposedException(nameof(ScriptContextFacade), "Script call context has been revoked.");
        }

        return call;
    }
}