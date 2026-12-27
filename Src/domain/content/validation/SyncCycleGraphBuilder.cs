using System.Globalization;
using System.Text;
using System.Text.Json;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Content;
using KemoCard.Frame.Gas;

namespace KemoCard.Domain.Content;

/// <summary>
/// 同步触发图构建器：预建 hook/tag 索引，对带参调用点按规范化参数签名记忆化（消除漏检与 2^32 爆炸），
/// 并识别回合/战斗限次守卫。
/// </summary>
internal sealed class SyncCycleGraphBuilder
{
    private const int MaxExpansionDepth = 32;

    internal readonly record struct Node(
        EContentCategory Category,
        string Id,
        string Hook = "",
        int CallSite = 0);

    internal sealed class NodeComparer : IComparer<Node>
    {
        public static readonly NodeComparer Instance = new();

        public int Compare(Node x, Node y)
        {
            var result = x.Category.CompareTo(y.Category);
            if (result != 0) return result;
            result = string.CompareOrdinal(x.Id, y.Id);
            if (result != 0) return result;
            result = string.CompareOrdinal(x.Hook, y.Hook);
            return result != 0 ? result : x.CallSite.CompareTo(y.CallSite);
        }
    }

    private readonly GameDefinitionStore _store;
    private readonly Dictionary<string, List<string>> _buffsByHook = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _buffsByTag = new(StringComparer.Ordinal);
    private readonly List<string> _debuffIds = [];
    private readonly List<string> _debuffGeIds = [];
    private readonly Dictionary<string, List<string>> _geByTag = new(StringComparer.Ordinal);
    private readonly Dictionary<(EContentCategory Category, string Id, string ParamsKey), Node> _callSiteMemo = [];
    private readonly HashSet<Node> _expandedCallSites = [];
    private int _callSiteCounter;

    public SortedDictionary<Node, SortedSet<Node>> Graph { get; } = new(NodeComparer.Instance);
    public HashSet<Node> AllNodes { get; } = [];
    public HashSet<Node> Creators { get; } = [];
    public HashSet<Node> RepeatableCreators { get; } = [];

    public SyncCycleGraphBuilder(GameDefinitionStore store)
    {
        _store = store;
        BuildIndexes();
    }

    public void Build()
    {
        foreach (var orb in _store.OrbTypes.Values.OrderBy(static o => o.Id, StringComparer.Ordinal))
        {
            var orbNode = new Node(EContentCategory.OrbType, orb.Id);
            foreach (var triggerRef in orb.TriggerEffects)
            {
                AddEffectRefEdges(orbNode, triggerRef, 0);
            }
        }

        foreach (var effect in _store.Effects.Values.OrderBy(static e => e.Id, StringComparer.Ordinal))
        {
            EffectBodyEdges(new Node(EContentCategory.Effect, effect.Id), effect, null, 0);
        }

        foreach (var action in _store.SkillActions.Values.OrderBy(static a => a.Id, StringComparer.Ordinal))
        {
            ActionBodyEdges(new Node(EContentCategory.SkillAction, action.Id), action, null, 0);
        }

        foreach (var buff in _store.Buffs.Values.OrderBy(static b => b.Id, StringComparer.Ordinal))
        {
            foreach (var (hookName, refs) in buff.Hooks.EnumerateAll())
            {
                if (refs.Count == 0)
                    continue;
                var hookNode = new Node(EContentCategory.Buff, buff.Id, GraphHookKey(hookName));
                foreach (var reference in refs)
                {
                    if (HasRateLimitGuard(reference.Params))
                        continue;
                    AddEffectRefEdges(hookNode, reference, 0);
                }
            }
        }

        foreach (var ge in _store.GameplayEffects.Values.OrderBy(static g => g.Id, StringComparer.Ordinal))
        {
            foreach (var reference in ge.DomainBuffRefs)
            {
                BuffApply(new Node(EContentCategory.GameplayEffect, ge.Id, "apply"), reference.BuffId);
                Edge(
                    new Node(EContentCategory.GameplayEffect, ge.Id, "remove"),
                    new Node(EContentCategory.Buff, reference.BuffId, "remove"));
            }

            var hooks = new (string HookKey, IReadOnlyList<SkillActionRefDto> Refs)[]
            {
                ("apply", ge.Hooks.OnApply),
                ("remove", ge.Hooks.OnRemove),
                ("stack", ge.Hooks.OnStackChanged),
            };
            foreach (var (hookKey, refs) in hooks)
            {
                if (refs.Count == 0)
                    continue;
                var hookNode = new Node(EContentCategory.GameplayEffect, ge.Id, hookKey);
                foreach (var reference in refs)
                {
                    if (HasRateLimitGuard(reference.Params))
                        continue;
                    AddActionRefEdges(hookNode, reference, 0);
                }
            }
        }
    }

