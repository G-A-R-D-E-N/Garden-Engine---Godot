using System;

namespace OpenCommonwealth.Services.Dialogue;

public static class VoiceTiming
{
    public const int TailMs = 150;

    public static int LineMs(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return 0;
        double total = Math.Ceiling(seconds * 1000) + TailMs;
        return total >= int.MaxValue ? int.MaxValue : (int)total;
    }
}
