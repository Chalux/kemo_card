using Godot;
using KemoCard.Frame.UI.Def;
using KemoCard.Frame.Logging;

namespace KemoCard.Frame.UI;

/// <summary>
/// UI 运行时路由元数据（嵌套路由）
/// </summary>
public sealed class UIRouteMeta
{
    public string? ParentId { get; set; }
    public UIOpenOpt? ParentOpenOpt { get; set; }
    public object? ParentOpenPayload { get; set; }
}

/// <summary>
/// UI 运行时注册项
/// </summary>
public sealed class UIRuntimeEntry
{
    /// <summary>界面归属标签 / 功能模块 id（必填）。</summary>
    public required string OwnerModId { get; init; }
    public required string Id { get; init; }
    public required string Dir { get; init; }
    public required EUIType Type { get; init; }
    public UIOpenOpt? BaseOpenOpt { get; init; }
    public UIOpenOpt? OpenOpt { get; init; }
    /// <summary>路由元数据（可选，用于父子嵌套路由）</summary>
    public UIRouteMeta? RouteMeta { get; init; }

    public string ScenePath => $"res://{Dir}/{Id}.tscn";
}

/// <summary>
/// UI 运行时注册表，含路由注册、父子路由解析与校验。
/// </summary>
public sealed class UIRuntimeRegistry(Func<UIRuntimeEntry, string>? scenePathResolver = null)
{
    private readonly Func<UIRuntimeEntry, string> _scenePathResolver =
        scenePathResolver ?? (static entry => entry.ScenePath);
    private readonly Dictionary<string, UIRuntimeEntry> _map = [];
    private readonly Dictionary<string, string> _parentMap = [];
    private readonly Dictionary<string, string> _conflictOwners = [];
    private Dictionary<string, List<string>>? _childrenMap;
    private IReadOnlyList<string>? _ownerModIds;
    private HashSet<string>? _knownOwnerModIds;

    /// <summary>
    /// 上次 <see cref="Validate"/> / 当前注册表是否发现致命问题
    /// （owner 缺失 / 跨 owner 抢注同名界面 / owner 未登记 / 父路由缺失 / 路由成环）。
    /// 启动期应据此断言，避免"注册漏了归属"拖到运行期才暴露。
    /// </summary>
    public bool HasErrors { get; private set; }

    /// <summary>已登记的归属 Mod id 集合（缓存，注册/注销及冲突变更时失效）。</summary>
    public IReadOnlyCollection<string> OwnerModIds
    {
        get
        {
            if (_ownerModIds is not null)
            {
                return _ownerModIds;
            }

            HashSet<string> owners = new(StringComparer.Ordinal);
            foreach (var entry in _map.Values)
            {
                owners.Add(entry.OwnerModId);
            }
            _ownerModIds = [.. owners];
            return _ownerModIds;
        }
    }

    private void InvalidateCaches()
    {
        _childrenMap = null;
        _ownerModIds = null;
    }

    public void Register(UIRuntimeEntry entry)
    {
        // 同一界面 id 被不同功能抢占属于装配错误：拒绝覆盖，否则双方生命周期管理都会错乱。
        if (_map.TryGetValue(entry.Id, out var existing) &&
            !string.Equals(existing.OwnerModId, entry.OwnerModId, StringComparison.Ordinal))
        {
            AppLog.Error(
                $"UIRoute: 界面 id {entry.Id} 已被归属 {existing.OwnerModId} 注册，"
                + $"又被 {entry.OwnerModId} 覆盖；同一 id 只能属于一个功能 Mod",
                "UI");
            _conflictOwners[entry.Id] = entry.OwnerModId;
            HasErrors = true;
            return;
        }

        _conflictOwners.Remove(entry.Id);
        _map[entry.Id] = entry;

        var route = entry.RouteMeta;
        _parentMap.Remove(entry.Id);
        if (route != null && !string.IsNullOrEmpty(route.ParentId))
        {
            _parentMap[entry.Id] = route.ParentId;
        }
        InvalidateCaches();
    }

    /// <summary>移除某功能的声明与父路由关系，阻止卸载后的界面再次打开。</summary>
    public void UnregisterOwner(string ownerModId)
    {
        HashSet<string> removedIds = new(StringComparer.Ordinal);
        foreach (var entry in GetByOwner(ownerModId))
        {
            _map.Remove(entry.Id);
            _parentMap.Remove(entry.Id);
            removedIds.Add(entry.Id);
        }

        List<string>? clearedConflicts = null;
        foreach (var pair in _conflictOwners)
        {
            // 原归属者或抢占者任一方注销后，该 id 的冲突记录都不再成立。
            if (removedIds.Contains(pair.Key) || string.Equals(pair.Value, ownerModId, StringComparison.Ordinal))
            {
                (clearedConflicts ??= []).Add(pair.Key);
            }
        }
        if (clearedConflicts is not null)
        {
            foreach (var id in clearedConflicts)
            {
                _conflictOwners.Remove(id);
            }
        }

        InvalidateCaches();
        HasErrors = ComputeErrors(out _);
    }

