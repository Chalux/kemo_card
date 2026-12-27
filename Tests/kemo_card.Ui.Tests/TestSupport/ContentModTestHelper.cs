namespace KemoCard.Ui.Tests;

using System.Text.Json;
using System.Text.Json.Nodes;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;

internal static class ContentModTestHelper
{
    /// <summary>与 Config/Luban/Defines/schema.xml 中重命名后的字段保持一致。</summary>
    private static readonly Dictionary<string, string> SchemaFieldRenames = new(StringComparer.Ordinal)
    {
        ["params"] = "paramsJson",
        ["default"] = "defaultKey",
    };

    private static readonly HashSet<string> RawJsonFields = new(StringComparer.Ordinal)
    {
        "params",
        "unlock",
        "attributes",
        "baseAttributes",
        "routes",
    };

    private static readonly HashSet<string> NullableListFields = new(StringComparer.Ordinal)
    {
        "skillOverrides",
        "anims",
        "countElementAny",
        "countRaceAny",
    };

    private static readonly JsonDocumentOptions SnippetDocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private static readonly JsonSerializerOptions TableJsonWriteOptions = new()
    {
        WriteIndented = true,
    };

    public static string CreateModFolder(
        string root,
        string folderName,
        string modId,
        int loadOrder = 0,
        string[]? required = null,
        string version = "1.0.0")
    {
        var dir = Path.Combine(root, folderName);
        Directory.CreateDirectory(Path.Combine(dir, "content", "tables", "json"));
        Directory.CreateDirectory(Path.Combine(dir, "content", "translations"));
        var requiredJson = required is { Length: > 0 }
            ? string.Join(", ", required.Select(static r => $"\"{r}\""))
            : "";
        var manifest = $$"""
		{
		  "modId": "{{modId}}",
		  "displayName": "{{modId}}",
		  "version": "{{version}}",
		  "loadOrder": {{loadOrder}},
		  "dependencies": { "required": [{{requiredJson}}], "optional": [] },
		  "contentRoot": "content"
		}
		""";
        File.WriteAllText(Path.Combine(dir, "mod.json"), manifest);
        return dir;
    }

    public static void AddCharacter(string modDir, string characterId, string json = "{}") =>
        WriteDefinition<CharacterDto>(modDir, "tbcharacter", characterId, json);

    public static void AddEnemy(string modDir, string enemyId, string json = "{}") =>
        WriteDefinition<EnemyDto>(modDir, "tbenemy", enemyId, json);

    public static void AddBattle(string modDir, string battleId, string json = "{}") =>
        WriteDefinition<BattleDto>(modDir, "tbbattle", battleId, json);

    public static void AddEvent(string modDir, string eventId, string json = "{}") =>
        WriteDefinition<EventDto>(modDir, "tbevent", eventId, json);

    public static void AddItem(string modDir, string itemId, string json = "{}") =>
        WriteDefinition<ItemDto>(modDir, "tbitem", itemId, json);

    public static void AddCard(string modDir, string cardId, string json = "{}") =>
        WriteDefinition<CardDto>(modDir, "tbcard", cardId, json);

    public static void AddSkill(string modDir, string skillId, string json = "{}") =>
        WriteDefinition<SkillDto>(modDir, "tbskill", skillId, json);

    public static void AddEffect(string modDir, string effectId, string json = "{}") =>
        WriteDefinition<EffectDto>(modDir, "tbeffect", effectId, json);

    public static void AddBuff(string modDir, string buffId, string json = "{}") =>
        WriteDefinition<BuffDto>(modDir, "tbbuff", buffId, json);

    public static void AddSkillAction(string modDir, string actionId, string json = "{}") =>
        WriteDefinition<SkillActionDto>(modDir, "tbskillaction", actionId, json);

    public static void AddAttribute(string modDir, string attributeId, string json = "{}") =>
        WriteDefinition<AttributeDefDto>(modDir, "tbattribute", attributeId, json);

