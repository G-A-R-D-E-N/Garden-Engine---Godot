namespace OpenCommonwealth.Services
{
using global::System;
using global::System.IO;
using global::Radicle.Interop;

public static class EngineDefaultSettings
{
    private const long RetryMilliseconds = 10_000;
    private static readonly object Gate = new();
    private static EngineDefaults? _executable;
    private static long _retryAt;
    private static bool _warned;

    public static double? Number(string name) => Current()?.Get(name)?.Number;

    private static EngineDefaults? Current()
    {
        lock (Gate)
        {
            if (_executable is null && Environment.TickCount64 >= _retryAt)
            {
                _executable = Load();
                _retryAt = Environment.TickCount64 + RetryMilliseconds;
            }
            return _executable;
        }
    }

    private static EngineDefaults? Load()
    {
        try
        {
            var defaults = ToolPaths.Fallout4Root() is { } root ? EngineDefaults.Load(Path.Combine(root, "Fallout4.exe")) : null;
            if (defaults is null) Warn("game folder not found");
            return defaults;
        }
        catch (Exception e) when (e is RadicleException or RadicleAbiMismatchException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or IOException)
        {
            Warn(e.Message);
            return null;
        }
    }

    private static void Warn(string reason)
    {
        if (_warned) return;
        _warned = true;
        DebugLog.Warn("EngineDefaults", $"Fallout4.exe settings unread: {reason}");
    }
}
}
