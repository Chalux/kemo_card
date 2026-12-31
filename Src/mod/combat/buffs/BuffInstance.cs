using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat.Runtime;

namespace KemoCard.Mod.Combat.Buffs;

/// <summary>
/// Buff 运行时实例：挂点为角色/敌人的 <see cref="BuffContainer"/> 或手牌槽位容器。
/// 属性修正按自身 Handle 注册进持有者 ASC 的聚合器（与 GameplayEffect 同一聚合管线），
/// 休眠（持有者条件不满足）= 撤销句柄，激活 = 重新注册；到期由 <see cref="BuffRuntime"/> 统一 tick。
/// </summary>
public sealed class BuffInstance
{
    public Guid Handle { get; } = Guid.NewGuid();
    public BuffDto Def { get; }

    /// <summary>实例参数（定义级默认参数 + 已过滤的投放覆盖参数），供 SetByCaller 修正、追打比例等实例级读取。</summary>
    public IReadOnlyDictionary<string, object>? Params { get; }

    /// <summary>
    /// 投放时传入的实例覆盖参数（已过滤钩子控制键）。
    /// 钩子派发只读取这一份覆盖效果参数；定义级 <see cref="BuffDto.Params"/> 是实例默认值，不参与覆盖钩子载荷。
    /// </summary>
    public IReadOnlyDictionary<string, object>? InstanceParams { get; }

    /// <summary>
    /// 施加者（投放时的来源）；缺省为持有者自身（开战被动 / 敌人固有 Buff）。
    /// 回合结束等"持有者自触发"的钩子用它把 DOT 伤害归属回真正的施加者，
    /// 而不是从承伤方读取 <c>DotDamageDealtScale</c>。
    /// </summary>
    public CombatTargetRef? Applier { get; }

    public int Stacks { get; private set; } = 1;

    /// <summary>
    /// 生效的最大层数上限：缺省 = <see cref="BuffDto.MaxStacks"/>，可被持有者身上带
    /// <c>maxStacksOverrideBuffId</c> / <c>maxStacksOverride</c> 参数的生效 Buff 抬高（由 <see cref="BuffRuntime"/> 同步）。
    /// </summary>
    public int EffectiveMaxStacks { get; internal set; } = 1;

    /// <summary>领域生命周期持有的独立实例，普通同名投放和驱散不得覆盖它。</summary>
    internal bool IsDomainOwned { get; set; }

    /// <summary>
    /// 充能（<see cref="BuiltinBuffTags.SlotCharge"/>）触发所需牌数：参数 <c>charge</c>，缺省 1
    /// （即「充能 I / II」的罗马数字）。非充能 buff 无意义。
    /// </summary>
    public int ChargeRequired => Math.Max(1, ReadIntParam("charge") ?? 1);

    /// <summary>定时扩散重用初始时长，不能重用归零后的剩余时长。</summary>
    public int FullDuration => Math.Max(1, Def.EffectiveTags.Contains(BuiltinBuffTags.SlotTimer)
        ? ReadIntParam("timerTurns") ?? Def.Duration : Def.Duration);

    /// <summary>充能进度：已打出的牌数（触发所需 − 剩余计数）；触发并重置后回到 0。</summary>
    public int ChargePlayed => Math.Max(0, ChargeRequired - ChargeCounter);

    /// <summary>充能进度比例（0..1），供进度条直接使用。</summary>
    public float ChargeProgress => Math.Clamp(ChargePlayed / (float)ChargeRequired, 0f, 1f);

    /// <summary><see cref="EBuffDurationType.Turns"/> 时的剩余回合数；其余时长类型为 <c>null</c>。</summary>
    public int? RemainingTurns { get; private set; }

    /// <summary>持有者条件不满足时休眠：不参与属性聚合、不触发钩子、不显示图标，但不移除。</summary>
    public bool IsDormant { get; private set; }

    public bool IsExpired => RemainingTurns is <= 0;

    /// <summary>是否持有随回合数轮换的属性修正（如 <c>cycleValues</c> 数组），回合末需重算聚合值。</summary>
    public bool HasTurnDependentModifiers => Params is not null && Params.ContainsKey("cycleValues");

    /// <summary>充能计数（<see cref="BuiltinBuffTags.SlotCharge"/>）：打出一张牌递减，归零触发并重置。</summary>
    public int ChargeCounter { get; private set; }

