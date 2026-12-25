using System;

namespace KemoCard.Frame.Audio;

public static class MuteFlagBits
{
    public static bool IsMuted(int muteFlag, int busIndex)
    {
        ValidateBusIndex(busIndex);
        return (muteFlag & (1 << busIndex)) != 0;
    }

    public static int WithMuted(int muteFlag, int busIndex, bool muted)
    {
        ValidateBusIndex(busIndex);
        return muted ? muteFlag | (1 << busIndex) : muteFlag & ~(1 << busIndex);
    }

    private static void ValidateBusIndex(int busIndex)
    {
        if (busIndex is < 0 or > 31)
        {
            throw new ArgumentOutOfRangeException(nameof(busIndex), busIndex, "总线索引须在 0..31 之间。");
        }
    }
}
