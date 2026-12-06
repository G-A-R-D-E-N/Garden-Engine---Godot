using System.Text.Json;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record ConvertExpectation(string? Records, string? MeshStamp, string? ScriptsStamp, IReadOnlyList<string>? DataRoots = null);

public static class ConvertCacheProbe
{
    public static readonly string[] RigFiles = ["player/player_male.tscn", "player/player_female.tscn", "player/player_male_1st.tscn", "player/player_male_prewar.tscn"];
    public const string ClipsMarker = ".rig_clips";
    public const string RigStampSuffix = ".rig_stamp";
    public static string? RigStamp(string? recordsStamp) => recordsStamp == null ? null : recordsStamp + "rig parts 7\n";
    public static readonly string[] RigClipMarkers = ["meshes/actors/character/animations/h2h/" + ClipsMarker, "meshes/actors/character/_1stperson/animations/h2h/" + ClipsMarker];
    public const string SkeletonFile = "meshes/actors/character/characterassets/skeleton.tscn";
    public const string QuestStartupFile = "quests.json";
    public const string QuestOwnersFile = "quest_owners.txt";
    public const string MeshStampFile = ".convert_records_fingerprint";
    public const string ScriptsStampFile = ".scripts_records_fingerprint";

    public static string? EyeRigStamp(string? recordsStamp) => RigStamp(recordsStamp) is { } stamp ? stamp + "facegen visuals 3\nhair palette 2\nskin sss 1\neye optics 1\n" : null;

    public static string DefaultScriptCacheRoot() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GardenEngine", "script-cache");

    public static IReadOnlyDictionary<ConvertStage, StageState> ProbeAll(string cacheRootAbs, string scriptCacheRootAbs, ConvertExpectation? expected = null, string? worldspace = null) =>
        ConvertPlanner.Specs.ToDictionary(s => s.Stage, s => Probe(s.Stage, cacheRootAbs, scriptCacheRootAbs, expected, worldspace));

    public static StageState Probe(ConvertStage stage, string root, string scriptCacheRoot, ConvertExpectation? expected = null, string? worldspace = null)
    {
        try
        {
            return stage switch
            {
                ConvertStage.Meshes => Meshes(root, expected?.MeshStamp),
                ConvertStage.Scripts => Scripts(root, scriptCacheRoot, expected?.ScriptsStamp, expected?.DataRoots),
                ConvertStage.Quests => Quests(root, scriptCacheRoot, expected?.Records),
                ConvertStage.Rigs => Rigs(root, expected?.ScriptsStamp),
                ConvertStage.Hkx => Tracked(root, "hkx", "clips/skeletons", Exists(CachePath(root, SkeletonFile)), expected?.Records) with { Usable = Exists(CachePath(root, SkeletonFile)) },
                ConvertStage.Ba2 => Tracked(root, "ba2", "clips", true, expected?.Records),
                ConvertStage.Cells => Tracked(root, "cells", "cells", true, expected?.Records, Count(Path.Combine(root, "cells"), "*.tscn", "cell scenes")),
                ConvertStage.Worldspace => Worldspaces(Path.Combine(root, "worldspaces"), worldspace),
                ConvertStage.LodNifs => LodLists(root),
                _ => new StageState(0, null, false, "not tracked"),
            };
        }
        catch (Exception ex)
        {
            return new StageState(0, null, false, $"unreadable: {ex.Message}");
        }
    }

    public const string MeshProgressFile = ".convert_progress.json";
    public const string ListProgressFile = ".convert_progress_list.json";

    public static bool ListRunFinished(string root, string nifListPath)
    {
        if (!File.Exists(nifListPath)) return false;
        if (WorldBuild.ListsNothing(nifListPath)) return true;
        return ReadMeshProgress(root, ListProgressFile) is { Running: false } p && p.Done >= p.Total;
    }

    public static (long Done, long Total, bool Running, long Failed)? ReadMeshProgress(string root, string file = MeshProgressFile)
    {
        var path = Path.Combine(root, file);
        if (!File.Exists(path)) return null;
        try
        {
            using var doc = JsonDocument.Parse(ReadShared(path));
            var e = doc.RootElement;
            return (e.GetProperty("done").GetInt64(), e.GetProperty("total").GetInt64(), e.GetProperty("running").GetBoolean(), e.GetProperty("failed").GetInt64());
        }
        catch { return null; }
    }

