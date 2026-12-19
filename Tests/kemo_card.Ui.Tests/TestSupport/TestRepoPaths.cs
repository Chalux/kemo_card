namespace KemoCard.Ui.Tests;

/// <summary>
/// 缓存仓库根目录定位，避免各测试文件重复向上扫盘查找 <c>Src</c> / <c>Config</c> / <c>Resource</c>。
/// </summary>
internal static class TestRepoPaths
{
    private static readonly Lazy<string> RepoRootLazy = new(ResolveRepoRoot);

    public static string RepoRoot => RepoRootLazy.Value;

    public static string LocateDir(string relativeDir)
    {
        var candidate = Path.Combine(RepoRoot, relativeDir);
        if (!Directory.Exists(candidate))
        {
            throw new DirectoryNotFoundException($"仓库内找不到目录 {relativeDir}（根目录：{RepoRoot}）。");
        }

        return candidate;
    }

    public static string LocateFile(string relativePath)
    {
        var candidate = Path.Combine(RepoRoot, relativePath);
        if (!File.Exists(candidate))
        {
            throw new FileNotFoundException($"仓库内找不到文件 {relativePath}（根目录：{RepoRoot}）。");
        }

        return candidate;
    }

    public static string RelativeToRepo(string fullPath)
    {
        var root = RepoRoot;
        if (!fullPath.StartsWith(root, StringComparison.Ordinal))
        {
            return fullPath;
        }

        var trimmed = fullPath[root.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed;
    }

    private static string ResolveRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "project.godot"))
                || Directory.Exists(Path.Combine(dir.FullName, "Config", "mods", "base-game")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException($"从测试输出目录 {AppContext.BaseDirectory} 向上找不到仓库根目录。");
    }
}
