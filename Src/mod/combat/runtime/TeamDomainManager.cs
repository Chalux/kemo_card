using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Presentation;

namespace KemoCard.Mod.Combat.Runtime;

public sealed class TeamDomainManager : IDisposable
{
    private readonly CombatSimulation _sim;

    /// <summary>带时长的玩家/敌方领域剩余回合数（<c>null</c> = 不自动收起）；回合结束时递减，归零收起。</summary>
    private int? _playerDomainTurnsLeft;
    private int? _enemyDomainTurnsLeft;
    private readonly Dictionary<Guid, List<OwnedDomainBuff>> _domainBuffs = [];
    private int _domainRevision;
    private bool _disposed;

    /// <summary>最近一次成功展开且仍处于生效侧的领域阵营（用于双领域共存时的主背景判定）。</summary>
    public ECombatSide? LatestDomainSide { get; private set; }

    /// <summary>解析当前应展示在舞台背景的主领域 ID（优先最新展开侧，失效时回退另一侧）。</summary>
    public string? ResolveDisplayDomainId()
    {
        var playerId = _sim.PlayerTeam.ActiveDomain?.GameplayEffectId;
        var enemyId = _sim.EnemyTeam.ActiveDomain?.GameplayEffectId;
        return LatestDomainSide switch
        {
            ECombatSide.Enemy => enemyId ?? playerId,
            ECombatSide.Player => playerId ?? enemyId,
            _ => playerId ?? enemyId,
        };
    }

    private void UpdateLatestSideAfterRemoval(ECombatSide removedSide)
    {
        if (LatestDomainSide != removedSide)
            return;

        LatestDomainSide = removedSide == ECombatSide.Player
            ? (_sim.EnemyTeam.ActiveDomain is not null ? ECombatSide.Enemy : null)
            : (_sim.PlayerTeam.ActiveDomain is not null ? ECombatSide.Player : null);
    }

    private void EmitDomainChanged(ECombatSide side, string? previousId, string? currentId)
    {
        _sim.Presentation.Emit(new DomainChangedEvent(side, previousId, currentId, ++_domainRevision, ResolveDisplayDomainId()));
    }