    private static StageState Meshes(string root, string? stamp)
    {
        if (ReadMeshProgress(root) is { } p)
        {
            var finished = !p.Running && p.Failed == 0 && p.Total > 0 && p.Done >= p.Total;
            var current = StampMatches(Path.Combine(root, MeshStampFile), stamp);
            return new StageState(p.Done, p.Total, finished && current,
                $"meshes {p.Done:N0}/{p.Total:N0}" + (p.Failed > 0 ? $", {p.Failed:N0} failed" : p.Running ? ", interrupted" : finished && !current ? ", built for another load order" : ""));
        }
        var manifest = Path.Combine(root, "manifest.json");
        if (!File.Exists(manifest)) return new StageState(0, null, false, "nothing converted");
        using var doc = JsonDocument.Parse(ReadShared(manifest));
        var n = doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.EnumerateObject().Count() : 0;
        return new StageState(n, null, false, $"manifest {n:N0} entries, total unknown");
    }

    private static StageState Scripts(string root, string scriptCacheRoot, string? stamp, IReadOnlyList<string>? dataRoots)
    {
        var manifest = Path.Combine(scriptCacheRoot, "current", "manifest.json");
        if (!File.Exists(manifest) || File.Exists(Path.Combine(scriptCacheRoot, "swap.marker"))) return new StageState(0, null, false, "no script cache");
        if (ManifestLong(manifest, "ScriptCount") is not { } count) return new StageState(0, null, false, "manifest has no script count");
        var current = StampMatches(Path.Combine(root, ScriptsStampFile), stamp);
        var sameRoots = dataRoots is null || RootsMatch(manifest, dataRoots);
        var sameSources = dataRoots is null || !sameRoots || SourcesMatch(manifest, dataRoots);
        return new StageState(count, count, current && sameRoots && sameSources, $"{count:N0} scripts" + (!current ? ", built for another load order" : !sameRoots ? ", built for another data folder or profile" : !sameSources ? ", script files changed since the cache was built" : ""));
    }

    public static bool ScriptCacheMatchesRoots(string scriptCacheRoot, IReadOnlyList<string> dataRoots)
    {
        var manifest = Path.Combine(scriptCacheRoot, "current", "manifest.json");
        if (!File.Exists(manifest) || File.Exists(Path.Combine(scriptCacheRoot, "swap.marker"))) return false;
        return RootsMatch(manifest, dataRoots);
    }
    private static bool RootsMatch(string manifest, IReadOnlyList<string> expected)
    {
        var wanted = NormalizeRoots(expected);
        if (wanted.Count == 0) return true;
        if (ManifestProperty(manifest, "LoadOrderRoots") is not { ValueKind: JsonValueKind.Array } recorded) return false;
        var have = recorded.EnumerateArray().Select(e => e.GetString() ?? "").ToList();
        return have.Count == wanted.Count && have.Zip(wanted, (a, b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase)).All(x => x);
    }

    private static bool SourcesMatch(string manifest, IReadOnlyList<string> expected)
    {
        if (NormalizeRoots(expected) is not { Count: > 0 } wanted) return true;
        var recorded = ManifestProperty(manifest, "LoadOrderSourceStats") is { ValueKind: JsonValueKind.Array } stats
            ? stats.EnumerateArray().Select(e => e.GetString() ?? "").ToList()
            : null;
        return ScriptSourceStats.Match(recorded, wanted);
    }

    private static List<string> NormalizeRoots(IReadOnlyList<string> roots) =>
        roots.Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static StageState Quests(string root, string scriptCacheRoot, string? records)
    {
        if (string.IsNullOrEmpty(records)) return new StageState(0, null, false, "load order not resolved");
        var dir = Path.Combine(root, "records", records);
        var quests = Path.Combine(dir, QuestStartupFile);
        if (!File.Exists(quests) || !File.Exists(Path.Combine(dir, QuestOwnersFile))) return new StageState(0, null, false, "not baked for this load order");
        var manifest = Path.Combine(scriptCacheRoot, "current", "manifest.json");
        if (!File.Exists(manifest)) return new StageState(0, null, false, "baked, but there is no script cache to match");
        var match = string.Equals(ManifestString(manifest, "QuestStartupSha256"), Sha256Hex.Of(File.ReadAllBytes(quests)), StringComparison.OrdinalIgnoreCase);
        return new StageState(match ? 1 : 0, 1, match, match ? "quest start data baked" : "baked data does not match the script cache");
    }

    private static bool StampMatches(string path, string? expected) =>
        !string.IsNullOrEmpty(expected) && File.Exists(path) && ReadShared(path) == expected;

    private static JsonElement? ManifestProperty(string manifest, string name)
    {
        using var doc = JsonDocument.Parse(ReadShared(manifest));
        foreach (var prop in doc.RootElement.EnumerateObject())
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return prop.Value.Clone();
        return null;
    }

