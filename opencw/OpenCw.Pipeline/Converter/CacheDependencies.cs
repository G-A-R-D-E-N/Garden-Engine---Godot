namespace OpenCommonwealth.Services
{
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;


public enum DependencyCheck { Fresh, Stale, SkinKey, Unmarked }

public static class CacheDependencies
{
    public const string NoSkinMark = "-";
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    public static bool IsCurrent(this DependencyCheck check) => check is DependencyCheck.Fresh or DependencyCheck.Unmarked;

    public static string PathFor(string cachedAbsPath) => Path.ChangeExtension(cachedAbsPath, ".deps");

    public static void Delete(string cachedAbsPath)
    {
        var deps = PathFor(cachedAbsPath);
        if (File.Exists(deps)) File.Delete(deps);
    }

    public static IReadOnlyList<string> MaterialsOf(JObject? geo)
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        if (geo?["shapes"] is JArray shapes)
        {
            for (int i = 0; i < shapes.Count; i++)
            {
                if (shapes[i] is not JObject shape) continue;
                Add(names, (string?)shape["materialPath"]);
                Add(names, (string?)shape["bgsmPath"]);
                Add(names, (string?)shape["effect"]?["materialName"]);
            }
        }
        var result = new List<string>(names.Count);
        foreach (string name in names) result.Add(name);
        return result;
    }

    public static void Write(string cachedAbsPath, string resolvedNifPath, IEnumerable<string> materials, Func<string, string?> resolveMaterial,
        IEnumerable<TextureDependency>? textures = null, string? skinKey = null)
    {
        var lines = new List<string> { $"nif\t{resolvedNifPath}\t{Fingerprint(resolvedNifPath)}" };
        foreach (var material in materials)
        {
            var path = resolveMaterial(material);
            lines.Add($"mat\t{material}\t{path ?? ""}\t{(path == null ? "" : Fingerprint(path))}");
        }
        foreach (var t in textures ?? [])
            lines.Add($"tex\t{t.Nif}\t{t.Relative}\t{t.Root}\t{t.Resolved ?? ""}\t{(t.Resolved == null ? "" : Fingerprint(t.Resolved))}");
        if (skinKey != null) lines.Add($"skin\t{skinKey}");
        if (StageStamp.Current is { } plugins) lines.Add(StageStamp.Line(plugins));
        File.WriteAllLines(PathFor(cachedAbsPath), lines);
    }

    public static bool Matches(string cachedAbsPath, string resolvedNifPath, Func<string, string?> resolveMaterial,
        Func<string, string, string, string?>? resolveTexture = null, Func<string?>? expectedSkinKey = null) =>
        Check(cachedAbsPath, resolvedNifPath, resolveMaterial, resolveTexture, expectedSkinKey).IsCurrent();

    private static readonly TimeSpan StampPatience = TimeSpan.FromSeconds(2);

    public static bool StampNoSkin(string cachedAbsPath)
    {
        var deps = PathFor(cachedAbsPath);
        var waited = Stopwatch.StartNew();
        for (var attempt = 1; ; attempt++)
        {
            try { return AppendSkinLine(deps); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException) { return false; }
            catch (IOException) when (waited.Elapsed < StampPatience) { Thread.Sleep(Math.Min(5 * attempt, 50)); }
            catch (IOException) { return false; }
        }
    }

    private static bool AppendSkinLine(string deps)
    {
        using var stream = new FileStream(deps, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using (var reader = new StreamReader(stream, Encoding.UTF8, true, 1024, leaveOpen: true))
            for (var line = reader.ReadLine(); line != null; line = reader.ReadLine())
                if (line.StartsWith("skin\t", StringComparison.Ordinal)) return true;
        var needsBreak = false;
        if (stream.Length > 0)
        {
            stream.Seek(-1, SeekOrigin.End);
            needsBreak = stream.ReadByte() != '\n';
        }
        stream.Seek(0, SeekOrigin.End);
        var bytes = Utf8NoBom.GetBytes($"{(needsBreak ? Environment.NewLine : "")}skin\t{NoSkinMark}{Environment.NewLine}");
        stream.Write(bytes, 0, bytes.Length);
        return true;
    }

    public static DependencyCheck Check(string cachedAbsPath, string resolvedNifPath, Func<string, string?> resolveMaterial,
        Func<string, string, string, string?>? resolveTexture = null, Func<string?>? expectedSkinKey = null)
    {
        using var _ = DependencyScope.Suspend();
        var deps = PathFor(cachedAbsPath);
        if (!File.Exists(deps)) return DependencyCheck.Stale;
        try { return CheckRecorded(File.ReadAllLines(deps), resolvedNifPath, resolveMaterial, resolveTexture, expectedSkinKey); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return DependencyCheck.Stale; }
    }

    private static DependencyCheck CheckRecorded(string[] lines, string resolvedNifPath, Func<string, string?> resolveMaterial,
        Func<string, string, string, string?>? resolveTexture, Func<string?>? expectedSkinKey)
    {
        if (lines.Length == 0 || lines[0] != $"nif\t{resolvedNifPath}\t{Fingerprint(resolvedNifPath)}") return DependencyCheck.Stale;
        string? recordedSkin = null, recordedPlugins = null;
        for (int i = 1; i < lines.Length; i++)
        {
            var f = lines[i].Split('\t');
            if (f.Length == 2 && f[0] == "skin")
            {
                if (recordedSkin != null) return DependencyCheck.Stale;
                recordedSkin = f[1];
                continue;
            }
            if (f.Length == 2 && f[0] == StageStamp.Field)
            {
                if (recordedPlugins != null) return DependencyCheck.Stale;
                recordedPlugins = f[1];
                continue;
            }
            if (!CheckDependencyLine(f, resolveMaterial, resolveTexture)) return DependencyCheck.Stale;
        }
        if (StageStamp.Current is { } plugins && !StageStamp.Reusable(recordedPlugins, plugins)) return DependencyCheck.Stale;
        return ClassifySkin(recordedSkin, expectedSkinKey?.Invoke());
    }

    private static bool CheckDependencyLine(string[] f, Func<string, string?> resolveMaterial,
        Func<string, string, string, string?>? resolveTexture)
    {
        string? path;
        if (f.Length == 4 && f[0] == "mat") path = resolveMaterial(f[1]);
        else if (f.Length == 6 && f[0] == "tex" && resolveTexture != null) path = resolveTexture(f[1], f[2], f[3]);
        else return false;
        return (path ?? "") == f[^2] && (path == null ? "" : Fingerprint(path)) == f[^1];
    }

    private static DependencyCheck ClassifySkin(string? recordedSkin, string? expected)
    {
        if (recordedSkin == expected) return recordedSkin == null ? DependencyCheck.Unmarked : DependencyCheck.Fresh;
        return recordedSkin == NoSkinMark && expected == null ? DependencyCheck.Fresh : DependencyCheck.SkinKey;
    }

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
        if (SourceStamp(sources) is not { } stamp || !File.Exists(sidecar)) return false;
        var recorded = File.ReadAllText(sidecar);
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

    public static bool StampAfterSave(string outputPath, Func<bool> save, params string?[] sources)
    {
        DeleteSource(outputPath);
        var saved = save();
        if (saved) WriteSource(outputPath, sources);
        return saved;
    }

    public static void DeleteSource(string outputPath)
    {
        if (File.Exists(SourceSidecar(outputPath))) File.Delete(SourceSidecar(outputPath));
    }

    private static void Add(ISet<string> names, string? name)
    {
        if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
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
