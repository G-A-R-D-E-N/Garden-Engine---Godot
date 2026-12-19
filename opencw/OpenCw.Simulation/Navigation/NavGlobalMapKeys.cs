using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Navigation;

internal static class NavGlobalMapKeys
{
    public static string? KeyOf(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static bool Finite(float x, float y, float z) => float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z);

    public static bool SameKey(string? left, string? right) =>
        string.Equals(KeyOf(left), KeyOf(right), StringComparison.OrdinalIgnoreCase);

    public static void AddKeys(HashSet<string> into, string self, IReadOnlyList<string>? keys)
    {
        if (keys is null) return;
        foreach (var raw in keys)
        {
            var key = KeyOf(raw);
            if (key is not null && !string.Equals(key, self, StringComparison.OrdinalIgnoreCase)) into.Add(key);
        }
    }

    public static string[] CleanPath(IReadOnlyList<string>? path) =>
        path is null ? [] : path.Where(static k => !string.IsNullOrWhiteSpace(k)).Select(static k => k.Trim()).ToArray();

    public static StringComparer Comparer => StringComparer.OrdinalIgnoreCase;
}