    private static long? ManifestLong(string manifest, string name) =>
        ManifestProperty(manifest, name) is { ValueKind: JsonValueKind.Number } v ? v.GetInt64() : null;

    private static string? ManifestString(string manifest, string name) =>
        ManifestProperty(manifest, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    private static string CachePath(string root, string relative) => Path.Combine(root, CachePathCase.Spell(root, relative));

    private static StageState Rigs(string root, string? recordsStamp)
    {
        var have = RigFiles.Count(f => Exists(Path.Combine(root, f)) && StampMatches(Path.Combine(root, f + RigStampSuffix), EyeRigStamp(recordsStamp)));
        var clips = RigClipMarkers.Count(m => StampMatches(CachePath(root, m), recordsStamp));
        var label = $"rigs {have}/{RigFiles.Length}, clip sets {clips}/{RigClipMarkers.Length}";
        var markers = RigClipMarkers.Concat(RigFiles.Select(f => f + RigStampSuffix));
        if ((clips < RigClipMarkers.Length || have < RigFiles.Length) && markers.Any(m => Exists(CachePath(root, m)))) label += ", some built for another load order";
        return new StageState(have, RigFiles.Length, have == RigFiles.Length && clips == RigClipMarkers.Length, label);
    }

    private static StageState Tracked(string root, string key, string unit, bool outputsPresent, string? records, StageState? fallback = null)
    {
        var p = StageProgress.Read(root, key);
        if (p == null) return fallback is { } f ? f with { Complete = false } : new StageState(0, null, false, "not run yet");
        var finished = StageProgress.IsComplete(p);
        var current = StageProgress.IsComplete(p, records);
        var label = $"{p.Done:N0}/{p.Total:N0} {unit}" + (p.Failed > 0 ? $", {p.Failed:N0} failed" : "") + (p.Running ? ", interrupted (will resume)" : "") + (p.Scope != "all" ? ", partial run" : "")
                    + (finished && !current ? ", built for another load order" : "");
        return new StageState(p.Done, p.Total, current && outputsPresent, label);
    }

    private static StageState Worldspaces(string dir, string? worldspace)
    {
        var name = string.IsNullOrWhiteSpace(worldspace) ? "Commonwealth" : worldspace.Trim();
        if (Path.GetFileName(name) != name) return new StageState(0, null, false, "invalid worldspace name");
        var manifest = Path.Combine(dir, name, "worldspace.json");
        if (!File.Exists(manifest)) return new StageState(0, null, false, "none compiled");
        long have = 0, want = 0;
        {
            using var doc = JsonDocument.Parse(ReadShared(manifest));
            if (!doc.RootElement.TryGetProperty("cells", out var cells) || cells.ValueKind != JsonValueKind.Array) return new StageState(0, null, false, "manifest has no cells");
            foreach (var c in cells.EnumerateArray())
            {
                var content = (c.TryGetProperty("hasLand", out var land) && land.ValueKind == JsonValueKind.True)
                              || (c.TryGetProperty("refCount", out var rc) && rc.ValueKind == JsonValueKind.Number && rc.GetInt64() > 0);
                if (!content) continue;
                want++;
                if (c.TryGetProperty("scene", out var scene) && scene.ValueKind == JsonValueKind.String) have++;
            }
        }
        return new StageState(have, want, want > 0 && have >= want, $"{name}, {have:N0}/{want:N0} cells compiled");
    }

    public static IReadOnlyList<string> FindMissingNifLists(string root)
    {
        var dir = Path.Combine(root, "worldspaces");
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateDirectories(dir)
            .Select(ws => Path.Combine(ws, "hlod", MissingModelsFile))
            .Where(f => File.Exists(f) && new FileInfo(f).Length > 0).ToList();
    }

    public const string MissingModelsFile = "missing_lod_nifs.txt";

    private static StageState LodLists(string root)
    {
        var n = FindMissingNifLists(root).Count;
        return n == 0 ? new StageState(0, 0, true, "no missing LOD NIFs listed") : new StageState(0, n, false, $"{n} worldspace list(s) of missing LOD NIFs (rebuild the HLOD to refresh)");
    }

    private static StageState Count(string dir, string pattern, string suffix)
    {
        if (!Directory.Exists(dir)) return new StageState(0, null, false, "none");
        var n = Directory.EnumerateFiles(dir, pattern, SearchOption.AllDirectories).Count(f => !f.EndsWith(".tmp.tscn", StringComparison.OrdinalIgnoreCase));
        return new StageState(n, null, false, $"{n:N0} {suffix}");
    }

    private static bool Exists(string path) => File.Exists(path);

    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        return sr.ReadToEnd();
    }
}
