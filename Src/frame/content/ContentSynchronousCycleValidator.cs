using System.Text.Json;
using KemoCard.Frame.Content.Definitions;

namespace KemoCard.Frame.Content;

/// <summary>只分析同步触发边；回合/波次等延迟钩子不能被当成递归调用。</summary>
internal static class ContentSynchronousCycleValidator
{
    private const int MaxExpansionDepth = 32;

    private readonly record struct Node(
        EContentCategory Category,
        string Id,
        string Hook = "",
        int CallSite = 0);

    private sealed class NodeComparer : IComparer<Node>
    {
        public static readonly NodeComparer Instance = new();

        public int Compare(Node x, Node y)
        {
            var result = x.Category.CompareTo(y.Category);
            if (result != 0)
                return result;
            result = string.CompareOrdinal(x.Id, y.Id);
            if (result != 0)
                return result;
            result = string.CompareOrdinal(x.Hook, y.Hook);
            return result != 0 ? result : x.CallSite.CompareTo(y.CallSite);
        }
    }

    public static void Validate(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        var graph = new SortedDictionary<Node, SortedSet<Node>>(NodeComparer.Instance);
        var allNodes = new HashSet<Node>();
        var creators = new HashSet<Node>();
        var repeatableCreators = new HashSet<Node>();
        var callSiteCounter = 0;

        Node NextCallSite(EContentCategory category, string id) =>
            new(category, id, "", ++callSiteCounter);

        void Edge(Node from, Node to)
        {
            allNodes.Add(from);
            allNodes.Add(to);
            if (!graph.TryGetValue(from, out var targets))
            {
                targets = new SortedSet<Node>(NodeComparer.Instance);
                graph[from] = targets;
            }

            targets.Add(to);
        }

        void BuffApply(Node from, string id)
        {
            if (!store.TryGetBuff(id, out var buff))
                return;
            creators.Add(from);
            Edge(from, new(EContentCategory.Buff, id, "apply"));
            if ((buff.StackRule is EBuffStackRule.Add or EBuffStackRule.AddAndRefresh) && buff.MaxStacks > 1)
                Edge(from, new(EContentCategory.Buff, id, "stack"));
            if (buff.StackRule == EBuffStackRule.Replace || !string.IsNullOrEmpty(buff.ExclusiveGroup) ||
                buff.EffectiveTags.Contains(BuiltinBuffTags.SlotCharge, StringComparer.Ordinal))
            {
                repeatableCreators.Add(from);
                // 其他组成员是否仍存在取决于此前的移除顺序，不能把所有成员的 onRemove 当成必然重发。
                // 跨定义的动态替换由共享执行预算兜底。
                Edge(from, new(EContentCategory.Buff, id, "remove"));
            }
        }

        void GameplayEffectApply(Node from, string id, bool domain)
        {
            if (!store.TryGetGameplayEffect(id, out var ge))
                return;
            creators.Add(from);
            Edge(from, new(EContentCategory.GameplayEffect, id, "apply"));
            if (ge.StackingPolicy != EStackingPolicy.None && ge.MaxStacks > 1)
                Edge(from, new(EContentCategory.GameplayEffect, id, "stack"));
            if (domain || ge.DurationPolicy == EDurationPolicy.Instant || ge.StackingPolicy == EStackingPolicy.None)
                repeatableCreators.Add(from);

            if (ge.RemoveEffectsWithTags.Count > 0)
            {
                foreach (var target in store.GameplayEffects.Values.OrderBy(static effect => effect.Id, StringComparer.Ordinal))
                {
                    if (target.GrantedTags.Any(granted =>
                            ge.RemoveEffectsWithTags.Any(removeTag => TagMatches(granted, removeTag))))
                    {
                        Edge(from, new(EContentCategory.GameplayEffect, target.Id, "remove"));
                    }
                }
            }
        }

        void DebuffRemoveEdges(Node from)
        {
            foreach (var buff in store.Buffs.Values.OrderBy(static buff => buff.Id, StringComparer.Ordinal))
            {
                if (!buff.EffectiveTags.Contains(BuiltinBuffTags.Undispellable, StringComparer.Ordinal) &&
                    buff.EffectiveTags.Any(BuiltinBuffTags.IsDebuffTag))
                {
                    Edge(from, new(EContentCategory.Buff, buff.Id, "remove"));
                }
            }

            foreach (var ge in store.GameplayEffects.Values.OrderBy(static effect => effect.Id, StringComparer.Ordinal))
            {
                if (!ge.GrantedTags.Contains(BuiltinBuffTags.Undispellable, StringComparer.Ordinal) &&
                    ge.GrantedTags.Any(BuiltinBuffTags.IsDebuffTag))
                {
                    Edge(from, new(EContentCategory.GameplayEffect, ge.Id, "remove"));
                }
            }
        }

        void BuffRemoveEdges(Node from, IReadOnlyDictionary<string, object>? parameters)
        {
            if (TryId(parameters, "buffId", out var buffId))
            {
                Edge(from, new(EContentCategory.Buff, buffId, "remove"));
            }

            if (!TryTagList(parameters, "withTags", out var tags))
                return;

            foreach (var buff in store.Buffs.Values.OrderBy(static buff => buff.Id, StringComparer.Ordinal))
            {
                if (buff.EffectiveTags.Contains(BuiltinBuffTags.Undispellable, StringComparer.Ordinal))
                    continue;
                if (tags.Any(tag => buff.EffectiveTags.Contains(tag, StringComparer.Ordinal)))
                {
                    Edge(from, new(EContentCategory.Buff, buff.Id, "remove"));
                }
            }
        }

        void BroadcastBuffHook(Node from, string hookPropertyName)
        {
            foreach (var buff in store.Buffs.Values.OrderBy(static buff => buff.Id, StringComparer.Ordinal))
            {
                if (FindHookRefs(buff.Hooks, hookPropertyName) is not { Count: > 0 })
                    continue;
                Edge(from, new(EContentCategory.Buff, buff.Id, GraphHookKey(hookPropertyName)));
            }
        }

        void EmitGainOrbEdges(Node from, IReadOnlyDictionary<string, object>? parameters, int depth)
        {
            if (TryId(parameters, "orbTypeId", out var orbTypeId) &&
                store.TryGetOrbType(orbTypeId, out var orbType))
            {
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

        void EmitDestructionEdges(Node from, IReadOnlyDictionary<string, object>? parameters)
        {
            var isHeal = TryReadBool(parameters, "heal");
            BroadcastBuffHook(from, isHeal ? "onHealDestructionTriggered" : "onDestructionTriggered");
        }

        void AddEffectRefEdges(Node from, EffectRefDto reference, int depth)
        {
            // 链式容器自身的参数不向子节点下传，叶定义才需要按调用点展开覆写后的派生边；
            // 这样既不会把带参调用边挂到共享节点上污染其他调用方，也不会丢失递归链环检测。
            if (reference.Params is { Count: > 0 } overrides &&
                store.TryGetEffect(reference.EffectId, out var effect) &&
                effect.Kind != EEffectKind.ChainEffects)
            {
                var callSite = NextCallSite(EContentCategory.Effect, reference.EffectId);
                Edge(from, callSite);
                EffectBodyEdges(callSite, effect, overrides, depth + 1);
                return;
            }

            Edge(from, new(EContentCategory.Effect, reference.EffectId));
        }

        void AddActionRefEdges(Node from, SkillActionRefDto reference, int depth)
        {
            if (reference.Params is { Count: > 0 } overrides &&
                store.TryGetSkillAction(reference.ActionId, out var action) &&
                action.Kind != ESkillActionKind.ChainActions)
            {
                var callSite = NextCallSite(EContentCategory.SkillAction, reference.ActionId);
                Edge(from, callSite);
                ActionBodyEdges(callSite, action, overrides, depth + 1);
                return;
            }

            Edge(from, new(EContentCategory.SkillAction, reference.ActionId));
        }

        void EffectBodyEdges(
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

            if ((effect.Kind is EEffectKind.ApplyBuff or EEffectKind.AttachSlotBuff) &&
                TryId(parameters, "buffId", out var buffId))
            {
                BuffApply(from, buffId);
            }

            if (effect.Kind == EEffectKind.RemoveBuff)
            {
                BuffRemoveEdges(from, parameters);
            }

            if (effect.Kind == EEffectKind.DispelDebuffs)
            {
                DebuffRemoveEdges(from);
            }

            if (effect.Kind == EEffectKind.SetDomain &&
                TryId(parameters, "gameplayEffectId", out var geId))
            {
                GameplayEffectApply(from, geId, domain: true);
            }

            if (effect.Kind is EEffectKind.GainOrb or EEffectKind.GainOrbPerPlayedCard or EEffectKind.GainOrbByDeckCount)
            {
                EmitGainOrbEdges(from, parameters, depth);
            }

            if (effect.Kind == EEffectKind.GainShield)
            {
                BroadcastBuffHook(from, "onAnyAllyShieldGained");
            }

            if (effect.Kind == EEffectKind.Destruction)
            {
                EmitDestructionEdges(from, parameters);
            }

            if (effect.Kind == EEffectKind.Discard)
            {
                BroadcastBuffHook(from, "onCardDiscarded");
            }
        }

        void ActionBodyEdges(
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

            if ((action.Kind is ESkillActionKind.ApplyBuff or ESkillActionKind.AttachSlotBuff) &&
                TryId(parameters, "buffId", out var buffId))
            {
                BuffApply(from, buffId);
            }

            if (action.Kind == ESkillActionKind.RemoveBuff)
            {
                BuffRemoveEdges(from, parameters);
            }

            if (action.Kind == ESkillActionKind.DispelDebuffs)
            {
                DebuffRemoveEdges(from);
            }

            if ((action.Kind is ESkillActionKind.ApplyGameplayEffect or ESkillActionKind.SetDomain) &&
                TryId(parameters, "gameplayEffectId", out var gameplayEffectId))
            {
                GameplayEffectApply(from, gameplayEffectId, action.Kind == ESkillActionKind.SetDomain);
            }

            if (action.Kind == ESkillActionKind.RemoveGameplayEffect &&
                TryId(parameters, "gameplayEffectId", out var removedGameplayEffect))
            {
                Edge(from, new(EContentCategory.GameplayEffect, removedGameplayEffect, "remove"));
            }

            if (action.Kind == ESkillActionKind.GainOrb)
            {
                EmitGainOrbEdges(from, parameters, depth);
            }

            if (action.Kind == ESkillActionKind.GainShield)
            {
                BroadcastBuffHook(from, "onAnyAllyShieldGained");
            }

            if (action.Kind == ESkillActionKind.Destruction)
            {
                EmitDestructionEdges(from, parameters);
            }

            if (action.Kind is ESkillActionKind.Discard or ESkillActionKind.DiscardAndRecord)
            {
                BroadcastBuffHook(from, "onCardDiscarded");
            }
        }

        foreach (var effect in store.Effects.Values.OrderBy(static effect => effect.Id, StringComparer.Ordinal))
        {
            EffectBodyEdges(new(EContentCategory.Effect, effect.Id), effect, null, 0);
        }

        foreach (var action in store.SkillActions.Values.OrderBy(static action => action.Id, StringComparer.Ordinal))
        {
            ActionBodyEdges(new(EContentCategory.SkillAction, action.Id), action, null, 0);
        }

        foreach (var buff in store.Buffs.Values.OrderBy(static buff => buff.Id, StringComparer.Ordinal))
        {
            foreach (var (hookName, refs) in buff.Hooks.EnumerateAll())
            {
                if (refs.Count == 0)
                    continue;
                var hookNode = new Node(EContentCategory.Buff, buff.Id, GraphHookKey(hookName));
                foreach (var reference in refs)
                {
                    AddEffectRefEdges(hookNode, reference, 0);
                }
            }
        }

        foreach (var ge in store.GameplayEffects.Values.OrderBy(static effect => effect.Id, StringComparer.Ordinal))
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
                    AddActionRefEdges(hookNode, reference, 0);
                }
            }
        }

