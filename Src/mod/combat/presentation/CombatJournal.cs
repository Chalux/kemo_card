using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;

namespace KemoCard.Mod.Combat.Presentation;

/// <summary>日志条目的行动者快照：记录时锁定定义 id，避免换波/召唤后下标指向别的单位。</summary>
public readonly record struct CombatJournalActor(ECombatSide Side, int Index, string DefinitionId);

/// <summary>战斗日志条目基类：纯值记录（不含运行时对象、不引用 Godot），由界面层负责本地化格式化。</summary>
public abstract record CombatJournalEntry;

public sealed record BattleStartedJournalEntry : CombatJournalEntry;

public sealed record WaveStartedJournalEntry(int WaveIndex) : CombatJournalEntry;

public sealed record TurnStartedJournalEntry(int TurnNumber) : CombatJournalEntry;

public sealed record BattleEndedJournalEntry(bool Victory) : CombatJournalEntry;

public sealed record CardPlayedJournalEntry(int CharacterIndex, string CharacterDefinitionId, string CardId) : CombatJournalEntry;

public sealed record DamageJournalEntry(
    CombatJournalActor Source,
    CombatJournalActor Target,
    float Amount,
    EDamageKind Kind,
    EElement Element) : CombatJournalEntry;

public sealed record HealJournalEntry(CombatJournalActor Source, CombatJournalActor Target, float Amount) : CombatJournalEntry;

public sealed record EnemyActionJournalEntry(int EnemyIndex, string EnemyDefinitionId, string SkillId) : CombatJournalEntry;

public sealed record EnemyDefeatedJournalEntry(int EnemyIndex, string EnemyDefinitionId) : CombatJournalEntry;

public sealed record EnemySummonedJournalEntry(int EnemyIndex, string EnemyDefinitionId) : CombatJournalEntry;

public sealed record MechanismDamageJournalEntry(string MechanismId, float Amount) : CombatJournalEntry;

public sealed record OrbGainedJournalEntry(string ProducerDefinitionId, int ProducerIndex, string OrbTypeId, int QueueCount)
    : CombatJournalEntry;

public sealed record OrbsTriggeredJournalEntry(IReadOnlyList<string> OrbTypeIds) : CombatJournalEntry;

public sealed record CSkillJournalEntry(int CharacterIndex, string CharacterDefinitionId, string SkillId, int CCount)
    : CombatJournalEntry;

/// <summary>
/// 单场战斗的日志与统计聚合：挂在 <see cref="CombatSimulation.Journal"/> 上，
/// 经 <see cref="CombatPresentationLog"/> 的同步观察者逐条记录值事件。
/// 生命周期跟随模拟器：回到回合开始 / 战斗开始会重建模拟器并得到全新日志。
/// </summary>
public sealed class CombatJournal
{
    private readonly List<CombatJournalEntry> _entries = [];
    private readonly IReadOnlyList<CombatJournalEntry> _entriesView;
    private readonly HashSet<int> _defeatedEnemyIndices = [];
    private readonly CombatStats _stats;

    public CombatJournal(int characterCount)
    {
        _stats = new CombatStats(characterCount);
        _entriesView = _entries.AsReadOnly();
    }

    public IReadOnlyList<CombatJournalEntry> Entries => _entriesView;

    public CombatStats Stats => _stats;

