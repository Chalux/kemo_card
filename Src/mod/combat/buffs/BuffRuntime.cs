using System.Text.Json;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat.Condition;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;

namespace KemoCard.Mod.Combat.Buffs;

public sealed record BuffApplyResult(bool Success, BuffInstance? Instance = null, string? Error = null);

/// <summary>
/// Buff 运行时编排：投放（叠层/互斥/范围展开）、钩子节点分发、时长 tick、驱散。
/// 挂点三类：角色容器、敌人容器、手牌槽位容器；修正走 ASC 聚合器句柄，休眠=撤销句柄。
/// 钩子效果的目标由效果参数决定：<c>hookTargets</c>（self/team/allies/randomEnemy/allEnemies）与
/// <c>targetFilter</c>（<c>self</c> / <c>excludeSelf</c> + <c>condition</c>，条件主体 = 候选）。
/// </summary>
public sealed class BuffRuntime
{
    private readonly GameDefinitionRegistry _registry;
    private readonly CombatEffectExecutor _executor;
    private bool _refreshingEnemyPresence;
    private bool _refreshingTeamHp;

    public BuffRuntime(GameDefinitionRegistry registry, CombatEffectExecutor executor)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(executor);
        _registry = registry;
        _executor = executor;
    }

    #region 投放

    /// <summary>
    /// 对目标挂 buff。<c>applyScope: AllAllies</c> 的团队型 buff 会展开到全部玩家角色
    /// （各自的容器独立叠层；条件 buff 靠休眠机制决定生效与否）。
    /// </summary>
    /// <param name="source">
    /// 施加者（缺省 = 持有者）。记录在实例上，供回合结束等自触发钩子把 DOT 伤害归属回施加者。
    /// </param>
    public BuffApplyResult Apply(
        CombatSimulation simulation,
        CombatTargetRef holder,
        string buffId,
        IReadOnlyDictionary<string, object>? parameters = null,
        CombatTargetRef? source = null)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        ArgumentException.ThrowIfNullOrWhiteSpace(buffId);

        if (!_registry.Store.TryGetBuff(buffId, out var def))
            return new BuffApplyResult(false, Error: $"Unknown buffId '{buffId}'.");

        using var scope = simulation.EffectBudget.TryEnter();
        if (scope is null)
            return new BuffApplyResult(false, Error: "Synchronous effect budget exceeded.");

        if (def.ApplyScope == EBuffApplyScope.AllAllies && holder.Side == ECombatSide.Player)
        {
            BuffInstance? last = null;
            for (var i = 0; i < simulation.PlayerTeam.Characters.Count; i++)
            {
                var result = ApplyToHolder(simulation, new CombatTargetRef(ECombatSide.Player, i), def, parameters, source);
                if (result.Instance is not null)
                    last = result.Instance;
            }

            return new BuffApplyResult(true, last);
        }

        return ApplyToHolder(simulation, holder, def, parameters, source);
    }

    private BuffApplyResult ApplyToHolder(
        CombatSimulation simulation,
        CombatTargetRef holder,
        BuffDto def,
        IReadOnlyDictionary<string, object>? parameters,
        CombatTargetRef? applier)
    {
        var container = TryResolveContainer(simulation, holder);
        if (container is null)
            return new BuffApplyResult(false, Error: "目标没有 buff 容器（队伍账本不是合法挂点）。");

        if ((def.EffectiveTags.Contains(CombatConstants.VirusTag, StringComparer.Ordinal) && container.HasTag(BuiltinBuffTags.TraitImmuneVirus)) ||
            (def.EffectiveTags.Contains(CombatConstants.PoisonTag, StringComparer.Ordinal) && container.HasTag(BuiltinBuffTags.TraitImmunePoison)) ||
            (def.EffectiveTags.Contains(CombatConstants.SealedTag, StringComparer.Ordinal) && container.HasTag(BuiltinBuffTags.TraitImmuneSeal)))
            return new BuffApplyResult(true);

        var instance = StackOrAdd(simulation, container, holder, def, parameters, applier ?? holder);
        // 新挂 / 叠层的 Buff 可能立刻满足或打破其它持有者条件（如 HasTaunt、BuffStacksAtLeast），
        // 必须当场重估休眠，而不是等到下个回合开始。
        RefreshHolderDormancy(simulation, holder);
        RefreshEnemyPresenceConditions(simulation);
        if (holder.Side == ECombatSide.Enemy && def.EffectiveTags.Any(BuiltinBuffTags.IsDebuffTag))
            FireDebuffAppliedToEnemy(simulation, holder);
        return new BuffApplyResult(true, instance);
    }

    /// <summary>叠层/互斥/新建的统一入口；onApply / onRemove / onStackChanged 钩子在此补发。</summary>
    private BuffInstance StackOrAdd(
        CombatSimulation simulation,
        BuffContainer container,
        CombatTargetRef holder,
        BuffDto def,
        IReadOnlyDictionary<string, object>? parameters,
        CombatTargetRef applier)
    {
        var holderRef = new BuffHolderRef(holder);

        // 先发布完整替换结果，再分发移除钩子；重入投放以最后一次提交为准。
        // 同 ID 非 Replace（如 Refresh/Add）的互斥组 Buff 不应先被自己移除，保护时长刷新与叠层语义。
        var conflicts = container.All.Where(instance => !instance.IsDomainOwned && (
            (!string.IsNullOrWhiteSpace(def.ExclusiveGroup) &&
                instance.Def.ExclusiveGroup == def.ExclusiveGroup &&
                (def.StackRule == EBuffStackRule.Replace || instance.Def.Id != def.Id)) ||
            (def.StackRule == EBuffStackRule.Replace && instance.Def.Id == def.Id))).ToArray();
        var removedInstances = new List<BuffInstance>(conflicts.Length);
        foreach (var conflict in conflicts)
        {
            if (!container.Remove(conflict))
                continue;
            removedInstances.Add(conflict);
            simulation.Presentation.Emit(new BuffRemovedEvent(holderRef, conflict.Def.Id));
        }

        var existing = container.All.FirstOrDefault(instance => !instance.IsDomainOwned && instance.Def.Id == def.Id);
        if (existing is not null)
        {
            var effectiveMaxStacks = container.ResolveEffectiveMaxStacks(def);
            existing.EffectiveMaxStacks = effectiveMaxStacks;
            switch (def.StackRule)
            {
                case EBuffStackRule.Add:
                    var stacksBefore = existing.Stacks;
                    existing.AddStack(effectiveMaxStacks);
                    if (existing.Stacks != stacksBefore)
                    {
                        existing.RegisterModifiers(GetAsc(simulation, holder));
                        container.RefreshStackScaledModifiers(def.Id);
                        RefreshHolderDormancy(simulation, holder);
                        simulation.Presentation.Emit(new BuffStacksChangedEvent(holderRef, def.Id, existing.Stacks));
                        if (!existing.IsDormant)
                            FireHook(simulation, holder, existing, def.Hooks.OnStackChanged);
                    }
                    return existing;
                case EBuffStackRule.AddAndRefresh:
                    var prevStacks = existing.Stacks;
                    existing.AddStackAndRefresh(effectiveMaxStacks);
                    if (existing.Stacks != prevStacks)
                    {
                        existing.RegisterModifiers(GetAsc(simulation, holder));
                        container.RefreshStackScaledModifiers(def.Id);
                        RefreshHolderDormancy(simulation, holder);
                        simulation.Presentation.Emit(new BuffStacksChangedEvent(holderRef, def.Id, existing.Stacks));
                        if (!existing.IsDormant)
                            FireHook(simulation, holder, existing, def.Hooks.OnStackChanged);
                    }
                    return existing;
                case EBuffStackRule.Refresh:
                    existing.RefreshDuration();
                    return existing;
                case EBuffStackRule.Independent:
                    if (container.All.Count(item => !item.IsDomainOwned && item.Def.Id == def.Id) >= effectiveMaxStacks)
                        return existing;
                    break;
            }
        }

        var instance = container.Add(def, parameters, BuildConditionContext(simulation, holder), applier);
        if (holder.Side == ECombatSide.Player)
            RefreshTeamStackScaledModifiers(simulation);
        // 提交冲突移除与新实例后再重估休眠，钩子看到的是最终生效状态。
        RefreshHolderDormancy(simulation, holder);
        simulation.Presentation.Emit(new BuffAppliedEvent(holderRef, def.Id, instance.Stacks));
        foreach (var removed in removedInstances)
        {
            if (!removed.IsDormant)
                FireHook(simulation, holder, removed, removed.Def.Hooks.OnRemove);
        }
        if (container.All.Contains(instance) && !instance.IsDormant)
            FireHook(simulation, holder, instance, def.Hooks.OnApply);
        return instance;
    }

    /// <summary>驱散：按 buffId 或 tag 集匹配；带 <see cref="BuiltinBuffTags.Undispellable"/> 的一律跳过。</summary>
    public int Dispel(
        CombatSimulation simulation,
        CombatTargetRef holder,
        string? buffId = null,
        IReadOnlyList<string>? withTags = null)
    {
        var container = TryResolveContainer(simulation, holder);
        if (container is null)
            return 0;

        var toRemove = container.All.Where(instance => MatchesDispel(instance, buffId, withTags)).ToList();
        var removedCount = 0;
        foreach (var instance in toRemove)
        {
            if (!container.Remove(instance))
                continue;
            removedCount++;
            simulation.Presentation.Emit(new BuffRemovedEvent(new BuffHolderRef(holder), instance.Def.Id));
            if (!instance.IsDormant)
                FireHook(simulation, holder, instance, instance.Def.Hooks.OnRemove);
        }

        RefreshHolderDormancy(simulation, holder);
        RefreshEnemyPresenceConditions(simulation);
        return removedCount;
    }

    /// <summary>开始时同时快照角色 Buff / GE；移除钩子新建的效果不进入本次驱散。</summary>
    public int DispelDebuffs(CombatSimulation simulation, CombatTargetRef holder)
    {
        var container = TryResolveContainer(simulation, holder);
        var asc = GetAsc(simulation, holder);
        if (container is null || asc is null)
            return 0;
        var buffs = container.All.Where(instance => !instance.IsDomainOwned &&
            !instance.Def.EffectiveTags.Contains(BuiltinBuffTags.Undispellable) &&
            instance.Def.EffectiveTags.Any(BuiltinBuffTags.IsDebuffTag)).ToArray();
        var effects = asc.ActiveEffects.Where(effect =>
            !effect.Def.GrantedTags.Contains(BuiltinBuffTags.Undispellable) &&
            effect.Def.GrantedTags.Any(BuiltinBuffTags.IsDebuffTag)).Select(effect => effect.Handle).ToArray();
        var removed = 0;
        foreach (var instance in buffs)
        {
            if (!container.Remove(instance))
                continue;
            removed++;
            simulation.Presentation.Emit(new BuffRemovedEvent(new BuffHolderRef(holder), instance.Def.Id));
            if (!instance.IsDormant)
                FireHook(simulation, holder, instance, instance.Def.Hooks.OnRemove);
        }
        foreach (var handle in effects)
            if (asc.RemoveActiveEffect(handle)) removed++;
        RefreshHolderDormancy(simulation, holder);
        RefreshEnemyPresenceConditions(simulation);
        return removed;
    }

    private static bool MatchesDispel(BuffInstance instance, string? buffId, IReadOnlyList<string>? withTags)
    {
        if (instance.IsDomainOwned || instance.Def.EffectiveTags.Contains(BuiltinBuffTags.Undispellable))
            return false;

        if (!string.IsNullOrWhiteSpace(buffId) &&
            string.Equals(instance.Def.Id, buffId, StringComparison.Ordinal))
            return true;

        if (withTags is { Count: > 0 } &&
            withTags.Any(tag => instance.Def.EffectiveTags.Contains(tag, StringComparer.Ordinal)))
            return true;

        return false;
    }

    #endregion

    #region 钩子节点

    /// <summary>换条为状态重置而非驱散：包括不可驱散状态，不触发会重建状态的移除钩子。</summary>
    internal void ResetEnemyLifeBar(CombatSimulation simulation, int enemyIndex)
    {
        var enemy = simulation.EnemyTeam.Enemies[enemyIndex];
        var holder = new BuffHolderRef(new(ECombatSide.Enemy, enemyIndex));
        foreach (var instance in enemy.Buffs.All.ToArray())
            if (!instance.IsDomainOwned && !instance.Def.PersistAcrossLifeBars && enemy.Buffs.Remove(instance))
                simulation.Presentation.Emit(new BuffRemovedEvent(holder, instance.Def.Id));
        foreach (var effect in enemy.Asc.ActiveEffects.ToArray())
            if (!effect.Def.PersistAcrossLifeBars)
                enemy.Asc.RemoveActiveEffect(effect.Handle, invokeRemoveHooks: false);
        enemy.Asc.SetBaseValue(AttributeIds.Shield, 0f);
        RefreshEnemyPresenceConditions(simulation);
    }

    /// <summary>每个入场敌人只作为本次钩子的默认目标，不重放阶层开始钩子。</summary>
    internal void FireEnemyEntered(CombatSimulation simulation, int enemyIndex)
    {
        if (enemyIndex < 0 || enemyIndex >= simulation.EnemyTeam.Enemies.Count || !simulation.EnemyTeam.Enemies[enemyIndex].IsAlive)
            return;
        var target = new CombatTargetRef(ECombatSide.Enemy, enemyIndex);
        for (var i = 0; i < simulation.PlayerTeam.Characters.Count; i++)
        {
            var character = simulation.PlayerTeam.Characters[i];
            foreach (var instance in character.Buffs.All.ToArray())
                if (!instance.IsDormant && character.Buffs.All.Contains(instance))
                    FireHook(simulation, new(ECombatSide.Player, i), instance, instance.Def.Hooks.OnEnemyEntered, defaultTargets: [target]);
        }
    }

    /// <summary>领域持有独立 Buff 实例，不与普通同名投放互相覆盖；在 onApply 之前执行登记回调以便领域被顶替时也能完整回收。</summary>
    internal BuffInstance? AddDomainBuff(
        CombatSimulation simulation,
        CombatTargetRef holder,
        BuffRefDto reference,
        Action<BuffInstance>? beforeOnApply = null)
    {
        using var scope = simulation.EffectBudget.TryEnter();
        if (scope is null)
            return null;
        var container = TryResolveContainer(simulation, holder);
        if (container is null || !_registry.Store.TryGetBuff(reference.BuffId, out var def))
            return null;
        var instance = container.Add(def, reference.Params, BuildConditionContext(simulation, holder));
        instance.IsDomainOwned = true;
        beforeOnApply?.Invoke(instance);
        // 领域先发布所属槽位，再重估休眠 / 队级缩放 / 敌方存在条件，最后发 onApply。
        RefreshHolderDormancy(simulation, holder);
        if (holder.Side == ECombatSide.Enemy)
            RefreshEnemyPresenceConditions(simulation);
        simulation.Presentation.Emit(new BuffAppliedEvent(new BuffHolderRef(holder), def.Id, instance.Stacks));
        if (container.All.Contains(instance) && !instance.IsDormant)
            FireHook(simulation, holder, instance, def.Hooks.OnApply);
        return instance;
    }

    internal void RemoveDomainBuff(CombatSimulation simulation, CombatTargetRef holder, BuffContainer container, BuffInstance instance)
    {
        if (!container.Remove(instance))
            return;
        simulation.Presentation.Emit(new BuffRemovedEvent(new BuffHolderRef(holder), instance.Def.Id));
        if (!instance.IsDormant)
            FireHook(simulation, holder, instance, instance.Def.Hooks.OnRemove);
        RefreshHolderDormancy(simulation, holder);
    }

    /// <summary>消耗目标身上指定 Buff 的指定层数；归 0 时移除并触发 onRemove，否则触发 onStackChanged。</summary>
    public int ConsumeStacks(CombatSimulation simulation, CombatTargetRef holder, string buffId, int count)
    {
        if (count <= 0 || string.IsNullOrWhiteSpace(buffId))
            return 0;

        var container = TryResolveContainer(simulation, holder);
        var instance = container?.Find(buffId);
        if (container is null || instance is null || instance.IsDormant)
            return 0;

        var before = instance.Stacks;
        if (!container.ConsumeStacks(instance, count, out var remaining))
            return 0;

        var holderRef = new BuffHolderRef(holder);
        if (remaining <= 0)
        {
            simulation.Presentation.Emit(new BuffRemovedEvent(holderRef, buffId));
            FireHook(simulation, holder, instance, instance.Def.Hooks.OnRemove);
        }
        else
        {
            simulation.Presentation.Emit(new BuffStacksChangedEvent(holderRef, buffId, remaining));
            FireHook(simulation, holder, instance, instance.Def.Hooks.OnStackChanged);
        }

        RefreshHolderDormancy(simulation, holder);
        RefreshEnemyPresenceConditions(simulation);
        if (holder.Side == ECombatSide.Player)
            simulation.SyncMarbleThresholds();
        return before - remaining;
    }

    /// <summary>
    /// 战斗条件（持有者条件、盘面/层数联动等）变化后：重算全队所有角色的 <see cref="EMagnitudeKind.BuffStacksScaled"/> 修正，
    /// 保证 <c>teamWide: true</c> 的修正即时读到其他角色层数 / 休眠变化。
    /// </summary>
    private static void RefreshTeamStackScaledModifiers(CombatSimulation simulation, string? changedBuffId = null)
    {
        foreach (var character in simulation.PlayerTeam.Characters)
        {
            if (changedBuffId is null)
                character.Buffs.RefreshAllStackScaledModifiers();
            else
                character.Buffs.RefreshStackScaledModifiers(changedBuffId);
        }
    }

    /// <summary>按持有者当前状态重估其容器内全部 Buff 的休眠状态（属性/层数/标签变化后立即生效）。</summary>
    private void RefreshHolderDormancy(CombatSimulation simulation, CombatTargetRef holder)
    {
        var container = TryResolveContainer(simulation, holder);
        if (container is null)
            return;
        container.EvaluateDormancy(BuildConditionContext(simulation, holder));
        if (holder.Side == ECombatSide.Player)
            RefreshTeamStackScaledModifiers(simulation);
    }

    /// <summary>敌方标签/存活状态改变后立即同步存在条件，不提前重估出牌或回合条件。</summary>
    internal void RefreshEnemyPresenceConditions(CombatSimulation simulation)
    {
        if (_refreshingEnemyPresence)
            return;
        _refreshingEnemyPresence = true;
        try
        {
            foreach (var (holder, container, _) in SnapshotContainers(simulation))
                container.EvaluateDormancy(BuildConditionContext(simulation, holder), BuiltinCombatConditions.EnemyHasBuffTag);
        }
        finally { _refreshingEnemyPresence = false; }
        RefreshTeamStackScaledModifiers(simulation);
        if (simulation.Phase == KemoCard.Mod.Combat.StateMachine.ECombatPhase.Player)
            simulation.EnemyIntents.RefreshAll();
    }

    /// <summary>队伍共享生命变化后立即同步生命比例条件（如 TeamHpRatioAtMost）。</summary>
    internal void RefreshTeamHpDormancy(CombatSimulation simulation)
    {
        if (_refreshingTeamHp)
            return;
        _refreshingTeamHp = true;
        try
        {
            foreach (var (holder, container, _) in SnapshotContainers(simulation))
            {
                if (holder.Side == ECombatSide.Player)
                {
                    container.EvaluateDormancy(BuildConditionContext(simulation, holder), BuiltinCombatConditions.TeamHpRatioAtMost);
                    container.EvaluateDormancy(BuildConditionContext(simulation, holder), BuiltinCombatConditions.TeamHpRatioAbove);
                }
            }
        }
        finally { _refreshingTeamHp = false; }
    }

    /// <summary>批次快照后逐条复查：本轮刚被击杀 / 已被新波同槽位实例顶替的敌人不再触发钩子、tick 或注册修正。</summary>
    private bool IsHolderActive(CombatSimulation simulation, CombatTargetRef holder, BuffContainer container)
    {
        if (holder.Side != ECombatSide.Enemy)
            return true;
        if (holder.Index < 0 || holder.Index >= simulation.EnemyTeam.Enemies.Count)
            return false;
        return simulation.EnemyTeam.Enemies[holder.Index].IsAlive &&
            ReferenceEquals(TryResolveContainer(simulation, holder), container);
    }

    /// <summary>回合开始：重估休眠 + 触发 onTurnStart（支持 per-effect <c>turnInterval</c> 按波内回合计数分档触发）。</summary>
    public void FireTurnStart(CombatSimulation simulation, bool expireBoundary = true)
    {
        if (expireBoundary)
            ExpireTurnStartBuffs(simulation);
        foreach (var (holder, container, instances) in SnapshotContainers(simulation))
        {
            if (!IsHolderActive(simulation, holder, container))
                continue;
            container.EvaluateDormancy(BuildConditionContext(simulation, holder));
            // 钩子可能对自己容器挂/删 buff，必须快照枚举（活列表枚举中修改会抛异常）。
            // 无论是否休眠，回合初都先清本回合次数门闩，避免休眠跨回合后残留旧门闩。
            foreach (var instance in instances)
            {
                if (!IsHolderActive(simulation, holder, container) || !container.All.Contains(instance))
                    continue;
                instance.ResetTurnFlags();
                if (instance.IsDormant)
                    continue;
                FireHook(simulation, holder, instance, instance.Def.Hooks.OnTurnStart, gateTurnInterval: true);
            }
        }
        RefreshTeamStackScaledModifiers(simulation);
    }

    /// <summary>
    /// 充能球触发结算后：对<b>参与本次产球</b>的角色触发全部 <c>onOrbTriggered</c> 钩子；
    /// 未参与本次产球的角色仅触发显式声明 <c>anyProducer: true</c> 的 <c>onOrbTriggered</c> 钩子
    /// （配合 <c>oncePerTurn</c> 即"每回合仅 1 次"）。
    /// </summary>
    public void FireOrbTriggered(CombatSimulation simulation, IReadOnlyCollection<int> producerIndexes)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        ArgumentNullException.ThrowIfNull(producerIndexes);
        if (producerIndexes.Count == 0)
            return;

        var producerSet = producerIndexes as HashSet<int> ?? [.. producerIndexes];
        for (var index = 0; index < simulation.PlayerTeam.Characters.Count; index++)
        {
            if (!TryGetCharacter(simulation, index, out var character, out _))
                continue;

            var isProducer = producerSet.Contains(index);
            var holder = new CombatTargetRef(ECombatSide.Player, index);
            foreach (var instance in character.Buffs.All.ToArray())
            {
                if (instance.IsDormant || !character.Buffs.All.Contains(instance))
                    continue;

                var hooks = instance.Def.Hooks.OnOrbTriggered;
                if (hooks.Count == 0)
                    continue;

                if (isProducer)
                {
                    FireHook(simulation, holder, instance, hooks);
                    continue;
                }

                var anyProducerHooks = hooks
                    .Where(effectRef => IsTrueFlag(MergeEffectParams(effectRef, instance.InstanceParams).Params, "anyProducer"))
                    .ToArray();
                if (anyProducerHooks.Length > 0)
                    FireHook(simulation, holder, instance, anyProducerHooks);
            }
        }
    }

    public void FireOrbAutoTriggered(CombatSimulation simulation) =>
        FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnOrbAutoTriggered);

    /// <summary>星爆：充能球队列充满后、执行充能球效果之前，对全队角色各触发一次。</summary>
    public void FireStarburst(CombatSimulation simulation) =>
        FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnStarburst);

    public void FireOrbGranted(CombatSimulation simulation) =>
        FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnOrbGranted);

    public void FireAnyAllyActiveSkillCast(CombatSimulation simulation, int casterIndex) =>
        FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnAnyAllyActiveSkillCast);

    public void FireAnyAllyCardSettled(CombatSimulation simulation, int casterIndex) =>
        FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnAnyAllyCardSettled);

    public void FireAnyAllyCounterattack(CombatSimulation simulation, int counterIndex) =>
        FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnAnyAllyCounterattack);

    public void FireAnyAllyShieldGained(CombatSimulation simulation, int targetIndex) =>
        FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnAnyAllyShieldGained);

    public void FireDebuffAppliedToEnemy(CombatSimulation simulation, CombatTargetRef enemyTarget) =>
        FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnDebuffAppliedToEnemy, defaultTargets: [enemyTarget]);

    public void FireEnemyKilled(CombatSimulation simulation, int killerSlotIndex)
    {
        if (!TryGetCharacter(simulation, killerSlotIndex, out var character, out _))
            return;
        var holder = new CombatTargetRef(ECombatSide.Player, killerSlotIndex);
        foreach (var instance in character.Buffs.All.ToArray())
        {
            if (!instance.IsDormant && character.Buffs.All.Contains(instance))
                FireHook(simulation, holder, instance, instance.Def.Hooks.OnEnemyKilled);
        }
    }

    public void FireBeforeMarbleAttackSettle(CombatSimulation simulation, int ownerSlotIndex) =>
        FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnBeforeMarbleAttackSettle);

    public void FireMarbleSettled(CombatSimulation simulation, int ownerSlotIndex) =>
        FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnMarbleSettled);

    /// <summary>单颗弹珠离场结算完成后（离盘 / 过期 / 困球）：对全队角色各分发一次 onMarbleBallSettled。</summary>
    public void FireMarbleBallSettled(CombatSimulation simulation) =>
        FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnMarbleBallSettled);

    /// <summary>玩家成功发射一颗弹珠后：对全队角色各分发一次 onMarbleLaunched。</summary>
    public void FireMarbleLaunched(CombatSimulation simulation) =>
        FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnMarbleLaunched);

    public void FireCSkillSettled(CombatSimulation simulation, int ownerSlotIndex) =>
        FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnCSkillSettled);

    public void FireCardDiscarded(CombatSimulation simulation, int ownerIndex, int count)
    {
        for (var i = 0; i < count; i++)
            FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnCardDiscarded);
    }

    public void FireMarbleCountMilestone(CombatSimulation simulation, int steps)
    {
        for (var i = 0; i < steps; i++)
            FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnMarbleCountMilestone);
    }

    /// <summary>弹珠阶段开始（全部额外弹珠已入队）：对全队角色各分发一次 onMarblePhaseStart。</summary>
    public void FireMarblePhaseStart(CombatSimulation simulation) =>
        FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnMarblePhaseStart);

    /// <summary>弹珠连锁成功触发（至少命中 1 枚撞钉）后：对全队角色各分发一次 onMarbleChainTriggered。</summary>
    public void FireMarbleChainTriggered(CombatSimulation simulation) =>
        FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnMarbleChainTriggered);

    /// <summary>任意充能撞钉触发后：对全队角色各分发一次 onChargePegTriggered。</summary>
    public void FireChargePegTriggered(CombatSimulation simulation) =>
        FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnChargePegTriggered);

    /// <summary>毁灭（非治疗）结算后：对全队角色各分发一次 onDestructionTriggered。</summary>
    public void FireDestructionTriggered(CombatSimulation simulation) =>
        FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnDestructionTriggered);

    /// <summary>治疗毁灭（<c>heal: true</c>）结算后：对全队角色各分发一次 onHealDestructionTriggered。</summary>
    public void FireHealDestructionTriggered(CombatSimulation simulation) =>
        FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnHealDestructionTriggered);

    private bool _firingDecrescendoReset;

    /// <summary>渐弱序列重置为 1 时：对全队角色各分发一次 onDecrescendoReset（防重入）。</summary>
    public void FireDecrescendoReset(CombatSimulation simulation)
    {
        if (_firingDecrescendoReset)
            return;
        _firingDecrescendoReset = true;
        try
        {
            FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnDecrescendoReset);
        }
        finally
        {
            _firingDecrescendoReset = false;
        }
    }

    /// <summary>渐弱等级上升达到新值时：对全队角色各分发一次 onDecrescendoReached。</summary>
    public void FireDecrescendoReached(CombatSimulation simulation) =>
        FireForAllPlayerCharacters(simulation, instance => instance.Def.Hooks.OnDecrescendoReached);

    internal void FireShieldDepleted(CombatSimulation simulation, int index)
    {
        var character = simulation.PlayerTeam.Characters[index];
        foreach (var instance in character.Buffs.All.ToArray())
            if (!instance.IsDormant && character.Buffs.All.Contains(instance))
                FireHook(simulation, new(ECombatSide.Player, index), instance, instance.Def.Hooks.OnShieldDepleted);

        FireForAllPlayerCharacters(
            simulation,
            instance => instance.Def.Hooks.OnAnyAllyShieldDepleted,
            defaultTargets: [new CombatTargetRef(ECombatSide.Player, index)]);
    }

    private void FireForAllPlayerCharacters(
        CombatSimulation simulation,
        Func<BuffInstance, IReadOnlyList<EffectRefDto>> selectHooks,
        IReadOnlyList<CombatTargetRef>? defaultTargets = null)
    {
        for (var index = 0; index < simulation.PlayerTeam.Characters.Count; index++)
        {
            if (!TryGetCharacter(simulation, index, out var character, out _))
                continue;

            var holder = new CombatTargetRef(ECombatSide.Player, index);
            foreach (var instance in character.Buffs.All.ToArray())
            {
                if (instance.IsDormant || !character.Buffs.All.Contains(instance))
                    continue;
                FireHook(simulation, holder, instance, selectHooks(instance), defaultTargets: defaultTargets);
            }
        }
    }

    /// <summary>回合结束：先触发 onTurnEnd，再递减时长，到期者触发 onRemove 并移除。</summary>
    public void FireTurnEnd(CombatSimulation simulation)
    {
        foreach (var (holder, container, instances) in SnapshotContainers(simulation))
        {
            if (!IsHolderActive(simulation, holder, container))
                continue;
            var holderRef = new BuffHolderRef(holder);
            // 以触发前的快照为本回合基准：钩子期间新增的 buff 本回合不 tick（刚挂上不应立刻扣时长）。

            foreach (var instance in instances)
            {
                if (!IsHolderActive(simulation, holder, container) || instance.IsDormant || !container.All.Contains(instance))
                    continue;
                FireHook(simulation, holder, instance, instance.Def.Hooks.OnTurnEnd);
            }

            foreach (var instance in instances)
            {
                if (!IsHolderActive(simulation, holder, container) || !container.All.Contains(instance))
                    continue;
                // 独立计时的层会随时间逐层脱落（2026-09-24）：层数变了必须重算属性修正，
                // 否则聚合器里还留着旧层数的幅度（例：两层 +6 掉成一层后仍按 +12 结算）。
                var stacksBefore = instance.Stacks;
                instance.TickTurnEnd();
                if (!instance.IsExpired && (instance.Stacks != stacksBefore || instance.HasTurnDependentModifiers))
                {
                    instance.RegisterModifiers(GetAsc(simulation, holder));
                    if (instance.Stacks != stacksBefore)
                    {
                        container.RefreshStackScaledModifiers(instance.Def.Id);
                        RefreshHolderDormancy(simulation, holder);
                        simulation.Presentation.Emit(new BuffStacksChangedEvent(holderRef, instance.Def.Id, instance.Stacks));
                        if (instance.Stacks > 0 && !instance.IsDormant)
                            FireHook(simulation, holder, instance, instance.Def.Hooks.OnStackChanged);
                    }
                }
            }

            var expired = instances.Where(instance => instance.IsExpired).ToList();
            foreach (var instance in expired)
            {
                if (!IsHolderActive(simulation, holder, container))
                    break;
                // 钩子期间可能已被驱散或被刷新（不再到期）：只对仍持有且仍到期的实例移除并补发 onRemove。
                if (!container.All.Contains(instance) || !instance.IsExpired)
                    continue;

                if (!container.Remove(instance))
                    continue;
                simulation.Presentation.Emit(new BuffRemovedEvent(holderRef, instance.Def.Id));
                if (!instance.IsDormant)
                    FireHook(simulation, holder, instance, instance.Def.Hooks.OnRemove);
                RefreshHolderDormancy(simulation, holder);
            }
        }
        RefreshTeamStackScaledModifiers(simulation);
        RefreshEnemyPresenceConditions(simulation);
    }

    /// <summary>波次（阶层）开始：触发 onWaveStart。第一波在 RunBattleStart 由状态机补发。</summary>
    public void FireWaveStart(CombatSimulation simulation, bool expireWaveBoundary = true)
    {
        if (expireWaveBoundary)
            ExpireWaveBuffs(simulation);
        foreach (var (holder, container, instances) in SnapshotContainers(simulation))
        {
            if (!IsHolderActive(simulation, holder, container))
                continue;
            foreach (var instance in instances)
            {
                if (!IsHolderActive(simulation, holder, container) || !container.All.Contains(instance))
                    continue;
                // 阶层记账在触发前清空（含休眠实例）：本阶层的"仅 1 次"从这一刻重新计数。
                instance.ResetWaveFlags();
                if (instance.IsDormant)
                    continue;
                FireHook(simulation, holder, instance, instance.Def.Hooks.OnWaveStart);
            }
        }
    }

    private (CombatTargetRef Holder, BuffContainer Container, BuffInstance[] Instances)[]
        SnapshotContainers(CombatSimulation simulation) => EnumerateContainers(simulation)
            .Select(pair => (pair.Holder, pair.Container, pair.Container.All.ToArray())).ToArray();

    /// <summary>持有者释放主动技后：触发其 onActiveSkillCast。</summary>
    public void FireActiveSkillCast(CombatSimulation simulation, int characterIndex)
    {
        if (!TryGetCharacter(simulation, characterIndex, out var character, out _))
            return;

        var holder = new CombatTargetRef(ECombatSide.Player, characterIndex);
        foreach (var instance in character.Buffs.All.ToArray())
        {
            if (instance.IsDormant || !character.Buffs.All.Contains(instance))
                continue;
            FireHook(simulation, holder, instance, instance.Def.Hooks.OnActiveSkillCast);
        }
    }

    /// <summary>
    /// 持有者打出的卡牌<b>结算完成后</b>触发其 onCardSettled（逐张，本回合内累计；2026-09-21 新增）。
    /// 与 onSlotCardPlayed 的分工：后者是槽位 buff 的"打牌瞬间（结算前）"，本钩子是角色级"结算后"。
    /// 莱因哈特被动2「本回合打出 2 张以上黄属性卡」据此接线：判定读
    /// <c>ICombatCondContext.CountCardsPlayedThisTurn</c>（该卡此时已登记进本回合出牌表）。
    /// </summary>
    public void FireCardSettled(CombatSimulation simulation, int characterIndex)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        if (!TryGetCharacter(simulation, characterIndex, out var character, out _))
            return;

        var holder = new CombatTargetRef(ECombatSide.Player, characterIndex);
        foreach (var instance in character.Buffs.All.ToArray())
        {
            if (instance.IsDormant || !character.Buffs.All.Contains(instance))
                continue;

            FireHook(simulation, holder, instance, instance.Def.Hooks.OnCardSettled);
        }
    }

    /// <summary>
    /// 持有者本批次被命中 <paramref name="hits"/> 次后逐次触发其 onDamaged
    /// （2026-09-25 新增；批次与记账见 <see cref="CombatSimulation.FlushOnDamagedHits"/>）。
    /// 每次触发独立走 <c>oncePerTurn</c> 门闩——"每次受击回复"应保持默认（不设门闩）。
    /// </summary>
    public void FireOnDamagedHits(CombatSimulation simulation, int characterIndex, int hits, CombatTargetRef? attacker = null)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        if (hits <= 0 || !TryGetCharacter(simulation, characterIndex, out var character, out _))
            return;

        var holder = new CombatTargetRef(ECombatSide.Player, characterIndex);
        foreach (var instance in character.Buffs.All.ToArray())
        {
            if (instance.IsDormant || !character.Buffs.All.Contains(instance) || instance.Def.Hooks.OnDamaged.Count == 0)
                continue;

            // 逐次触发：`oncePerTurn` 之类的门闩由 FireHook 按实例自行处理；首击后可能已休眠/移除。
            for (var hit = 0; hit < hits && character.Buffs.All.Contains(instance) && !instance.IsDormant; hit++)
                FireHook(simulation, holder, instance, instance.Def.Hooks.OnDamaged, attacker: attacker);
        }
    }

    /// <summary>致命伤害可由钩子授予免疫抵消；次数门闩按战斗实例保存。</summary>
    internal void FireBeforeFatalDamage(CombatSimulation simulation, CombatTargetRef holder)
    {
        var container = TryResolveContainer(simulation, holder);
        if (container is null)
            return;
        foreach (var instance in container.All.ToArray())
        {
            if (!instance.IsDormant && container.All.Contains(instance))
                FireHook(simulation, holder, instance, instance.Def.Hooks.OnBeforeFatalDamage);
        }
    }

    internal void ExpireTurnStartBuffs(CombatSimulation simulation)
    {
        ExpireDuration(simulation, EBuffDurationType.UntilNextTurnStart);
        RefreshEnemyPresenceConditions(simulation);
    }

    internal void ExpireWaveBuffs(CombatSimulation simulation)
    {
        ExpireDuration(simulation, EBuffDurationType.Wave);
        RefreshEnemyPresenceConditions(simulation);
    }

    private void ExpireDuration(CombatSimulation simulation, EBuffDurationType durationType)
    {
        foreach (var (holder, container, instances) in SnapshotContainers(simulation))
        {
            if (!IsHolderActive(simulation, holder, container))
                continue;
            foreach (var instance in instances)
            {
                if (!IsHolderActive(simulation, holder, container))
                    break;
                if (instance.Def.DurationType != durationType || !container.Remove(instance))
                    continue;
                simulation.Presentation.Emit(new BuffRemovedEvent(new BuffHolderRef(holder), instance.Def.Id));
                if (!instance.IsDormant)
                    FireHook(simulation, holder, instance, instance.Def.Hooks.OnRemove);
                RefreshHolderDormancy(simulation, holder);
            }
        }
    }

    #endregion

    #region 目标与容器解析

    private BuffContainer? TryResolveContainer(CombatSimulation simulation, CombatTargetRef holder) =>
        holder.Side switch
        {
            ECombatSide.Player when holder.Index >= 0 &&
                holder.Index < simulation.PlayerTeam.Characters.Count =>
                simulation.PlayerTeam.Characters[holder.Index].Buffs,
            ECombatSide.Enemy when holder.Index >= 0 &&
                holder.Index < simulation.EnemyTeam.Enemies.Count =>
                simulation.EnemyTeam.Enemies[holder.Index].Buffs,
            _ => null,
        };

    private static AbilitySystemComponent? GetAsc(CombatSimulation simulation, CombatTargetRef holder)
    {
        if (holder.Side == ECombatSide.Player &&
            holder.Index >= 0 && holder.Index < simulation.PlayerTeam.Characters.Count)
            return simulation.PlayerTeam.Characters[holder.Index].Asc;
        if (holder.Side == ECombatSide.Enemy &&
            holder.Index >= 0 && holder.Index < simulation.EnemyTeam.Enemies.Count)
            return simulation.EnemyTeam.Enemies[holder.Index].Asc;
        return null;
    }

    /// <summary>
    /// 持有者的条件上下文（2026-09-26）：身份类条件的主体 = 持有者；回合/出牌统计走仿真。
    /// </summary>
    private static CombatCondContext BuildConditionContext(CombatSimulation simulation, CombatTargetRef holder)
    {
        var (elementFlags, raceFlags) = CombatIdentity.Resolve(simulation, holder);
        return new CombatCondContext(simulation, holder, elementFlags, raceFlags);
    }

    /// <summary>枚举角色和敌人的 buff 容器。</summary>
    private IEnumerable<(CombatTargetRef Holder, BuffContainer Container)> EnumerateContainers(
        CombatSimulation simulation)
    {
        for (var i = 0; i < simulation.PlayerTeam.Characters.Count; i++)
        {
            var character = simulation.PlayerTeam.Characters[i];
            yield return (new CombatTargetRef(ECombatSide.Player, i), character.Buffs);
        }

        for (var i = 0; i < simulation.EnemyTeam.Enemies.Count; i++)
        {
            if (!simulation.EnemyTeam.Enemies[i].IsAlive)
                continue;
            yield return (new CombatTargetRef(ECombatSide.Enemy, i), simulation.EnemyTeam.Enemies[i].Buffs);
        }
    }

    private static bool TryGetCharacter(
        CombatSimulation simulation,
        int characterIndex,
        out CharacterBattleInstance character,
        out string? error)
    {
        if (characterIndex < 0 || characterIndex >= simulation.PlayerTeam.Characters.Count)
        {
            character = null!;
            error = "角色索引无效。";
            return false;
        }

        character = simulation.PlayerTeam.Characters[characterIndex];
        error = null;
        return true;
    }

    /// <summary>
    /// 钩子效果目标解析（委托 <see cref="CombatTargetSelector"/>）：按单个效果引用的合并参数
    /// （效果参数 + 实例挂载参数）解析 <c>hookTargets</c> / <c>targetFilter</c>，缺省为来源自身。
    /// </summary>
    private static IReadOnlyList<CombatTargetRef> ResolveHookTargets(
        CombatSimulation simulation,
        CombatTargetRef source,
        IReadOnlyDictionary<string, object>? mergedParams) =>
        CombatTargetSelector.Resolve(simulation, source, mergedParams);

    #endregion

    #region 钩子执行

    private void FireHook(
        CombatSimulation simulation,
        CombatTargetRef holder,
        BuffInstance instance,
        IReadOnlyList<EffectRefDto> hooks,
        bool gateTurnInterval = false,
        CombatTargetRef? attacker = null,
        IReadOnlyList<CombatTargetRef>? defaultTargets = null)
    {
        if (hooks.Count == 0)
            return;

        foreach (var effectRef in hooks)
        {
            var merged = MergeEffectParams(effectRef, instance.InstanceParams);
            if (gateTurnInterval && !PassesTurnInterval(simulation, merged))
                continue;

            var limitKey = merged.Params?.GetValueOrDefault("limitKey")?.ToString();
            if (string.IsNullOrWhiteSpace(limitKey))
                limitKey = effectRef.EffectId;
            var triggerInterval = merged.Params is not null
                ? ContentParameters.ReadInt(merged.Params, "triggerInterval", 0)
                : 0;
            var turnTriggerInterval = merged.Params is not null
                ? ContentParameters.ReadInt(merged.Params, "turnTriggerInterval", 0)
                : 0;

            var oncePerTurn = IsOncePerTurn(merged.Params);
            var maxPerTurn = merged.Params is not null ? ContentParameters.ReadInt(merged.Params, "maxPerTurn", 0) : 0;
            var oncePerWave = IsOncePerWave(merged.Params);
            var oncePerCombat = IsTrueFlag(merged.Params, "oncePerCombat");
            if (!instance.CanFireHook(limitKey, oncePerTurn, oncePerWave, oncePerCombat, maxPerTurn))
                continue;
            var effectiveSelectorParams = _registry.Store.TryGetEffect(effectRef.EffectId, out var effectDef) &&
                effectDef.Params is { Count: > 0 }
                ? ContentParameters.Merge(effectDef.Params, merged.Params)
                : merged.Params;
            var isAttackerHook = string.Equals(effectiveSelectorParams?.GetValueOrDefault("hookTargets")?.ToString(), "attacker", StringComparison.Ordinal);
            var targets = isAttackerHook
                ? attacker is { Side: ECombatSide.Enemy } target && target.Index >= 0 &&
                    target.Index < simulation.EnemyTeam.Enemies.Count && simulation.EnemyTeam.Enemies[target.Index].IsAlive
                    ? new[] { target } : []
                : defaultTargets is not null && (effectiveSelectorParams is null || !BuffActionParams.HasTargetSelector(effectiveSelectorParams))
                    ? defaultTargets : ResolveHookTargets(simulation, holder, effectiveSelectorParams);
            if (isAttackerHook)
            {
                if (targets.Count == 0)
                    continue;
                if (merged.Params is not null)
                {
                    var stripped = merged.Params
                        .Where(pair => !string.Equals(pair.Key, "hookTargets", StringComparison.Ordinal))
                        .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                    merged = new EffectRefDto { EffectId = merged.EffectId, Params = stripped.Count > 0 ? stripped : null };
                }
            }
            if (triggerInterval > 1 || turnTriggerInterval > 1 || oncePerTurn || oncePerWave || oncePerCombat || maxPerTurn > 0)
            {
                // 间隔计数与次数门闩都在条件、目标与执行预算通过后原子登记：未实际触发的事件不消耗间隔。
                _executor.ExecuteEffectRefWhen(merged, simulation, holder, targets, () =>
                {
                    if (!instance.CanFireHook(limitKey, oncePerTurn, oncePerWave, oncePerCombat, maxPerTurn))
                        return false;
                    if (!instance.AdvanceHookTriggerIntervals(limitKey, triggerInterval, turnTriggerInterval))
                    {
                        return false;
                    }

                    return instance.TryMarkHookFired(limitKey, oncePerTurn, oncePerWave, oncePerCombat, maxPerTurn);
                });
            }
            else
                _executor.ExecuteEffectRef(merged, simulation, holder, targets);
        }
    }

    /// <summary>钩子参数 <c>oncePerTurn: true</c> 判定（记账键用 effectId，同 buff 的不同效果互不影响）。</summary>
    private static bool IsOncePerTurn(IReadOnlyDictionary<string, object>? parameters) =>
        IsTrueFlag(parameters, "oncePerTurn");

    /// <summary>钩子参数 <c>oncePerWave: true</c> 判定（记账周期 = 整个阶层）。</summary>
    private static bool IsOncePerWave(IReadOnlyDictionary<string, object>? parameters) =>
        IsTrueFlag(parameters, "oncePerWave");

    private static bool IsTrueFlag(IReadOnlyDictionary<string, object>? parameters, string key)
    {
        if (parameters is null || !parameters.TryGetValue(key, out var value) || value is null)
            return false;

        return value is bool flag
            ? flag
            : string.Equals(value.ToString(), "true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>波内每 N 回合触发：效果参数 <c>turnInterval</c>（N ≥ 1）；未配置则每回合触发。</summary>
    private static bool PassesTurnInterval(
        CombatSimulation simulation,
        EffectRefDto effectRef)
    {
        if (effectRef.Params is null ||
            !effectRef.Params.TryGetValue("turnInterval", out var value) ||
            value is null)
            return true;

        return int.TryParse(value.ToString(), out var interval) &&
            interval > 0 &&
            simulation.TurnsIntoWave > 0 &&
            simulation.TurnsIntoWave % interval == 0;
    }

    /// <summary>挂载参数覆盖效果引用参数（载荷可配）。</summary>
    private static EffectRefDto MergeEffectParams(EffectRefDto effectRef, IReadOnlyDictionary<string, object>? overrides)
    {
        if (overrides is null || overrides.Count == 0 || effectRef.Params is null || effectRef.Params.Count == 0)
        {
            return overrides is null || overrides.Count == 0
                ? effectRef
                : new EffectRefDto
                {
                    EffectId = effectRef.EffectId,
                    Params = new Dictionary<string, object>(overrides, StringComparer.Ordinal),
                };
        }

        var merged = new Dictionary<string, object>(effectRef.Params, StringComparer.Ordinal);
        foreach (var (key, value) in overrides)
            merged[key] = value;
        return new EffectRefDto { EffectId = effectRef.EffectId, Params = merged };
    }

    #endregion
}