    private readonly Func<MagnitudeDefDto, float>? _magnitudeResolver;
    private readonly Dictionary<string, int> _firedThisTurnCounts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _firedThisWave = new(StringComparer.Ordinal);
    private readonly HashSet<string> _firedThisCombat = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _hookTriggerCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _turnHookTriggerCounts = new(StringComparer.Ordinal);

    /// <summary>
    /// <see cref="EMagnitudeKind.TeamMaxHealthScaled"/> 的快照值（按 MagnitudeDefDto 实例缓存）：
    /// 首次求值即结算当场，之后不随队伍生命上限变化。
    /// </summary>
    private readonly Dictionary<MagnitudeDefDto, float> _snapshotMagnitudes = [];

    /// <summary>
    /// <see cref="EBuffDurationType.Turns"/> 下**每层各自的剩余回合**（2026-09-24）：
    /// <c>stackRule: Add</c> 叠层时新层从完整时长起算、旧层不受影响（"持续时间各自独立计算"），
    /// 层随时间逐层脱落；<see cref="RemainingTurns"/> 取其最大值供 UI 显示。
    /// <c>deferFirstTurnEnd</c> 同样按层记录：新叠 / 新刷新的层各自跳过一次回合结束递减。
    /// </summary>
    private readonly List<int> _stackTurns = [];
    private readonly List<bool> _stackDeferFirstTurnEnd = [];

    public BuffInstance(
        BuffDto def,
        IReadOnlyDictionary<string, object>? parameters,
        Func<MagnitudeDefDto, float>? magnitudeResolver = null,
        CombatTargetRef? applier = null)
    {
        ArgumentNullException.ThrowIfNull(def);
        Def = def;
        EffectiveMaxStacks = Math.Max(1, def.MaxStacks);
        Applier = applier;
        _magnitudeResolver = magnitudeResolver;
        var instanceParams = FilterInstanceParams(parameters);
        InstanceParams = instanceParams;
        var mergedParams = ContentParameters.Merge(def.Params, instanceParams);
        Params = mergedParams.Count > 0 ? mergedParams : null;
        RemainingTurns = def.DurationType == EBuffDurationType.Turns
            ? FullDuration
            : null;
        if (RemainingTurns is { } initial)
        {
            _stackTurns.Add(initial);
            _stackDeferFirstTurnEnd.Add(def.DeferFirstTurnEnd);
        }
        ChargeCounter = ChargeRequired;
    }

    /// <summary>
    /// 叠一层（不超过 <paramref name="maxStacks"/>）。<c>Turns</c> 型下新层拿到**完整时长**并独立计时，
    /// 因此先挂的层会先到期（"持续时间各自独立计算"）；新层同样按定义跳过一次回合结束递减。
    /// </summary>
    public void AddStack(int maxStacks)
    {
        if (Stacks >= Math.Max(1, maxStacks))
            return;

        Stacks++;
        if (Def.DurationType != EBuffDurationType.Turns)
            return;

        _stackTurns.Add(FullDuration);
        _stackDeferFirstTurnEnd.Add(Def.DeferFirstTurnEnd);
        RemainingTurns = _stackTurns.Max();
    }

    /// <summary>StackRule.Refresh：重置时长（保持层数）——所有层的计时一起回到完整时长。</summary>
    public void RefreshDuration()
    {
        if (Def.DurationType != EBuffDurationType.Turns)
            return;

        var full = FullDuration;
        if (_stackTurns.Count == 0)
        {
            _stackTurns.Add(full);
            _stackDeferFirstTurnEnd.Add(Def.DeferFirstTurnEnd);
        }

        for (var i = 0; i < _stackTurns.Count; i++)
        {
            _stackTurns[i] = full;
            _stackDeferFirstTurnEnd[i] = Def.DeferFirstTurnEnd;
        }
        Stacks = Math.Max(1, _stackTurns.Count);
        RemainingTurns = full;
    }

    /// <summary>
    /// <see cref="EBuffStackRule.AddAndRefresh"/>：叠一层（不超过 <paramref name="maxStacks"/>），
    /// 并将全部层数的剩余回合刷新为完整时长。
    /// </summary>
    public void AddStackAndRefresh(int maxStacks)
    {
        if (Stacks < Math.Max(1, maxStacks))
        {
            Stacks++;
            if (Def.DurationType == EBuffDurationType.Turns)
            {
                _stackTurns.Add(FullDuration);
                _stackDeferFirstTurnEnd.Add(Def.DeferFirstTurnEnd);
            }
        }

        RefreshDuration();
    }

