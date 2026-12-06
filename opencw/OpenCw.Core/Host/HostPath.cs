namespace OpenCommonwealth.Services
{
using System.IO;

public static class HostPath
{
    private static readonly bool IsWindows = OperatingSystem.IsWindows();

    private static readonly object _lock = new();
    private static readonly Dictionary<string, Dictionary<string, string>> _dirCache = new(StringComparer.Ordinal);

    public static void Invalidate()
    {
        lock (_lock) _dirCache.Clear();
    }

    public static string? ResolveFile(string? path) => Resolve(path, wantFile: true);

    public static string? ResolveDir(string? path) => Resolve(path, wantFile: false);

    public static bool FileExists(string? path) => ResolveFile(path) != null;

    public static bool DirExists(string? path) => ResolveDir(path) != null;

    private static string? Resolve(string? path, bool wantFile)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (IsWindows) return Matches(path, wantFile) ? path : null;

        var p = path.Replace('\\', '/');
        if (Matches(p, wantFile)) return p;
        if (!Path.IsPathRooted(p)) return null;

        var segments = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var current = "/";
        for (var i = 0; i < segments.Length; i++)
        {
            var last = i == segments.Length - 1;
            var direct = Path.Combine(current, segments[i]);
            if (last ? Matches(direct, wantFile) : Directory.Exists(direct))
            {
                current = direct;
                continue;
            }

            if (!Entries(current).TryGetValue(segments[i].ToLowerInvariant(), out var real)) return null;
            current = real;
        }
        return Matches(current, wantFile) ? current : null;
    }

    private static bool Matches(string path, bool wantFile) =>
        wantFile ? File.Exists(path) : Directory.Exists(path);

    private static Dictionary<string, string> Entries(string dir)
    {
        lock (_lock)
        {
            if (_dirCache.TryGetValue(dir, out var cached)) return cached;

            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
                    map[Path.GetFileName(entry).ToLowerInvariant()] = entry;
            }
            catch (Exception ex) { DebugLog.Exception("HostPath.Entries", ex); }

            _dirCache[dir] = map;
            return map;
        }
    }
}
}

namespace OpenCommonwealth.Services
{


public sealed class AppSettings
{
    public string DataFolder { get; set; } = "";
    public string Mo2InstancePath { get; set; } = "";
    public string Fallout4Path { get; set; } = "";
}
}

namespace OpenCommonwealth.Services
{


public static class TempOutput
{
    public static string HiddenResTemp(string basePathNoExt, string ext)
    {
        int slash = basePathNoExt.LastIndexOf('/');
        return slash < 0
            ? ProcessTemp.PathFor("." + basePathNoExt, ext)
            : ProcessTemp.PathFor(basePathNoExt[..(slash + 1)] + "." + basePathNoExt[(slash + 1)..], ext);
    }

    public static string HiddenAbsTemp(string basePathNoExt, string ext)
    {
        var dir = Path.GetDirectoryName(basePathNoExt) ?? ".";
        return ProcessTemp.PathFor(Path.Combine(dir, "." + Path.GetFileName(basePathNoExt)), ext);
    }
}
}

namespace OpenCommonwealth.Services
{
using System.IO;

public static class WinePath
{
    public static string ToNative(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || OperatingSystem.IsWindows()) return path;

        path = path.Trim();
        if (path.Length < 2 || path[1] != ':' || !char.IsLetter(path[0]))
            return path.Replace('\\', '/');

        char drive = char.ToLowerInvariant(path[0]);
        string rest = path[2..].Replace('\\', '/').TrimStart('/');

        if (drive == 'z') return HostPath.ResolveDir("/" + rest) ?? HostPath.ResolveFile("/" + rest) ?? "/" + rest;

        foreach (var prefix in WinePrefixes())
        {
            var link = Path.Combine(prefix, "dosdevices", drive + ":");
            try
            {
                if (!Directory.Exists(link)) continue;
                var target = new DirectoryInfo(link).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? link;
                var full = Path.Combine(target, rest);
                if (HostPath.ResolveDir(full) is { } d) return d;
                if (HostPath.ResolveFile(full) is { } f) return f;
            }
            catch { }
        }
        return path.Replace('\\', '/');
    }

    private static IEnumerable<string> WinePrefixes()
    {
        var explicitPrefix = Environment.GetEnvironmentVariable("WINEPREFIX");
        if (!string.IsNullOrWhiteSpace(explicitPrefix)) yield return explicitPrefix!;

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return Path.Combine(home, ".wine");

        foreach (var steam in new[]
                 {
                     Path.Combine(home, ".steam", "steam"),
                     Path.Combine(home, ".local", "share", "Steam"),
                 })
        {
            var compat = Path.Combine(steam, "steamapps", "compatdata");
            if (!Directory.Exists(compat)) continue;
            IEnumerable<string> apps;
            try { apps = Directory.EnumerateDirectories(compat); } catch { continue; }
            foreach (var app in apps) yield return Path.Combine(app, "pfx");
        }
    }
}
}
