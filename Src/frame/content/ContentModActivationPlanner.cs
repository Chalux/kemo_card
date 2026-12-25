namespace KemoCard.Frame.Content;

public sealed class ContentModActivationPlanner
{
    public ContentModActivationResult Plan(
        IReadOnlyList<DiscoveredModEntry> validMods,
        IReadOnlyList<string> enabledModIds,
        IReadOnlyList<ModSkipEntry> discoverySkipped)
    {
        var manifestsById = validMods.ToDictionary(static m => m.Manifest.ModId, static m => m.Manifest, StringComparer.Ordinal);
        var entriesById = validMods.ToDictionary(static m => m.Manifest.ModId, static m => m, StringComparer.Ordinal);
        var expanded = ContentModRequiredExpander.Expand(enabledModIds, manifestsById);
        var skipped = new List<ModSkipEntry>(discoverySkipped);
        var discoverySkippedIds = discoverySkipped
            .Select(static skip => skip.ModId)
            .ToHashSet(StringComparer.Ordinal);

        // 先收集磁盘上存在且在启用闭包内的候选 Mod；已由发现阶段记录过失败的 Mod 不再重复记一条。
        var candidateIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var modId in expanded.OrderBy(static id => id, StringComparer.Ordinal))
        {
            if (!entriesById.ContainsKey(modId))
            {
                if (!discoverySkippedIds.Contains(modId))
                {
                    skipped.Add(new ModSkipEntry(modId, ModSkipReason.MissingRequiredDependency, "mod not found on disk"));
                }

                continue;
            }

            candidateIds.Add(modId);
        }