    private void BuildIndexes()
    {
        foreach (var buff in _store.Buffs.Values.OrderBy(static b => b.Id, StringComparer.Ordinal))
        {
            foreach (var (hookName, refs) in buff.Hooks.EnumerateAll())
            {
                if (refs.Count == 0)
                    continue;
                // 仅在存在至少一条无频次守卫的引用时纳入同步广播边。
                if (!refs.Any(static r => !HasRateLimitGuard(r.Params)))
                    continue;

                var key = GraphHookKey(hookName);
                if (!_buffsByHook.TryGetValue(key, out var list))
                {
                    list = [];
                    _buffsByHook[key] = list;
                }
                list.Add(buff.Id);
            }

            var undispellable = buff.EffectiveTags.Contains(BuiltinBuffTags.Undispellable, StringComparer.Ordinal);
            if (!undispellable)
            {
                if (buff.EffectiveTags.Any(BuiltinBuffTags.IsDebuffTag))
                {
                    _debuffIds.Add(buff.Id);
                }

                foreach (var tag in buff.EffectiveTags)
                {
                    if (!_buffsByTag.TryGetValue(tag, out var list))
                    {
                        list = [];
                        _buffsByTag[tag] = list;
                    }
                    list.Add(buff.Id);
                }
            }
        }

        foreach (var ge in _store.GameplayEffects.Values.OrderBy(static g => g.Id, StringComparer.Ordinal))
        {
            var undispellable = ge.GrantedTags.Contains(BuiltinBuffTags.Undispellable, StringComparer.Ordinal);
            if (!undispellable && ge.GrantedTags.Any(BuiltinBuffTags.IsDebuffTag))
            {
                _debuffGeIds.Add(ge.Id);
            }

            foreach (var tag in ge.GrantedTags)
            {
                if (!_geByTag.TryGetValue(tag, out var list))
                {
                    list = [];
                    _geByTag[tag] = list;
                }
                list.Add(ge.Id);
            }
        }
    }

    private Node GetOrCreateCallSite(
        EContentCategory category,
        string id,
        IReadOnlyDictionary<string, object> overrides,
        out bool isNew)
    {
        var paramsKey = CanonicalizeParams(overrides);
        var memoKey = (category, id, paramsKey);
        if (_callSiteMemo.TryGetValue(memoKey, out var existing))
        {
            isNew = false;
            return existing;
        }

        var node = new Node(category, id, "", ++_callSiteCounter);
        _callSiteMemo[memoKey] = node;
        isNew = true;
        return node;
    }

    private void Edge(Node from, Node to)
    {
        AllNodes.Add(from);
        AllNodes.Add(to);
        if (!Graph.TryGetValue(from, out var targets))
        {
            targets = new SortedSet<Node>(NodeComparer.Instance);
            Graph[from] = targets;
        }
        targets.Add(to);
    }

    private void BuffApply(Node from, string id)
    {
        if (!_store.TryGetBuff(id, out var buff))
            return;
        Creators.Add(from);
        Edge(from, new Node(EContentCategory.Buff, id, "apply"));
        if (buff.StackRule is EBuffStackRule.Add or EBuffStackRule.AddAndRefresh && buff.MaxStacks > 1)
            Edge(from, new Node(EContentCategory.Buff, id, "stack"));
        if (buff.StackRule == EBuffStackRule.Replace
            || !string.IsNullOrEmpty(buff.ExclusiveGroup)
            || buff.EffectiveTags.Contains(BuiltinBuffTags.SlotCharge, StringComparer.Ordinal))
        {
            RepeatableCreators.Add(from);
            Edge(from, new Node(EContentCategory.Buff, id, "remove"));
        }
    }

