namespace KemoCard.Domain.Condition;

public sealed class ConditionRefs : KemoCard.Frame.Condition.IConditionRefs
{
    public IReadOnlyList<string> ItemIds { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> FlagIds { get; init; } = Array.Empty<string>();
}