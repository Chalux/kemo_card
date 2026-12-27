using System.Reflection;
using Puerts;

namespace KemoCard.Frame.Scripting;

public sealed class ModScriptLoader : ILoader
{
    /// <summary>内置 puerts JS 的内嵌资源名前缀（与 <c>Frame.Scripting.csproj</c> 的 AssemblyMetadata 保持单一权威）。</summary>
    internal static readonly string EmbeddedPrefix = ResolveEmbeddedPrefix();

    private const string RuntimeScriptPrefix = "puerts/";

    private readonly ModScriptCatalog _catalog;
    private readonly object _cacheGate = new();
    private readonly Dictionary<string, (string FullPath, string LogicalSpecifier)> _resolvedCache =
        new(StringComparer.Ordinal);
    private int _cachedCatalogVersion = -1;

    private static string ResolveEmbeddedPrefix()
    {
        foreach (var attr in typeof(ModScriptLoader).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
        {
            if (string.Equals(attr.Key, "PuertsEmbeddedPrefix", StringComparison.Ordinal)
                && !string.IsNullOrEmpty(attr.Value))
            {
                return attr.Value;
            }
        }

        return "PuertsJs.";
    }

    internal void InvalidateCache()
    {
        lock (_cacheGate)
        {
            _resolvedCache.Clear();
            _cachedCatalogVersion = _catalog.Version;
        }
    }

    // NuGet 的 Puerts.Core.targets 只在 Build 之后把 contentFiles/puerts/ 拷到 OutDir：编辑器进程的
    // 程序集目录就是 OutDir，能直接读文件；**导出的 data 目录里没有这些 JS**，因此再兜一层内嵌资源
    // （见 ReadFile / TryGetEmbedded），否则导出后启动会在 esm_bootstrap.cjs 上抛
    // DirectoryNotFoundException。
    private readonly DefaultLoader _fallback = new(AppContext.BaseDirectory);

    public ModScriptLoader(ModScriptCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
    }

    public bool FileExists(string filepath)
    {
        // PuerTS 内置运行时（puerts/<文件名>）优先由程序集内嵌资源/OutDir 提供，保留给运行时；
        // 其余路径才解析为「modId/scripts/...」，避免同名 Mod 遮蔽内置脚本。
        if (TryGetRuntimeScriptName(filepath, out var runtimeName)
            || TryMapRuntimeAbsolutePath(filepath, out runtimeName))
        {
            var logical = "puerts/" + runtimeName;
            return _fallback.FileExists(logical)
                || typeof(ModScriptLoader).Assembly.GetManifestResourceInfo(EmbeddedPrefix + runtimeName) is not null;
        }

        return TryResolveModScript(filepath, out _);
    }

    public string ReadFile(string filepath, out string debugpath)
    {
        if (TryGetRuntimeScriptName(filepath, out var runtimeName)
            || TryMapRuntimeAbsolutePath(filepath, out runtimeName))
        {
            var logical = "puerts/" + runtimeName;
            if (!_fallback.FileExists(logical) && TryGetEmbedded(logical, out var embedded))
            {
                // 模块 URL 保持「数据目录/puerts/<名>」的真实形状：JS 侧按它做相对路径解析，
                // 后续 import 仍会回到本 loader，再按文件名映射到内嵌资源。
                debugpath = Path.Combine(AppContext.BaseDirectory, "puerts", runtimeName);
                return embedded;
            }

            var content = _fallback.ReadFile(logical, out _);
            debugpath = Path.Combine(AppContext.BaseDirectory, "puerts", runtimeName);
            return content;
        }

        if (TryResolveModScript(filepath, out var fullPath, out var logicalSpecifier))
        {
            // 返回逻辑模块 URL（modId/scriptPath）：ESM 相对 import 会以它为基准解析回本 loader，
            // 又不会把真实绝对路径暴露给越权路径探测。
            debugpath = logicalSpecifier;
            try
            {
                return File.ReadAllText(fullPath);
            }
            catch (FileNotFoundException)
            {
                EvictCached(filepath);
                if (TryResolveModScript(filepath, out fullPath, out logicalSpecifier))
                {
                    debugpath = logicalSpecifier;
                    return File.ReadAllText(fullPath);
                }

                throw;
            }
        }

        debugpath = filepath;
        throw new FileNotFoundException(
            $"Mod script '{filepath}' was not found inside any mod's scripts/ directory.",
            filepath);
    }

    private static bool TryMapRuntimeAbsolutePath(string filepath, out string runtimeName)
    {
        runtimeName = string.Empty;
        if (string.IsNullOrEmpty(filepath) || !Path.IsPathRooted(filepath))
            return false;

        try
        {
            var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "puerts"));
            var full = Path.GetFullPath(filepath);
            var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!full.StartsWith(prefix, comparison))
                return false;
            var relative = full[prefix.Length..].Replace('\\', '/');
            if (relative.Length == 0 || relative.Contains('/') || relative is "." or "..")
                return false;
            runtimeName = relative;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// 按**文件名**在程序集内嵌资源里找 puerts 内置 JS（导出产物里没有 OutDir/puerts 的拷贝）；
    /// 找不到返回 <c>false</c>。按文件名而不是完整路径，是因为 JS 侧的相对 import 解析出来的
    /// 路径前缀取决于它拿到的模块 URL。
    /// </summary>
    internal static bool TryGetEmbedded(string filepath, out string content)
    {
        content = string.Empty;
        var name = Path.GetFileName(filepath);
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        var resourceName = EmbeddedPrefix + name;
        var assembly = typeof(ModScriptLoader).Assembly;
        if (assembly.GetManifestResourceInfo(resourceName) is null)
        {
            return false;
        }

        using var stream = assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            return false;
        }

