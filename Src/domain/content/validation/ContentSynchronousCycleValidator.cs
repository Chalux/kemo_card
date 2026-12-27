using Node = KemoCard.Domain.Content.SyncCycleGraphBuilder.Node;
using NodeComparer = KemoCard.Domain.Content.SyncCycleGraphBuilder.NodeComparer;

namespace KemoCard.Domain.Content;

/// <summary>只分析同步触发边；回合/波次等延迟钩子不能被当成递归调用。</summary>
internal static class ContentSynchronousCycleValidator
{
    public static void Validate(GameDefinitionStore store, List<ContentDefinitionValidationError> errors)
    {
        var builder = new SyncCycleGraphBuilder(store);
        builder.Build();

        if (builder.AllNodes.Count == 0)
            return;

        var nodes = builder.AllNodes.OrderBy(static n => n, NodeComparer.Instance).ToList();
        var adjacency = new Dictionary<Node, List<Node>>(nodes.Count);
        var reverse = new Dictionary<Node, List<Node>>(nodes.Count);
        foreach (var node in nodes)
        {
            adjacency[node] = builder.Graph.TryGetValue(node, out var targets) ? targets.ToList() : [];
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
        var fatalComponentByNode = new Dictionary<Node, HashSet<Node>>();

        void MarkFatalComponent(List<Node> component)
        {
            if (component.Count == 0)
                return;

            var componentSet = component.ToHashSet();
            foreach (var node in component)
            {
                fatalNodes.Add(node);
                fatalComponentByNode.TryAdd(node, componentSet);
            }
        }

        // 1) 无任何钩子节点的纯内容递归（含 ChainEffects / ChainActions / OrbType 参数化自环）永远判定为致命环。
        var nonHookComponents = ComputeStronglyConnectedComponents(
            nodes, adjacency, reverse, static node => node.Hook.Length == 0);
        foreach (var component in nonHookComponents)
        {
            if (IsCyclic(component, adjacency))
            {
                MarkFatalComponent(component);
            }
        }

        // 2) 带钩子节点的环：含可重复创建节点（含无守卫广播闭环），或同时含创建节点与 remove 钩子才判为致命环。
        var fullComponents = ComputeStronglyConnectedComponents(nodes, adjacency, reverse, static _ => true);
        foreach (var component in fullComponents)
        {
            if (!IsCyclic(component, adjacency))
                continue;

            if (!component.Any(static node => node.Hook.Length > 0))
                continue;

            var hasRepeatableCreator = component.Any(builder.RepeatableCreators.Contains);
            var hasCreator = component.Any(builder.Creators.Contains);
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
        foreach (var fatalNode in fatalNodes.OrderBy(static n => n, NodeComparer.Instance))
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

        var reportedDefs = new HashSet<(EContentCategory Category, string Id)>();
        foreach (var error in errors)
        {
            if (error.Message.Contains("cycle", StringComparison.Ordinal))
            {
                reportedDefs.Add((error.Category, error.DefinitionId));
            }
        }

        foreach (var root in nodes)
        {
            if (root.CallSite > 0)
                continue;
            if (!affected.Contains(root) || !builder.Graph.ContainsKey(root))
                continue;
            if (!reportedDefs.Add((root.Category, root.Id)))
                continue;

            var path = BuildFailurePath(root, fatalNodes, nextToFatal, adjacency, fatalComponentByNode);
            errors.Add(new ContentDefinitionValidationError(
                root.Category,
                root.Id,
                $"Synchronous reference cycle: {string.Join(" -> ", path.Select(FormatNode))}."));
        }
    }

    private static bool IsCyclic(List<Node> component, Dictionary<Node, List<Node>> adjacency)
    {
        if (component.Count > 1)
            return true;
        var single = component[0];
        return adjacency[single].Contains(single);
    }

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
        Dictionary<Node, List<Node>> adjacency,
        Dictionary<Node, HashSet<Node>> fatalComponentByNode)
    {
        var prefix = new List<Node>();
        var current = root;
        while (!fatalNodes.Contains(current)
               && nextToFatal.TryGetValue(current, out var next)
               && prefix.Count < 128)
        {
            prefix.Add(current);
            current = next;
        }

        // 从实际进入 SCC 的节点 current 出发找环，避免拼接出不存在的边 X -> component[0]。
        if (fatalComponentByNode.TryGetValue(current, out var componentSet))
        {
            prefix.AddRange(FindCyclePath(adjacency, componentSet, current));
        }
        else
        {
            prefix.Add(current);
        }

        return prefix;
    }

    private static List<Node> FindCyclePath(
        Dictionary<Node, List<Node>> adjacency,
        HashSet<Node> component,
        Node start)
    {
        var parent = new Dictionary<Node, Node>();
        var queue = new Queue<Node>();
        var visited = new HashSet<Node>();
        foreach (var next in adjacency[start])
        {
            if (!component.Contains(next))
                continue;
            if (next == start)
                return [start, start];
            if (visited.Add(next))
            {
                parent[next] = start;
                queue.Enqueue(next);
            }
        }

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var next in adjacency[current])
            {
                if (!component.Contains(next))
                    continue;
                if (next == start)
                {
                    var path = new List<Node> { start };
                    var trace = current;
                    while (trace != start)
                    {
                        path.Add(trace);
                        trace = parent[trace];
                    }
                    path.Add(start);
                    path.Reverse();
                    return path;
                }

                if (visited.Add(next))
                {
                    parent[next] = current;
                    queue.Enqueue(next);
                }
            }
        }

        return [start];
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
            var root = order[i];
            if (!assigned.Add(root))
                continue;

            var component = new List<Node>();
            var stack = new Stack<Node>();
            stack.Push(root);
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

        return components;
    }
}
