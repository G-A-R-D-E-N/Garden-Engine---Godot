namespace OpenCommonwealth.Services
{
using System;
using System.Collections.Generic;


public static class StageStamp
{
    public const string Field = "plugins";

    private static string? _current;

    public static string? Current => _current;

    public static void Record(IEnumerable<(string Name, long Size, long LastWriteUtcTicks)> plugins, string header) =>
        _current = Key(plugins, header);

    public static void Clear() => _current = null;

    public static string Key(IEnumerable<(string Name, long Size, long LastWriteUtcTicks)> plugins, string header) =>
        PluginStamp.SourceHash(plugins, header);

    public static string Line(string key) => $"{Field}\t{key}";

    public static bool Reusable(string? recorded, string? current) =>
        !string.IsNullOrEmpty(recorded) && string.Equals(recorded, current, StringComparison.Ordinal);
}
}
