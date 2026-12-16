using System.Text.Json;
using KemoCard.Frame.Content.Definitions;

namespace KemoCard.Frame.Content;

/// <summary>
/// 读取内容 Mod 的 Luban 导出表（<c>content/tables/json</c> 或 <c>content/tables/bin</c>）。
/// 源配置是 <c>Config/Luban/Data/*.xlsx</c>，由 Luban 生成表数据与强类型读取代码。
/// 开发构建读 JSON 便于 debug，打包构建读二进制。
/// </summary>
public sealed class ContentModLoader
{
    private const string TablesFolderName = "tables";
    private const string JsonFolderName = "json";
    private const string BinaryFolderName = "bin";

    private static readonly JsonDocumentOptions TableJsonDocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static ModContentBundle Load(DiscoveredModEntry entry) =>
        Load(entry, ContentDataFormat.Json);

    public static ModContentBundle Load(DiscoveredModEntry entry, ContentDataFormat format)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var manifest = entry.Manifest;
        var contentRoot = Path.Combine(entry.FolderPath, manifest.ContentRoot);
        try
        {
            var tables = LoadTables(contentRoot, format);
            var definitions = new ModDefinitionsBundle(
                LubanTableConverter.ConvertTable<CharacterDto>(tables, "TbCharacter"),
                LubanTableConverter.ConvertTable<EnemyDto>(tables, "TbEnemy"),
                LubanTableConverter.ConvertTable<BattleDto>(tables, "TbBattle"),
                LubanTableConverter.ConvertTable<EventDto>(tables, "TbEvent"),
                LubanTableConverter.ConvertTable<ItemDto>(tables, "TbItem"),
                LubanTableConverter.ConvertTable<CardDto>(tables, "TbCard"),
                LubanTableConverter.ConvertTable<SkillDto>(tables, "TbSkill"),
                LubanTableConverter.ConvertTable<BuffDto>(tables, "TbBuff"),
                LubanTableConverter.ConvertTable<EffectDto>(tables, "TbEffect"),
                LubanTableConverter.ConvertTable<AttributeDefDto>(tables, "TbAttribute"),
                LubanTableConverter.ConvertTable<GameplayEffectDefDto>(tables, "TbGameplayEffect"),
                LubanTableConverter.ConvertTable<GameplayTagDefDto>(tables, "TbGameplayTag"),
                LubanTableConverter.ConvertTable<SkillActionDto>(tables, "TbSkillAction"),
                LubanTableConverter.ConvertTable<StoryDto>(tables, "TbStory"),
                LubanTableConverter.ConvertTable<OrbTypeDto>(tables, "TbOrbType"));

            return new ModContentBundle(manifest.ModId, definitions);
        }
        catch (Exception ex) when (ex is not ContentModLoadException)
        {
            throw new ContentModLoadException(manifest.ModId, ex.Message, ex);
        }
    }

    private static object LoadTables(string contentRoot, ContentDataFormat format)
    {
        var tablesRoot = Path.Combine(contentRoot, TablesFolderName);
        return format switch
        {
            ContentDataFormat.Json => LoadJsonTables(Path.Combine(tablesRoot, JsonFolderName)),
            ContentDataFormat.Binary => LoadBinaryTables(Path.Combine(tablesRoot, BinaryFolderName)),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
        };
    }

    private static KemoCard.Config.Json.Tables LoadJsonTables(string tableDir)
    {
        return new KemoCard.Config.Json.Tables(name =>
        {
            var filePath = Path.Combine(tableDir, name + ".json");
            if (!File.Exists(filePath))
            {
                return JsonDocument.Parse("[]").RootElement.Clone();
            }

            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(filePath), TableJsonDocumentOptions);
                return document.RootElement.Clone();
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"content table '{filePath}' is invalid: {ex.Message}", ex);
            }
        });
    }

    private static KemoCard.Config.Bin.Tables LoadBinaryTables(string tableDir)
    {
        return new KemoCard.Config.Bin.Tables(name =>
        {
            var filePath = Path.Combine(tableDir, name + ".bytes");
            if (!File.Exists(filePath))
            {
                // map 表二进制格式以元素个数（varint）开头，0 即空表。
                return new Luban.ByteBuf(new byte[] { 0 });
            }

            try
            {
                return new Luban.ByteBuf(File.ReadAllBytes(filePath));
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"content table '{filePath}' is invalid: {ex.Message}", ex);
            }
        });
    }
}
