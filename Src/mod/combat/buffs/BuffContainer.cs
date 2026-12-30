using KemoCard.Frame.Condition;
using KemoCard.Domain.Condition;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat.Condition;
using KemoCard.Mod.Combat.Runtime;

namespace KemoCard.Mod.Combat.Buffs;

/// <summary>
/// 单个持有者（角色 / 敌人 / 手牌槽位）的 buff 容器。
/// 纯状态管理：应用、叠层、休眠评估、到期递减；钩子触发与投放范围由 <see cref="BuffRuntime"/> 编排。
/// 槽位容器没有 ASC 与持有者属性，conditions / modifiers 均不适用（只承载钩子与 tag）。
/// </summary>
public sealed class BuffContainer
{
    private readonly List<BuffInstance> _instances = [];
    private readonly AbilitySystemComponent? _asc;
    private readonly Func<EElement>? _elementProvider;
    private readonly Func<ERace>? _raceProvider;
    private readonly Func<MagnitudeDefDto, float>? _magnitudeResolver;
    private readonly Func<int, int, bool, int>? _partyCountQuery;

    public BuffContainer(
        AbilitySystemComponent? asc = null,
        Func<EElement>? elementProvider = null,
        Func<ERace>? raceProvider = null,
        Func<MagnitudeDefDto, float>? magnitudeResolver = null,
        Func<int, int, bool, int>? partyCountQuery = null)
    {
        _asc = asc;
        _elementProvider = elementProvider;
        _raceProvider = raceProvider;
        _magnitudeResolver = magnitudeResolver;
        _partyCountQuery = partyCountQuery;
    }

    public IReadOnlyList<BuffInstance> All => _instances;

    /// <summary>
    /// UI 展示集：非休眠且未标记 hidden 的实例（休眠 buff 不显示图标）。
    /// 预留给后置的正式战斗界面（2026-09-19 规格后置项 §7）；当前消费方只有 RunDebugDlg 的检查输出。
    /// </summary>
    public IReadOnlyList<BuffInstance> Visible => _instances.Where(instance => !instance.IsDormant && !instance.Def.Hidden).ToArray();

    public BuffInstance? Find(string buffId) =>
        _instances.FirstOrDefault(instance => string.Equals(instance.Def.Id, buffId, StringComparison.Ordinal));

    public bool HasTag(string tag) => _instances.Any(instance =>
        !instance.IsDormant && instance.Def.EffectiveTags.Contains(tag, StringComparer.Ordinal));

    /// <summary>按机制 tag 找第一个非休眠实例（如手牌槽充能 <c>slot.charge</c>）；找不到返回 null。</summary>
    public BuffInstance? FindByTag(string tag) => _instances.FirstOrDefault(instance =>
        !instance.IsDormant && instance.Def.EffectiveTags.Contains(tag, StringComparer.Ordinal));

    /// <summary>新建实例并入容器（不做叠层/互斥判定——那属于 <see cref="BuffRuntime"/> 的编排职责）。</summary>
    /// <param name="context">条件上下文（2026-09-26）：身份类条件的主体 = 持有者；未传时用持有者自身
    /// 的属性/种族/队伍查询构造（回合与出牌统计为 0/-1）。</param>
    public BuffInstance Add(
        BuffDto def,
        IReadOnlyDictionary<string, object>? parameters,
        ICombatCondContext? context = null,
        CombatTargetRef? applier = null)
    {
        var instance = new BuffInstance(def, parameters, _magnitudeResolver, applier);
        EvaluateDormancy(instance, context);
        _instances.Add(instance);
        instance.RegisterModifiers(_asc);
        RefreshEffectiveMaxStacks();
        RefreshStackScaledModifiers(def.Id);
        return instance;
    }

    public bool Remove(BuffInstance instance)
    {
        if (!_instances.Remove(instance))
            return false;

        instance.UnregisterModifiers(_asc);
        RefreshEffectiveMaxStacks();
        RefreshStackScaledModifiers(instance.Def.Id);
        return true;
    }

    /// <summary>消耗指定实例的若干层数；归 0 时移除实例，否则立即重算修饰符并返回剩余层数。</summary>
    public bool ConsumeStacks(BuffInstance instance, int count, out int remainingStacks)
    {
        remainingStacks = instance.Stacks;
        if (count <= 0 || !_instances.Contains(instance))
            return false;

        remainingStacks = instance.RemoveStacks(count);
        if (remainingStacks <= 0)
        {
            Remove(instance);
            return true;
        }

        instance.RegisterModifiers(_asc);
        RefreshStackScaledModifiers(instance.Def.Id);
        return true;
    }

