using System.Globalization;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Content.Keywords;

namespace KemoCard.Mod.Global.Glossary;

/// <summary>图鉴“名词”标签页分类。</summary>
public enum ETermCategory
{
    All = 0,
    CombatBasics = 1,
    CardAndCost = 2,
    MarbleAndCSkill = 3,
    Orb = 4,
    Status = 5,
}

/// <summary>
/// 图鉴“名词”标签页单条数据（纯数据结构，不依赖 Godot，供界面与单测共用）。
/// </summary>
public sealed record TermCodexEntry(
    string Id,
    ETermCategory Category,
    string TitleKey,
    string DescKey,
    IReadOnlyList<object>? DescArgs,
    string SourceKey,
    string? SourceDetail,
    IReadOnlyList<string> RelatedTermIds,
    IReadOnlyList<string> RelatedEntityTitleKeys);

/// <summary>
/// 图鉴“名词”页签装配器：统一收集系统词条（<see cref="KeywordCatalog"/>）与充能球，
/// 并构建悬停 Tip（含释义、来源与关联内容）。
/// </summary>
public static class TermCodexBuilder
{
    public const int PageSize = 12;

    public const string SourceCoreKey = "UI_TERM_SOURCE_CORE";
    public const string SourceOrbKey = "UI_TERM_SOURCE_ORB";

    private static readonly Dictionary<string, (ETermCategory Category, string[] Related)> KeywordCategoryMap =
        new(StringComparer.Ordinal)
        {
            ["shared_hp"] = (ETermCategory.CombatBasics, ["character_passive", "seal"]),
            ["character_passive"] = (ETermCategory.CombatBasics, ["shared_hp"]),
            ["seal"] = (ETermCategory.CombatBasics, ["action_count", "shared_hp", "normal_attack"]),
            ["action_count"] = (ETermCategory.CombatBasics, ["seal"]),
            ["domain"] = (ETermCategory.CombatBasics, ["character_passive"]),
            ["sacrifice"] = (ETermCategory.CombatBasics, ["shared_hp", "devour_life"]),
            ["devour_life"] = (ETermCategory.CombatBasics, ["shared_hp", "sacrifice"]),

            ["crescendo"] = (ETermCategory.CardAndCost, ["decrescendo"]),
            ["decrescendo"] = (ETermCategory.CardAndCost, ["crescendo"]),
            ["blessing"] = (ETermCategory.CardAndCost, []),
            ["lightweight"] = (ETermCategory.CardAndCost, []),
            ["elation"] = (ETermCategory.CardAndCost, []),
            ["mirror"] = (ETermCategory.CardAndCost, []),
            ["leap"] = (ETermCategory.CardAndCost, []),

            ["normal_attack"] = (ETermCategory.MarbleAndCSkill, ["follow_up", "c_skill", "destruction"]),
            ["follow_up"] = (ETermCategory.MarbleAndCSkill, ["normal_attack"]),
            ["c_skill"] = (ETermCategory.MarbleAndCSkill, ["normal_attack", "bomb"]),
            ["bomb"] = (ETermCategory.MarbleAndCSkill, ["laser", "chain_link", "c_skill"]),
            ["laser"] = (ETermCategory.MarbleAndCSkill, ["bomb", "chain_link"]),
            ["chain_link"] = (ETermCategory.MarbleAndCSkill, ["bomb", "charge_peg"]),
            ["destruction"] = (ETermCategory.MarbleAndCSkill, ["normal_attack", "c_skill", "bomb"]),
            ["charge_peg"] = (ETermCategory.MarbleAndCSkill, ["chain_link", "orb"]),
            ["non_special"] = (ETermCategory.MarbleAndCSkill, ["charge_peg"]),
            ["void"] = (ETermCategory.MarbleAndCSkill, ["normal_attack", "peg_growth", "tide", "ghost"]),
            ["ghost"] = (ETermCategory.MarbleAndCSkill, ["void", "normal_attack", "tide"]),
            ["tide"] = (ETermCategory.MarbleAndCSkill, ["normal_attack", "bomb", "void"]),
            ["peg_spawn"] = (ETermCategory.MarbleAndCSkill, ["peg_growth", "bomb"]),
            ["absorb_pegs"] = (ETermCategory.MarbleAndCSkill, ["charge_peg", "peg_growth"]),
            ["peg_growth"] = (ETermCategory.MarbleAndCSkill, ["peg_spawn", "normal_attack"]),
            ["synergy"] = (ETermCategory.MarbleAndCSkill, ["normal_attack"]),
            ["overdrive_destruction"] = (ETermCategory.MarbleAndCSkill, ["c_skill", "destruction"]),

            ["orb"] = (ETermCategory.Orb, ["orb_element", "eternal"]),
            ["orb_element"] = (ETermCategory.Orb, ["orb"]),
            ["eternal"] = (ETermCategory.Orb, ["orb", "orb_element"]),
            ["starburst"] = (ETermCategory.Orb, ["orb", "orb_element"]),

            ["dot"] = (ETermCategory.Status, ["burn", "poison"]),
            ["burn"] = (ETermCategory.Status, ["dot"]),
            ["poison"] = (ETermCategory.Status, ["dot"]),
            ["virus"] = (ETermCategory.Status, ["dot"]),
            ["mark"] = (ETermCategory.Status, ["normal_attack"]),
            ["glacial_dragon_might"] = (ETermCategory.Status, ["normal_attack"]),
            ["crimson_pact"] = (ETermCategory.Status, ["shared_hp"]),
            ["calamity_erosion"] = (ETermCategory.Status, ["dot"]),
            ["primordial_dragon_blood"] = (ETermCategory.Status, ["shared_hp"]),
            ["dragon_scale_armor"] = (ETermCategory.Status, ["shared_hp"]),
            ["terminus"] = (ETermCategory.Status, ["dot", "orb"]),
            ["magazine"] = (ETermCategory.Status, []),
        };

