using KemoCard.Frame.Gas;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Gas.Executions;
using KemoCard.Domain.Gas.Magnitude;

namespace KemoCard.Domain.Gas;

public sealed record ApplyGameplayEffectResult(bool Success, string? Error = null, Guid? Handle = null);

public sealed class AbilitySystemComponent
{
    public AttributeSet Attributes { get; } = new();
    public AttributeAggregator Aggregator { get; }
    public GameplayTagContainer Tags { get; } = new();

    private readonly List<ActiveGameplayEffect> _activeEffects = [];
    private readonly MagnitudeEvaluator _magnitudeEvaluator = new();
    private readonly ExecutionRunner _executionRunner = new();
    private bool _refreshingSuspensions;
    private bool _suspensionRefreshPending;
    private static readonly EElement[] NonNoneElements =
        Enum.GetValues<EElement>().Where(static e => e != EElement.None).ToArray();

    public AbilitySystemComponent()
    {
        Aggregator = new AttributeAggregator(Attributes);
        Tags.InherentTagsChanged += RefreshAllSuspensions;
    }

    public float GetCurrentValue(string attributeId) => Attributes.GetCurrentValue(attributeId);

    public float GetBaseValue(string attributeId) => Attributes.GetBaseValue(attributeId);

    /// <summary>
    /// 修改属性基础值，并按当前修饰符重算当前值。
    /// </summary>
    /// <remarks>
    /// 持有 ASC 的调用方必须走这里，不要直接调用 <see cref="AttributeSet.SetBaseValue"/>：
    /// 后者会把 <c>CurrentValue</c> 直接写成 baseValue，等于抹掉聚合进来的修饰符贡献
    /// （例如队伍 ASC 上域 GameplayEffect 提供的 MaxHealth 修饰），且不会触发重算。
    /// </remarks>
    public void SetBaseValue(string attributeId, float baseValue)
    {
        if (!float.IsFinite(baseValue))
            baseValue = 0f;
        // 只发布最终聚合值，避免观察者把写入基础值的中间状态当成有效属性。
        Aggregator.StageBaseValue(attributeId, baseValue);
        Aggregator.Recalculate(attributeId);
    }

    public IReadOnlyList<ActiveGameplayEffect> ActiveEffects => _activeEffects;

    public IGameplayEffectHookDispatcher? HookDispatcher { get; set; }

    public Action<ActiveGameplayEffect>? OnPeriodicTriggered { get; set; }

    public event Action<ActiveGameplayEffect>? ActiveEffectRemoved;

    public void OnTurnStart(IReadOnlyList<ActiveGameplayEffect>? snapshot = null)
    {
        foreach (var effect in snapshot ?? _activeEffects.ToArray())
        {
            if (effect.IsExpired || !_activeEffects.Contains(effect))
                continue;

            UpdateSuspensionState(effect, deferRecalculate: false);

            // 恢复时派发的 onApply 钩子可能移除自身；后续周期与钩子不得再作用于已移除效果。
            if (effect.IsSuspended || !_activeEffects.Contains(effect))
                continue;

            if (effect.OnTurnStart())
                OnPeriodicTriggered?.Invoke(effect);

            if (!_activeEffects.Contains(effect))
                continue;
            var hooks = effect.Def.Hooks;
            if (HookDispatcher is not null && hooks.OnTurnStart.Count > 0)
                HookDispatcher.DispatchTurnStart(effect, hooks.OnTurnStart);
        }
    }

    public void OnTurnEnd(IReadOnlyList<ActiveGameplayEffect>? snapshot = null)
    {
        var items = snapshot ?? _activeEffects.ToArray();

        // 先对未过期且未休眠的快照效果派发 onTurnEnd，避免 1 回合效果在派发前即被判过期而漏触。
        foreach (var effect in items)
        {
            if (effect.IsExpired || effect.IsSuspended || !_activeEffects.Contains(effect))
                continue;

            var hooks = effect.Def.Hooks;
            if (HookDispatcher is not null && hooks.OnTurnEnd.Count > 0)
                HookDispatcher.DispatchTurnEnd(effect, hooks.OnTurnEnd);
        }

        var expired = new List<ActiveGameplayEffect>();
        foreach (var effect in items)
        {
            if (effect.IsExpired || !_activeEffects.Contains(effect))
                continue;

            effect.OnTurnEnd();
            if (effect.IsExpired)
                expired.Add(effect);
        }

        // 批量移除到期效果，只在结束后统一刷新一次标签与聚合值；无到期效果时跳过无意义重算。
        if (expired.Count > 0 && !RemoveActiveEffectsCore(expired))
            Aggregator.RecalculateAll();
    }

