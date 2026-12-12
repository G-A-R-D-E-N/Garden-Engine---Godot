using System.Text.Json;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record ConvertExpectation(string? Records, string? MeshStamp, string? ScriptsStamp, IReadOnlyList<string>? DataRoots = null, string? HairStamp = null);

public static class ConvertCacheProbe
{
    public static readonly string[] RigFiles = ["player/player_male.tscn", "player/player_female.tscn", "player/player_male_1st.tscn", "player/player_male_prewar.tscn", "player/player_female_prewar.tscn"];
    public static readonly string[] OpeningNpcKeys = ["000A7D35:Fallout4.esm", "000AA763:Fallout4.esm", "000A7D34:Fallout4.esm", "000ABF9E:Fallout4.esm"];
    public static readonly string[] OpeningNpcFiles =
    [
        "npc12/000A7D35_fallout4.esm_shared.tscn",
        "npc12/000AA763_fallout4.esm_shared.tscn",
        "npc12/000A7D34_fallout4.esm_shared.tscn",
        "npc12/000ABF9E_fallout4.esm_shared.tscn",
    ];
    public const string NpcSceneStampSuffix = ".eye_stamp";
    public const string NpcSceneStamp = "facegen visuals 6 skin sss 1 eye optics 1 body segments 1 head part textures 1 hair sheen 1 neck weld 2";
    public const string AllNpcsStampFile = "npc12/.all_npcs_stamp";
    public static string? AllNpcsStamp(string? recordsStamp) => recordsStamp == null ? null : recordsStamp + "\n" + NpcSceneStamp + "\n";
    public const string ClipsMarker = ".rig_clips";
    public const string RigStampSuffix = ".rig_stamp";
    public static string? RigStamp(string? recordsStamp) => recordsStamp == null ? null : recordsStamp + "rig parts 7\n";
    public static readonly string[] RigClipMarkers = ["meshes/actors/character/animations/h2h/" + ClipsMarker, "meshes/actors/character/_1stperson/animations/h2h/" + ClipsMarker];
    public const string SkeletonFile = "meshes/actors/character/characterassets/skeleton.tscn";
    public const string QuestStartupFile = "quests.json";
    public const string QuestOwnersFile = "quest_owners.txt";
    public const string MeshStampFile = ".convert_records_fingerprint";
    public const string ScriptsStampFile = ".scripts_records_fingerprint";
    public const string MeshFormatFile = ".convert_format";

    public static string? EyeRigStamp(string? recordsStamp) => RigStamp(recordsStamp) is { } stamp ? stamp + "facegen visuals 4\nhair palette 2\nskin sss 1\neye optics 1\nhead part textures 1\nneck weld 2\n" : null;

    public static string DefaultScriptCacheRoot() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GardenEngine", "script-cache");

