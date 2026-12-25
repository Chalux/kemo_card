using KemoCard.Frame.Content;

namespace KemoCard.Frame.Scripting;

public sealed class ScriptContextFacade
{
    private readonly ScriptCallContext _call;
    private readonly HostRng _rng;
    private readonly IModScriptLogger _logger;

    public ScriptContextFacade(ScriptCallContext call, IModScriptLogger logger)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(logger);
        _call = call;
        _rng = new HostRng(call.RunSeed, call.StreamKey);
        _logger = logger;
    }

    public int RunSeed => _call.RunSeed;

    public string StreamKey => _call.StreamKey;

    public int Layer => _call.Layer;

    public string? CallerId => _call.CallerId;

    public bool Contains(string category, string id)
    {
        if (string.IsNullOrWhiteSpace(category) || string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        // Enum.TryParse 也接受数字字符串（如 "999"），必须用 Enum.IsDefined 拒绝未定义枚举值。
        if (!Enum.TryParse<EContentCategory>(category.Trim(), ignoreCase: true, out var contentCategory)
            || !Enum.IsDefined(contentCategory))
        {
            return false;
        }

        return _call.Registry.Contains(contentCategory, id);
    }

    public int NextInt(int minInclusive, int maxExclusive) =>
        _rng.NextInt(minInclusive, maxExclusive);

    public void Log(string message) => _logger.Log(message ?? string.Empty);
}
