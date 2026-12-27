namespace KemoCard.Frame.Condition;

/// <summary>由宿主声明的条件引用元数据，求值器只负责透传。</summary>
public interface IConditionRefs { }

public sealed class LeafEvalData
{
    public required bool Passed { get; init; }
    public IReadOnlyList<object?> Fill { get; init; } = Array.Empty<object?>();
    public ConditionProgress? Progress { get; init; }
    public IConditionRefs? Refs { get; init; }
}