    public static string GetCategoryLocaleKey(ETermCategory category) => category switch
    {
        ETermCategory.All => "UI_TERM_CATEGORY_ALL",
        ETermCategory.CombatBasics => "UI_TERM_CATEGORY_COMBAT",
        ETermCategory.CardAndCost => "UI_TERM_CATEGORY_CARD_COST",
        ETermCategory.MarbleAndCSkill => "UI_TERM_CATEGORY_MARBLE",
        ETermCategory.Orb => "UI_TERM_CATEGORY_ORB",
        ETermCategory.Status => "UI_TERM_CATEGORY_STATUS",
        _ => category.ToString(),
    };

    /// <summary>收集全部专有名词条目（关键词词典 + 充能球）。</summary>
    public static IReadOnlyList<TermCodexEntry> Build(
        GameDefinitionStore store,
        KeywordCatalog? catalog = null,
        Func<string, string>? translate = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        var keywords = catalog ?? KeywordCatalog.Shared;
        var entries = new List<TermCodexEntry>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        // 1. 关键词词典
        foreach (var kw in keywords.Entries)
        {
            var (category, mappedRelated) = KeywordCategoryMap.TryGetValue(kw.Id, out var meta)
                ? meta
                : (ETermCategory.CombatBasics, []);
            // 词条正文里的 [url=kw:...] 只存在于翻译后的文本，翻译键本身不含引用。
            var descText = translate is null ? kw.DescKey : translate(kw.DescKey);
            var related = MergeRelated(kw.Id, mappedRelated, ExtractKeywordRefs(descText));
            entries.Add(new TermCodexEntry(
                kw.Id,
                category,
                kw.TitleKey,
                kw.DescKey,
                DescArgs: null,
                SourceKey: SourceCoreKey,
                SourceDetail: null,
                RelatedTermIds: related,
                RelatedEntityTitleKeys: []));
            seenIds.Add(kw.Id);
        }

        // 2. 充能球类型
        foreach (var orb in store.OrbTypes.Values.OrderBy(o => o.Id, StringComparer.Ordinal))
        {
            var id = $"orb:{orb.Id}";
            if (!seenIds.Add(id))
                continue;

            entries.Add(new TermCodexEntry(
                id,
                ETermCategory.Orb,
                string.IsNullOrWhiteSpace(orb.DisplayNameId) ? orb.Id : orb.DisplayNameId,
                GlossaryBuilder.ResolveOrbBodyKey(orb),
                GlossaryBuilder.ResolveOrbBodyArgs(orb),
                SourceKey: SourceOrbKey,
                SourceDetail: orb.Id,
                RelatedTermIds: orb.IsEternal ? ["orb", "eternal"] : ["orb", "orb_element"],
                RelatedEntityTitleKeys: []));
        }

        return entries;
    }

    public static IReadOnlyList<TermCodexEntry> Filter(
        IReadOnlyList<TermCodexEntry> entries,
        ETermCategory category,
        string? textFilter,
        Func<string, string> translate)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(translate);

        var query = textFilter?.Trim() ?? string.Empty;
        var filtered = new List<TermCodexEntry>(entries.Count);
        foreach (var entry in entries)
        {
            if (category != ETermCategory.All && entry.Category != category)
                continue;

            if (query.Length > 0)
            {
                var title = translate(entry.TitleKey);
                var desc = FormatDesc(entry, translate);
                var source = FormatSource(entry, translate);
                if (!title.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !desc.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !source.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
            }

            filtered.Add(entry);
        }

        return filtered;
    }

