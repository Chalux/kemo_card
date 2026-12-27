using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Global.Def;

namespace KemoCard.Mod.Global.Ui;

public readonly record struct CardSummaryTip(string Title, string Body);

public static partial class CardSummaryBuilder
{
    [GeneratedRegex(@"\[url=[^\]]*\](.*?)\[/url\]", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex UrlTagRegex();

    [GeneratedRegex(
        @"\[(?:/(?:b|i|u|s|code|center|left|right|fill|indent|url|hint|img|font|font_size|dropcap|opentype_features|lang|color|bgcolor|fgcolor|outline_size|outline_color|p|br|ul|ol|table|cell|meta|pulse|wave|tornado|shake|fade|rainbow)|(?:b|i|u|s|code|center|left|right|fill|indent|url|hint|img|font|font_size|dropcap|opentype_features|lang|color|bgcolor|fgcolor|outline_size|outline_color|p|br|ul|ol|table|cell|meta|pulse|wave|tornado|shake|fade|rainbow)(?:=[^\]]*|\s+[a-z_][a-z0-9_]*=[^\]]*)?)\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OtherTagRegex();

    public static CardSummaryTip Build(
        CardDto card,
        Func<string, SkillDto?> resolveSkill,
        Func<string, string> translate,
        Func<string, string?> resolveExclusiveCharacterName,
        GameDefinitionStore? store = null,
        Func<SkillDto, string, string, string?>? valueResolver = null) =>
        BuildInternal(card, resolveSkill, translate, resolveExclusiveCharacterName, store, valueResolver, out _);

    /// <summary>与 <see cref="Build"/> 相同，同时返回未经 BBCode 剥离的原始描述，供悬停词条解析复用。</summary>
    public static CardSummaryTip BuildWithRaw(
        CardDto card,
        Func<string, SkillDto?> resolveSkill,
        Func<string, string> translate,
        Func<string, string?> resolveExclusiveCharacterName,
        out string rawDesc,
        GameDefinitionStore? store = null,
        Func<SkillDto, string, string, string?>? valueResolver = null) =>
        BuildInternal(card, resolveSkill, translate, resolveExclusiveCharacterName, store, valueResolver, out rawDesc);

    private static CardSummaryTip BuildInternal(
        CardDto card,
        Func<string, SkillDto?> resolveSkill,
        Func<string, string> translate,
        Func<string, string?> resolveExclusiveCharacterName,
        GameDefinitionStore? store,
        Func<SkillDto, string, string, string?>? valueResolver,
        out string rawDesc)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(resolveSkill);
        ArgumentNullException.ThrowIfNull(translate);
        ArgumentNullException.ThrowIfNull(resolveExclusiveCharacterName);

        var title = string.IsNullOrWhiteSpace(card.DisplayNameId)
            ? ""
            : translate(card.DisplayNameId);

        var lines = new List<string>();

        var meta = BuildMetaLine(card, translate);
        if (!string.IsNullOrEmpty(meta))
        {
            lines.Add(meta);
        }

        rawDesc = CardDescBuilder.Build(card, resolveSkill, translate, store, valueResolver);
        var effect = StripRichText(rawDesc);
        if (!string.IsNullOrWhiteSpace(effect))
        {
            lines.Add(effect.Trim());
        }

        if (card.IsExclusive)
        {
            var exclusiveName = resolveExclusiveCharacterName(card.Id);
            if (!string.IsNullOrWhiteSpace(exclusiveName))
            {
                lines.Add(translate(CardUiDefinitions.ExclusivePrefixKey) + exclusiveName);
            }
        }

        return new CardSummaryTip(title, string.Join("\n", lines));
    }

    public static string StripRichText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        try
        {
            var withoutUrl = UrlTagRegex().Replace(text, "$1");
            return OtherTagRegex().Replace(withoutUrl, "")
                .Replace("[lb]", "[", StringComparison.OrdinalIgnoreCase)
                .Replace("[rb]", "]", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return text;
        }
    }

    /// <summary>
    /// 专属卡的持有角色显示名：按 <c>character.cards</c> 反查（内容约定：专属卡只属于一个角色）。
    /// 找不到归属 / 角色无名时返回 <c>null</c>；取 translate 委托以便脱离 Godot 单测。
    /// </summary>
    public static string? ResolveExclusiveCharacterName(
        GameDefinitionStore store,
        string cardId,
        Func<string, string> translate)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(cardId);
        ArgumentNullException.ThrowIfNull(translate);

        CharacterDto? owner = null;
        var version = ResolveDefinitionVersion();
        if (version >= 0)
        {
            var index = ExclusiveIndexCache.GetOrCreateValue(store);
            lock (index)
            {
                if (index.Version != version)
                {
                    index.Owners.Clear();
                    foreach (var character in store.Characters.Values)
                    {
                        if (character.Cards is not { Count: > 0 })
                            continue;

                        foreach (var id in character.Cards)
                            index.Owners.TryAdd(id, character);
                    }

                    index.Version = version;
                }

                index.Owners.TryGetValue(cardId, out owner);
            }
        }
        else
        {
            foreach (var character in store.Characters.Values)
            {
                if (character.Cards is not { Count: > 0 } || !character.Cards.Contains(cardId))
                    continue;

                owner = character;
                break;
            }
        }

        return owner is null || string.IsNullOrWhiteSpace(owner.DisplayNameId)
            ? null
            : translate(owner.DisplayNameId);
    }

    private sealed class ExclusiveOwnerIndex
    {
        public int Version = int.MinValue;
        public readonly Dictionary<string, CharacterDto> Owners = new(StringComparer.Ordinal);
    }

    private static readonly ConditionalWeakTable<GameDefinitionStore, ExclusiveOwnerIndex> ExclusiveIndexCache = new();

    private static int ResolveDefinitionVersion()
    {
        if (!AppRoot.IsInitialized)
            return -1;

        try
        {
            return AppRoot.Services.ContentModPipeline.Registry.DefinitionVersion;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }

    private static string BuildMetaLine(CardDto card, Func<string, string> translate)
    {
        var parts = new List<string>();

        var cost = CardUiDefinitions.FormatCostForTip(card.CostType, card.Cost, translate);
        if (!string.IsNullOrEmpty(cost))
        {
            parts.Add(cost);
        }

        var elements = FormatElements(card.Element, translate);
        if (!string.IsNullOrEmpty(elements))
        {
            parts.Add(elements);
        }

        if (card.Role != ERole.None
            && CodexFilterDefinitions.TryGetRoleLocaleKey(card.Role, out var roleKey))
        {
            parts.Add(translate(roleKey));
        }

        return string.Join(" ", parts);
    }

    private static string FormatElements(int elementFlags, Func<string, string> translate)
    {
        if (elementFlags == 0)
        {
            return "";
        }

        var names = new List<string>();
        foreach (EElement e in Enum.GetValues<EElement>())
        {
            if (e == EElement.None)
            {
                continue;
            }

            if ((elementFlags & (int)e) == 0)
            {
                continue;
            }

            if (CodexFilterDefinitions.TryGetElementLocaleKey(e, out var key))
            {
                names.Add(translate(key));
            }
        }

        return names.Count == 0 ? "" : string.Join("、", names);
    }
}