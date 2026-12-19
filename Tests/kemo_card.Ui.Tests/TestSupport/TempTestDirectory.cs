namespace KemoCard.Ui.Tests;

/// <summary>
/// 临时测试目录：<c>Dispose</c> 时尽力递归清理，避免在 <c>%TEMP%</c> 下持续堆积随机文件夹。
/// </summary>
internal sealed class TempTestDirectory : IDisposable
{
    public string FullPath { get; }

    public TempTestDirectory(string prefix = "kemo_card_tests", bool create = false)
    {
        FullPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), prefix, Guid.NewGuid().ToString("N"));
        if (create)
        {
            Directory.CreateDirectory(FullPath);
        }
    }

    public string Combine(params string[] segments)
    {
        var parts = new string[segments.Length + 1];
        parts[0] = FullPath;
        Array.Copy(segments, 0, parts, 1, segments.Length);
        return System.IO.Path.Combine(parts);
    }

    public static implicit operator string(TempTestDirectory dir) => dir.FullPath;

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(FullPath))
            {
                Directory.Delete(FullPath, recursive: true);
            }
        }
        catch (IOException)
        {
            // 文件句柄尚未释放时尽力而为，不遮蔽测试本身的结果。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
