using System.Globalization;
using KemoCard.Frame.Content;

namespace KemoCard.Frame.Scripting;

public sealed class PuertsContentEffectScriptHost : IContentEffectScriptHost
{
    /// <summary>
    /// 这些上下文字段不含调用序号，但能区分同一脚本的不同触发位置（回合 / 波次 / 来源），
    /// 纳入 StreamKey 后即使重建宿主也能稳定区分。
    /// </summary>
    private static readonly string[] StreamDiscriminatorKeys =
        ["layer", "turn", "round", "step", "ring", "sourceSide", "sourceIndex", "callerId", "effectId", "eventId"];

    private readonly ModScriptRuntime _runtime;
    private readonly GameDefinitionRegistry _registry;
    private readonly object _counterGate = new();
    private readonly Dictionary<(string ModId, string ScriptPath, string Entry, string RunIdentity), int>
        _invocationCounters = [];
    private int _lastRunSeed;
    private bool _hasRunSeed;

    public PuertsContentEffectScriptHost(ModScriptRuntime runtime, GameDefinitionRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(registry);
        _runtime = runtime;
        _registry = registry;
    }

    public bool TryExecute(
        string modId,
        string scriptPath,
        string scriptEntry,
        IReadOnlyDictionary<string, object>? context,
        out IReadOnlyList<Dictionary<string, object>> proposedEffects)
    {
        proposedEffects = Array.Empty<Dictionary<string, object>>();
        var entry = string.IsNullOrWhiteSpace(scriptEntry) ? "execute" : scriptEntry;
        var runSeed = ExtractInt(context, "runSeed", 0);
        var runIdentity = BuildRunIdentity(context, runSeed);
        var invocation = NextInvocation(runSeed, runIdentity, modId, scriptPath, entry);
        var call = new ScriptCallContext
        {
            RunSeed = runSeed,
            // 同一局内重复触发同一效果脚本时，调用序号（及上下文字段）必须进入流键，
            // 否则每次 Invoke 都 new 出相同种子的 HostRng，随机序列完全重复。
            StreamKey = $"effect:{modId}:{scriptPath}:{entry}:{runIdentity}:{invocation}",
            Registry = _registry,
            Layer = ExtractInt(context, "layer", 0),
            CallerId = ExtractString(context, "callerId")
                ?? ExtractString(context, "effectId")
                ?? ExtractString(context, "eventId"),
        };

        var result = _runtime.Invoke(modId, scriptPath, entry, call);
        if (!result.Success)
        {
            return false;
        }

        if (!ModScriptResultParser.TryParseProposedEffects(result.RawReturn, out proposedEffects, out var parseError))
        {
            _runtime.Logger.Log($"Effect script parse failed: {modId}/{scriptPath}#{entry}: {parseError}");
            return false;
        }

        return true;
    }

    private int NextInvocation(int runSeed, string runIdentity, string modId, string scriptPath, string entry)
    {
        // 每个 RunIdentity 独立计数：同一脚本被不同来源/回合交错触发时不能互相重置序号；
        // runSeed 变化（新一局/读档切换）时清理旧局计数，避免进程历史污染新局。
        var key = (modId, scriptPath, entry, runIdentity);
        lock (_counterGate)
        {
            if (!_hasRunSeed || _lastRunSeed != runSeed)
            {
                _invocationCounters.Clear();
                _lastRunSeed = runSeed;
                _hasRunSeed = true;
            }

            var next = _invocationCounters.TryGetValue(key, out var count) ? count + 1 : 1;
            _invocationCounters[key] = next;
            return next;
        }
    }

    private static string BuildRunIdentity(IReadOnlyDictionary<string, object>? context, int runSeed)
    {
        var parts = new List<string> { runSeed.ToString(CultureInfo.InvariantCulture) };
        var runId = ExtractString(context, "runId");
        if (!string.IsNullOrWhiteSpace(runId))
        {
            parts.Add(runId);
        }

        foreach (var key in StreamDiscriminatorKeys)
        {
            var value = ExtractString(context, key);
            if (!string.IsNullOrWhiteSpace(value))
            {
                parts.Add($"{key}={value}");
            }
        }

        return string.Join(':', parts);
    }

    private static int ExtractInt(IReadOnlyDictionary<string, object>? context, string key, int fallback)
    {
        if (context is null || !context.TryGetValue(key, out var value) || value is null)
        {
            return fallback;
        }

        return ContentParameters.TryInt(value, out var parsed) ? parsed : fallback;
    }

    private static string? ExtractString(IReadOnlyDictionary<string, object>? context, string key)
    {
        if (context is null || !context.TryGetValue(key, out var value) || value is null)
        {
            return null;
        }

        return value as string ?? Convert.ToString(value, CultureInfo.InvariantCulture);
    }
}
