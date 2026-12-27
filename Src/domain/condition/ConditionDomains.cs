using KemoCard.Frame.Condition;
namespace KemoCard.Domain.Condition;

public static class ConditionDomains
{
    public static ConditionRegistry<IPersistentCondContext> Persistent { get; } = new();
    public static ConditionRegistry<ICombatCondContext> Combat { get; } = new();
}