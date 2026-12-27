using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;

namespace KemoCard.Mod.Combat.Presentation;

/// <summary>
/// 单个伤害 / 治疗归属桶（玩家角色槽位或队伍公共来源）的累计统计。
/// 由 <see cref="CombatStats.Record"/> 更新，界面只读展示。
/// </summary>
public sealed class CombatCombatantStats
{
    public float DamageDealt { get; internal set; }
    public float HealingDone { get; internal set; }
    public int CardsPlayed { get; internal set; }
}

/// <summary>
/// 战斗统计器（伤害占比等）：只消费表现值事件，与动画 / 界面解耦，纯 C# 可单测。
/// 伤害占比按「玩家方对敌方造成的实际损血」口径计算；治疗只统计玩家来源对玩家方的有效回复。
/// </summary>
public sealed class CombatStats
{
    private readonly CombatCombatantStats[] _characters;
    private readonly HashSet<int> _defeatedEnemies = [];

    public CombatStats(int characterCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(characterCount);
        _characters = new CombatCombatantStats[characterCount];
        for (var i = 0; i < _characters.Length; i++)
            _characters[i] = new CombatCombatantStats();
    }

    /// <summary>按角色槽位排列的统计桶（长度 = 开战时队伍人数）。</summary>
    public IReadOnlyList<CombatCombatantStats> Characters => _characters;

    /// <summary>无法归属到具体角色槽位的玩家方来源（<c>PlayerTeam</c>，如全队机制）。</summary>
    public CombatCombatantStats Team { get; } = new();

    public int Turns { get; private set; }
    public int CardsPlayed { get; private set; }
    public int EnemiesDefeated { get; private set; }
    public int OrbsTriggered { get; private set; }

    /// <summary>玩家方对敌方造成的实际损血总量（含 <see cref="Team"/> 来源）。</summary>
    public float TotalDamageDealt { get; private set; }
    public float PhysicalDamageDealt { get; private set; }
    public float ElementalDamageDealt { get; private set; }

    /// <summary>玩家方承受的全部损血（敌袭、献祭、战斗机制等）。</summary>
    public float TotalDamageTaken { get; private set; }

    public float TotalHealingDone { get; private set; }

    /// <summary>终局结果：true 胜利 / false 失败 / null 尚未结束。</summary>
    public bool? Victory { get; private set; }

    /// <summary>指定角色槽位的伤害占比（0..1）；无效索引或总伤害为 0 时返回 0。</summary>
    public float GetDamageShare(int characterIndex)
    {
        if (TotalDamageDealt <= 0f || characterIndex < 0 || characterIndex >= _characters.Length)
            return 0f;

        return _characters[characterIndex].DamageDealt / TotalDamageDealt;
    }

    /// <summary>队伍公共来源伤害占比（0..1）。</summary>
    public float TeamDamageShare => TotalDamageDealt <= 0f ? 0f : Team.DamageDealt / TotalDamageDealt;

    internal void Record(CombatPresentationEvent presentationEvent)
    {
        switch (presentationEvent)
        {
            case PhaseChangedEvent phase:
                RecordPhase(phase);
                break;
            case CardSettleStartedEvent card:
                CardsPlayed++;
                if (TryGetCharacter(card.CharacterIndex) is { } character)
                    character.CardsPlayed++;
                break;
            case DamageDealtEvent damage:
                RecordDamage(damage);
                break;
            case HealedEvent heal:
                RecordHeal(heal);
                break;
            case BattleMechanismDamageEvent mechanism:
                if (IsPositiveFinite(mechanism.Amount))
                    TotalDamageTaken += mechanism.Amount;
                break;
            case OrbsTriggeredEvent orbs:
                OrbsTriggered += orbs.OrbTypeIds.Count;
                break;
            case WaveStartedEvent:
                // 换波后敌人下标会指向全新单位：旧波已击败记录不能挡住新波同下标敌人的首次击杀。
                _defeatedEnemies.Clear();
                break;
        }
    }

    private void RecordPhase(PhaseChangedEvent phase)
    {
        switch (phase.To)
        {
            case ECombatPhase.Player:
                Turns = Math.Max(Turns, phase.TurnNumber);
                break;
            case ECombatPhase.Victory:
                Victory = true;
                break;
            case ECombatPhase.Defeat:
                Victory = false;
                break;
        }
    }

    private void RecordDamage(DamageDealtEvent damage)
    {
        if (!IsPositiveFinite(damage.Amount))
            return;

        if (damage.Target.Side == ECombatSide.Enemy)
        {
            if (!damage.TargetAlive && damage.Target.Index >= 0 && _defeatedEnemies.Add(damage.Target.Index))
                EnemiesDefeated++;

            if (damage.Source.Side != ECombatSide.Player)
                return;

            TotalDamageDealt += damage.Amount;
            if (damage.Kind == EDamageKind.Physical)
                PhysicalDamageDealt += damage.Amount;
            else
                ElementalDamageDealt += damage.Amount;

            var bucket = TryGetCharacter(damage.Source.Index) ?? Team;
            bucket.DamageDealt += damage.Amount;
            return;
        }

        if (damage.Target.Side == ECombatSide.Player)
            TotalDamageTaken += damage.Amount;
    }

    private void RecordHeal(HealedEvent heal)
    {
        if (!IsPositiveFinite(heal.Amount) || heal.Source.Side != ECombatSide.Player || heal.Target.Side != ECombatSide.Player)
            return;

        TotalHealingDone += heal.Amount;
        var bucket = TryGetCharacter(heal.Source.Index) ?? Team;
        bucket.HealingDone += heal.Amount;
    }

    private CombatCombatantStats? TryGetCharacter(int index) =>
        index >= 0 && index < _characters.Length ? _characters[index] : null;

    private static bool IsPositiveFinite(float value) => float.IsFinite(value) && value > 0f;
}
