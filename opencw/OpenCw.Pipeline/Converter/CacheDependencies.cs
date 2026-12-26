namespace OpenCommonwealth.Services
{
using System;
using System.IO;
using System.Text;


public static class CacheDependencies
{
    public static string SourceSidecar(string outputPath) => outputPath + ".src";

    public static string? SourceStamp(params string?[] sources)
    {
        if (SourceBody(sources) is not { } body) return null;
        return StageStamp.Current is { } plugins ? $"{body}\n{StageStamp.Line(plugins)}" : body;
    }

    private static string? SourceBody(string?[] sources)
    {
        if (sources.Length == 0) return null;
        for (int i = 0; i < sources.Length; i++)
        {
            if (sources[i] == null) return null;
        }
        var sb = new StringBuilder();
        for (int i = 0; i < sources.Length; i++)
        {
            if (i > 0) sb.Append('\n');
            string s = sources[i]!;
            sb.Append(s).Append('|').Append(Fingerprint(s));
        }
        return sb.ToString();
    }

    public static bool SourceMatches(string outputPath, params string?[] sources)
    {
        var sidecar = SourceSidecar(outputPath);
        return File.Exists(sidecar) && StampMatches(File.ReadAllText(sidecar), sources);
    }

    public static bool StampMatches(string? recorded, params string?[] sources)
    {
        if (recorded == null || SourceStamp(sources) is not { } stamp) return false;
        if (StageStamp.Current is not { } plugins) return WithoutStampLine(recorded) == stamp;
        return RecordedStampMatches(recorded, plugins) && recorded == stamp;
    }

    private static string WithoutStampLine(string recorded)
    {
        var cut = recorded.LastIndexOf('\n');
        return cut >= 0 && recorded[(cut + 1)..].StartsWith(StageStamp.Field + "\t", StringComparison.Ordinal) ? recorded[..cut] : recorded;
    }

    private static bool RecordedStampMatches(string recorded, string plugins)
    {
        int cut = recorded.LastIndexOf('\n');
        ReadOnlySpan<char> line = cut >= 0 ? recorded.AsSpan(cut + 1) : recorded.AsSpan();
        return line.StartsWith(StageStamp.Field, StringComparison.Ordinal)
            && line.Length > StageStamp.Field.Length
            && line[StageStamp.Field.Length] == '\t'
            && StageStamp.Reusable(line[(StageStamp.Field.Length + 1)..].ToString(), plugins);
    }

    public static void WriteSource(string outputPath, params string?[] sources)
    {
        if (SourceStamp(sources) is { } stamp) File.WriteAllText(SourceSidecar(outputPath), stamp);
    }

    public static void DeleteSource(string outputPath)
    {
        if (File.Exists(SourceSidecar(outputPath))) File.Delete(SourceSidecar(outputPath));
    }

    public static string Fingerprint(string file)
    {
        var info = new FileInfo(file);
        if (!info.Exists) return "";
        var (size, ticks) = PluginStamp.Of(info);
        return $"{size}:{ticks}";
    }
}
}

namespace OpenCommonwealth.Services
{
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;


public readonly record struct TextureDependency(string Nif, string Relative, string Root, string? Resolved);

public sealed class DependencyScope
{
    private static readonly AsyncLocal<DependencyScope?> Current = new();
    private readonly ConcurrentDictionary<(string Nif, string Relative, string Root), string?> _textures = new();

    public IReadOnlyList<TextureDependency> Textures
    {
        get
        {
            var list = new List<TextureDependency>(_textures.Count);
            foreach (var t in _textures)
                list.Add(new TextureDependency(t.Key.Nif, t.Key.Relative, t.Key.Root, t.Value));
            list.Sort(static (a, b) =>
            {
                int cmp = StringComparer.OrdinalIgnoreCase.Compare(a.Relative, b.Relative);
                return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.Root, b.Root);
            });
            return list;
        }
    }

    public static void RecordTexture(string nif, string relative, string root, string? resolved)
    {
        var scope = Current.Value;
        if (scope != null) scope._textures[(nif, relative, root)] = resolved;
    }

    public IDisposable Enter() => Swap(this);

    public static IDisposable Suspend() => Swap(null);

    private static Restore Swap(DependencyScope? next)
    {
        var previous = Current.Value;
        Current.Value = next;
        return new Restore(previous);
    }

    private sealed class Restore(DependencyScope? previous) : IDisposable
    {
        public void Dispose() => Current.Value = previous;
    }
}
}
