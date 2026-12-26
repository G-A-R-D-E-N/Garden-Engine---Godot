using System.Collections.Concurrent;

namespace OpenCommonwealth.Services;

public static class TextureSourceNames
{
    private static readonly ConcurrentDictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);

    public static string OriginalName(string path) => _names.TryGetValue(path, out var name) ? name : path;

    public static void Record(string path, string name) => _names[path] = name;

    public static void Clear() => _names.Clear();
}