        using var reader = new StreamReader(stream);
        content = reader.ReadToEnd();
        return true;
    }

    /// <summary>
    /// 判断是否是 PuerTS 内置运行时脚本（<c>puerts/&lt;文件名&gt;</c>），并返回其资源名后缀。
    /// 只接受单段相对文件名，拒绝 <c>..</c>、子目录与绝对路径。
    /// </summary>
    private static bool TryGetRuntimeScriptName(string filepath, out string name)
    {
        name = string.Empty;
        if (string.IsNullOrEmpty(filepath))
        {
            return false;
        }

        var normalized = filepath.Replace('\\', '/');
        if (!normalized.StartsWith(RuntimeScriptPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var relative = normalized[RuntimeScriptPrefix.Length..];
        if (relative.Length == 0 || relative is "." or ".." || relative.Contains('/'))
        {
            return false;
        }

        name = relative;
        return true;
    }

    private void EvictCached(string specifier)
    {
        var normalizedSpecifier = specifier.Replace('\\', '/');
        lock (_cacheGate)
        {
            _resolvedCache.Remove(normalizedSpecifier);
        }
    }

    private bool TryResolveModScript(string specifier, out string fullPath) =>
        TryResolveModScript(specifier, out fullPath, out _);

    private bool TryResolveModScript(string specifier, out string fullPath, out string logicalSpecifier)
    {
        fullPath = string.Empty;
        logicalSpecifier = string.Empty;
        if (string.IsNullOrWhiteSpace(specifier))
        {
            return false;
        }

        var normalizedSpecifier = specifier.Replace('\\', '/');
        var catalogVersion = _catalog.Version;
        lock (_cacheGate)
        {
            if (_cachedCatalogVersion != catalogVersion)
            {
                _resolvedCache.Clear();
                _cachedCatalogVersion = catalogVersion;
            }
            else if (_resolvedCache.TryGetValue(normalizedSpecifier, out var cached))
            {
                fullPath = cached.FullPath;
                logicalSpecifier = cached.LogicalSpecifier;
                return true;
            }
        }

        var slash = normalizedSpecifier.IndexOf('/');
        if (slash <= 0 || slash >= normalizedSpecifier.Length - 1)
        {
            return false;
        }

        var modId = normalizedSpecifier[..slash];
        var scriptPath = normalizedSpecifier[(slash + 1)..];
        if (!_catalog.TryGetFolderPath(modId, out var modFolder))
        {
            return false;
        }

        try
        {
            var scriptsRoot = Path.GetFullPath(Path.Combine(modFolder, "scripts"));
            var relativePath = scriptPath.Replace('/', Path.DirectorySeparatorChar);
            var candidate = Path.GetFullPath(Path.Combine(scriptsRoot, relativePath));

            // 仅允许 .js / .mjs 脚本扩展名，拒绝读取 Mod scripts/ 下的任意非脚本文件。
            var ext = Path.GetExtension(candidate);
            if (!ext.Equals(".js", StringComparison.OrdinalIgnoreCase)
                && !ext.Equals(".mjs", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // 前缀必须带目录分隔符：否则同级目录 "<mod>/scripts-evil/x.js" 也以
            // "<mod>/scripts" 为前缀，会被误判为合法脚本路径而越出 scripts/ 根。
            var rootPrefix = scriptsRoot.EndsWith(Path.DirectorySeparatorChar)
                ? scriptsRoot
                : scriptsRoot + Path.DirectorySeparatorChar;
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            if (!candidate.StartsWith(rootPrefix, comparison))
            {
                return false;
            }

            if (!File.Exists(candidate))
            {
                return false;
            }

            // 逐级解析符号链接/目录联接最终目标，防止通过软链或父目录 Junction 逃逸出 scripts/ 根。
            if (!TryResolveSafeRealPath(scriptsRoot, rootPrefix, candidate, comparison, out var resolvedFull))
            {
                return false;
            }

            // 以解析后的真实相对路径作为逻辑模块 URL，避免 sub/../a.js 或内部软链别名产生重复 ESM 实例。
            var canonicalRelative = Path.GetRelativePath(scriptsRoot, resolvedFull).Replace('\\', '/');
            fullPath = resolvedFull;
            logicalSpecifier = $"{modId}/{canonicalRelative}";
            lock (_cacheGate)
            {
                if (_cachedCatalogVersion == catalogVersion)
                {
                    _resolvedCache[normalizedSpecifier] = (fullPath, logicalSpecifier);
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryResolveSafeRealPath(
        string scriptsRoot,
        string rootPrefix,
        string candidate,
        StringComparison comparison,
        out string realPath)
    {
        realPath = string.Empty;
        var resolvedFile = File.ResolveLinkTarget(candidate, returnFinalTarget: true)?.FullName ?? candidate;
        var resolvedFull = Path.GetFullPath(resolvedFile);
        if (!resolvedFull.StartsWith(rootPrefix, comparison))
        {
            return false;
        }

        var current = Path.GetDirectoryName(candidate);
        var normalizedRoot = scriptsRoot.TrimEnd(Path.DirectorySeparatorChar);
        var finalTarget = resolvedFull;
        var guard = 0;
        var reachedRoot = false;

        while (!string.IsNullOrEmpty(current) && guard++ < 64)
        {
            var currentFull = Path.GetFullPath(current).TrimEnd(Path.DirectorySeparatorChar);
            var dirTarget = Directory.ResolveLinkTarget(currentFull, returnFinalTarget: true)?.FullName;
            if (dirTarget is not null)
            {
                var targetFull = Path.GetFullPath(dirTarget);
                var targetWithSep = targetFull.EndsWith(Path.DirectorySeparatorChar)
                    ? targetFull
                    : targetFull + Path.DirectorySeparatorChar;
                if (!targetWithSep.StartsWith(rootPrefix, comparison))
                {
                    return false;
                }

                // 若当前目录是指向 scripts/ 内部的软链且 finalTarget 仍位于其下，按真实目录逐级重映射。
                var currentPrefix = currentFull + Path.DirectorySeparatorChar;
                if (finalTarget.StartsWith(currentPrefix, comparison))
                {
                    var suffix = Path.GetRelativePath(currentFull, finalTarget);
                    var remapped = Path.GetFullPath(Path.Combine(targetFull, suffix));
                    if (!remapped.StartsWith(rootPrefix, comparison))
                    {
                        return false;
                    }
                    finalTarget = remapped;
                }
            }

            if (string.Equals(currentFull, normalizedRoot, comparison))
            {
                reachedRoot = true;
                break;
            }

            var parent = Path.GetDirectoryName(currentFull);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, currentFull, comparison))
            {
                break;
            }

            current = parent;
        }

        if (!reachedRoot)
        {
            return false;
        }

        realPath = finalTarget;
        return true;
    }
}