        if (allNodes.Count == 0)
            return;

        var nodes = allNodes.OrderBy(node => node, NodeComparer.Instance).ToList();
        var adjacency = new Dictionary<Node, List<Node>>(nodes.Count);
        var reverse = new Dictionary<Node, List<Node>>(nodes.Count);
        foreach (var node in nodes)
        {
            adjacency[node] = graph.TryGetValue(node, out var targets)
                ? targets.ToList()
                : [];
            reverse[node] = [];
        }

        foreach (var node in nodes)
        {
            foreach (var target in adjacency[node])
            {
                reverse[target].Add(node);
            }
        }

        foreach (var predecessors in reverse.Values)
        {
            predecessors.Sort(NodeComparer.Instance);
        }

        var fatalNodes = new HashSet<Node>();
        var fatalCycleByNode = new Dictionary<Node, List<Node>>();

        void MarkFatalComponent(List<Node> component)
        {
            if (component.Count == 0)
                return;

            var start = component[0];
            foreach (var node in component)
            {
                if (!fatalCycleByNode.ContainsKey(node))
                {
                    start = node;
                    break;
                }
            }

            var componentSet = component.ToHashSet();
            var cyclePath = FindCyclePath(adjacency, componentSet, start);
            foreach (var node in component)
            {
                fatalNodes.Add(node);
                if (!fatalCycleByNode.ContainsKey(node))
                {
                    fatalCycleByNode[node] = cyclePath;
                }
            }
        }