    private void GameplayEffectApply(Node from, string id, bool domain)
    {
        if (!_store.TryGetGameplayEffect(id, out var ge))
            return;
        Creators.Add(from);
        Edge(from, new Node(EContentCategory.GameplayEffect, id, "apply"));
        if (ge.StackingPolicy != EStackingPolicy.None && ge.MaxStacks > 1)
            Edge(from, new Node(EContentCategory.GameplayEffect, id, "stack"));
        if (domain || ge.DurationPolicy == EDurationPolicy.Instant || ge.StackingPolicy == EStackingPolicy.None)
            RepeatableCreators.Add(from);

        if (ge.RemoveEffectsWithTags.Count > 0)
        {
            HashSet<string>? matchedIds = null;
            foreach (var removeTag in ge.RemoveEffectsWithTags)
            {
                foreach (var (grantedTag, targets) in _geByTag)
                {
                    if (!GameplayTag.Matches(grantedTag, removeTag))
                        continue;
                    matchedIds ??= new HashSet<string>(StringComparer.Ordinal);
                    foreach (var targetId in targets)
                    {
                        if (matchedIds.Add(targetId))
                        {
                            Edge(from, new Node(EContentCategory.GameplayEffect, targetId, "remove"));
                        }
                    }
                }
            }
        }
    }

    private void DebuffRemoveEdges(Node from)
    {
        foreach (var id in _debuffIds)
        {
            Edge(from, new Node(EContentCategory.Buff, id, "remove"));
        }

        foreach (var geId in _debuffGeIds)
        {
            Edge(from, new Node(EContentCategory.GameplayEffect, geId, "remove"));
        }
    }

    private void BuffRemoveEdges(Node from, IReadOnlyDictionary<string, object>? parameters)
    {
        if (TryId(parameters, "buffId", out var buffId))
        {
            Edge(from, new Node(EContentCategory.Buff, buffId, "remove"));
        }

        if (!TryTagList(parameters, "withTags", out var tags))
            return;

        foreach (var tag in tags)
        {
            if (!_buffsByTag.TryGetValue(tag, out var ids))
                continue;
            foreach (var id in ids)
            {
                Edge(from, new Node(EContentCategory.Buff, id, "remove"));
            }
        }
    }

    private void BroadcastBuffHook(Node from, string hookPropertyName)
    {
        var hookKey = GraphHookKey(hookPropertyName);
        if (!_buffsByHook.TryGetValue(hookKey, out var buffIds))
            return;
        foreach (var buffId in buffIds)
        {
            Edge(from, new Node(EContentCategory.Buff, buffId, hookKey));
        }
    }

    private void EmitGainOrbEdges(Node from, IReadOnlyDictionary<string, object>? parameters, int depth)
    {
        if (TryId(parameters, "orbTypeId", out var orbTypeId) && _store.TryGetOrbType(orbTypeId, out var orbType))
        {
            // 仅将自身标记为可重入广播发射器：实际是否成环仍由 SCC 决定。
            RepeatableCreators.Add(from);
            Creators.Add(from);
            foreach (var triggerRef in orbType.TriggerEffects)
            {
                AddEffectRefEdges(from, triggerRef, depth);
            }
        }

        foreach (var hookName in new[] { "onOrbGranted", "onStarburst", "onOrbTriggered", "onOrbAutoTriggered" })
        {
            BroadcastBuffHook(from, hookName);
        }
    }

    private void EmitDestructionEdges(Node from, IReadOnlyDictionary<string, object>? parameters)
    {
        var isHeal = TryReadBool(parameters, "heal");
        RepeatableCreators.Add(from);
        Creators.Add(from);
        BroadcastBuffHook(from, isHeal ? "onHealDestructionTriggered" : "onDestructionTriggered");
    }

