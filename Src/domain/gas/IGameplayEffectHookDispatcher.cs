using KemoCard.Frame.Gas;
using KemoCard.Domain.Content.Definitions;

namespace KemoCard.Domain.Gas;

public interface IGameplayEffectHookDispatcher
{
    void DispatchApply(ActiveGameplayEffect effect, IReadOnlyList<SkillActionRefDto> actions) { }
    void DispatchStackChanged(ActiveGameplayEffect effect, IReadOnlyList<SkillActionRefDto> actions) { }
    void DispatchTurnStart(ActiveGameplayEffect effect, IReadOnlyList<SkillActionRefDto> actions);

    void DispatchTurnEnd(ActiveGameplayEffect effect, IReadOnlyList<SkillActionRefDto> actions);

    void DispatchRemove(ActiveGameplayEffect effect, IReadOnlyList<SkillActionRefDto> actions);
}