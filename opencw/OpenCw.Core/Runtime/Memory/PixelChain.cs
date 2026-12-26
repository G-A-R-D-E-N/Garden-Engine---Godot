using System;

namespace OpenCommonwealth.Core;

public static class PixelChain
{
    public static byte[] Join(byte[][] levels)
    {
        if (levels.Length == 1) return levels[0];
        int length = 0;
        foreach (var level in levels) length = checked(length + level.Length);
        var joined = GC.AllocateUninitializedArray<byte>(length);
        int offset = 0;
        foreach (var level in levels)
        {
            level.CopyTo(joined, offset);
            offset += level.Length;
        }
        return joined;
    }
}
