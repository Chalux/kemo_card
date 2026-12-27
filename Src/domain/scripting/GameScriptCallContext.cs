using System.Globalization;
using KemoCard.Frame.Scripting;

namespace KemoCard.Domain.Scripting;

/// <summary>保持现有游戏脚本的大小写别名，框架仅提供通用种子与随机流。</summary>
public sealed class GameScriptCallContext : ScriptCallContext
{
    private IReadOnlyDictionary<string, int>? _integerFields;
    private string? _integerFieldsJson;

    public int Layer { get; init; }

    public override IReadOnlyDictionary<string, int> IntegerFields =>
        _integerFields ??= new Dictionary<string, int>
        {
            ["layer"] = Layer,
            ["Layer"] = Layer,
            ["runSeed"] = Seed,
            ["RunSeed"] = Seed,
        };

    public override string IntegerFieldsJson =>
        _integerFieldsJson ??= string.Create(
            CultureInfo.InvariantCulture,
            $$"""{"layer":{{Layer}},"Layer":{{Layer}},"runSeed":{{Seed}},"RunSeed":{{Seed}}}""");
}