        // 1) 无任何钩子节点的纯内容递归（含 ChainEffects / ChainActions）永远判定为致命环。
        var nonHookComponents = ComputeStronglyConnectedComponents(
            nodes, adjacency, reverse, static node => node.Hook.Length == 0);
        foreach (var component in nonHookComponents)
        {
            if (IsCyclic(component, adjacency))
            {
                MarkFatalComponent(component);
            }
        }

        // 2) 带钩子节点的环：含可重复创建节点，或同时含创建节点与 remove 钩子才判为随时可重开。
        var fullComponents = ComputeStronglyConnectedComponents(nodes, adjacency, reverse, static _ => true);
        foreach (var component in fullComponents)
        {
            if (!IsCyclic(component, adjacency))
                continue;

            var hasHook = component.Any(static node => node.Hook.Length > 0);
            if (!hasHook)
                continue;

            var hasRepeatableCreator = component.Any(repeatableCreators.Contains);
            var hasCreator = component.Any(creators.Contains);
            var hasRemoveHook = component.Any(static node => node.Hook == "remove");
            if (hasRepeatableCreator || (hasCreator && hasRemoveHook))
            {
                MarkFatalComponent(component);
            }
        }

        if (fatalNodes.Count == 0)
            return;

        var affected = new HashSet<Node>(fatalNodes);
        var nextToFatal = new Dictionary<Node, Node>();
        var queue = new Queue<Node>();
        foreach (var fatalNode in fatalNodes.OrderBy(node => node, NodeComparer.Instance))
        {
            queue.Enqueue(fatalNode);
        }

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var predecessor in reverse[current])
            {
                if (affected.Add(predecessor))
                {
                    nextToFatal[predecessor] = current;
                    queue.Enqueue(predecessor);
                }
            }
        }

        foreach (var root in nodes)
        {
            // 合成调用点节点只用于展开带参覆写，定义归属应落在实际调用方/被引用定义，不能把环误报到共享定义上。
            if (root.CallSite > 0)
                continue;
            if (!affected.Contains(root) || !graph.ContainsKey(root))
                continue;

            if (errors.Any(error =>
                    error.Category == root.Category &&
                    error.DefinitionId == root.Id &&
                    error.Message.Contains("cycle", StringComparison.Ordinal)))
            {
                continue;
            }

            var path = BuildFailurePath(root, fatalNodes, nextToFatal, fatalCycleByNode);
            errors.Add(new(
                root.Category,
                root.Id,
                $"Synchronous reference cycle: {string.Join(" -> ", path.Select(FormatNode))}."));
        }
    }

    private static string GraphHookKey(string hookPropertyName) => hookPropertyName switch
    {
        "onApply" => "apply",
        "onRemove" => "remove",
        "onStackChanged" => "stack",
        _ => hookPropertyName,
    };

    private static List<EffectRefDto>? FindHookRefs(BuffEffectHooksDto hooks, string hookPropertyName) => hookPropertyName switch
    {
        "onOrbGranted" => hooks.OnOrbGranted,
        "onStarburst" => hooks.OnStarburst,
        "onOrbTriggered" => hooks.OnOrbTriggered,
        "onOrbAutoTriggered" => hooks.OnOrbAutoTriggered,
        "onAnyAllyShieldGained" => hooks.OnAnyAllyShieldGained,
        "onDestructionTriggered" => hooks.OnDestructionTriggered,
        "onHealDestructionTriggered" => hooks.OnHealDestructionTriggered,
        "onCardDiscarded" => hooks.OnCardDiscarded,
        _ => null,
    };

    private static string FormatNode(Node node)
    {
        var hook = node.Hook.Length > 0 ? $":{node.Hook}" : "";
        var callSite = node.CallSite > 0 ? $"#{node.CallSite}" : "";
        return $"{node.Category}:{node.Id}{hook}{callSite}";
    }

    private static List<Node> BuildFailurePath(
        Node root,
        HashSet<Node> fatalNodes,
        Dictionary<Node, Node> nextToFatal,
        Dictionary<Node, List<Node>> fatalCycleByNode)
    {
        var prefix = new List<Node>();
        var current = root;
        while (!fatalNodes.Contains(current) &&
               nextToFatal.TryGetValue(current, out var next) &&
               prefix.Count < 128)
        {
            prefix.Add(current);
            current = next;
        }

        if (fatalCycleByNode.TryGetValue(current, out var cycle))
        {
            prefix.AddRange(cycle);
        }
        else
        {
            prefix.Add(current);
        }

        return prefix;
    }

    private static List<List<Node>> ComputeStronglyConnectedComponents(
        IReadOnlyList<Node> nodes,
        IReadOnlyDictionary<Node, List<Node>> adjacency,
        IReadOnlyDictionary<Node, List<Node>> reverse,
        Func<Node, bool> include)
    {
        var includedNodes = nodes.Where(include).ToList();
        var visited = new HashSet<Node>();
        var order = new List<Node>();

        foreach (var start in includedNodes)
        {
            if (!visited.Add(start))
                continue;

            var stack = new Stack<(Node Node, int Index)>();
            stack.Push((start, 0));
            while (stack.Count > 0)
            {
                var (node, index) = stack.Peek();
                var neighbors = adjacency[node];
                while (index < neighbors.Count && !include(neighbors[index]))
                {
                    index++;
                }

                if (index < neighbors.Count)
                {
                    stack.Pop();
                    stack.Push((node, index + 1));
                    var next = neighbors[index];
                    if (visited.Add(next))
                    {
                        stack.Push((next, 0));
                    }
                }
                else
                {
                    stack.Pop();
                    order.Add(node);
                }
            }
        }

        var assigned = new HashSet<Node>();
        var components = new List<List<Node>>();
        for (var i = order.Count - 1; i >= 0; i--)
        {
            var start = order[i];
            if (!assigned.Add(start))
                continue;

            var component = new List<Node>();
            var stack = new Stack<Node>();
            stack.Push(start);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                component.Add(node);
                foreach (var predecessor in reverse[node])
                {
                    if (include(predecessor) && assigned.Add(predecessor))
                    {
                        stack.Push(predecessor);
                    }
                }
            }

            component.Sort(NodeComparer.Instance);
            components.Add(component);
        }

        components.Sort(static (left, right) => NodeComparer.Instance.Compare(left[0], right[0]));
        return components;
    }

    private static bool IsCyclic(List<Node> component, IReadOnlyDictionary<Node, List<Node>> adjacency)
    {
        if (component.Count > 1)
            return true;

        return component.Count == 1 &&
            adjacency.TryGetValue(component[0], out var neighbors) &&
            neighbors.Contains(component[0]);
    }

    private static List<Node> FindCyclePath(
        IReadOnlyDictionary<Node, List<Node>> adjacency,
        HashSet<Node> component,
        Node start)
    {
        var parent = new Dictionary<Node, Node> { [start] = start };
        var queue = new Queue<Node>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var next in adjacency[current])
            {
                if (!component.Contains(next))
                    continue;

                if (next == start)
                {
                    var path = new List<Node> { current };
                    var cursor = current;
                    while (cursor != start)
                    {
                        cursor = parent[cursor];
                        path.Add(cursor);
                    }

                    path.Reverse();
                    path.Add(start);
                    return path;
                }

                if (!parent.ContainsKey(next))
                {
                    parent[next] = current;
                    queue.Enqueue(next);
                }
            }
        }

        return [start, start];
    }

    private static bool TagMatches(string ownedTag, string queryTag)
    {
        if (string.IsNullOrEmpty(ownedTag) || string.IsNullOrEmpty(queryTag))
            return false;
        if (string.Equals(ownedTag, queryTag, StringComparison.Ordinal))
            return true;
        return ownedTag.Length > queryTag.Length &&
            ownedTag[queryTag.Length] == '.' &&
            ownedTag.StartsWith(queryTag, StringComparison.Ordinal);
    }

    private static bool TryId(IReadOnlyDictionary<string, object>? parameters, string key, out string id)
    {
        id = "";
        if (parameters is null || !parameters.TryGetValue(key, out var value) || value is null)
            return false;

        if (value is string text)
        {
            id = text;
        }
        else if (value is JsonElement { ValueKind: JsonValueKind.String } element)
        {
            id = element.GetString() ?? "";
        }
        else
        {
            return false;
        }

        return !string.IsNullOrWhiteSpace(id);
    }

    private static bool TryTagList(
        IReadOnlyDictionary<string, object>? parameters,
        string key,
        out List<string> tags)
    {
        tags = [];
        if (parameters is null || !parameters.TryGetValue(key, out var value) || value is null)
            return false;

        switch (value)
        {
            case JsonElement { ValueKind: JsonValueKind.Array } element:
                foreach (var item in element.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } text)
                    {
                        tags.Add(text);
                    }
                }

                break;
            case IEnumerable<string> strings:
                tags.AddRange(strings.Where(static text => !string.IsNullOrWhiteSpace(text)));
                break;
            case IEnumerable<object> list:
                foreach (var item in list)
                {
                    var text = item switch
                    {
                        string direct => direct,
                        JsonElement { ValueKind: JsonValueKind.String } json => json.GetString(),
                        _ => null,
                    };
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        tags.Add(text);
                    }
                }

                break;
        }

        return tags.Count > 0;
    }

    private static bool TryReadBool(IReadOnlyDictionary<string, object>? parameters, string key)
    {
        if (parameters is null || !parameters.TryGetValue(key, out var value) || value is null)
            return false;

        return value switch
        {
            bool typed => typed,
            JsonElement { ValueKind: JsonValueKind.True } => true,
            JsonElement { ValueKind: JsonValueKind.False } => false,
            _ => bool.TryParse(value.ToString(), out var parsed) && parsed,
        };
    }
}
