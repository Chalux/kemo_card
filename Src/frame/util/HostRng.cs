using System.Buffers;
using System.Text;

namespace KemoCard.Frame.Scripting;

public sealed class HostRng
{
    private readonly Random _random;

    public int Seed { get; }
    public string StreamKey { get; }

    public HostRng(int seed, string streamKey)
    {
        ArgumentNullException.ThrowIfNull(streamKey);

        Seed = seed;
        StreamKey = streamKey;
        _random = new Random(DeriveSeed(seed, streamKey));
    }

    public int NextInt(int minInclusive, int maxExclusive) => _random.Next(minInclusive, maxExclusive);

    /// <summary>
    /// 稳定种子派生：FNV-1a 混合 seed 与 streamKey 的 UTF-8 字节。
    /// </summary>
    /// <remarks>
    /// 不得改用 <c>HashCode.Combine</c> / <c>string.GetHashCode()</c>：.NET Core 的字符串哈希
    /// 按进程随机化，会让同一 Seed 在重启进程后产生不同随机序列，破坏
    /// "Seed + StreamKey 可复现"与持久化重放语义。
    /// 本实现只依赖算术，跨进程、跨 .NET 版本结果一致。
    /// </remarks>
    internal static int DeriveSeed(int seed, string streamKey)
    {
        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;

        var hash = offsetBasis;

        for (var i = 0; i < sizeof(int); i++)
        {
            hash = unchecked((hash ^ (byte)(seed >> (i * 8))) * prime);
        }

        var maxByteCount = Encoding.UTF8.GetMaxByteCount(streamKey.Length);
        if (maxByteCount <= 256)
        {
            Span<byte> buffer = stackalloc byte[256];
            var written = Encoding.UTF8.GetBytes(streamKey, buffer);
            for (var i = 0; i < written; i++)
            {
                hash = unchecked((hash ^ buffer[i]) * prime);
            }
        }
        else
        {
            var rented = ArrayPool<byte>.Shared.Rent(maxByteCount);
            try
            {
                var written = Encoding.UTF8.GetBytes(streamKey, rented);
                for (var i = 0; i < written; i++)
                {
                    hash = unchecked((hash ^ rented[i]) * prime);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        return unchecked((int)hash);
    }
}