    public ApplyGameplayEffectResult ApplyGameplayEffect(GameplayEffectSpec spec)
    {
        if (spec is null)
            return new ApplyGameplayEffectResult(false, "Spec is null.");

        if (spec.TargetAsc is not null && !ReferenceEquals(spec.TargetAsc, this))
            return new ApplyGameplayEffectResult(false, "Spec target does not match current ASC.");

        if (!CanApplyGameplayEffect(spec))
            return new ApplyGameplayEffectResult(false, "Tag requirement check failed.");

        if (spec.Def.DurationPolicy == EDurationPolicy.HasDuration && spec.Def.DurationTurns <= 0)
            return new ApplyGameplayEffectResult(false, "Effect expired immediately.");

        RemoveEffectsMatchingTags(spec.Def.RemoveEffectsWithTags);

        // 移除旧效果可能触发 OnRemove 钩子添加免疫/阻塞标签，须复检准入。
        if (!CanApplyGameplayEffect(spec))
            return new ApplyGameplayEffectResult(false, "Tag requirement check failed after removing conflicting effects.");

        return spec.Def.DurationPolicy switch
        {
            EDurationPolicy.Instant => ApplyInstantEffect(spec),
            EDurationPolicy.HasDuration or EDurationPolicy.Infinite => ApplyActiveEffect(spec),
            _ => new ApplyGameplayEffectResult(false, "Unknown duration policy."),
        };
    }

    public bool RemoveActiveEffect(Guid handle, bool invokeRemoveHooks = true)
    {
        var effect = _activeEffects.FirstOrDefault(item => item.Handle == handle);
        if (effect is null || !RemoveActiveEffectInternal(handle))
            return false;

        RefreshGrantedTags();
        Aggregator.RecalculateAll();
        ActiveEffectRemoved?.Invoke(effect);
        if (invokeRemoveHooks && effect.HasAppliedHooks && effect.Def.Hooks.OnRemove.Count > 0)
            HookDispatcher?.DispatchRemove(effect, effect.Def.Hooks.OnRemove);
        return true;
    }

    private bool RemoveActiveEffectInternal(Guid handle)
    {
        var index = _activeEffects.FindIndex(effect => effect.Handle == handle);
        if (index < 0)
            return false;

        _activeEffects.RemoveAt(index);
        Aggregator.RemoveModifiersForHandle(handle, recalculate: false);
        return true;
    }

    /// <summary>批量移除已从列表摘除的效果，结束后只刷新一次标签/聚合值，再逐个派发移除事件与钩子。</summary>
    private bool RemoveActiveEffectsCore(IReadOnlyList<ActiveGameplayEffect> effects)
    {
        List<ActiveGameplayEffect>? removed = null;
        foreach (var effect in effects)
        {
            if (!RemoveActiveEffectInternal(effect.Handle))
                continue;
            (removed ??= new List<ActiveGameplayEffect>()).Add(effect);
        }

        if (removed is null)
            return false;

        RefreshGrantedTags();
        Aggregator.RecalculateAll();
        foreach (var effect in removed)
        {
            ActiveEffectRemoved?.Invoke(effect);
            if (effect.HasAppliedHooks && effect.Def.Hooks.OnRemove.Count > 0)
                HookDispatcher?.DispatchRemove(effect, effect.Def.Hooks.OnRemove);
        }

        return true;
    }

    private ApplyGameplayEffectResult ApplyInstantEffect(GameplayEffectSpec spec)
    {
        if (spec.InstantExecutionScope is not null)
            spec.InstantExecutionScope(() => ExecuteInstantValues(spec));
        else
            ExecuteInstantValues(spec);

        if (spec.Def.Hooks.OnApply.Count > 0)
            HookDispatcher?.DispatchApply(new ActiveGameplayEffect(spec), spec.Def.Hooks.OnApply);
        return new ApplyGameplayEffectResult(true);
    }

