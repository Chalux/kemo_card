using KemoCard.Frame.Content;
using System.Text.Json;
using KemoCard.Domain.Content.Definitions;

namespace KemoCard.Domain.Content;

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

    internal static readonly JsonDocumentOptions TableJsonDocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static ModContentBundle Load(DiscoveredModEntry entry) =>
        Load(entry, ContentDataFormat.Json);

    public static ModContentBundle Load(DiscoveredModEntry entry, ContentDataFormat format) =>
        Load(entry, format, null);

    public static ModContentBundle Load(DiscoveredModEntry entry, ContentDataFormat format, IContentModLogger? logger)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var manifest = entry.Manifest;
        var contentRoot = Path.Combine(entry.FolderPath, manifest.ContentRoot);
        try
        {
            var tableDirectory = ResolveTableDirectory(contentRoot, format);
            if (!Directory.Exists(tableDirectory))
            {
                logger?.LogWarning(
                    $"Content mod '{manifest.ModId}' has no tables directory at '{tableDirectory}'; all tables will be empty.");
            }

            var tables = LoadTables(tableDirectory, format);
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

    private static string ResolveTableDirectory(string contentRoot, ContentDataFormat format)
    {
        var tablesRoot = Path.Combine(contentRoot, TablesFolderName);
        return format switch
        {
            ContentDataFormat.Json => Path.Combine(tablesRoot, JsonFolderName),
            ContentDataFormat.Binary => Path.Combine(tablesRoot, BinaryFolderName),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
        };
    }

    private static object LoadTables(string tableDirectory, ContentDataFormat format) =>
        format switch
        {
            ContentDataFormat.Json => LoadJsonTables(tableDirectory),
            ContentDataFormat.Binary => LoadBinaryTables(tableDirectory),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
        };

    private static KemoCard.Config.Json.Tables LoadJsonTables(string tableDir)
    {
        return new KemoCard.Config.Json.Tables(name =>
        {
            var filePath = Path.Combine(tableDir, name + ".json");
            if (!File.Exists(filePath))
            {
                using var emptyDocument = JsonDocument.Parse("[]", TableJsonDocumentOptions);
                return emptyDocument.RootElement.Clone();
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