    public TeamDomainManager(CombatSimulation simulation)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        _sim = simulation;
        _sim.PlayerTeam.Asc.ActiveEffectRemoved += OnPlayerEffectRemoved;
        _sim.EnemyTeam.Asc.ActiveEffectRemoved += OnEnemyEffectRemoved;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _sim.PlayerTeam.Asc.ActiveEffectRemoved -= OnPlayerEffectRemoved;
        _sim.EnemyTeam.Asc.ActiveEffectRemoved -= OnEnemyEffectRemoved;
    }

    private void OnPlayerEffectRemoved(ActiveGameplayEffect effect)
    {
        if (_sim.PlayerTeam.ActiveDomain?.ActiveEffectHandle != effect.Handle)
            return;

        var previousId = _sim.PlayerTeam.ActiveDomain.GameplayEffectId;
        _sim.PlayerTeam.ActiveDomain = null;
        RefreshPegScales();
        _playerDomainTurnsLeft = null;
        RemoveDomainBuffs(effect.Handle);
        UpdateLatestSideAfterRemoval(ECombatSide.Player);
        EmitDomainChanged(ECombatSide.Player, previousId, null);
    }

    private void OnEnemyEffectRemoved(ActiveGameplayEffect effect)
    {
        if (_sim.EnemyTeam.ActiveDomain?.ActiveEffectHandle != effect.Handle)
            return;

        var previousId = _sim.EnemyTeam.ActiveDomain.GameplayEffectId;
        _sim.EnemyTeam.ActiveDomain = null;
        RefreshPegScales();
        _enemyDomainTurnsLeft = null;
        RemoveDomainBuffs(effect.Handle);
        UpdateLatestSideAfterRemoval(ECombatSide.Enemy);
        EmitDomainChanged(ECombatSide.Enemy, previousId, null);
    }

    public bool TrySetPlayerDomain(string gameplayEffectId, IReadOnlyDictionary<string, object>? parameters = null)
        => TrySetPlayerDomain(gameplayEffectId, parameters, turns: null);

    /// <summary>
    /// 展开玩家领域（<paramref name="turns"/> = 持续回合数，<c>null</c> = 不自动收起）。
    /// 「领域展开 2 回合」即 <c>turns: 2</c>：到期在回合结束时由 <see cref="FireTurnEndHooks"/> 收起。
    /// </summary>
    public bool TrySetPlayerDomain(
        string gameplayEffectId,
        IReadOnlyDictionary<string, object>? parameters,
        int? turns)
    {
        // turns 非正数是非法/无效时长，不能静默退化成永久领域。
        if (turns is <= 0)
            return false;
        var previousId = _sim.PlayerTeam.ActiveDomain?.GameplayEffectId;
        var success = TrySetDomain(_sim.PlayerTeam, gameplayEffectId, parameters, turns);
        if (success)
        {
            var priorityChanged = LatestDomainSide != ECombatSide.Player;
            LatestDomainSide = ECombatSide.Player;
            if (priorityChanged || previousId != gameplayEffectId)
                EmitDomainChanged(ECombatSide.Player, previousId, gameplayEffectId);
        }
        else if (previousId is not null && _sim.PlayerTeam.ActiveDomain is null)
        {
            UpdateLatestSideAfterRemoval(ECombatSide.Player);
            EmitDomainChanged(ECombatSide.Player, previousId, null);
        }
        RefreshDomainBuffs();
        return success;
    }

    public bool TrySetEnemyDomain(
        string gameplayEffectId,
        IReadOnlyDictionary<string, object>? parameters = null,
        int? turns = null)
    {
        if (turns is <= 0)
            return false;
        var previousId = _sim.EnemyTeam.ActiveDomain?.GameplayEffectId;
        var success = TrySetDomain(_sim.EnemyTeam, gameplayEffectId, parameters, turns);
        if (success)
        {
            var priorityChanged = LatestDomainSide != ECombatSide.Enemy;
            LatestDomainSide = ECombatSide.Enemy;
            if (priorityChanged || previousId != gameplayEffectId)
                EmitDomainChanged(ECombatSide.Enemy, previousId, gameplayEffectId);
        }
        else if (previousId is not null && _sim.EnemyTeam.ActiveDomain is null)
        {
            UpdateLatestSideAfterRemoval(ECombatSide.Enemy);
            EmitDomainChanged(ECombatSide.Enemy, previousId, null);
        }
        RefreshDomainBuffs();
        return success;
    }

    public void FireTurnStartHooks()
    {
        _sim.EffectLifecycle.TurnStart();
        RecolorPegs(_sim.PlayerTeam.ActiveDomain);
        RecolorPegs(_sim.EnemyTeam.ActiveDomain);
    }

    public void FireTurnEndHooks()
    {
        var playerHandle = _sim.PlayerTeam.ActiveDomain?.ActiveEffectHandle;
        var enemyHandle = _sim.EnemyTeam.ActiveDomain?.ActiveEffectHandle;
        _sim.EffectLifecycle.TurnEnd();
        if (_sim.PlayerTeam.ActiveDomain?.ActiveEffectHandle == playerHandle)
            TickPlayerDomainDuration();
        if (_sim.EnemyTeam.ActiveDomain?.ActiveEffectHandle == enemyHandle)
            TickEnemyDomainDuration();
    }

    private static bool TryPegColor(IReadOnlyDictionary<string, object> parameters, out MarbleColor color)
    {
        color = MarbleColor.None;
        return BuffActionParams.TryGetString(parameters, "pegColor", out var value) &&
            Enum.TryParse(value, true, out color) && MarbleColorRules.IsValid(color) && color != MarbleColor.None;
    }

    private void RecolorPegs(CombatDomain? domain)
    {
        if (domain?.Params is not { } parameters || !TryPegColor(parameters, out var color))
            return;
        var count = ContentParameters.ReadInt(parameters, "recolorPegsPerTurn", 0);
        if (count <= 0)
            return;
        var board = _sim.Marble;
        var available = board.Pegs.Count - board.CountPegsByColor(color);
        board.RecolorRandomPegs(Math.Min(count, available), color);
    }

    private void RefreshPegScales()
    {
        _sim.Marble.ResetPegPointScales();
        ApplyScale(_sim.PlayerTeam.ActiveDomain);
        ApplyScale(_sim.EnemyTeam.ActiveDomain);

        void ApplyScale(CombatDomain? domain)
        {
            if (domain?.Params is not { } parameters || !TryPegColor(parameters, out var color))
                return;
            var percent = ContentParameters.ReadInt(parameters, "pegPointPercent", 100);
            _sim.Marble.ScalePegPoints(color, Math.Max(0, percent) / 100d);
        }
    }

    /// <summary>
    /// 带时长的领域在回合结束时递减，归零则收起（移除 GE + 清空领域槽）。
    /// 无时长的领域（<c>turns</c> 缺省）不受影响，直到被新领域顶替。
    /// </summary>
    private void TickPlayerDomainDuration()
    {
        if (_playerDomainTurnsLeft is not > 0 || _sim.PlayerTeam.ActiveDomain is null)
            return;

        _playerDomainTurnsLeft--;
        if (_playerDomainTurnsLeft > 0)
            return;

        _playerDomainTurnsLeft = null;
        ClearPlayerDomain();
    }

    private void TickEnemyDomainDuration()
    {
        if (_enemyDomainTurnsLeft is not > 0 || _sim.EnemyTeam.ActiveDomain is null)
            return;

        _enemyDomainTurnsLeft--;
        if (_enemyDomainTurnsLeft > 0)
            return;

        _enemyDomainTurnsLeft = null;
        ClearEnemyDomain();
    }

    /// <summary>收起当前玩家领域（移除队伍 ASC 上的域 GE 并清空领域槽）。</summary>
    public void ClearPlayerDomain()
    {
        var domain = _sim.PlayerTeam.ActiveDomain;
        if (domain is null)
            return;

        var previousId = domain.GameplayEffectId;
        _sim.PlayerTeam.ActiveDomain = null;
        RefreshPegScales();
        _playerDomainTurnsLeft = null;
        RemoveDomainBuffs(domain.ActiveEffectHandle);
        _sim.PlayerTeam.Asc.RemoveActiveEffect(domain.ActiveEffectHandle);
        UpdateLatestSideAfterRemoval(ECombatSide.Player);
        EmitDomainChanged(ECombatSide.Player, previousId, null);
    }

    /// <summary>收起当前敌方领域（移除敌方队伍 ASC 上的域 GE 并清空领域槽）。</summary>
    public void ClearEnemyDomain()
    {
        var domain = _sim.EnemyTeam.ActiveDomain;
        if (domain is null)
            return;

        var previousId = domain.GameplayEffectId;
        _sim.EnemyTeam.ActiveDomain = null;
        RefreshPegScales();
        _enemyDomainTurnsLeft = null;
        RemoveDomainBuffs(domain.ActiveEffectHandle);
        _sim.EnemyTeam.Asc.RemoveActiveEffect(domain.ActiveEffectHandle);
        UpdateLatestSideAfterRemoval(ECombatSide.Enemy);
        EmitDomainChanged(ECombatSide.Enemy, previousId, null);
    }

    #region domain replacement

    private bool TrySetDomain(
        PlayerTeamState team,
        string gameplayEffectId,
        IReadOnlyDictionary<string, object>? parameters,
        int? turns)
    {
        return TrySetDomain(
            team.Asc,
            team.ActiveDomain,
            newDomain =>
            {
                var previous = team.ActiveDomain;
                team.ActiveDomain = newDomain;
                RefreshPegScales();
                _playerDomainTurnsLeft = newDomain is not null && turns is > 0 ? turns : null;
                if (previous is not null && previous.ActiveEffectHandle != newDomain?.ActiveEffectHandle)
                {
                    RemoveDomainBuffs(previous.ActiveEffectHandle);
                    team.Asc.RemoveActiveEffect(previous.ActiveEffectHandle);
                }
            },
            gameplayEffectId,
            parameters);
    }

    private bool TrySetDomain(
        EnemyTeamState team,
        string gameplayEffectId,
        IReadOnlyDictionary<string, object>? parameters,
        int? turns)
    {
        return TrySetDomain(
            team.Asc,
            team.ActiveDomain,
            newDomain =>
            {
                var previous = team.ActiveDomain;
                team.ActiveDomain = newDomain;
                RefreshPegScales();
                _enemyDomainTurnsLeft = newDomain is not null && turns is > 0 ? turns : null;
                if (previous is not null && previous.ActiveEffectHandle != newDomain?.ActiveEffectHandle)
                {
                    RemoveDomainBuffs(previous.ActiveEffectHandle);
                    team.Asc.RemoveActiveEffect(previous.ActiveEffectHandle);
                }
            },
            gameplayEffectId,
            parameters);
    }

    #endregion

    private bool TrySetDomain(
        AbilitySystemComponent teamAsc,
        CombatDomain? oldDomain,
        Action<CombatDomain?> setDomain,
        string gameplayEffectId,
        IReadOnlyDictionary<string, object>? parameters)
    {
        if (!_sim.Definitions.Store.TryGetGameplayEffect(gameplayEffectId, out var gameplayEffectDef))
            return false;

        var infiniteDef = BuildInfiniteDomainEffect(gameplayEffectDef);
        var spec = new GameplayEffectSpec(
            infiniteDef,
            sourceAsc: teamAsc,
            targetAsc: teamAsc,
            setByCaller: ContentParameters.ToSetByCaller(parameters),
            activeEffectRegistered: active => setDomain(new CombatDomain(gameplayEffectId, active.Handle,
                parameters is null ? null : ContentParameters.Merge(null, parameters))));

        // 先验证新领域 GE 满足标签准入再拆除旧领域，避免新领域失败却误拆旧领域。
        if (!teamAsc.CanApplyGameplayEffect(spec))
            return false;

        if (oldDomain is not null)
            setDomain(null);

        var result = teamAsc.ApplyGameplayEffect(spec);
        if (!result.Success || result.Handle is null)
        {
            setDomain(null);
            return false;
        }

        return true;
    }

    private static GameplayEffectDefDto BuildInfiniteDomainEffect(GameplayEffectDefDto source)
    {
        return new GameplayEffectDefDto
        {
            Id = source.Id,
            DisplayNameId = source.DisplayNameId,
            DurationPolicy = EDurationPolicy.Infinite,
            DurationTurns = 0,
            PeriodTurns = source.PeriodTurns,
            StackingPolicy = source.StackingPolicy,
            MaxStacks = source.MaxStacks,
            LifestealScale = source.LifestealScale,
            PersistAcrossLifeBars = source.PersistAcrossLifeBars,
            Modifiers = [.. source.Modifiers],
            Executions = [.. source.Executions],
            GrantedTags = [.. source.GrantedTags],
            ApplicationRequiredTags = [.. source.ApplicationRequiredTags],
            ApplicationBlockedTags = [.. source.ApplicationBlockedTags],
            OngoingRequiredTags = [.. source.OngoingRequiredTags],
            ImmunityTags = [.. source.ImmunityTags],
            RemoveEffectsWithTags = [.. source.RemoveEffectsWithTags],
            Hooks = source.Hooks,
            DomainBuffRefs = [.. source.DomainBuffRefs],
        };
    }

    #region domain owned buffs

    /// <summary>领域 Buff 覆盖双方；新敌人入场后补齐，原有实例不重复投放。</summary>
    internal void RefreshDomainBuffs()
    {
        using var scope = _sim.EffectBudget.TryEnter();
        if (scope is null)
            return;
        foreach (var domain in new[] { _sim.PlayerTeam.ActiveDomain, _sim.EnemyTeam.ActiveDomain })
        {
            if (domain is null || !_sim.Definitions.Store.TryGetGameplayEffect(domain.GameplayEffectId, out var def) || def.DomainBuffRefs.Count == 0)
                continue;
            if (!_domainBuffs.TryGetValue(domain.ActiveEffectHandle, out var owned))
                _domainBuffs[domain.ActiveEffectHandle] = owned = [];
            foreach (var (holder, container, enemy) in EnumerateCombatants())
            {
                if (!IsDomainActive(domain.ActiveEffectHandle))
                    break;
                foreach (var reference in def.DomainBuffRefs)
                {
                    if (!IsDomainActive(domain.ActiveEffectHandle))
                        break;
                    if (owned.Any(entry => ReferenceEquals(entry.Container, container) && entry.Instance.Def.Id == reference.BuffId && container.All.Contains(entry.Instance)))
                        continue;
                    // 先将新实例记入 owned 再触发 OnApply，确保 OnApply 顶替领域时也能完整回收。
                    OwnedDomainBuff? registered = null;
                    var instance = _sim.Buffs.AddDomainBuff(
                        _sim,
                        holder,
                        reference,
                        beforeOnApply: created =>
                        {
                            registered = new OwnedDomainBuff(holder, container, created, enemy);
                            owned.Add(registered);
                        });
                    if (instance is null)
                        continue;
                    if (!IsDomainActive(domain.ActiveEffectHandle))
                    {
                        if (registered is not null)
                            owned.Remove(registered);
                        _sim.Buffs.RemoveDomainBuff(_sim, holder, container, instance);
                        break;
                    }
                }
            }
        }
    }

    private bool IsDomainActive(Guid handle) =>
        _sim.PlayerTeam.ActiveDomain?.ActiveEffectHandle == handle || _sim.EnemyTeam.ActiveDomain?.ActiveEffectHandle == handle;

    private IEnumerable<(CombatTargetRef Holder, BuffContainer Container, EnemyUnit? Enemy)> EnumerateCombatants()
    {
        for (var i = 0; i < _sim.PlayerTeam.Characters.Count; i++)
            yield return (new(ECombatSide.Player, i), _sim.PlayerTeam.Characters[i].Buffs, null);
        for (var i = 0; i < _sim.EnemyTeam.Enemies.Count; i++)
        {
            var enemy = _sim.EnemyTeam.Enemies[i];
            if (enemy.IsAlive)
                yield return (new(ECombatSide.Enemy, i), enemy.Buffs, enemy);
        }
    }

    private void RemoveDomainBuffs(Guid handle)
    {
        if (!_domainBuffs.Remove(handle, out var owned))
            return;
        foreach (var entry in owned)
        {
            if (entry.Enemy is not null)
            {
                var currentIndex = FindLivingEnemyIndex(entry.Enemy);
                if (currentIndex < 0)
                {
                    // 来源敌人已阵亡或来自上一波：静默卸除，不向新波同槽位敌人发移除事件或钩子。
                    entry.Container.Remove(entry.Instance);
                    continue;
                }

                _sim.Buffs.RemoveDomainBuff(_sim, new CombatTargetRef(ECombatSide.Enemy, currentIndex), entry.Container, entry.Instance);
                continue;
            }

            _sim.Buffs.RemoveDomainBuff(_sim, entry.Holder, entry.Container, entry.Instance);
        }
    }

    private int FindLivingEnemyIndex(EnemyUnit enemy)
    {
        for (var i = 0; i < _sim.EnemyTeam.Enemies.Count; i++)
        {
            if (ReferenceEquals(_sim.EnemyTeam.Enemies[i], enemy))
                return enemy.IsAlive ? i : -1;
        }

        return -1;
    }

    private sealed record OwnedDomainBuff(CombatTargetRef Holder, BuffContainer Container, BuffInstance Instance, EnemyUnit? Enemy);

    #endregion
}