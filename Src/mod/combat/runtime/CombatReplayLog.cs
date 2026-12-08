using KemoCard.Mod.Combat.Commands;

namespace KemoCard.Mod.Combat.Runtime;

public abstract record CombatReplayEntry;

public sealed record CombatReplayCommandEntry(ICombatCommand Command) : CombatReplayEntry;

public sealed record CombatReplayMarbleStepEntry(int Steps) : CombatReplayEntry;

public sealed record CombatReplayAdvancePhaseEntry : CombatReplayEntry
{
    public static readonly CombatReplayAdvancePhaseEntry Instance = new();
}
