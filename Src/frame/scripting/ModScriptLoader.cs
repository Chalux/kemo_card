using Puerts;

namespace KemoCard.Frame.Scripting;

public sealed class ModScriptLoader : ILoader
{
    /// <summary>内置 puerts JS 的内嵌资源名前缀（资源在 <c>kemo_card.csproj</c> 里声明）。</summary>
    private const string EmbeddedPrefix = "KemoCard.PuertsJs.";

    private const string RuntimeScriptPrefix = "puerts/";

    private readonly ModScriptCatalog _catalog;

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
            return File.ReadAllText(fullPath);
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

    private bool TryResolveModScript(string specifier, out string fullPath) =>
        TryResolveModScript(specifier, out fullPath, out _);

    private bool TryResolveModScript(string specifier, out string fullPath, out string logicalSpecifier)
    {
        fullPath = string.Empty;
        logicalSpecifier = string.Empty;
        var slash = specifier.IndexOf('/');
        if (slash <= 0 || slash >= specifier.Length - 1)
        {
            return false;
        }

        var modId = specifier[..slash];
        var scriptPath = specifier[(slash + 1)..];
        if (!_catalog.TryGetFolderPath(modId, out var modFolder))
        {
            return false;
        }

        var scriptsRoot = Path.GetFullPath(Path.Combine(modFolder, "scripts"));
        var relativePath = scriptPath.Replace('/', Path.DirectorySeparatorChar);
        var candidate = Path.GetFullPath(Path.Combine(scriptsRoot, relativePath));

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

        fullPath = candidate;
        logicalSpecifier = $"{modId}/{scriptPath.Replace('\\', '/')}";
        return true;
    }
}