    public static IReadOnlyDictionary<ConvertStage, StageState> ProbeAll(string cacheRootAbs, string scriptCacheRootAbs, ConvertExpectation? expected = null, string? worldspace = null)
    {
        var stages = Enum.GetValues<ConvertStage>();
        var result = new Dictionary<ConvertStage, StageState>(stages.Length);
        for (int i = 0; i < stages.Length; i++)
        {
            var stage = stages[i];
            result[stage] = Probe(stage, cacheRootAbs, scriptCacheRootAbs, expected, worldspace);
        }
        return result;
    }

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
                ConvertStage.Worldspace => Worldspaces(root, Path.Combine(root, "worldspaces"), worldspace),
                ConvertStage.LodNifs => LodLists(root),
                ConvertStage.Hair => Hair(root, expected?.HairStamp),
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
        int n = 0;
        if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var _ in doc.RootElement.EnumerateObject()) n++;
        }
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
        if (recorded.GetArrayLength() != wanted.Count) return false;
        int i = 0;
        foreach (var e in recorded.EnumerateArray())
        {
            if (!string.Equals(e.GetString() ?? "", wanted[i++], StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    private static bool SourcesMatch(string manifest, IReadOnlyList<string> expected)
    {
        if (NormalizeRoots(expected) is not { Count: > 0 } wanted) return true;
        List<string>? recorded = null;
        if (ManifestProperty(manifest, "LoadOrderSourceStats") is { ValueKind: JsonValueKind.Array } stats)
        {
            recorded = new List<string>(stats.GetArrayLength());
            foreach (var e in stats.EnumerateArray()) recorded.Add(e.GetString() ?? "");
        }
        return ScriptSourceStats.Match(recorded, wanted);
    }

    private static List<string> NormalizeRoots(IReadOnlyList<string> roots)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>(roots.Count);
        for (int i = 0; i < roots.Count; i++)
        {
            string r = roots[i];
            if (string.IsNullOrWhiteSpace(r)) continue;
            string norm = Path.TrimEndingDirectorySeparator(Path.GetFullPath(r));
            if (seen.Add(norm)) list.Add(norm);
        }
        return list;
    }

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
        string? eyeStamp = EyeRigStamp(recordsStamp);
        int have = 0;
        for (int i = 0; i < RigFiles.Length; i++)
        {
            string f = RigFiles[i];
            if (Exists(Path.Combine(root, f)) && StampMatches(Path.Combine(root, f + RigStampSuffix), eyeStamp)) have++;
        }
        int npcs = 0;
        for (int i = 0; i < OpeningNpcFiles.Length; i++)
        {
            string f = OpeningNpcFiles[i];
            if (Exists(Path.Combine(root, f)) && StampMatches(Path.Combine(root, f + NpcSceneStampSuffix), NpcSceneStamp)) npcs++;
        }
        var allNpcs = StampMatches(Path.Combine(root, AllNpcsStampFile), AllNpcsStamp(recordsStamp));
        int clips = 0;
        for (int i = 0; i < RigClipMarkers.Length; i++)
        {
            if (StampMatches(CachePath(root, RigClipMarkers[i]), recordsStamp)) clips++;
        }
        var label = $"rigs {have}/{RigFiles.Length}, opening NPCs {npcs}/{OpeningNpcFiles.Length}, all NPCs {(allNpcs ? "baked" : "incomplete")}, clip sets {clips}/{RigClipMarkers.Length}";
        if ((clips < RigClipMarkers.Length || have < RigFiles.Length || !allNpcs) && HasAnyRigMarker(root))
            label += ", some built for another load order";
        return new StageState(have + npcs, RigFiles.Length + OpeningNpcFiles.Length, have == RigFiles.Length && npcs == OpeningNpcFiles.Length && allNpcs && clips == RigClipMarkers.Length, label);
    }

    private static bool HasAnyRigMarker(string root)
    {
        for (int i = 0; i < RigClipMarkers.Length; i++)
            if (Exists(CachePath(root, RigClipMarkers[i]))) return true;
        for (int i = 0; i < RigFiles.Length; i++)
            if (Exists(CachePath(root, RigFiles[i] + RigStampSuffix))) return true;
        return Exists(CachePath(root, AllNpcsStampFile));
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

    public static string? ReadMeshFormat(string root)
    {
        var path = Path.Combine(root, MeshFormatFile);
        try { return File.Exists(path) && ReadShared(path).Trim() is { Length: > 0 } text ? text : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static StageState Hair(string root, string? stamp)
    {
        var state = Tracked(root, "hair", "hair styles", Exists(HairBakeLayout.ManifestPath(Path.Combine(root, HairBakeLayout.BakesDir))), stamp);
        if (!state.Complete) return state;
        var ran = File.GetLastWriteTimeUtc(StageProgress.PathFor(root, "hair"));
        var format = Path.Combine(root, MeshFormatFile);
        var meshesNewer = File.Exists(format) && File.GetLastWriteTimeUtc(format) > ran;
        return meshesNewer ? state with { Complete = false, Label = state.Label + ", older than the meshes" } : state;
    }

    private static StageState Worldspaces(string root, string dir, string? worldspace)
    {
        var name = string.IsNullOrWhiteSpace(worldspace) ? "Commonwealth" : worldspace.Trim();
        if (Path.GetFileName(name) != name) return new StageState(0, null, false, "invalid worldspace name");
        if (StageProgress.Read(root, "worldspace") is { Running: true, Total: > 0 } live
            && DateTime.UtcNow - File.GetLastWriteTimeUtc(StageProgress.PathFor(root, "worldspace")) <= TimeSpan.FromMinutes(10))
        {
            var liveLabel = $"{name}, {live.Done:N0}/{live.Total:N0} cells" + (live.Failed > 0 ? $", {live.Failed:N0} failed" : "");
            return new StageState(live.Done, live.Total, false, liveLabel);
        }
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
        var found = new List<string>();
        foreach (string ws in Directory.EnumerateDirectories(dir))
        {
            string f = Path.Combine(ws, "hlod", MissingModelsFile);
            if (File.Exists(f) && new FileInfo(f).Length > 0) found.Add(f);
        }
        return found;
    }

    public const string MissingModelsFile = WorldBuild.MissingModelsFile;

    private static StageState LodLists(string root)
    {
        var n = FindMissingNifLists(root).Count;
        return n == 0 ? new StageState(0, 0, true, "no missing LOD NIFs listed") : new StageState(0, n, false, $"{n} worldspace list(s) of missing LOD NIFs (rebuild the HLOD to refresh)");
    }

    private static StageState Count(string dir, string pattern, string suffix)
    {
        if (!Directory.Exists(dir)) return new StageState(0, null, false, "none");
        int n = 0;
        foreach (string f in Directory.EnumerateFiles(dir, pattern, SearchOption.AllDirectories))
        {
            if (!f.EndsWith(".tmp.tscn", StringComparison.OrdinalIgnoreCase)) n++;
        }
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