    public static void AddGameplayEffect(string modDir, string gameplayEffectId, string json = "{}") =>
        WriteDefinition<GameplayEffectDefDto>(modDir, "tbgameplayeffect", gameplayEffectId, json);

    public static void AddGameplayTag(string modDir, string gameplayTagId, string json = "{}") =>
        WriteDefinition<GameplayTagDefDto>(modDir, "tbgameplaytag", gameplayTagId, json);

    public static void AddStory(string modDir, string storyId, string json = "{}") =>
        WriteDefinition<StoryDto>(modDir, "tbstory", storyId, json);

    /// <summary>从磁盘扫描并加载指定 mod 的 bundle（复用 ContentModLoader 加载路径）。</summary>
    public static ModContentBundle CreateBundleFromFolder(string root, string modId)
    {
        var discovery = new ContentModDiscovery();
        var scan = discovery.Scan(root);
        var entry = scan.ValidMods.First(m => m.Manifest.ModId == modId);
        return ContentModLoader.Load(entry);
    }

    public static void AddScript(string modDir, string relativePath, string jsSource)
    {
        var path = Path.Combine(modDir, "scripts", relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, jsSource);
    }

    public static ModContentBundle EmptyBundle(string modId) => new(modId, ModDefinitionsBundle.Empty);

    public static ModContentBundle Bundle(string modId, ModDefinitionsBundle definitions) =>
        new(modId, definitions);

    private static void WriteDefinition<TDto>(string modDir, string tableName, string id, string json)
        where TDto : class
    {
        var root = JsonNode.Parse(json, documentOptions: SnippetDocumentOptions) as JsonObject
            ?? throw new JsonException($"Definition '{id}' must be a JSON object.");
        root["id"] = id;
        var dto = root.Deserialize<TDto>(ContentDefinitionJson.Options)
            ?? throw new JsonException($"Failed to deserialize definition '{id}'.");

        var record = JsonSerializer.SerializeToNode(dto, ContentDefinitionJson.Options) as JsonObject
            ?? throw new JsonException($"Failed to serialize definition '{id}'.");
        var normalized = NormalizeToTableSchema(record) as JsonObject
            ?? throw new JsonException($"Failed to normalize definition '{id}'.");

        var dir = Path.Combine(modDir, "content", "tables", "json");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, tableName + ".json");
        var array = File.Exists(path)
            ? JsonNode.Parse(File.ReadAllText(path)) as JsonArray ?? new JsonArray()
            : new JsonArray();
        for (var i = array.Count - 1; i >= 0; i--)
        {
            if (array[i] is JsonObject existing &&
                string.Equals(existing["id"]?.GetValue<string>(), id, StringComparison.Ordinal))
            {
                array.RemoveAt(i);
            }
        }

        array.Add(normalized);
        File.WriteAllText(path, array.ToJsonString(TableJsonWriteOptions));
    }

    /// <summary>
    /// 把 DTO 序列化结果改写成 Luban 表数据形状：保留字改名字段、字典/任意 JSON 字段转成 JSON 文本、
    /// 可空列表用空数组占位（Luban 容器不可空）。
    /// </summary>
    private static JsonNode? NormalizeToTableSchema(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
            {
                var result = new JsonObject();
                foreach (var (key, value) in obj.ToList())
                {
                    var schemaKey = SchemaFieldRenames.TryGetValue(key, out var renamed) ? renamed : key;
                    if (RawJsonFields.Contains(key))
                    {
                        result[schemaKey] = value is JsonObject or JsonArray
                            ? JsonValue.Create(value.ToJsonString())
                            : value?.DeepClone();
                    }
                    else if (value is null && NullableListFields.Contains(key))
                    {
                        result[schemaKey] = new JsonArray();
                    }
                    else
                    {
                        result[schemaKey] = NormalizeToTableSchema(value);
                    }
                }

                return result;
            }
            case JsonArray array:
            {
                var result = new JsonArray();
                foreach (var item in array)
                {
                    result.Add(NormalizeToTableSchema(item));
                }

                return result;
            }
            default:
                return node?.DeepClone();
        }
    }
}