    private void ExecuteInstantValues(GameplayEffectSpec spec)
    {
        if (spec.Def.Modifiers.Count > 0)
        {
            var pendingAttributes = new HashSet<string>(StringComparer.Ordinal);
            void FlushPending()
            {
                if (pendingAttributes.Count == 0)
                    return;
                foreach (var attributeId in pendingAttributes)
                    Aggregator.Recalculate(attributeId);
                pendingAttributes.Clear();
            }

            try
            {
                foreach (var modifierDef in spec.Def.Modifiers)
                {
                    if (string.IsNullOrWhiteSpace(modifierDef.AttributeId))
                        continue;

                    // AttributeBased 修饰符会读取 CurrentValue：先发布此前批量写入的 Base，保证顺序语义。
                    if (modifierDef.Magnitude.Kind == EMagnitudeKind.AttributeBased)
                        FlushPending();

                    var magnitude = EvaluateMagnitude(spec, modifierDef.Magnitude);
                    if (!float.IsFinite(magnitude))
                        continue;

                    foreach (var attributeId in ResolveModifierAttributeIds(modifierDef))
                    {
                        ApplyInstantModifier(attributeId, modifierDef.Operation, magnitude);
                        pendingAttributes.Add(attributeId);
                    }
                }
            }
            finally
            {
                // 即使中途求值抛异常，也要发布已经写入 Base 的属性，避免状态撕裂。
                FlushPending();
            }
        }

        if (spec.Def.Executions.Count > 0)
            _executionRunner.Run(spec, this);
    }

    private ApplyGameplayEffectResult ApplyActiveEffect(GameplayEffectSpec spec)
    {
        var existing = FindStackTarget(spec);
        if (existing is not null)
        {
            var changed = existing.AddStack();
            var parametersChanged = !SetByCallerEquals(existing.Spec.SetByCaller, spec.SetByCaller);
            existing.RefreshSpec(spec);
            if (changed || parametersChanged)
            {
                RegisterEffectModifiers(existing);
                RefreshGrantedTags();
            }
            if (_activeEffects.Contains(existing))
                spec.ActiveEffectRegistered?.Invoke(existing);
            if (changed && _activeEffects.Contains(existing) && !existing.IsSuspended &&
                existing.Def.Hooks.OnStackChanged.Count > 0)
                HookDispatcher?.DispatchStackChanged(existing, existing.Def.Hooks.OnStackChanged);

            return new ApplyGameplayEffectResult(true, Handle: existing.Handle);
        }

        var active = new ActiveGameplayEffect(spec);
        if (active.IsExpired)
            return new ApplyGameplayEffectResult(false, "Effect expired immediately.");

        _activeEffects.Add(active);
        // 先纳入自身 GrantedTags 再判定 OngoingRequiredTags：自身标签可满足自身持续条件，不能误休眠。
        RefreshGrantedTagsCore();
        if (active.Def.OngoingRequiredTags.Count > 0 && !Tags.HasAll(active.Def.OngoingRequiredTags))
        {
            active.IsSuspended = true;
            // 休眠效果不授予标签。
            RefreshGrantedTagsCore();
        }

        RegisterEffectModifiers(active);
        // 先发布所属业务槽位，再触发可能恢复其他效果 OnApply 的 RefreshGrantedTags，遵守 ActiveEffectRegistered 不变量。
        if (_activeEffects.Contains(active))
            spec.ActiveEffectRegistered?.Invoke(active);
        RefreshGrantedTags();
        NotifyEffectActivated(active);
        return new ApplyGameplayEffectResult(true, Handle: active.Handle);
    }

    private ActiveGameplayEffect? FindStackTarget(GameplayEffectSpec spec)
    {
        if (spec.Def.StackingPolicy == EStackingPolicy.None)
            return null;

        foreach (var effect in _activeEffects)
        {
            if (effect.IsExpired || !string.Equals(effect.Def.Id, spec.Def.Id, StringComparison.Ordinal))
                continue;

            if (spec.Def.StackingPolicy == EStackingPolicy.AggregateByTarget)
                return effect;

            if (spec.Def.StackingPolicy == EStackingPolicy.AggregateBySource &&
                ReferenceEquals(effect.Spec.SourceAsc, spec.SourceAsc))
                return effect;
        }

        return null;
    }