    /// <summary>
    /// 回合结束：每层各自减 1（待首次延期的层本次跳过），到期的层先掉（层数随之减少）；
    /// 全部到期时 <see cref="IsExpired"/> 为真，由 <see cref="BuffRuntime"/> 在本轮移除。
    /// </summary>
    public void TickTurnEnd()
    {
        if (RemainingTurns is not > 0)
            return;

        for (var i = _stackTurns.Count - 1; i >= 0; i--)
        {
            if (i < _stackDeferFirstTurnEnd.Count && _stackDeferFirstTurnEnd[i])
            {
                _stackDeferFirstTurnEnd[i] = false;
                continue;
            }

            _stackTurns[i]--;
            if (_stackTurns[i] <= 0)
            {
                _stackTurns.RemoveAt(i);
                if (i < _stackDeferFirstTurnEnd.Count)
                    _stackDeferFirstTurnEnd.RemoveAt(i);
            }
        }

        Stacks = _stackTurns.Count;
        RemainingTurns = _stackTurns.Count > 0 ? _stackTurns.Max() : 0;
    }

    /// <summary>消耗一层充能计数；归零返回 true（调用方触发载荷后 ResetCharge）。</summary>
    public bool TryConsumeCharge()
    {
        if (ChargeCounter <= 0)
            return false;
        ChargeCounter--;
        return ChargeCounter == 0;
    }

    /// <summary>
    /// 主动移除指定层数（<c>Turns</c> 型从最早挂载的层开始移除），返回剩余层数。
    /// </summary>
    public int RemoveStacks(int count)
    {
        if (count <= 0 || Stacks <= 0)
            return Stacks;

        var removed = Math.Min(count, Stacks);
        Stacks -= removed;
        if (Def.DurationType == EBuffDurationType.Turns)
        {
            for (var i = 0; i < removed && _stackTurns.Count > 0; i++)
            {
                _stackTurns.RemoveAt(0);
                if (_stackDeferFirstTurnEnd.Count > 0)
                    _stackDeferFirstTurnEnd.RemoveAt(0);
            }

            RemainingTurns = _stackTurns.Count > 0 ? _stackTurns.Max() : 0;
        }

        return Stacks;
    }

    public void ResetCharge() => ChargeCounter = ChargeRequired;

    public void SetDormant(bool dormant) => IsDormant = dormant;

    #region 钩子次数门闩

    /// <summary>
    /// 钩子参数 <c>turnTriggerInterval: N</c> 记账（每回合内每收到 N 次该钩子事件才放行一次）：
    /// 计数器按回合重置。
    /// </summary>
    internal bool AdvanceTurnHookTriggerInterval(string hookKey, int interval)
    {
        var count = _turnHookTriggerCounts.GetValueOrDefault(hookKey) + 1;
        _turnHookTriggerCounts[hookKey] = count;
        return interval <= 1 || count % interval == 0;
    }

    /// <summary>
    /// 同时推进全局间隔与本回合间隔；两个条件都到点才放行。任一间隔未到点也必须推进另一方，
    /// 不能因短路让计数错位或让未通过的事件消耗另一方间隔。
    /// </summary>
    internal bool AdvanceHookTriggerIntervals(string hookKey, int triggerInterval, int turnTriggerInterval)
    {
        var globalReady = true;
        var turnReady = true;
        if (triggerInterval > 1)
        {
            var count = _hookTriggerCounts.GetValueOrDefault(hookKey) + 1;
            _hookTriggerCounts[hookKey] = count;
            globalReady = count % triggerInterval == 0;
        }
        if (turnTriggerInterval > 1)
        {
            var count = _turnHookTriggerCounts.GetValueOrDefault(hookKey) + 1;
            _turnHookTriggerCounts[hookKey] = count;
            turnReady = count % turnTriggerInterval == 0;
        }

        return globalReady && turnReady;
    }

    /// <summary>
    /// 钩子参数 <c>triggerInterval: N</c> 记账（每收到 N 次该钩子事件才放行一次）：
    /// 计数器按实例 + 钩子键在整场战斗中累计，跨回合 / 跨阶层不重置。
    /// </summary>
    internal bool AdvanceHookTriggerInterval(string hookKey, int interval)
    {
        var count = _hookTriggerCounts.GetValueOrDefault(hookKey) + 1;
        _hookTriggerCounts[hookKey] = count;
        return interval <= 1 || count % interval == 0;
    }

