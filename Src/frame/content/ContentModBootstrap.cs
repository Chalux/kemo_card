using System.Text.Json;

namespace KemoCard.Frame.Content;

public static class ContentModBootstrap
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// 把随包分发的 Mod 拷贝到用户可写目录。<b>版本号相同即跳过</b>（发布语义：不每次启动都重拷）。
    /// </summary>
    /// <param name="forceRefresh">
    /// 调试构建用：忽略版本号，总是重新拷贝。开发期修改内容资源常常忘了抬
    /// <c>mod.json</c> 版本号，导致游戏里看不到——打开它即可让每次启动都同步最新内容。
    /// 由调用方显式注入，本类<b>不</b>直接读 Godot 的构建标记，
    /// 以便逻辑层测试不依赖引擎。
    /// </param>
    public static void EnsureDefaultModsCopied(
        string modRootDirectory,
        string bundledModsSourceDirectory,
        bool forceRefresh = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRootDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(bundledModsSourceDirectory);

        if (!Directory.Exists(bundledModsSourceDirectory))
        {
            return;
        }

        Directory.CreateDirectory(modRootDirectory);
        foreach (var sourceDir in Directory.EnumerateDirectories(bundledModsSourceDirectory))
        {
            var folderName = Path.GetFileName(sourceDir);
            if (folderName.EndsWith(".staging", StringComparison.OrdinalIgnoreCase) ||
                folderName.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var destDir = Path.Combine(modRootDirectory, folderName);
            EnsureModCopied(sourceDir, destDir, forceRefresh);
        }
    }

    private static void EnsureModCopied(string sourceDir, string destDir, bool forceRefresh)
    {
        var stagingDir = destDir + ".staging";
        var backupDir = destDir + ".bak";

        // 上次进程中断可能留下「旧目录已改名、暂存尚未就位」的现场，先恢复旧安装。
        if (!Directory.Exists(destDir) && Directory.Exists(backupDir))
        {
            try
            {
                Directory.Move(backupDir, destDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 恢复失败时保留备份，继续尝试用新暂存覆盖安装。
            }
        }

        DeleteDirectoryIfExists(stagingDir);

        if (!TryReadManifestVersion(sourceDir, out var bundledVersion))
        {
            return;
        }

        if (Directory.Exists(destDir))
        {
            if (!forceRefresh &&
                TryReadManifestVersion(destDir, out var installedVersion) &&
                string.Equals(installedVersion, bundledVersion, StringComparison.Ordinal))
            {
                return;
            }
        }

        try
        {
            // 先完整拷贝到临时目录，全部成功后再原子切换；中途失败不会清空已安装的 Mod。
            CopyDirectoryRecursive(sourceDir, stagingDir);

            if (Directory.Exists(destDir))
            {
                DeleteDirectoryIfExists(backupDir);
                Directory.Move(destDir, backupDir);
            }

            try
            {
                Directory.Move(stagingDir, destDir);
            }
            catch
            {
                if (!Directory.Exists(destDir) && Directory.Exists(backupDir))
                {
                    try
                    {
                        Directory.Move(backupDir, destDir);
                    }
                    catch (Exception restoreEx) when (restoreEx is IOException or UnauthorizedAccessException)
                    {
                        // 回滚失败时保留 backupDir，下一次启动会尝试恢复。
                    }
                }

                throw;
            }

            // 替换成功后清理 .bak 属于 best-effort：临时文件占用不得中断后续随包 Mod 安装。
            try
            {
                DeleteDirectoryIfExists(backupDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 留待下次启动清理
            }
        }
        catch
        {
            DeleteDirectoryIfExists(stagingDir);
            throw;
        }
    }

    private static bool TryReadManifestVersion(string modDir, out string version)
    {
        version = string.Empty;
        var manifestPath = Path.Combine(modDir, "mod.json");
        if (!File.Exists(manifestPath))
        {
            return false;
        }

        try
        {
            var json = File.ReadAllText(manifestPath);
            var manifest = JsonSerializer.Deserialize<ContentModManifestDto>(json, JsonOptions);
            if (manifest is null || string.IsNullOrWhiteSpace(manifest.Version))
            {
                return false;
            }

            version = manifest.Version;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            var destFile = Path.Combine(destDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: true);
        }

        foreach (var subDir in Directory.EnumerateDirectories(sourceDir))
        {
            var destSub = Path.Combine(destDir, Path.GetFileName(subDir));
            CopyDirectoryRecursive(subDir, destSub);
        }
    }

    private static void DeleteDirectoryIfExists(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
