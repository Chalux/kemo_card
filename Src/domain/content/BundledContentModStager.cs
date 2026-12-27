using Godot;

namespace KemoCard.Domain.Content;

/// <summary>
/// 解析随包内容 Mod 的本地源码目录。编辑器/开发运行时直接使用工程下的 <c>res://Config/mods</c>；
/// 导出包中随包文件只存在于 PCK 内，<see cref="System.IO"/> 无法读取，因此先解包到 user:// 下临时目录，
/// 完整成功后再原子替换到 <c>user://bundled_content_mods</c>，避免拷贝中途失败清空已有解包内容。
/// </summary>
public static class BundledContentModStager
{
    private const string DefaultResourceRoot = "res://Config/mods";
    private const string ExtractUserPath = "user://bundled_content_mods";
    private const string StagingUserPath = "user://bundled_content_mods.staging";

    public static string Resolve(string resourceRoot = DefaultResourceRoot)
    {
        var projectPath = ProjectSettings.GlobalizePath(resourceRoot);
        if (System.IO.Directory.Exists(projectPath))
        {
            return projectPath;
        }

        var extractRoot = ProjectSettings.GlobalizePath(ExtractUserPath);
        var stagingRoot = ProjectSettings.GlobalizePath(StagingUserPath);
        var backupRoot = extractRoot + ".bak";

        // 启动自愈：上次进程若在备份后、替换前崩溃，先恢复旧解包目录。
        if (!System.IO.Directory.Exists(extractRoot) && System.IO.Directory.Exists(backupRoot))
        {
            try
            {
                System.IO.Directory.Move(backupRoot, extractRoot);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                GD.PushWarning($"Failed to recover bundled content backup '{backupRoot}': {ex.Message}");
            }
        }

        TryDeleteDirectoryIfExists(stagingRoot);

        // 先完整拷贝到临时目录并校验源目录可读；失败时保留上一次成功解包的内容。
        if (!CopyResourceTree(resourceRoot, stagingRoot))
        {
            GD.PushWarning($"Failed to stage bundled content from '{resourceRoot}'; keeping existing extraction if any.");
            TryDeleteDirectoryIfExists(stagingRoot);
            System.IO.Directory.CreateDirectory(extractRoot);
            return extractRoot;
        }

        TryDeleteDirectoryIfExists(backupRoot);
        var hadExisting = System.IO.Directory.Exists(extractRoot);
        if (hadExisting)
        {
            System.IO.Directory.Move(extractRoot, backupRoot);
        }

        try
        {
            System.IO.Directory.Move(stagingRoot, extractRoot);
        }
        catch
        {
            // 先独立恢复备份再尽力清理暂存目录：避免删除暂存失败（如文件被占用）跳过回滚。
            if (hadExisting && !System.IO.Directory.Exists(extractRoot) && System.IO.Directory.Exists(backupRoot))
            {
                try
                {
                    System.IO.Directory.Move(backupRoot, extractRoot);
                }
                catch (Exception restoreEx) when (restoreEx is System.IO.IOException or UnauthorizedAccessException)
                {
                    GD.PushWarning($"Failed to restore bundled content backup '{backupRoot}': {restoreEx.Message}");
                }
            }

            TryDeleteDirectoryIfExists(stagingRoot);
            throw;
        }

        TryDeleteDirectoryIfExists(backupRoot);
        return extractRoot;
    }

    private static void TryDeleteDirectoryIfExists(string path)
    {
        if (!System.IO.Directory.Exists(path))
        {
            return;
        }

        try
        {
            System.IO.Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Failed to delete temporary directory '{path}': {ex.Message}");
        }
    }

    private static bool CopyResourceTree(string resourceDir, string destDir)
    {
        using var dir = DirAccess.Open(resourceDir);
        if (dir is null)
        {
            GD.PushWarning(
                $"Failed to open bundled content directory '{resourceDir}' ({DirAccess.GetOpenError()}).");
            return false;
        }

        try
        {
            System.IO.Directory.CreateDirectory(destDir);
            dir.ListDirBegin();
            try
            {
                while (true)
                {
                    var name = dir.GetNext();
                    if (string.IsNullOrEmpty(name))
                    {
                        break;
                    }

                    if (name is "." or "..")
                    {
                        continue;
                    }

                    var source = resourceDir.TrimEnd('/') + "/" + name;
                    var destination = System.IO.Path.Combine(destDir, name);
                    if (dir.CurrentIsDir())
                    {
                        if (!CopyResourceTree(source, destination))
                        {
                            return false;
                        }

                        continue;
                    }

                    var bytes = global::Godot.FileAccess.GetFileAsBytes(source);
                    var openError = global::Godot.FileAccess.GetOpenError();
                    // Godot 4 读取失败返回空数组而非 null，必须结合 GetOpenError 判定。
                    if (bytes.Length == 0 && openError != Error.Ok)
                    {
                        GD.PushWarning($"Failed to read bundled content file '{source}' ({openError}).");
                        return false;
                    }

                    System.IO.File.WriteAllBytes(destination, bytes);
                }
            }
            finally
            {
                dir.ListDirEnd();
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Failed to write bundled content under '{destDir}': {ex.Message}");
            return false;
        }

        return true;
    }
}