    public static int TotalPages(int totalCount, int pageSize = PageSize)
    {
        if (totalCount <= 0)
            return 1;
        var size = Math.Max(1, pageSize);
        return (totalCount + size - 1) / size;
    }

    public static IReadOnlyList<TermCodexEntry> SlicePage(
        IReadOnlyList<TermCodexEntry> entries,
        int page,
        int pageSize = PageSize)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var size = Math.Max(1, pageSize);
        var safePage = Math.Max(0, page);
        var start = safePage * size;
        if (start >= entries.Count)
            return [];
        var count = Math.Min(size, entries.Count - start);
        var result = new List<TermCodexEntry>(count);
        for (var i = 0; i < count; i++)
            result.Add(entries[start + i]);
        return result;
    }

    /// <summary>
    /// 为名词项构建悬停提示面板列表：主面板展示「释义 + 分类/来源 + 关联内容」，
    /// 最多附加 2 个关联名词面板方便联动查阅。
    /// </summary>
    public static IReadOnlyList<(string Title, string Desc)> BuildHoverTips(
        TermCodexEntry entry,
        IReadOnlyDictionary<string, TermCodexEntry> lookup,
        Func<string, string> translate)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(lookup);
        ArgumentNullException.ThrowIfNull(translate);

        var title = translate(entry.TitleKey);
        var desc = FormatDesc(entry, translate);
        var categoryText = translate(GetCategoryLocaleKey(entry.Category));
        var sourceText = FormatSource(entry, translate);

        var lines = new List<string>
        {
            desc,
            "",
            $"[b]{translate("UI_TERM_TIP_CATEGORY")}[/b]{categoryText}",
            $"[b]{translate("UI_TERM_TIP_SOURCE")}[/b]{sourceText}",
        };

        var relatedTitles = new List<string>();
        var extraPanels = new List<(string Title, string Desc)>();
        var visited = new HashSet<string>(StringComparer.Ordinal) { entry.Id };

        foreach (var relId in entry.RelatedTermIds)
        {
            if (!visited.Add(relId) || !lookup.TryGetValue(relId, out var rel))
                continue;

            var relTitle = translate(rel.TitleKey);
            relatedTitles.Add(relTitle);
            if (extraPanels.Count < 2)
                extraPanels.Add((relTitle, FormatDesc(rel, translate)));
        }

        foreach (var entityKey in entry.RelatedEntityTitleKeys)
        {
            var entityName = translate(entityKey);
            if (!string.IsNullOrWhiteSpace(entityName) && !relatedTitles.Contains(entityName, StringComparer.Ordinal))
                relatedTitles.Add(entityName);
        }

        if (relatedTitles.Count > 0)
        {
            var sep = translate("UI_TERM_TIP_SEP");
            lines.Add($"[b]{translate("UI_TERM_TIP_RELATED")}[/b]{string.Join(sep, relatedTitles)}");
        }

        var result = new List<(string Title, string Desc)>(1 + extraPanels.Count)
        {
            (title, string.Join("\n", lines)),
        };
        result.AddRange(extraPanels);
        return result;
    }

    public static string FormatDesc(TermCodexEntry entry, Func<string, string> translate)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(translate);

        var raw = translate(entry.DescKey);
        if (entry.DescArgs is not { Count: > 0 } args)
            return raw;

        try
        {
            return string.Format(CultureInfo.InvariantCulture, raw, args.ToArray());
        }
        catch (FormatException)
        {
            return raw;
        }
    }

    private static string FormatSource(TermCodexEntry entry, Func<string, string> translate)
    {
        var baseSource = translate(entry.SourceKey);
        return string.IsNullOrWhiteSpace(entry.SourceDetail)
            ? baseSource
            : $"{baseSource} ({entry.SourceDetail})";
    }

    private static string[] MergeRelated(string selfId, string[] mapped, IEnumerable<string> extracted)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { selfId };
        foreach (var id in mapped)
        {
            if (!string.IsNullOrWhiteSpace(id) && seen.Add(id))
                list.Add(id);
        }
        foreach (var id in extracted)
        {
            if (!string.IsNullOrWhiteSpace(id) && seen.Add(id))
                list.Add(id);
        }
        return [.. list];
    }

    private static IEnumerable<string> ExtractKeywordRefs(string text)
    {
        // 仅作保底：通常翻译后文本带 [url=kw:...]，若密钥本身未带则为空，运行时在 BuildHoverTips 中也可以再按需解析。
        return KeywordTextFormatter.ExtractKeywordIds(text);
    }
}