    private void AddEffectRefEdges(Node from, EffectRefDto reference, int depth)
    {
        if (reference.Params is { Count: > 0 } overrides
            && _store.TryGetEffect(reference.EffectId, out var effect)
            && effect.Kind != EEffectKind.ChainEffects)
        {
            var callSite = GetOrCreateCallSite(EContentCategory.Effect, reference.EffectId, overrides, out _);
            Edge(from, callSite);
            if (_expandedCallSites.Add(callSite))
            {
                EffectBodyEdges(callSite, effect, overrides, depth + 1);
            }
            return;
        }

        Edge(from, new Node(EContentCategory.Effect, reference.EffectId));
    }

    private void AddActionRefEdges(Node from, SkillActionRefDto reference, int depth)
    {
        if (reference.Params is { Count: > 0 } overrides
            && _store.TryGetSkillAction(reference.ActionId, out var action)
            && action.Kind != ESkillActionKind.ChainActions)
        {
            var callSite = GetOrCreateCallSite(EContentCategory.SkillAction, reference.ActionId, overrides, out _);
            Edge(from, callSite);
            if (_expandedCallSites.Add(callSite))
            {
                ActionBodyEdges(callSite, action, overrides, depth + 1);
            }
            return;
        }

        Edge(from, new Node(EContentCategory.SkillAction, reference.ActionId));
    }

    private void EffectBodyEdges(
        Node from,
        EffectDto effect,
        IReadOnlyDictionary<string, object>? overrides,
        int depth)
    {
        if (depth > MaxExpansionDepth)
            return;

        var parameters = ContentParameters.Merge(effect.Params, overrides);
        if (effect.Kind == EEffectKind.ChainEffects)
        {
            foreach (var child in effect.EffectRefs)
            {
                AddEffectRefEdges(from, child, depth);
            }
        }

        if (effect.Kind is EEffectKind.ApplyBuff or EEffectKind.AttachSlotBuff
            && TryId(parameters, "buffId", out var buffId))
        {
            BuffApply(from, buffId);
        }

        if (effect.Kind == EEffectKind.RemoveBuff)
            BuffRemoveEdges(from, parameters);

        if (effect.Kind == EEffectKind.DispelDebuffs)
            DebuffRemoveEdges(from);

        if (effect.Kind == EEffectKind.SetDomain && TryId(parameters, "gameplayEffectId", out var geId))
            GameplayEffectApply(from, geId, domain: true);

        if (effect.Kind is EEffectKind.GainOrb or EEffectKind.GainOrbPerPlayedCard or EEffectKind.GainOrbByDeckCount)
            EmitGainOrbEdges(from, parameters, depth);

        if (effect.Kind == EEffectKind.GainShield)
        {
            RepeatableCreators.Add(from);
            Creators.Add(from);
            BroadcastBuffHook(from, "onAnyAllyShieldGained");
        }

        if (effect.Kind == EEffectKind.Destruction)
            EmitDestructionEdges(from, parameters);

        if (effect.Kind is EEffectKind.Discard or EEffectKind.DiscardSlot)
        {
            RepeatableCreators.Add(from);
            Creators.Add(from);
            BroadcastBuffHook(from, "onCardDiscarded");
        }
    }

    private void ActionBodyEdges(
        Node from,
        SkillActionDto action,
        IReadOnlyDictionary<string, object>? overrides,
        int depth)
    {
        if (depth > MaxExpansionDepth)
            return;

        var parameters = ContentParameters.Merge(action.Params, overrides);
        if (action.Kind == ESkillActionKind.ChainActions)
        {
            foreach (var child in action.ActionRefs)
            {
                AddActionRefEdges(from, child, depth);
            }
        }

        if (action.Kind is ESkillActionKind.ApplyBuff or ESkillActionKind.AttachSlotBuff
            && TryId(parameters, "buffId", out var buffId))
        {
            BuffApply(from, buffId);
        }

        if (action.Kind == ESkillActionKind.RemoveBuff)
            BuffRemoveEdges(from, parameters);

        if (action.Kind == ESkillActionKind.DispelDebuffs)
            DebuffRemoveEdges(from);

        if (action.Kind is ESkillActionKind.ApplyGameplayEffect or ESkillActionKind.SetDomain
            && TryId(parameters, "gameplayEffectId", out var gameplayEffectId))
        {
            GameplayEffectApply(from, gameplayEffectId, action.Kind == ESkillActionKind.SetDomain);
        }

        if (action.Kind == ESkillActionKind.RemoveGameplayEffect
            && TryId(parameters, "gameplayEffectId", out var removedGameplayEffect))
        {
            Edge(from, new Node(EContentCategory.GameplayEffect, removedGameplayEffect, "remove"));
        }

        if (action.Kind == ESkillActionKind.GainOrb)
            EmitGainOrbEdges(from, parameters, depth);

        if (action.Kind == ESkillActionKind.GainShield)
        {
            RepeatableCreators.Add(from);
            Creators.Add(from);
            BroadcastBuffHook(from, "onAnyAllyShieldGained");
        }

        if (action.Kind == ESkillActionKind.Destruction)
            EmitDestructionEdges(from, parameters);

        if (action.Kind is ESkillActionKind.Discard or ESkillActionKind.DiscardAndRecord or ESkillActionKind.DiscardSlot)
        {
            RepeatableCreators.Add(from);
            Creators.Add(from);
            BroadcastBuffHook(from, "onCardDiscarded");
        }
    }