    /// <summary>只读检查，重复触发在解析随机目标之前退出。</summary>
    internal bool CanFireHook(
        string hookKey,
        bool oncePerTurn,
        bool oncePerWave,
        bool oncePerCombat = false,
        int maxPerTurn = 0)
    {
        var turnLimit = maxPerTurn > 0 ? maxPerTurn : (oncePerTurn ? 1 : 0);
        if (turnLimit > 0 && _firedThisTurnCounts.GetValueOrDefault(hookKey) >= turnLimit)
            return false;
        return (!oncePerWave || !_firedThisWave.Contains(hookKey)) &&
            (!oncePerCombat || !_firedThisCombat.Contains(hookKey));
    }

    /// <summary>效果条件通过后原子登记各账期；两个门闩同时配置时不能只消耗其中一个。</summary>
    internal bool TryMarkHookFired(
        string hookKey,
        bool oncePerTurn,
        bool oncePerWave,
        bool oncePerCombat = false,
        int maxPerTurn = 0)
    {
        if (!CanFireHook(hookKey, oncePerTurn, oncePerWave, oncePerCombat, maxPerTurn))
            return false;
        if (oncePerTurn || maxPerTurn > 0)
            _firedThisTurnCounts[hookKey] = _firedThisTurnCounts.GetValueOrDefault(hookKey) + 1;
        if (oncePerWave)
            _firedThisWave.Add(hookKey);
        if (oncePerCombat)
            _firedThisCombat.Add(hookKey);
        return true;
    }

    /// <summary>回合开始：清空"本回合仅 1 次 / 每回合 N 次"记账。</summary>
    public void ResetTurnFlags()
    {
        _firedThisTurnCounts.Clear();
        _turnHookTriggerCounts.Clear();
    }

    /// <summary>
    /// "本阶层（波次）仅 1 次"门闩（钩子参数 <c>oncePerWave: true</c>）：与
    /// <see cref="TryMarkHookFired"/> 同构，记账周期改为整个阶层。
    /// </summary>
    public void ResetWaveFlags() => _firedThisWave.Clear();

    #endregion

    /// <summary>
    /// 把属性修正按叠层公式注册进持有者 ASC 聚合器；休眠实例或无 ASC 的容器（槽位）为空操作。
    /// 叠层口径：<c>Add => 幅度 × 层数</c>、<c>Multiply/Divide => 幅度^层数</c>、<c>Override => 幅度</c>。
    /// </summary>
    public void RegisterModifiers(AbilitySystemComponent? asc)
    {
        if (asc is null || IsDormant || Def.Modifiers.Count == 0)
            return;

        var grouped = new Dictionary<string, List<AttributeModifier>>(StringComparer.Ordinal);
        foreach (var modifierDef in Def.Modifiers)
        {
            if (string.IsNullOrWhiteSpace(modifierDef.AttributeId))
                continue;

            var magnitude = ScaleStackedMagnitude(
                modifierDef.Operation, EvaluateMagnitude(modifierDef.Magnitude), Stacks);
            // 球伤害增加的「元素掩码」修正按元素拆分记账，球结算时只吃自己那一份。
            foreach (var attributeId in ResolveModifierAttributeIds(modifierDef))
            {
                if (!grouped.TryGetValue(attributeId, out var list))
                {
                    list = [];
                    grouped[attributeId] = list;
                }

                list.Add(new AttributeModifier(modifierDef.Operation, magnitude, sourceHandle: Handle));
            }
        }

        foreach (var pair in grouped)
            asc.Aggregator.SetModifiersForHandle(pair.Key, Handle, pair.Value);
    }

    /// <summary>按操作类型计算叠层后的单一幅度（与 GameplayEffect 修饰符叠层口径对齐）。</summary>
    internal static float ScaleStackedMagnitude(EAttributeModifierOp operation, float magnitude, int stacks)
    {
        var count = Math.Max(1, stacks);
        return operation switch
        {
            EAttributeModifierOp.Add => magnitude * count,
            EAttributeModifierOp.Multiply or EAttributeModifierOp.Divide =>
                count == 1 ? magnitude : MathF.Pow(magnitude, count),
            EAttributeModifierOp.Override => magnitude,
            _ => magnitude * count,
        };
    }

    private static readonly EElement[] AllElements = Enum.GetValues<EElement>();

