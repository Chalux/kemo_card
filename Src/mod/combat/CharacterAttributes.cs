using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;

namespace KemoCard.Mod.Combat;

public readonly record struct CharacterAttributes
{
    private static readonly IReadOnlyDictionary<string, float> EmptyValues =
        new Dictionary<string, float>(StringComparer.Ordinal);

    private readonly IReadOnlyDictionary<string, float>? _values;

    public CharacterAttributes(IReadOnlyDictionary<string, float> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        _values = new Dictionary<string, float>(values, StringComparer.Ordinal);
    }

    public CharacterAttributes(
        int hpCap,
        int attack,
        int defense,
        int healPower,
        int damageScale,
        int damageTakenScale,
        int maxEnergy,
        int initialEnergy)
        : this(new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = hpCap,
            [AttributeIds.Attack] = attack,
            [AttributeIds.Defense] = defense,
            [AttributeIds.HealPower] = healPower,
            [AttributeIds.Damage] = damageScale,
            [AttributeIds.DamageTakenScale] = damageTakenScale,
            [AttributeIds.MaxEnergy] = maxEnergy,
            [AttributeIds.InitialEnergy] = initialEnergy,
        })
    {
    }

    public static CharacterAttributes Zero { get; } = new(EmptyValues);

    public IReadOnlyDictionary<string, float> Values => _values ?? EmptyValues;

    public int HpCap => ReadInt(AttributeIds.MaxHealth);
    public int Attack => ReadInt(AttributeIds.Attack);
    public int Defense => ReadInt(AttributeIds.Defense);
    public int HealPower => ReadInt(AttributeIds.HealPower);
    public int PhysicalShield => 0;
    public int DamageScale => ReadInt(AttributeIds.Damage);
    public int DamageTakenScale => ReadInt(AttributeIds.DamageTakenScale);
    public int Taunt => 0;
    public int DrawCount => 0;
    public int MaxEnergy => ReadInt(AttributeIds.MaxEnergy);
    public int InitialEnergy => ReadInt(AttributeIds.InitialEnergy);

    public static CharacterAttributes FromMap(IReadOnlyDictionary<string, float> values) => new(values);

    public static CharacterAttributes FromCardStats(CardStatBlockDto stats) =>
        new(AttributeContributionMapper.MapCardStats(stats));

    public static CharacterAttributes operator +(CharacterAttributes left, CharacterAttributes right)
    {
        var merged = new Dictionary<string, float>(left.Values, StringComparer.Ordinal);
        foreach (var (attributeId, value) in right.Values)
        {
            merged.TryGetValue(attributeId, out var current);
            merged[attributeId] = current + value;
        }

        return new CharacterAttributes(merged);
    }

    private int ReadInt(string attributeId)
    {
        if (!Values.TryGetValue(attributeId, out var value))
            return 0;
        return (int)MathF.Round(value);
    }
}