    /// <summary>取某功能 Mod 名下的全部注册项。</summary>
    public IReadOnlyList<UIRuntimeEntry> GetByOwner(string ownerModId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerModId);
        List<UIRuntimeEntry> owned = [];
        foreach (var entry in _map.Values)
        {
            if (string.Equals(entry.OwnerModId, ownerModId, StringComparison.Ordinal))
            {
                owned.Add(entry);
            }
        }
        return owned;
    }

    public void RegisterRange(IEnumerable<UIRuntimeEntry> entries)
    {
        foreach (var entry in entries)
        {
            Register(entry);
        }
    }

    public UIRuntimeEntry? Get(string id)
    {
        return _map.TryGetValue(id, out var entry) ? entry : null;
    }

    /// <summary>解析指定界面的场景路径（允许宿主在构造注册表时注入自定义路由解析器）。</summary>
    public string ResolveScenePath(string id)
    {
        return _map.TryGetValue(id, out var entry) ? _scenePathResolver(entry) : string.Empty;
    }

    public IEnumerable<UIRuntimeEntry> GetAll()
    {
        return _map.Values;
    }

    public IReadOnlyDictionary<string, UIRuntimeEntry> GetAllMap()
    {
        return _map;
    }

    public string? GetParentId(string id)
    {
        return _parentMap.TryGetValue(id, out var parentId) ? parentId : null;
    }

    public IReadOnlyList<string> GetChildren(string id)
    {
        EnsureChildrenMap();
        return (_childrenMap?.TryGetValue(id, out var children) ?? false) ? children : [];
    }

    /// <summary>
    /// 校验全部注册项：归属合法性（三条硬校验）+ 路由循环引用与注册一致性。
    /// </summary>
    /// <param name="knownOwnerModIds">
    /// 组合根已装配的功能模块 id 清单。传 null 表示跳过该项校验。
    /// </param>
    /// <returns>是否发现致命问题（同时见 <see cref="HasErrors"/>）。</returns>
    public bool Validate(IReadOnlyCollection<string>? knownOwnerModIds = null)
    {
        _knownOwnerModIds = knownOwnerModIds is null
            ? null
            : new HashSet<string>(knownOwnerModIds, StringComparer.Ordinal);
        HasErrors = ComputeErrors(out List<string> errors);
        foreach (var error in errors)
        {
            AppLog.Error(error, "UI");
        }
        return HasErrors;
    }

    private bool ComputeErrors(out List<string> errors)
    {
        errors = [];
        bool hasErrors = false;

        foreach (var (id, entry) in _map)
        {
            // ① 归属必须声明
            if (string.IsNullOrWhiteSpace(entry.OwnerModId))
            {
                errors.Add($"UIRoute: 界面 {id} 未声明归属 Mod（OwnerModId），无法按功能管理其生命周期");
                hasErrors = true;
            }
            // ② 归属必须是已装配的功能模块（防拼写错误）
            else if (_knownOwnerModIds is not null && !_knownOwnerModIds.Contains(entry.OwnerModId))
            {
                errors.Add($"UIRoute: 界面 {id} 声明的归属 Mod {entry.OwnerModId} 未在已装配功能 Mod 清单登记");
                hasErrors = true;
            }

            var route = entry.RouteMeta;
            if (route == null) continue;

            if (!string.IsNullOrEmpty(route.ParentId) && !_map.ContainsKey(route.ParentId))
            {
                errors.Add($"UIRoute: 路由 {id} 的父路由 {route.ParentId} 未注册");
                hasErrors = true;
            }
        }

        foreach (string startId in _parentMap.Keys)
        {
            HashSet<string> idSet = [];
            string? cur = startId;
            while (cur != null)
            {
                if (!idSet.Add(cur))
                {
                    errors.Add($"UIRoute: 路由 {cur} 存在循环引用");
                    hasErrors = true;
                    break;
                }
                cur = GetParentId(cur);
            }
        }

        if (_conflictOwners.Count > 0)
        {
            hasErrors = true;
        }

        return hasErrors;
    }

    private void EnsureChildrenMap()
    {
        if (_childrenMap != null) return;

        _childrenMap = [];
        foreach (var (id, parent) in _parentMap)
        {
            if (!_childrenMap.TryGetValue(parent, out List<string>? children))
            {
                children = [];
                _childrenMap[parent] = children;
            }
            children.Add(id);
        }
    }
}
