using System;
using System.Diagnostics;

namespace OpenCommonwealth.Services.Cloth;

internal static class RadicleClothHairLog
{
    internal static void LogLoadFailure(string surface, Exception error) =>
        Trace.TraceWarning($"RadicleClothHairReader {surface} load failed: {error.GetType().Name}: {error.Message}");

    internal static bool IsRadicleFailure(Exception e) =>
        e is Radicle.Interop.RadicleException or Radicle.Interop.RadicleAbiMismatchException or DllNotFoundException
            or BadImageFormatException or InvalidOperationException or OverflowException
            or NotSupportedException or System.IO.IOException or UnauthorizedAccessException;
}
