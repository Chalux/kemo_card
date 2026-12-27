using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;

namespace KemoCard.Mod.Combat;

/// <summary>
/// 局内角色实例：持有角色定义、星级与不可编辑的初始卡组。
/// 玩家不再手动编辑卡组；获得的卡牌按定位存放在 RunMod 的角色卡池中，开战时再合并进卡组。
/// </summary>
public sealed class CharacterInstance
{
    public const int MinStars = PassiveRefDto.MinRequiredStars;
    public const int MaxStars = PassiveRefDto.MaxRequiredStars;

    private readonly List<string> _starterCardIds = [];
    private readonly IReadOnlyList<string> _starterCardView;

    public string InstanceId { get; }
    public string DefinitionId { get; private set; } = "";
    public CharacterDto? Definition { get; private set; }

    /// <summary>角色定义自带的初始卡（专属卡）；只读，玩家不能增删。</summary>
    public IReadOnlyList<string> StarterCardIds => _starterCardView;

    /// <summary>角色定位，用于把对应定位的已获得卡牌合并进战斗卡组。</summary>
    public ERole Role => Definition?.Role ?? ERole.None;

    /// <summary>局内角色星级（默认 0 星，最高 2 星，只增不减；非局外成长）。</summary>
    public int Stars { get; private set; }

    public CharacterInstance(CharacterDto definition, string? instanceId = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _starterCardView = _starterCardIds.AsReadOnly();
        InstanceId = instanceId ?? Guid.NewGuid().ToString("N");
        BindDefinition(definition);
    }

    public CharacterInstance()
    {
        _starterCardView = _starterCardIds.AsReadOnly();
        InstanceId = Guid.NewGuid().ToString("N");
        DefinitionId = "";
    }

    public void BindDefinition(CharacterDto definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        Definition = definition;
        DefinitionId = definition.Id;
        _starterCardIds.Clear();
        _starterCardIds.AddRange(definition.Cards.Where(static id => !string.IsNullOrWhiteSpace(id)));
    }

    /// <summary>提升角色星级（只增不减，上限 <see cref="MaxStars"/>）；返回是否实际提升了星级。</summary>
    public bool TryAddStars(int delta = 1)
    {
        if (delta <= 0 || Stars >= MaxStars)
            return false;

        Stars = Math.Min(MaxStars, Stars + delta);
        return true;
    }

    /// <summary>从 Run 存档恢复星级（仅允许单调恢复到 <c>[MinStars, MaxStars]</c>，不可降低当前星级）。</summary>
    internal void RestoreStars(int stars)
    {
        var clamped = Math.Clamp(stars, MinStars, MaxStars);
        if (clamped > Stars)
            Stars = clamped;
    }

    /// <summary>该角色当前星级是否已解锁指定被动。</summary>
    public bool IsPassiveUnlocked(PassiveRefDto passive)
    {
        ArgumentNullException.ThrowIfNull(passive);
        return Stars >= passive.RequiredStars;
    }

    /// <summary>
    /// 合并角色初始卡与按定位存放的已获得卡牌（去重，保持展示顺序）。
    /// 战斗开始时由 <see cref="CharacterBattleInstance"/> 调用；面板属性/卡组预览使用同一口径。
    /// </summary>
    public IReadOnlyList<string> BuildDeckCardIds(IReadOnlyList<string>? roleCardIds)
    {
        var result = new List<string>(_starterCardIds.Count + (roleCardIds?.Count ?? 0));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var cardId in _starterCardIds)
        {
            if (seen.Add(cardId))
                result.Add(cardId);
        }

        if (roleCardIds is not null)
        {
            foreach (var cardId in roleCardIds)
            {
                if (!string.IsNullOrWhiteSpace(cardId) && seen.Add(cardId))
                    result.Add(cardId);
            }
        }

        return result;
    }

    public Dictionary<string, float> ComputeAttributeMap(
        GameDefinitionRegistry definitions,
        IReadOnlyList<string>? roleCardIds = null)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var totals = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var cardId in BuildDeckCardIds(roleCardIds))
        {
            if (!definitions.Store.TryGetCard(cardId, out var card) || card.Stats is null)
                continue;
            var contribution = AttributeContributionMapper.MapCardStats(card.Stats);
            foreach (var (attributeId, value) in contribution)
            {
                totals.TryGetValue(attributeId, out var current);
                totals[attributeId] = current + value;
            }
        }

        // 角色定义级的能量保底：加算在卡组贡献之上，卡组未成型时也能保证面板能量。
        if (Definition is not null)
        {
            MergeCharacterEnergy(totals, AttributeIds.MaxEnergy, Definition.MaxEnergy);
            MergeCharacterEnergy(totals, AttributeIds.InitialEnergy, Definition.InitialEnergy);
        }

        return totals;
    }

    private static void MergeCharacterEnergy(Dictionary<string, float> totals, string attributeId, int value)
    {
        if (value <= 0)
            return;
        totals.TryGetValue(attributeId, out var current);
        totals[attributeId] = current + value;
    }

    public CharacterAttributes ComputeAttributes(
        GameDefinitionRegistry definitions,
        IReadOnlyList<string>? roleCardIds = null) =>
        CharacterAttributes.FromMap(ComputeAttributeMap(definitions, roleCardIds));
}
