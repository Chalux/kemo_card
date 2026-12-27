using KemoCard.Domain.Gas;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Content.Definitions;

namespace KemoCard.Domain.Gas.Executions;

public interface IExecutionCalculation
{
    string Kind { get; }

    void Execute(ExecutionDefDto executionDef, GameplayEffectSpec spec, AbilitySystemComponent targetAsc);
}