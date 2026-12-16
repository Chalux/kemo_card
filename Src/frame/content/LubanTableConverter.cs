using System.Collections;
using System.Reflection;
using System.Text.Json;
using KemoCard.Frame.Content.Definitions;

namespace KemoCard.Frame.Content;

/// <summary>
/// 把 Luban 生成的表记录（JSON/Binary 两套生成命名空间形状一致）转成运行时 DTO。
/// 生成的 Bean 字段名是 PascalCase；这里反射展开为与旧内容 JSON 一致的小驼峰属性，
/// 再交给 <see cref="ContentDefinitionJson.Options"/> 反序列化，保证 DTO 默认值与枚举语义不变。
/// </summary>
internal static class LubanTableConverter
{
    /// <summary>表格中以 JSON 文本保存的字段；展开时还原为 JSON 值而非字符串。</summary>
    private static readonly HashSet<string> RawJsonFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "params",
        "unlock",
        "attributes",
        "baseAttributes",
        "routes",
    };

    /// <summary>Luban/C# 保留字改名后的字段 → 原 DTO JSON 字段名。</summary>
    private static readonly Dictionary<string, string> RenamedFields = new(StringComparer.OrdinalIgnoreCase)
    {
        ["paramsJson"] = "params",
        ["defaultKey"] = "default",
    };

    private static readonly Dictionary<Type, FieldInfo[]> FieldCache = new();

    public static Dictionary<string, TDto> ConvertTable<TDto>(object tables, string tablePropertyName)
    {
        var tableObject = tables.GetType().GetProperty(tablePropertyName)?.GetValue(tables)
            ?? throw new MissingMemberException(tables.GetType().FullName, tablePropertyName);
        if (tableObject.GetType().GetProperty("DataList")?.GetValue(tableObject) is not IEnumerable records)
        {
            throw new InvalidOperationException($"Luban table '{tablePropertyName}' does not expose DataList.");
        }

        var recordList = new List<object>();
        foreach (var record in records)
        {
            if (record is not null)
            {
                recordList.Add(record);
            }
        }

        var result = new Dictionary<string, TDto>(StringComparer.Ordinal);
        if (recordList.Count == 0)
        {
            return result;
        }

        var ids = new List<string>(recordList.Count);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            foreach (var record in recordList)
            {
                ids.Add(ReadId(record));
                WriteBean(writer, record);
            }

            writer.WriteEndArray();
        }

        var dtos = JsonSerializer.Deserialize<List<TDto>>(stream.ToArray(), ContentDefinitionJson.Options)
            ?? throw new JsonException($"Failed to convert Luban table '{tablePropertyName}'.");
        for (var i = 0; i < recordList.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(ids[i]))
            {
                throw new JsonException($"Luban table '{tablePropertyName}' contains a row with empty id.");
            }

            result[ids[i]] = dtos[i];
        }

        return result;
    }

    private static string ReadId(object record)
    {
        var idField = record.GetType().GetField("Id", BindingFlags.Instance | BindingFlags.Public);
        return idField?.GetValue(record) as string ?? string.Empty;
    }

    private static FieldInfo[] GetFields(Type type)
    {
        if (!FieldCache.TryGetValue(type, out var fields))
        {
            fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public)
                .OrderBy(static f => f.MetadataToken)
                .ToArray();
            FieldCache[type] = fields;
        }

        return fields;
    }

    private static string MapFieldName(string generatedFieldName)
    {
        var camel = char.ToLowerInvariant(generatedFieldName[0]) + generatedFieldName[1..];
        return RenamedFields.TryGetValue(camel, out var original) ? original : camel;
    }

    private static void WriteBean(Utf8JsonWriter writer, object bean)
    {
        writer.WriteStartObject();
        foreach (var field in GetFields(bean.GetType()))
        {
            var value = field.GetValue(bean);
            if (value is null)
            {
                continue;
            }

            var name = MapFieldName(field.Name);
            if (RawJsonFields.Contains(name))
            {
                if (value is not string json || string.IsNullOrWhiteSpace(json))
                {
                    continue;
                }

                writer.WritePropertyName(name);
                using var document = JsonDocument.Parse(json);
                document.RootElement.WriteTo(writer);
                continue;
            }

            writer.WritePropertyName(name);
            WriteValue(writer, value);
        }

        writer.WriteEndObject();
    }

    private static void WriteValue(Utf8JsonWriter writer, object value)
    {
        switch (value)
        {
            case string s:
                writer.WriteStringValue(s);
                return;
            case bool b:
                writer.WriteBooleanValue(b);
                return;
            case int i:
                writer.WriteNumberValue(i);
                return;
            case long l:
                writer.WriteNumberValue(l);
                return;
            case float f:
                writer.WriteNumberValue(f);
                return;
            case double d:
                writer.WriteNumberValue(d);
                return;
            case Enum e:
                writer.WriteStringValue(e.ToString());
                return;
            case IDictionary dictionary:
                writer.WriteStartObject();
                foreach (DictionaryEntry entry in dictionary)
                {
                    writer.WritePropertyName(Convert.ToString(entry.Key) ?? string.Empty);
                    if (entry.Value is null)
                    {
                        writer.WriteNullValue();
                    }
                    else
                    {
                        WriteValue(writer, entry.Value);
                    }
                }

                writer.WriteEndObject();
                return;
            case IEnumerable enumerable:
                writer.WriteStartArray();
                foreach (var item in enumerable)
                {
                    if (item is null)
                    {
                        writer.WriteNullValue();
                    }
                    else
                    {
                        WriteValue(writer, item);
                    }
                }

                writer.WriteEndArray();
                return;
            default:
                WriteBean(writer, value);
                return;
        }
    }
}