    private void RegisterEffectModifiers(ActiveGameplayEffect effect, bool recalculate = true)
    {
        if (effect.IsExpired || effect.IsSuspended)
            return;

        var grouped = new Dictionary<string, List<AttributeModifier>>(StringComparer.Ordinal);
        foreach (var modifierDef in effect.Def.Modifiers)
        {
            if (string.IsNullOrWhiteSpace(modifierDef.AttributeId))
                continue;

            var baseMagnitude = EvaluateMagnitude(effect.Spec, modifierDef.Magnitude);
            var magnitude = AttributeModifier.ScaleMagnitudeByStacks(modifierDef.Operation, baseMagnitude, effect.Stacks);
            if (!float.IsFinite(magnitude))
                continue;

            foreach (var attributeId in ResolveModifierAttributeIds(modifierDef))
            {
                if (!grouped.TryGetValue(attributeId, out var modifiers))
                {
                    modifiers = [];
                    grouped[attributeId] = modifiers;
                }

                modifiers.Add(new AttributeModifier(
                    modifierDef.Operation,
                    magnitude,
                    sourceHandle: effect.Handle));
            }
        }

        foreach (var pair in grouped)
        {
            Aggregator.SetModifiersForHandle(pair.Key, effect.Handle, pair.Value, recalculate);
        }

        // 若某些属性本次重算因非有限值（NaN/Infinity）被跳过，必须清理该句柄在这些属性上残留的旧修饰器。
        Aggregator.RemoveModifiersForHandleExcept(effect.Handle, grouped.Keys, recalculate);
    }

    private static IEnumerable<string> ResolveModifierAttributeIds(AttributeModifierDefDto modifierDef)
    {
        if (!string.Equals(modifierDef.AttributeId, AttributeIds.OrbDamageScale, StringComparison.Ordinal) ||
            modifierDef.ElementMask == 0)
        {
            yield return modifierDef.AttributeId;
            yield break;
        }

        for (var i = 0; i < NonNoneElements.Length; i++)
        {
            var element = NonNoneElements[i];
            if ((modifierDef.ElementMask & (int)element) != 0)
                yield return AttributeIds.OrbDamageScaleFor(element);
        }
    }

    private float EvaluateMagnitude(GameplayEffectSpec spec, MagnitudeDefDto magnitudeDef)
    {
        return _magnitudeEvaluator.Evaluate(
            magnitudeDef,
            new MagnitudeEvaluationContext
            {
                SourceAsc = spec.SourceAsc,
                TargetAsc = this,
                SetByCaller = spec.SetByCaller,
            });
    }

    private void ApplyInstantModifier(string attributeId, EAttributeModifierOp operation, float magnitude)
    {
        var baseValue = Attributes.GetBaseValue(attributeId);
        if (!float.IsFinite(baseValue))
            baseValue = 0f;
        var updated = operation switch
        {
            EAttributeModifierOp.Add => baseValue + magnitude,
            EAttributeModifierOp.Multiply => baseValue * magnitude,
            EAttributeModifierOp.Divide => magnitude == 0f ? baseValue : baseValue / magnitude,
            EAttributeModifierOp.Override => magnitude,
            _ => baseValue,
        };
        if (!float.IsFinite(updated))
            return;

        // 只写基础值；调用方在批末统一 Recalculate，避免中间值广播与重复重算。
        Aggregator.StageBaseValue(attributeId, updated);
    }

    public bool CanApplyGameplayEffect(GameplayEffectSpec spec)
    {
        if (spec.Def.ApplicationRequiredTags.Count > 0 &&
            !Tags.HasAll(spec.Def.ApplicationRequiredTags))
            return false;

        if (spec.Def.ApplicationBlockedTags.Count > 0 &&
            Tags.HasAny(spec.Def.ApplicationBlockedTags))
            return false;

        foreach (var immunityTag in spec.Def.ImmunityTags)
        {
            if (Tags.HasImmunityTo(immunityTag))
                return false;
        }

        return true;
    }

    private void RemoveEffectsMatchingTags(IReadOnlyList<string> removeTags)
    {
        if (removeTags.Count == 0)
            return;

        var toRemove = new List<ActiveGameplayEffect>();
        foreach (var effect in _activeEffects)
        {
            if (EffectMatchesAnyRemoveTag(effect, removeTags))
                toRemove.Add(effect);
        }

        if (toRemove.Count > 0)
            RemoveActiveEffectsCore(toRemove);
    }

