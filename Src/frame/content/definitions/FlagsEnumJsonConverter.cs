using System.Text.Json;
using System.Text.Json.Serialization;

namespace KemoCard.Frame.Content.Definitions;

/// <summary>
/// 内容 JSON 的枚举名解析：拒绝纯数字写法（<see cref="Enum.TryParse{TEnum}(string?, out TEnum)"/> 会放行
/// 任意未定义整数如 <c>"999"</c>），并要求每个 token 都是已定义成员；位标志枚举可用逗号组合。
/// </summary>
internal static class StrictEnumNames
{
    public static bool IsNumericLike(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        return char.IsDigit(trimmed[0]) || trimmed[0] is '-' or '+';
    }

    public static bool TryParse<TEnum>(string? text, out TEnum value, bool allowCombinedFlags)
        where TEnum : struct, Enum
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parts = text.Trim().Split(',');
        if (parts.Length > 1 && !allowCombinedFlags)
        {
            return false;
        }

        ulong combined = 0;
        var parsedAny = false;
        foreach (var rawPart in parts)
        {
            var part = rawPart.Trim();
            if (part.Length == 0 || IsNumericLike(part))
            {
                return false;
            }

            if (!Enum.TryParse<TEnum>(part, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
            {
                return false;
            }

            try
            {
                combined |= Convert.ToUInt64(parsed);
            }
            catch (OverflowException)
            {
                return false;
            }

            parsedAny = true;
        }

        if (!parsedAny)
        {
            return false;
        }

        value = (TEnum)Enum.ToObject(typeof(TEnum), combined);
        return true;
    }
}

public sealed class FlagsEnumJsonConverter<TEnum> : JsonConverter<TEnum> where TEnum : struct, Enum
{
    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            return ParseOne(reader.GetString());
        }

        if (reader.TokenType == JsonTokenType.StartArray)
        {
            ulong combined = 0;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                if (reader.TokenType != JsonTokenType.String)
                {
                    throw new JsonException($"Flags enum array expects strings for {typeof(TEnum).Name}.");
                }

                combined |= Convert.ToUInt64(ParseOne(reader.GetString()));
            }

            return (TEnum)Enum.ToObject(typeof(TEnum), combined);
        }

        throw new JsonException($"Unexpected token {reader.TokenType} for {typeof(TEnum).Name}.");
    }

    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToString());
    }

    private static TEnum ParseOne(string? name)
    {
        if (!StrictEnumNames.TryParse<TEnum>(name, out var value, allowCombinedFlags: true))
        {
            throw new JsonException($"Unknown {typeof(TEnum).Name} value '{name}'.");
        }

        return value;
    }
}
