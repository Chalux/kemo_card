using Godot;

namespace KemoCard.Fixed.Godot;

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
        DeleteDirectoryIfExists(stagingRoot);

        // 先完整拷贝到临时目录并校验源目录可读；失败时保留上一次成功解包的内容。
        if (!CopyResourceTree(resourceRoot, stagingRoot))
        {
            GD.PushWarning($"Failed to stage bundled content from '{resourceRoot}'; keeping existing extraction if any.");
            DeleteDirectoryIfExists(stagingRoot);
            System.IO.Directory.CreateDirectory(extractRoot);
            return extractRoot;
        }

        var backupRoot = extractRoot + ".bak";
        DeleteDirectoryIfExists(backupRoot);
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
            DeleteDirectoryIfExists(stagingRoot);
            if (hadExisting && !System.IO.Directory.Exists(extractRoot) && System.IO.Directory.Exists(backupRoot))
            {
                System.IO.Directory.Move(backupRoot, extractRoot);
            }

            throw;
        }

        DeleteDirectoryIfExists(backupRoot);
        return extractRoot;
    }

    private static void DeleteDirectoryIfExists(string path)
    {
        if (System.IO.Directory.Exists(path))
        {
            System.IO.Directory.Delete(path, recursive: true);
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

        return true;
    }
}