    /// <summary>
    /// 修正落到哪个（些）属性键上：普通修正是自身；<c>OrbDamageScale</c> + 非 0 元素掩码
    /// 展开为每个命中元素的 <c>OrbDamageScale:&lt;Element&gt;</c>。
    /// </summary>
    private static IEnumerable<string> ResolveModifierAttributeIds(AttributeModifierDefDto modifierDef)
    {
        if (!string.Equals(modifierDef.AttributeId, AttributeIds.OrbDamageScale, StringComparison.Ordinal) ||
            modifierDef.ElementMask == 0)
        {
            yield return modifierDef.AttributeId;
            yield break;
        }

        foreach (var element in AllElements)
        {
            if (element != EElement.None && (modifierDef.ElementMask & (int)element) != 0)
                yield return AttributeIds.OrbDamageScaleFor(element);
        }
    }

    /// <summary>从持有者 ASC 聚合器撤销全部修正句柄（休眠或移除时调用）。</summary>
    public void UnregisterModifiers(AbilitySystemComponent? asc)
    {
        asc?.Aggregator.RemoveModifiersForHandle(Handle);
    }

    /// <summary>
    /// buff 修正幅度支持 Scalar / SetByCaller（取自挂载参数）/ PartyCountScaled（走容器的自定义取值，
    /// 需要队伍视角）/ TeamMaxHealthScaled（创建时取一次队伍生命上限并缓存，之后不随变）；
    /// AttributeBased 与其余 Custom 按 0 处理。
    /// </summary>
    private float EvaluateMagnitude(MagnitudeDefDto magnitudeDef)
    {
        switch (magnitudeDef.Kind)
        {
            case EMagnitudeKind.Scalar:
                return magnitudeDef.Scalar;
            case EMagnitudeKind.SetByCaller when Params is not null &&
                !string.IsNullOrWhiteSpace(magnitudeDef.CallerName) &&
                Params.TryGetValue(magnitudeDef.CallerName, out var value):
                if (TryEvaluateCyclingValue(value, out var cycled))
                    return cycled;
                return KemoCard.Frame.Content.ContentParameters.TryFloat(value, out var parsed) ? parsed : 0f;
            case EMagnitudeKind.PartyCountScaled:
            case EMagnitudeKind.PegColorCountScaled:
            case EMagnitudeKind.TeamMaxHealthStepScaled:
            case EMagnitudeKind.BuffStacksScaled:
                return _magnitudeResolver?.Invoke(magnitudeDef) ?? 0f;
            case EMagnitudeKind.TeamMaxHealthScaled:
                // 快照语义：第一次求值（挂载/结算当场）取值一次，之后队伍生命上限变化不影响本实例。
                if (!_snapshotMagnitudes.TryGetValue(magnitudeDef, out var snapshot))
                {
                    snapshot = _magnitudeResolver?.Invoke(magnitudeDef) ?? 0f;
                    _snapshotMagnitudes[magnitudeDef] = snapshot;
                }

                return snapshot;
            default:
                return 0f;
        }
    }

    /// <summary>投放参数里的控制键（目标解析/分档）不进入实例参数。</summary>
    internal static IReadOnlyDictionary<string, object>? FilterInstanceParams(IReadOnlyDictionary<string, object>? parameters)
    {
        if (parameters is null || parameters.Count == 0)
            return null;

        var filtered = parameters
            .Where(pair => pair.Key is not ("hookTargets" or "targetFilter" or "turnInterval" or "triggerInterval" or "turnTriggerInterval" or "oncePerTurn" or "anyProducer" or "maxPerTurn" or "oncePerWave" or "oncePerCombat" or "limitKey"))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        return filtered.Count > 0 ? filtered : null;
    }

    private bool TryEvaluateCyclingValue(object? value, out float result)
    {
        result = 0f;
        var elapsed = Math.Max(0, FullDuration - (RemainingTurns ?? FullDuration));
        if (value is System.Text.Json.JsonElement json && json.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            var count = json.GetArrayLength();
            if (count <= 0)
                return false;
            var item = json[elapsed % count];
            return KemoCard.Frame.Content.ContentParameters.TryFloat(item, out result);
        }

        if (value is System.Collections.IList list)
        {
            if (list.Count <= 0)
                return false;
            return KemoCard.Frame.Content.ContentParameters.TryFloat(list[elapsed % list.Count], out result);
        }

        return false;
    }

    private int? ReadIntParam(string key)
    {
        if (Params is null || !Params.TryGetValue(key, out var value) || value is null)
            return null;

        return KemoCard.Frame.Content.ContentParameters.TryInt(value, out var parsed) ? parsed : null;
    }
}
