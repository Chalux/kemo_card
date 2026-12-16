using Godot;

namespace KemoCard.Fixed.Godot;

/// <summary>
/// 解析随包内容 Mod 的本地源码目录。编辑器/开发运行时直接使用工程下的 <c>res://Config/mods</c>；
/// 导出包中随包文件只存在于 PCK 内，<see cref="System.IO"/> 无法读取，因此先解包到 user:// 下再交给
/// <c>ContentModBootstrap</c> 暂存到 <c>user://content_mods</c>。
/// </summary>
public static class BundledContentModStager
{
    private const string DefaultResourceRoot = "res://Config/mods";
    private const string ExtractUserPath = "user://bundled_content_mods";

    public static string Resolve(string resourceRoot = DefaultResourceRoot)
    {
        var projectPath = ProjectSettings.GlobalizePath(resourceRoot);
        if (System.IO.Directory.Exists(projectPath))
        {
            return projectPath;
        }

        var extractRoot = ProjectSettings.GlobalizePath(ExtractUserPath);
        if (System.IO.Directory.Exists(extractRoot))
        {
            System.IO.Directory.Delete(extractRoot, recursive: true);
        }

        CopyResourceTree(resourceRoot, extractRoot);
        return extractRoot;
    }

    private static void CopyResourceTree(string resourceDir, string destDir)
    {
        using var dir = DirAccess.Open(resourceDir);
        if (dir is null)
        {
            return;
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
                    CopyResourceTree(source, destination);
                    continue;
                }

                var bytes = global::Godot.FileAccess.GetFileAsBytes(source);
                if (bytes is null)
                {
                    GD.PushWarning($"Failed to read bundled content file '{source}'.");
                    continue;
                }

                System.IO.File.WriteAllBytes(destination, bytes);
            }
        }
        finally
        {
            dir.ListDirEnd();
        }
    }
}