    private static bool EffectMatchesAnyRemoveTag(ActiveGameplayEffect effect, IReadOnlyList<string> removeTags)
    {
        foreach (var grantedTag in effect.Def.GrantedTags)
        {
            foreach (var removeTag in removeTags)
            {
                if (GameplayTag.Matches(grantedTag, removeTag))
                    return true;
            }
        }

        return false;
    }

    private void RefreshGrantedTags()
    {
        RefreshGrantedTagsCore();
        RefreshAllSuspensions();
    }

    private void RefreshGrantedTagsCore()
    {
        Tags.ClearGrantedTags();
        foreach (var effect in _activeEffects)
        {
            if (effect.IsExpired || effect.IsSuspended)
                continue;

            foreach (var tag in effect.Def.GrantedTags)
                Tags.AddGrantedTag(tag);
        }
    }

    private void RefreshAllSuspensions()
    {
        if (_refreshingSuspensions)
        {
            // 记录重入期间发生的标签/效果变更，当前轮次结束释放守卫后再补跑。
            _suspensionRefreshPending = true;
            return;
        }

        var outerGuard = 0;
        while (outerGuard++ < 8)
        {
            _suspensionRefreshPending = false;
            _refreshingSuspensions = true;
            List<ActiveGameplayEffect>? resumed = null;
            var changedAny = false;
            try
            {
                var changed = true;
                var guard = 0;
                while (changed && guard++ < 16)
                {
                    changed = false;
                    foreach (var effect in _activeEffects.ToArray())
                    {
                        if (effect.IsExpired || !_activeEffects.Contains(effect))
                            continue;

                        if (!UpdateSuspensionState(effect, deferRecalculate: true, refreshTags: false))
                            continue;

                        changed = true;
                        changedAny = true;
                        if (!effect.IsSuspended)
                            (resumed ??= new List<ActiveGameplayEffect>()).Add(effect);
                    }

                    if (changed)
                        RefreshGrantedTagsCore();
                }
            }
            finally
            {
                _refreshingSuspensions = false;
            }

            // RecalculateAll 移到守卫之外：避免观察者触发的 Tag/GE 变更被静默丢弃。
            if (changedAny)
                Aggregator.RecalculateAll();

            if (resumed is not null)
            {
                foreach (var effect in resumed)
                    NotifyEffectActivated(effect);
            }

            if (!_suspensionRefreshPending)
                break;
        }
    }

    private bool UpdateSuspensionState(
        ActiveGameplayEffect effect,
        bool deferRecalculate = false,
        bool refreshTags = true)
    {
        if (effect.IsExpired)
            return false;

        var shouldSuspend = effect.Def.OngoingRequiredTags.Count > 0 &&
            !Tags.HasAll(effect.Def.OngoingRequiredTags);
        if (effect.IsSuspended == shouldSuspend)
            return false;

        effect.IsSuspended = shouldSuspend;
        if (shouldSuspend)
        {
            Aggregator.RemoveModifiersForHandle(effect.Handle, recalculate: false);
        }
        else
        {
            RegisterEffectModifiers(effect, recalculate: false);
        }

        if (!deferRecalculate)
            Aggregator.RecalculateAll();
        if (refreshTags)
            RefreshGrantedTags();
        // 批量挂起评估把激活通知延后到重算与标签刷新完成之后，避免钩子读到旧属性/旧标签。
        if (!shouldSuspend && !deferRecalculate)
            NotifyEffectActivated(effect);
        return true;
    }

    /// <summary>效果首次进入活跃状态时派发一次 onApply，并与移除时的 onRemove 配对。</summary>
    private void NotifyEffectActivated(ActiveGameplayEffect effect)
    {
        if (effect.HasAppliedHooks || effect.IsExpired || effect.IsSuspended || !_activeEffects.Contains(effect))
            return;

        effect.HasAppliedHooks = true;
        if (effect.Def.Hooks.OnApply.Count > 0)
            HookDispatcher?.DispatchApply(effect, effect.Def.Hooks.OnApply);
    }

    private static bool SetByCallerEquals(IReadOnlyDictionary<string, float> left, IReadOnlyDictionary<string, float> right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left.Count != right.Count)
            return false;

        foreach (var pair in left)
        {
            if (!right.TryGetValue(pair.Key, out var value))
                return false;
            if (pair.Value != value && !(float.IsNaN(pair.Value) && float.IsNaN(value)))
                return false;
        }

        return true;
    }
}