    private static string GraphHookKey(string hookPropertyName) => hookPropertyName switch
    {
        "onApply" => "apply",
        "onRemove" => "remove",
        "onStackChanged" => "stack",
        _ => hookPropertyName,
    };

    private static bool HasRateLimitGuard(IReadOnlyDictionary<string, object>? parameters)
    {
        if (parameters is null)
            return false;
        if (TryReadBool(parameters, "oncePerTurn")
            || TryReadBool(parameters, "oncePerWave")
            || TryReadBool(parameters, "oncePerCombat"))
            return true;
        if (parameters.TryGetValue("maxPerTurn", out var mpt) && mpt is not null
            && ContentParameters.TryInt(mpt, out var mptVal) && mptVal >= 1)
            return true;
        return false;
    }

    private static string CanonicalizeParams(IReadOnlyDictionary<string, object> parameters)
    {
        var sb = new StringBuilder();
        foreach (var key in parameters.Keys.OrderBy(static k => k, StringComparer.Ordinal))
        {
            sb.Append(key).Append('=');
            var value = parameters[key];
            if (value is JsonElement je)
            {
                sb.Append(je.GetRawText());
            }
            else if (value is null)
            {
                sb.Append("null");
            }
            else
            {
                sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
            }
            sb.Append(';');
        }
        return sb.ToString();
    }

    private static bool TryId(IReadOnlyDictionary<string, object>? parameters, string key, out string id)
    {
        id = string.Empty;
        if (parameters is null || !parameters.TryGetValue(key, out var raw) || raw is null)
            return false;

        var text = raw switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } e => e.GetString(),
            _ => null,
        };
        if (string.IsNullOrWhiteSpace(text))
            return false;
        id = text;
        return true;
    }

    private static bool TryReadBool(IReadOnlyDictionary<string, object>? parameters, string key)
    {
        if (parameters is null || !parameters.TryGetValue(key, out var raw) || raw is null)
            return false;

        return raw switch
        {
            bool b => b,
            JsonElement { ValueKind: JsonValueKind.True } => true,
            _ => false,
        };
    }

    private static bool TryTagList(IReadOnlyDictionary<string, object>? parameters, string key, out List<string> tags)
    {
        tags = [];
        if (parameters is null || !parameters.TryGetValue(key, out var raw) || raw is null)
            return false;

        switch (raw)
        {
            case IEnumerable<string> strEnum:
                foreach (var s in strEnum)
                    if (!string.IsNullOrWhiteSpace(s)) tags.Add(s);
                break;
            case JsonElement { ValueKind: JsonValueKind.Array } arr:
                foreach (var el in arr.EnumerateArray())
                    if (el.ValueKind == JsonValueKind.String && el.GetString() is { } s && !string.IsNullOrWhiteSpace(s))
                        tags.Add(s);
                break;
            case IEnumerable<object> objEnum:
                foreach (var o in objEnum)
                {
                    var text = o switch
                    {
                        string s => s,
                        JsonElement { ValueKind: JsonValueKind.String } e => e.GetString(),
                        _ => null,
                    };
                    if (!string.IsNullOrWhiteSpace(text)) tags.Add(text);
                }
                break;
        }

        return tags.Count > 0;
    }
}
