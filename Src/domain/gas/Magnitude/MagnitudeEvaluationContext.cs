using KemoCard.Domain.Gas;
using KemoCard.Frame.Gas;
namespace KemoCard.Domain.Gas.Magnitude;

public sealed class MagnitudeEvaluationContext
{
    private static readonly IReadOnlyDictionary<string, float> EmptySetByCaller =
        new Dictionary<string, float>(StringComparer.Ordinal);

    public AbilitySystemComponent? SourceAsc { get; init; }
    public AbilitySystemComponent? TargetAsc { get; init; }
    public IReadOnlyDictionary<string, float> SetByCaller { get; init; } = EmptySetByCaller;
}