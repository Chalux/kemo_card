using System.Text.Json;
using KemoCard.Mod.Combat;

namespace KemoCard.Mod.Run;

public sealed class PlayerRunState
{
    public CharacterInstance? ActiveCharacter { get; private set; }
    public List<RunModifierDto> Modifiers { get; } = [];
    public Dictionary<string, object> EventFlags { get; } = new(StringComparer.Ordinal);

    public void SetActiveCharacter(CharacterInstance? character)
    {
        ActiveCharacter = character;
    }

    public void AddModifier(RunModifierDto modifier)
    {
        ArgumentNullException.ThrowIfNull(modifier);
        Modifiers.Add(modifier);
    }

    public void SetEventFlag(string key, object value)
    {
        EventFlags[key] = value;
    }

    public T? GetEventFlag<T>(string key)
    {
        if (!EventFlags.TryGetValue(key, out var value))
            return default;

        if (value is T typed)
            return typed;

        // 存档反序列化后的 object 值统一为 JsonElement（bool / 数字 / 字符串 / 数组）。
        if (value is JsonElement element)
        {
            if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                return default;

            try
            {
                return JsonSerializer.Deserialize<T>(element.GetRawText());
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                return default;
            }
        }

        return default;
    }

    public PlayerRunStateDto ToDto()
    {
        return new PlayerRunStateDto
        {
            ActiveCharacterIndex = null,
            Modifiers = [.. Modifiers],
            EventFlags = new Dictionary<string, object>(EventFlags, StringComparer.Ordinal),
        };
    }
}