    /// <summary>按当前容器内生效的覆盖参数刷新全部实例的 <see cref="BuffInstance.EffectiveMaxStacks"/>。</summary>
    public void RefreshEffectiveMaxStacks()
    {
        foreach (var instance in _instances)
            instance.EffectiveMaxStacks = ResolveEffectiveMaxStacks(instance.Def);
    }

    /// <summary>
    /// 解析 <paramref name="def"/> 在该容器内的生效最大层数：扫描持有者身上全部生效（非休眠）Buff 的
    /// 参数，若某实例声明 <c>maxStacksOverrideBuffId == def.Id</c> 与整数 <c>maxStacksOverride</c>，
    /// 取 <c>max(def.MaxStacks, 所有覆盖值)</c>。低层被抬高后叠层上限按此值结算。
    /// </summary>
    public int ResolveEffectiveMaxStacks(BuffDto def)
    {
        ArgumentNullException.ThrowIfNull(def);
        var result = Math.Max(1, def.MaxStacks);
        foreach (var instance in _instances)
        {
            if (instance.IsDormant)
                continue;
            if (TryReadMaxStacksOverride(instance.Def.Params, def.Id, out var byDef))
                result = Math.Max(result, byDef);
            if (TryReadMaxStacksOverride(instance.Params, def.Id, out var byInstance))
                result = Math.Max(result, byInstance);
        }

        return result;
    }

    private static bool TryReadMaxStacksOverride(
        IReadOnlyDictionary<string, object>? parameters,
        string targetBuffId,
        out int overrideMax)
    {
        overrideMax = 0;
        if (parameters is null ||
            !parameters.TryGetValue("maxStacksOverrideBuffId", out var idValue) ||
            idValue is null ||
            !string.Equals(idValue.ToString(), targetBuffId, StringComparison.Ordinal) ||
            !parameters.TryGetValue("maxStacksOverride", out var maxValue) ||
            !ContentParameters.TryInt(maxValue, out overrideMax))
        {
            return false;
        }

        return overrideMax > 0;
    }

    /// <summary>
    /// 重算并重新注册全部动态缩放修正（队伍人数 / 盘面撞钉颜色数 / 队伍生命档位 / 指定 Buff 层数）。
    /// 盘面撞钉增删 / 染色 / 转换后调用，保证依赖盘面计数的修正立即读到新值。
    /// </summary>
    public void RefreshDynamicMagnitudeModifiers()
    {
        if (_asc is null)
            return;

        foreach (var instance in _instances.ToArray())
        {
            if (instance.IsDormant)
                continue;
            if (instance.Def.Modifiers.Any(m => m.Magnitude.Kind is
                EMagnitudeKind.PartyCountScaled or EMagnitudeKind.PegColorCountScaled or
                EMagnitudeKind.TeamMaxHealthStepScaled or EMagnitudeKind.BuffStacksScaled))
            {
                instance.RegisterModifiers(_asc);
            }
        }
    }

    /// <summary>
    /// 重算并重新注册本容器全部 <see cref="EMagnitudeKind.BuffStacksScaled"/> 修正（不按 Buff id 过滤）；
    /// 供 <c>BuffRuntime</c> 在某角色层数 / 休眠变化时刷新全队容器（含 <c>teamWide: true</c>）。
    /// </summary>
    public void RefreshAllStackScaledModifiers() => RefreshStackScaledModifiers();

    /// <summary>
    /// 重算并重新注册所有 <see cref="EMagnitudeKind.BuffStacksScaled"/> 修正（可按依赖的 Buff id 过滤）：
    /// 依赖 Buff 的层数/休眠/增删变化后必须调用，否则聚合器仍保留旧层数对应的幅度。
    /// </summary>
    public void RefreshStackScaledModifiers(string? changedBuffId = null)
    {
        if (_asc is null)
            return;

        foreach (var instance in _instances.ToArray())
        {
            if (instance.IsDormant)
                continue;

            var affected = false;
            foreach (var modifier in instance.Def.Modifiers)
            {
                if (modifier.Magnitude.Kind != EMagnitudeKind.BuffStacksScaled)
                    continue;
                if (changedBuffId is null ||
                    string.Equals(modifier.Magnitude.BuffId, changedBuffId, StringComparison.Ordinal))
                {
                    affected = true;
                    break;
                }
            }

            if (affected)
                instance.RegisterModifiers(_asc);
        }
    }

    /// <summary>互斥组：移除同组已有实例，返回被移除的实例（供运行时补发 onRemove 钩子）。</summary>
    public List<BuffInstance> RemoveExclusiveGroup(string exclusiveGroup)
    {
        var removed = _instances
            .Where(instance => string.Equals(instance.Def.ExclusiveGroup, exclusiveGroup, StringComparison.Ordinal))
            .ToList();
        foreach (var instance in removed)
            Remove(instance);
        return removed;
    }

