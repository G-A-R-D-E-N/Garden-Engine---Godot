using System;
using System.IO;

namespace OpenCommonwealth.Services;

public static class InputFilePolicy
{
    public const long MaximumHkxBytes = 512L * 1024 * 1024;

    public static void EnsureHkx(long length, string name = "HKX input") =>
        Ensure(length, MaximumHkxBytes, "HKX", name);

    private static void Ensure(long length, long maximum, string kind, string name)
    {
        if (length < 0)
            throw new InvalidDataException($"{name}: {kind} input has a negative length.");
        if (length > maximum)
            throw new InvalidDataException(
                $"{name}: {kind} input is {MiB(length):N1} MiB; the supported maximum is " +
                $"{MiB(maximum):N0} MiB.");
        if (length > int.MaxValue)
            throw new InvalidDataException(
                $"{name}: {kind} input is too large for an in-memory byte array.");
    }

    private static double MiB(long bytes) => bytes / (1024d * 1024d);
}
