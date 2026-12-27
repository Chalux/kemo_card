using KemoCard.Frame.Content;
namespace KemoCard.Domain.Content;

/// <summary>
/// 效果脚本宿主桩。Mod 脚本位于 <c>scripts/</c> 下相对路径（如 <c>effects/strike.ts</c>）。
/// 脚本入口默认 execute，通过 ExecuteScript 效果的 scriptEntry 覆盖。
/// </summary>
public interface IContentEffectScriptHost
{
    bool TryExecute(
        string modId,
        string scriptPath,
        string scriptEntry,
        IReadOnlyDictionary<string, object>? context,
        out IReadOnlyList<Dictionary<string, object>> proposedEffects);

    /// <summary>清空调用计数状态（同种子读档/重开战斗时由宿主调用以保证可复现性）。</summary>
    void ResetCounters() { }
}

public sealed class NullContentEffectScriptHost : IContentEffectScriptHost
{
    public bool TryExecute(
        string modId,
        string scriptPath,
        string scriptEntry,
        IReadOnlyDictionary<string, object>? context,
        out IReadOnlyList<Dictionary<string, object>> proposedEffects)
    {
        proposedEffects = Array.Empty<Dictionary<string, object>>();
        return false;
    }
}