        // 不动点级联裁剪：只要任一必选依赖已被剔除 / 缺失，依赖它的 Mod 也不能激活。
        // 单轮遍历只能剔除「直接依赖缺失」的 Mod，传递链需要反复迭代到稳定。
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var modId in candidateIds.OrderBy(static id => id, StringComparer.Ordinal).ToArray())
            {
                if (!candidateIds.Contains(modId))
                {
                    continue;
                }

                var missingRequired = entriesById[modId].Manifest.Dependencies.Required
                    .Where(dep => !string.IsNullOrWhiteSpace(dep) && !candidateIds.Contains(dep))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(static dep => dep, StringComparer.Ordinal)
                    .ToList();
                if (missingRequired.Count == 0)
                {
                    continue;
                }

                candidateIds.Remove(modId);
                skipped.Add(new ModSkipEntry(
                    modId,
                    ModSkipReason.MissingRequiredDependency,
                    string.Join(", ", missingRequired)));
                changed = true;
            }
        }

        var candidates = candidateIds
            .OrderBy(static id => id, StringComparer.Ordinal)
            .Select(id => entriesById[id])
            .ToList();
        var ordered = TopologicalSort(candidates, entriesById, candidateIds, skipped);
        return new ContentModActivationResult(ordered, skipped, expanded);
    }

    private static List<DiscoveredModEntry> TopologicalSort(
        IReadOnlyList<DiscoveredModEntry> candidates,
        IReadOnlyDictionary<string, DiscoveredModEntry> entriesById,
        IReadOnlySet<string> candidateIds,
        List<ModSkipEntry> skipped)
    {
        // 第一阶段：仅按必选依赖做 Kahn 排序。未出队的节点（必选环及其必选下游）判为循环依赖并跳过。
        var requiredInDegree = candidateIds.ToDictionary(static id => id, static _ => 0, StringComparer.Ordinal);
        var requiredDependents = candidateIds.ToDictionary(static id => id, static _ => new List<string>(), StringComparer.Ordinal);
        foreach (var entry in candidates)
        {
            foreach (var dep in entry.Manifest.Dependencies.Required
                         .Where(dep => !string.IsNullOrWhiteSpace(dep) && candidateIds.Contains(dep))
                         .Distinct(StringComparer.Ordinal))
            {
                requiredInDegree[entry.Manifest.ModId]++;
                requiredDependents[dep].Add(entry.Manifest.ModId);
            }
        }

        var ready = candidates
            .Where(c => requiredInDegree[c.Manifest.ModId] == 0)
            .OrderBy(static c => c.Manifest.LoadOrder)
            .ThenBy(static c => c.Manifest.ModId, StringComparer.Ordinal)
            .ToList();
        var loadableIds = new HashSet<string>(StringComparer.Ordinal);
        var loadableEntries = new List<DiscoveredModEntry>();
        while (ready.Count > 0)
        {
            var current = ready[0];
            ready.RemoveAt(0);
            loadableIds.Add(current.Manifest.ModId);
            loadableEntries.Add(current);

            foreach (var dependentId in requiredDependents[current.Manifest.ModId].OrderBy(static id => id, StringComparer.Ordinal))
            {
                requiredInDegree[dependentId]--;
                if (requiredInDegree[dependentId] != 0)
                    continue;

                InsertReadySorted(ready, entriesById[dependentId]);
            }
        }

        foreach (var modId in candidateIds.Where(id => !loadableIds.Contains(id)).OrderBy(static id => id, StringComparer.Ordinal))
            skipped.Add(new ModSkipEntry(modId, ModSkipReason.CyclicDependency));

        if (loadableIds.Count == 0)
            return [];

        // 第二阶段：只在可加载集合内加入 Optional 软排序边（不引入环；且不再被必选环成员阻断）。
        var inDegree = loadableIds.ToDictionary(static id => id, static _ => 0, StringComparer.Ordinal);
        var dependents = loadableIds.ToDictionary(static id => id, static _ => new List<string>(), StringComparer.Ordinal);

        void AddEdge(string dependencyId, string dependentId)
        {
            inDegree[dependentId]++;
            dependents[dependencyId].Add(dependentId);
        }

        foreach (var entry in loadableEntries)
        {
            foreach (var dep in entry.Manifest.Dependencies.Required
                         .Where(dep => !string.IsNullOrWhiteSpace(dep) && loadableIds.Contains(dep))
                         .Distinct(StringComparer.Ordinal))
            {
                AddEdge(dep, entry.Manifest.ModId);
            }
        }

        foreach (var entry in loadableEntries.OrderBy(static c => c.Manifest.LoadOrder).ThenBy(static c => c.Manifest.ModId, StringComparer.Ordinal))
        {
            var dependentId = entry.Manifest.ModId;
            foreach (var dep in entry.Manifest.Dependencies.Optional
                         .Where(dep => !string.IsNullOrWhiteSpace(dep) && loadableIds.Contains(dep))
                         .Distinct(StringComparer.Ordinal)
                         .OrderBy(static id => id, StringComparer.Ordinal))
            {
                if (string.Equals(dep, dependentId, StringComparison.Ordinal) ||
                    dependents[dep].Contains(dependentId, StringComparer.Ordinal) ||
                    HasPath(dependents, dependentId, dep))
                {
                    continue;
                }

                AddEdge(dep, dependentId);
            }
        }

        var optionalReady = loadableEntries
            .Where(c => inDegree[c.Manifest.ModId] == 0)
            .OrderBy(static c => c.Manifest.LoadOrder)
            .ThenBy(static c => c.Manifest.ModId, StringComparer.Ordinal)
            .ToList();
        var ordered = new List<DiscoveredModEntry>();
        while (optionalReady.Count > 0)
        {
            var current = optionalReady[0];
            optionalReady.RemoveAt(0);
            ordered.Add(current);

            foreach (var dependentId in dependents[current.Manifest.ModId].OrderBy(static id => id, StringComparer.Ordinal))
            {
                inDegree[dependentId]--;
                if (inDegree[dependentId] != 0)
                    continue;

                InsertReadySorted(optionalReady, entriesById[dependentId]);
            }
        }

        return ordered;
    }

    private static bool HasPath(
        IReadOnlyDictionary<string, List<string>> dependents,
        string from,
        string target)
    {
        if (string.Equals(from, target, StringComparison.Ordinal))
        {
            return true;
        }

        var visited = new HashSet<string>(StringComparer.Ordinal) { from };
        var queue = new Queue<string>();
        queue.Enqueue(from);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!dependents.TryGetValue(current, out var nextList))
            {
                continue;
            }

            foreach (var next in nextList)
            {
                if (string.Equals(next, target, StringComparison.Ordinal))
                {
                    return true;
                }

                if (visited.Add(next))
                {
                    queue.Enqueue(next);
                }
            }
        }

        return false;
    }

    private static void InsertReadySorted(List<DiscoveredModEntry> ready, DiscoveredModEntry entry)
    {
        var index = ready.FindIndex(c =>
            c.Manifest.LoadOrder > entry.Manifest.LoadOrder
            || (c.Manifest.LoadOrder == entry.Manifest.LoadOrder
                && string.CompareOrdinal(c.Manifest.ModId, entry.Manifest.ModId) > 0));
        if (index < 0)
        {
            ready.Add(entry);
            return;
        }

        ready.Insert(index, entry);
    }
}
