using KemoCard.Frame.Content;
using System.Text.Json.Serialization;

namespace KemoCard.Domain.Content.Definitions;

public sealed class ItemDto
{
    [JsonPropertyName("cardPhaseOnly")]
    public bool CardPhaseOnly { get; init; }

    [JsonPropertyName("kind")]
    public EItemKind Kind { get; init; } = EItemKind.Consumable;

    [JsonPropertyName("battleStartSkillRefs")]
    public List<SkillRefDto> BattleStartSkillRefs { get; init; } = [];

    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    [JsonPropertyName("displayNameId")]
    public string DisplayNameId { get; init; } = "";

    [JsonPropertyName("descId")]
    public string DescId { get; init; } = "";

    [JsonPropertyName("rarity")]
    public ERarity Rarity { get; init; }

    [JsonPropertyName("useSkillRefs")]
    public List<SkillRefDto> UseSkillRefs { get; init; } = [];

    [JsonPropertyName("targetSpec")]
    public TargetSpecDto? TargetSpec { get; init; }

    [JsonPropertyName("maxStack")]
    public int MaxStack { get; init; } = 1;

    [JsonPropertyName("artPath")]
    public string ArtPath { get; init; } = "";

    [JsonPropertyName("shopPrice")]
    public int? ShopPrice { get; init; }

    [JsonPropertyName("tags")]
    public List<string> Tags { get; init; } = [];
}