    /// <summary>记录一条表现事件（日志条目 + 统计）。由模拟器在事件入队时调用。</summary>
    public void Record(CombatPresentationEvent presentationEvent, CombatSimulation simulation)
    {
        ArgumentNullException.ThrowIfNull(presentationEvent);
        ArgumentNullException.ThrowIfNull(simulation);

        _stats.Record(presentationEvent);

        switch (presentationEvent)
        {
            case BattleStartedEvent:
                Add(new BattleStartedJournalEntry());
                break;

            case WaveStartedEvent wave:
                _defeatedEnemyIndices.Clear();
                Add(new WaveStartedJournalEntry(wave.WaveIndex));
                break;

            case PhaseChangedEvent phase:
                if (phase.To == ECombatPhase.Player)
                    Add(new TurnStartedJournalEntry(phase.TurnNumber));
                else if (phase.To == ECombatPhase.Victory)
                    Add(new BattleEndedJournalEntry(true));
                else if (phase.To == ECombatPhase.Defeat)
                    Add(new BattleEndedJournalEntry(false));
                break;

            case CardSettleStartedEvent card:
                Add(new CardPlayedJournalEntry(
                    card.CharacterIndex,
                    ResolvePlayerDefinitionId(simulation, card.CharacterIndex),
                    card.CardId));
                break;

            case DamageDealtEvent damage:
                var source = ResolveActor(simulation, damage.Source);
                var target = ResolveActor(simulation, damage.Target);
                var defeated = damage.Target.Side == ECombatSide.Enemy &&
                    !damage.TargetAlive &&
                    damage.Target.Index >= 0 &&
                    _defeatedEnemyIndices.Add(damage.Target.Index);
                Add(new DamageJournalEntry(source, target, damage.Amount, damage.Kind, damage.Element));
                if (defeated)
                    Add(new EnemyDefeatedJournalEntry(target.Index, target.DefinitionId));
                break;

            case HealedEvent heal:
                Add(new HealJournalEntry(ResolveActor(simulation, heal.Source), ResolveActor(simulation, heal.Target), heal.Amount));
                break;

            case EnemyActionStartedEvent action:
                Add(new EnemyActionJournalEntry(
                    action.EnemyIndex,
                    ResolveEnemyDefinitionId(simulation, action.EnemyIndex),
                    action.SkillId));
                break;

            case EnemySummonedEvent summoned:
                Add(new EnemySummonedJournalEntry(summoned.EnemyIndex, summoned.DefinitionId));
                break;

            case BattleMechanismDamageEvent mechanism when mechanism.Amount > 0f:
                Add(new MechanismDamageJournalEntry(mechanism.MechanismId, mechanism.Amount));
                break;

            case OrbGainedEvent orb:
                Add(new OrbGainedJournalEntry(
                    ResolvePlayerDefinitionId(simulation, orb.ProducerIndex),
                    orb.ProducerIndex,
                    orb.OrbTypeId,
                    orb.QueueCount));
                break;

            case OrbsTriggeredEvent triggered when triggered.OrbTypeIds.Count > 0:
                Add(new OrbsTriggeredJournalEntry(triggered.OrbTypeIds.ToArray()));
                break;

            case CSkillTriggeredEvent cSkill:
                Add(new CSkillJournalEntry(
                    cSkill.CharacterIndex,
                    ResolvePlayerDefinitionId(simulation, cSkill.CharacterIndex),
                    cSkill.SkillId,
                    cSkill.CCount));
                break;
        }
    }

    private void Add(CombatJournalEntry entry) => _entries.Add(entry);

    private static CombatJournalActor ResolveActor(CombatSimulation simulation, CombatTargetRef target)
    {
        if (target.Side == ECombatSide.Player)
        {
            if (target.Index >= 0 && target.Index < simulation.PlayerTeam.Characters.Count)
                return new CombatJournalActor(
                    ECombatSide.Player,
                    target.Index,
                    simulation.PlayerTeam.Characters[target.Index].DefinitionId);

            // PlayerTeam(-1)：队伍公共账本来源，不是具体角色槽位。
            return new CombatJournalActor(ECombatSide.Player, -1, "");
        }

        var enemies = simulation.EnemyTeam.Enemies;
        return target.Index >= 0 && target.Index < enemies.Count
            ? new CombatJournalActor(ECombatSide.Enemy, target.Index, enemies[target.Index].DefinitionId)
            : new CombatJournalActor(ECombatSide.Enemy, target.Index, "");
    }

    private static string ResolvePlayerDefinitionId(CombatSimulation simulation, int index) =>
        index >= 0 && index < simulation.PlayerTeam.Characters.Count
            ? simulation.PlayerTeam.Characters[index].DefinitionId
            : "";

    private static string ResolveEnemyDefinitionId(CombatSimulation simulation, int index)
    {
        var enemies = simulation.EnemyTeam.Enemies;
        return index >= 0 && index < enemies.Count ? enemies[index].DefinitionId : "";
    }
}