    /// <summary>
    /// 重新评估全部实例的休眠状态并同步修正注册。
    /// 每回合开始时调用一次；持有者属性/种族战斗中变化后下一回合自动生效。
    /// </summary>
    public void EvaluateDormancy(ICombatCondContext? context = null, string? conditionKind = null)
    {
        foreach (var instance in _instances.ToArray())
        {
            if ((conditionKind is null || instance.Def.Conditions.Any(condition => condition.Kind == conditionKind))
                && EvaluateDormancy(instance, context))
            {
                // 后续实例的条件可能读取实时属性（HasTaunt / TeamHpRatio 等）：翻转后必须先发布当前值，
                // 否则会把前一个实例已撤销/新增的修正延迟到整轮结束才反映出来。
                _asc?.Aggregator.RecalculateAll();
            }

            // 动态缩放属性（队伍人数 / 盘面撞钉数 / 队伍生命档位 / 指定 Buff 层数）在条件重估时同步刷新修正。
            if (!instance.IsDormant && instance.Def.Modifiers.Any(m => m.Magnitude.Kind is
                EMagnitudeKind.PartyCountScaled or EMagnitudeKind.PegColorCountScaled or
                EMagnitudeKind.TeamMaxHealthStepScaled or EMagnitudeKind.BuffStacksScaled))
            {
                instance.RegisterModifiers(_asc);
            }
        }

        // 休眠状态可能在遍历过程中变化：先同步覆盖上限，再统一刷新依赖层数的修正，保证读到最新状态。
        RefreshEffectiveMaxStacks();
        RefreshStackScaledModifiers();
    }

    private bool EvaluateDormancy(BuffInstance instance, ICombatCondContext? context)
    {
        var shouldDormant = instance.Def.Conditions.Count > 0 && !ConditionsPass(instance.Def, context);
        if (shouldDormant == instance.IsDormant)
            return false;

        instance.SetDormant(shouldDormant);
        if (shouldDormant)
            instance.UnregisterModifiers(_asc);
        else
            instance.RegisterModifiers(_asc);
        return true;
    }

    /// <summary>
    /// 持有者条件（2026-09-26 统一走战斗条件域）：主体 = 持有者，身份/人数维度与其它条件共用
    /// <c>IdentityMatch</c> 等条件类型。角色 / 敌人容器用调用方传入的持有者上下文；
    /// 槽位容器没有 ASC 与持有者身份，一律用容器自身 provider（槽位为 null → 身份条件不满足而休眠），
    /// 避免槽位 buff 意外按"所属角色的身份"求值（与类注释口径一致）。
    /// </summary>
    private bool ConditionsPass(BuffDto def, ICombatCondContext? context)
    {
        var effective = _asc is null
            ? new HolderCondContext(_elementProvider, _raceProvider, _partyCountQuery)
            : context ?? new HolderCondContext(_elementProvider, _raceProvider, _partyCountQuery);
        return CombatConditionEvaluator.Pass(def.Conditions, effective, $"buff:{def.Id}:conditions");
    }

    /// <summary>持有者上下文：只提供身份主体与队伍人数查询，其余查询（回合 / 出牌 / 连携）为 0/-1。</summary>
    private sealed class HolderCondContext : ICombatCondContext
    {
        private readonly Func<EElement>? _elementProvider;
        private readonly Func<ERace>? _raceProvider;
        private readonly Func<int, int, bool, int>? _partyCountQuery;

        public HolderCondContext(
            Func<EElement>? elementProvider,
            Func<ERace>? raceProvider,
            Func<int, int, bool, int>? partyCountQuery)
        {
            _elementProvider = elementProvider;
            _raceProvider = raceProvider;
            _partyCountQuery = partyCountQuery;
        }

        public int TurnNumber => 0;

        public int TurnsIntoWave => 0;

        public int SourceCharacterIndex => -1;

        public int SubjectElementFlags => (int)(_elementProvider?.Invoke() ?? EElement.None);

        public int SubjectRaceFlags => (int)(_raceProvider?.Invoke() ?? ERace.None);

        public int CountCardsPlayedThisTurn(int characterIndex, int elementFlags) => 0;

        public int CountChainParticipants(int elementFlags) => 0;

        public int CountPartyIdentityMatches(int elementFlags, int raceFlags, bool matchAll) =>
            _partyCountQuery?.Invoke(elementFlags, raceFlags, matchAll) ?? 0;

        /// <summary>没有模拟上下文：球触发批次 / 上一回合受击账都读不到（恒 false，与出牌/连携查询同口径）。</summary>
        public bool OrbTriggeredInBatch(int elementMask, string? orbTypeId) => false;

        public bool SubjectTookDamageLastTurn() => false;
    }
}