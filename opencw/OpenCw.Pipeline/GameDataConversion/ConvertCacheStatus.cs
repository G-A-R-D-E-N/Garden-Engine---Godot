using System.Diagnostics;
using System.Text.Json;
using OpenCommonwealth.Services.Compression;
using OpenCommonwealth.Services.Flora;
using OpenCommonwealth.Services.Water;
using OpenCommonwealth.Services.Worldspace.Seamless;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record ConvertExpectation(string? Records, string? MeshStamp, string? ScriptsStamp, IReadOnlyList<string>? DataRoots = null, string? HairStamp = null, IReadOnlyList<string>? Archives = null)
{
    public bool ObjectHlod { get; init; } = true;
}

public static class ConvertCacheProbe
{
    public static readonly string[] RigFiles = ["player/player_male.tscn", "player/player_female.tscn", "player/player_male_1st.tscn", "player/player_male_prewar.tscn", "player/player_female_prewar.tscn"];
    public static readonly string[] OpeningNpcFiles =
    [
        "npc12/000A7D35_fallout4.esm_shared.tscn",
        "npc12/000AA763_fallout4.esm_shared.tscn",
        "npc12/000A7D34_fallout4.esm_shared.tscn",
        "npc12/000ABF9E_fallout4.esm_shared.tscn",
    ];
    public const string NpcSceneStampSuffix = ".eye_stamp";
    public const string NpcSceneStamp = "facegen visuals 7 skin sss 1 skin gi albedo 1 hair layers 1 eye optics 1 body segments 1 head part textures 1 hair sheen 1 neck weld 2 creature clips 1 hair ramp 1 part materials 2";
    public const string AllNpcsStampFile = "npc12/.all_npcs_stamp";
    public static string? AllNpcsStamp(string? recordsStamp) => recordsStamp == null ? null : recordsStamp + "\n" + NpcSceneStamp + "\n";
    public static string AllNpcsResumeStamp(string? recordsStamp) => (recordsStamp ?? "") + "\t" + NpcSceneStamp;
    public const string ClipsMarker = ".rig_clips";
    public const string WeaponsMarker = "weapons.stamp";
    public const string RigStampSuffix = ".rig_stamp";
    public const string RigPackPrefix = "rigs_";
    public static string? RigStamp(string? recordsStamp) => recordsStamp == null ? null : recordsStamp + "rig parts 8\n";
    public static readonly string[] RigClipMarkers =
    [
        "meshes/actors/character/animations/h2h/" + ClipsMarker,
        "meshes/actors/character/_1stperson/animations/h2h/" + ClipsMarker,
        "meshes/actors/character/_1stperson/animations/h2h/" + WeaponsMarker,
    ];
    public const string SkeletonFile = "meshes/actors/character/characterassets/skeleton.tscn";
    public const string QuestStartupFile = "quests.json";
    public const string QuestOwnersFile = "quest_owners.txt";
    public const string MeshStampFile = ".convert_records_fingerprint";
    public const string ScriptsStampFile = ".scripts_records_fingerprint";
    public const string MeshFormatFile = ".convert_format";

    public static string? EyeRigStamp(string? recordsStamp) => RigStamp(recordsStamp) is { } stamp ? stamp + "facegen visuals 5\nhair palette 3\nskin sss 1\nskin gi albedo 1\nhair layers 1\neye optics 1\nhead part textures 1\nneck weld 2\npart materials 2\nplayer own face 1\n" : null;

    public const string RigLeftForGameSuffix = ".left_for_game";

    public static bool RigLeftForGame(string packAbs, string? eyeStamp) => StampMatches(packAbs + RigLeftForGameSuffix, eyeStamp);

    public const string ScriptManifestEntry = "scripts/manifest.json";
    public const string AllWorldspaces = "all";
    public const string DefaultWorldspace = "Commonwealth";
    public const long WorldspaceUnits = 1000;

    public static IReadOnlyDictionary<ConvertStage, StageState> ProbeAll(string cacheRootAbs, ConvertExpectation? expected = null, string? worldspace = null, string? startWorldspace = null)
    {
        var stages = Enum.GetValues<ConvertStage>();
        var result = new Dictionary<ConvertStage, StageState>(stages.Length);
        for (int i = 0; i < stages.Length; i++)
        {
            var stage = stages[i];
            result[stage] = Probe(stage, cacheRootAbs, expected, worldspace, startWorldspace);
        }
        return result;
    }

    public static StageState Probe(ConvertStage stage, string root, ConvertExpectation? expected = null, string? worldspace = null, string? startWorldspace = null)
    {
        try
        {
            return stage switch
            {
                ConvertStage.Meshes => Meshes(root, expected?.MeshStamp),
                ConvertStage.Scripts => Scripts(root, expected?.ScriptsStamp, expected?.DataRoots, expected?.Archives),
                ConvertStage.Quests => Quests(root, expected?.Records),
                ConvertStage.Rigs => Rigs(root, expected?.ScriptsStamp),
                ConvertStage.Hkx => Animations(root, "hkx", "clips/skeletons", expected?.Records, needsSkeleton: true),
                ConvertStage.Ba2 => Animations(root, "ba2", "clips", expected?.Records),
                ConvertStage.Cells => Cells(root, expected?.Records),
                ConvertStage.Worldspace => IsAllWorldspaces(worldspace) ? AllWorldspacesState(root, expected?.Records) : Worldspaces(root, Path.Combine(root, "worldspaces"), worldspace, "worldspace", expected),
                ConvertStage.StartWorld => string.IsNullOrWhiteSpace(startWorldspace)
                    ? new StageState(0, null, false, "no new game worldspace configured")
                    : Worldspaces(root, Path.Combine(root, "worldspaces"), startWorldspace, "startworld", expected),
                ConvertStage.LodNifs => LodLists(root),
                ConvertStage.Hair => Hair(root, expected?.HairStamp),
                ConvertStage.Audio => Audio(root, expected?.Records),
                ConvertStage.Grass => Grass(root, expected?.Records),
                ConvertStage.Seamless => Seamless(root),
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

    public static (long Done, long Total, bool Running, long Failed)? ReadMeshProgress(string root, string file = MeshProgressFile) =>
        ReadMeshSnapshot(root, file) is { } s ? (s.Done, s.Total, s.Running, s.Failed) : null;

    public const string MeshMissingSourcesField = "missing_sources";

    public static long ReadMissingSources(string root, string file = MeshProgressFile) =>
        ReadMeshSnapshot(root, file)?.Missing ?? 0;

    private static (long Done, long Total, bool Running, long Failed, long Missing)? ReadMeshSnapshot(string root, string file)
    {
        var path = Path.Combine(root, file);
        if (!File.Exists(path)) return null;
        try
        {
            using var doc = JsonDocument.Parse(ReadShared(path));
            var e = doc.RootElement;
            long missing = e.TryGetProperty(MeshMissingSourcesField, out var v) && v.ValueKind == JsonValueKind.Number ? Math.Max(0, v.GetInt64()) : 0;
            return (e.GetProperty("done").GetInt64(), e.GetProperty("total").GetInt64(), e.GetProperty("running").GetBoolean(), e.GetProperty("failed").GetInt64(), missing);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"ConvertCacheStatus: couldn't read {path}: {ex.Message}");
            return null;
        }
    }

    private static StageState Animations(string root, string stage, string unit, string? records, bool needsSkeleton = false)
    {
        var progress = StageProgress.Read(root, stage);
        bool packed = File.Exists(AnimationCacheLayout.CurrentSceneListPath(root, stage))
            || File.Exists(AnimationCacheLayout.LooseSceneListPath(root, stage));
        var animPacks = packed
            ? GpakCacheDiscovery.PackFamily(root, AnimationCacheLayout.PackFileName(stage))
            : GpakCacheDiscovery.DiscoverStagePacks(root, "animations");
        if (!packed && !InspectStagePacks(animPacks, out _, out string? corruptPack))
            return new StageState(0, null, false, $"corrupt animations .gpak archive: {corruptPack}");

        bool hasSkeleton = needsSkeleton && (Exists(CachePath(root, SkeletonFile)) || HasEntryInPacks(animPacks, SkeletonFile));
        bool usable = !needsSkeleton || hasSkeleton;
        var state = Tracked(progress, unit, usable, records) with { Usable = hasSkeleton };
        if (!packed || progress is null || !AnimationCacheLayout.IsCurrent(progress, records))
            return state;

        string? problem = AnimationCacheLayout.PackedOutputProblem(root, stage, progress.Done);
        return state with { Complete = usable && problem is null, Label = problem is null ? state.Label : $"{state.Label}, {problem}" };
    }

    private static bool HasEntryInPacks(IReadOnlyList<string> packs, string virtualPath)
    {
        string normalized = virtualPath.Replace('\\', '/').Trim('/').ToLowerInvariant();
        for (int i = 0; i < packs.Count; i++)
        {
            if (GpakArchiveInspector.HasEntry(packs[i], normalized))
                return true;
        }
        return false;
    }

    private static StageState Meshes(string root, string? stamp)
    {
        var meshPacks = GpakCacheDiscovery.DiscoverStagePacks(root, "meshes");
        var texturePacks = GpakCacheDiscovery.DiscoverStagePacks(root, "textures");
        if (!InspectStagePacks(meshPacks, out long meshEntries, out string? corruptMesh))
            return new StageState(0, null, false, $"corrupt .gpak archive: {corruptMesh}");
        if (!InspectStagePacks(texturePacks, out _, out string? corruptTex))
            return new StageState(0, null, false, $"corrupt .gpak archive: {corruptTex}");

        bool oldFormat = !(GpakCacheDiscovery.MeshFormatOnDisk(root) >= GpakCacheDiscovery.MeshFormatVersion);
        string staleLabel = oldFormat ? ", built by an older converter" : ", built for another load order";

        if (ReadMeshSnapshot(root, MeshProgressFile) is { } p)
            return MeshesFromProgress(root, stamp, oldFormat, staleLabel, p, meshEntries);
        if (meshPacks.Count > 0)
        {
            bool current = !oldFormat && (string.IsNullOrEmpty(stamp) || StampMatches(Path.Combine(root, MeshStampFile), stamp));
            return new StageState(meshEntries, meshEntries, meshEntries > 0 && current,
                $"meshes {meshEntries:N0} entries ({meshPacks.Count} .gpak)" + (!current ? staleLabel : ""));
        }
        return MeshesFromManifest(root);
    }

    private static StageState MeshesFromProgress(string root, string? stamp, bool oldFormat, string staleLabel, (long Done, long Total, bool Running, long Failed, long Missing) p, long meshEntries)
    {
        long missing = Math.Min(p.Failed, p.Missing);
        long realFailed = p.Failed - missing;
        var finished = !p.Running && realFailed == 0 && p.Total > 0 && p.Done >= p.Total;
        var current = !oldFormat && StampMatches(Path.Combine(root, MeshStampFile), stamp);
        string suffix = realFailed > 0 ? $", {realFailed:N0} failed" : p.Running ? ", interrupted" : finished && !current ? staleLabel : "";
        string gapNote = missing > 0 ? $", {missing:N0} references have no source file" : "";
        bool usable = meshEntries > 0 && current && !p.Running && p.Total > 0 && p.Done >= p.Total;
        return new StageState(p.Done, p.Total, finished && current, $"meshes {p.Done:N0}/{p.Total:N0}{suffix}{gapNote}", usable);
    }

    private static StageState MeshesFromManifest(string root)
    {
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

    private static StageState Cells(string root, string? records)
    {
        var state = CellScenes(root, records);
        if (records == null)
            return state;
        if (CellPackLayout.SceneFormatIsOutdated(root))
            return state with { Complete = false, Usable = state.Complete, Label = state.Label + ", built for an older scene format" };
        return CellPackLayout.InteriorWaterIsOutdated(root)
            ? state with { Complete = false, Usable = state.Complete, Label = state.Label + ", interior water built by an older algorithm" }
            : state;
    }

    private static StageState CellScenes(string root, string? records)
    {
        var cellPacks = GpakCacheDiscovery.DiscoverStagePacks(root, "cells");
        if (cellPacks.Count == 0)
            return Tracked(root, "cells", "cells", true, records, Count(Path.Combine(root, "cells"), "*.tscn", "cell scenes"));
        if (!InspectStagePacks(cellPacks, out _, out string? corruptPack))
            return new StageState(0, null, false, $"corrupt cells .gpak archive: {corruptPack}");
        long scenes = 0;
        foreach (var pack in cellPacks)
            scenes += CellPackLayout.SceneCount(GpakArchiveInspector.TryReadRawEntry(pack, CellPackLayout.IndexEntry));
        var fallback = new StageState(scenes, null, false, $"{scenes:N0} cell scenes ({cellPacks.Count} .gpak)");
        return Tracked(root, "cells", "cells", true, records, fallback);
    }

    private static StageState Audio(string root, string? records)
    {
        var audioPacks = GpakCacheDiscovery.DiscoverStagePacks(root, "audio");
        if (audioPacks.Count > 0)
        {
            if (!InspectStagePacks(audioPacks, out long entryCount, out string? corruptPack))
                return new StageState(0, null, false, $"corrupt audio .gpak archive: {corruptPack}");
            if (IsAudioCodecOutdated(root))
                return new StageState(0, entryCount, false, $"audio pack codec changed ({audioPacks.Count} .gpak)");
            var fallback = new StageState(entryCount, null, false, $"{entryCount:N0} audio entries ({audioPacks.Count} .gpak)");
            return Tracked(root, "audio", "audio files", entryCount > 0, records, fallback);
        }
        return Tracked(root, "audio", "audio files", false, records, Count(Path.Combine(root, "audio"), "*.gfuz", "audio files"));
    }

    private static bool IsAudioCodecOutdated(string root)
    {
        string stampPath = AudioCacheLayout.PackStampPath(root);
        if (!File.Exists(stampPath))
            return false;
        try
        {
            string recorded = File.ReadAllText(stampPath).Trim();
            return !AudioCacheLayout.PackStampMatchesCodec(recorded, AudioCacheLayout.ActiveCodec());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static StageState Scripts(string root, string? stamp, IReadOnlyList<string>? dataRoots, IReadOnlyList<string>? archives = null)
    {
        var scriptPacks = GpakCacheDiscovery.DiscoverStagePacks(root, "scripts");
        if (scriptPacks.Count == 0) return new StageState(0, null, false, "no script cache");
        if (!InspectStagePacks(scriptPacks, out long packedScripts, out string? corruptPack))
            return new StageState(0, null, false, $"corrupt scripts .gpak archive: {corruptPack}");
        if (ReadScriptManifest(scriptPacks) is not { } manifest)
        {
            bool packedCurrent = string.IsNullOrEmpty(stamp) || StampMatches(Path.Combine(root, ScriptsStampFile), stamp);
            return new StageState(packedScripts, packedScripts, packedScripts > 0 && packedCurrent,
                $"{packedScripts:N0} scripts ({scriptPacks.Count} .gpak)" + (!packedCurrent ? ", built for another load order" : ""));
        }
        if (ManifestLong(manifest, "ScriptCount") is not { } count) return new StageState(0, null, false, "manifest has no script count");
        var current = StampMatches(Path.Combine(root, ScriptsStampFile), stamp);
        var sameRoots = dataRoots is null || RootsMatch(manifest, dataRoots);
        var sameSources = dataRoots is null || !sameRoots || SourcesMatch(manifest, dataRoots, archives);
        return new StageState(count, count, current && sameRoots && sameSources, $"{count:N0} scripts" + (!current ? ", built for another load order" : !sameRoots ? ", built for another data folder or profile" : !sameSources ? ", script files changed since the cache was built" : ""));
    }

    private static string? ReadScriptManifest(IReadOnlyList<string> scriptPacks)
    {
        for (int i = scriptPacks.Count - 1; i >= 0; i--)
        {
            if (GpakArchiveInspector.TryReadRawEntry(scriptPacks[i], ScriptManifestEntry) is { } bytes)
                return System.Text.Encoding.UTF8.GetString(bytes);
        }
        return null;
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

    private static bool SourcesMatch(string manifest, IReadOnlyList<string> expected, IReadOnlyList<string>? archives = null)
    {
        if (NormalizeRoots(expected) is not { Count: > 0 } wanted) return true;
        List<string>? recorded = null;
        if (ManifestProperty(manifest, "LoadOrderSourceStats") is { ValueKind: JsonValueKind.Array } stats)
        {
            recorded = new List<string>(stats.GetArrayLength());
            foreach (var e in stats.EnumerateArray()) recorded.Add(e.GetString() ?? "");
        }
        return ScriptSourceStats.Match(recorded, wanted, archives);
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

    private static StageState Quests(string root, string? records)
    {
        if (string.IsNullOrEmpty(records)) return new StageState(0, null, false, "load order not resolved");
        var dir = Path.Combine(root, "records", records);
        var quests = Path.Combine(dir, QuestStartupFile);
        if (!File.Exists(quests) || !File.Exists(Path.Combine(dir, QuestOwnersFile))) return new StageState(0, null, false, "not baked for this load order");
        if (ReadScriptManifest(GpakCacheDiscovery.DiscoverStagePacks(root, "scripts")) is not { } manifest)
            return new StageState(0, null, false, "baked, but there is no script cache to match");
        var match = string.Equals(ManifestString(manifest, "QuestStartupSha256"), Sha256Hex.Of(File.ReadAllBytes(quests)), StringComparison.OrdinalIgnoreCase);
        return new StageState(match ? 1 : 0, 1, match, match ? "quest start data baked" : "baked data does not match the script cache");
    }

    private static bool StampMatches(string path, string? expected)
    {
        if (string.IsNullOrEmpty(expected) || !File.Exists(path)) return false;
        try { return ReadShared(path) == expected; }
        catch (FileNotFoundException) { return false; }
    }

    private static JsonElement? ManifestProperty(string manifestJson, string name)
    {
        using var doc = JsonDocument.Parse(manifestJson);
        foreach (var prop in doc.RootElement.EnumerateObject())
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return prop.Value.Clone();
        return null;
    }

    private static long? ManifestLong(string manifest, string name) =>
        ManifestProperty(manifest, name) is { ValueKind: JsonValueKind.Number } v ? v.GetInt64() : null;

    private static string? ManifestString(string manifest, string name) =>
        ManifestProperty(manifest, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    private static string CachePath(string root, string relative) => Path.Combine(root, CachePathCase.Spell(relative));

    private static StageState Rigs(string root, string? recordsStamp)
    {
        string? eyeStamp = EyeRigStamp(recordsStamp);
        int have = 0;
        for (int i = 0; i < RigFiles.Length; i++)
        {
            string f = RigFiles[i];
            if (eyeStamp != null && (RigPackStamp(root, f) == eyeStamp || RigLeftForGame(Path.Combine(root, RigPackFileName(f)), eyeStamp))) have++;
        }
        int npcs = 0;
        for (int i = 0; i < OpeningNpcFiles.Length; i++)
        {
            string f = Path.Combine(root, OpeningNpcFiles[i]);
            if (Exists(f) && StampMatches(f + NpcSceneStampSuffix, NpcSceneStamp) || RigLeftForGame(f, eyeStamp)) npcs++;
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

    public static string RigPackFileName(string rigRelativePath)
    {
        string stem = rigRelativePath.Replace('\\', '/');
        int dot = stem.LastIndexOf('.');
        if (dot > stem.LastIndexOf('/')) stem = stem[..dot];
        return RigPackPrefix + stem.Replace('/', '_') + ".gpak";
    }

    private static string? RigPackStamp(string root, string rigRelativePath) =>
        GpakArchiveInspector.LegacyChunkCleared(Path.Combine(root, RigPackFileName(rigRelativePath)), rigRelativePath)
        && GpakArchiveInspector.TryReadRawEntry(Path.Combine(root, RigPackFileName(rigRelativePath)), rigRelativePath + RigStampSuffix) is { } bytes
            ? System.Text.Encoding.UTF8.GetString(bytes)
            : null;

    private static bool HasAnyRigMarker(string root)
    {
        for (int i = 0; i < RigClipMarkers.Length; i++)
            if (Exists(CachePath(root, RigClipMarkers[i]))) return true;
        for (int i = 0; i < RigFiles.Length; i++)
            if (File.Exists(Path.Combine(root, RigPackFileName(RigFiles[i])))) return true;
        return Exists(CachePath(root, AllNpcsStampFile));
    }

    private static StageState Tracked(string root, string key, string unit, bool outputsPresent, string? records, StageState? fallback = null) =>
        Tracked(StageProgress.Read(root, key), unit, outputsPresent, records, fallback);

    private static StageState Tracked(StageProgressData? p, string unit, bool outputsPresent, string? records, StageState? fallback = null)
    {
        if (p == null) return fallback is { } f ? f with { Complete = false } : new StageState(0, null, false, "not run yet");
        var finished = StageProgress.IsComplete(p);
        var current = StageProgress.IsComplete(p, records);
        var label = $"{p.Done:N0}/{p.Total:N0} {unit}" + (p.RealFailed > 0 ? $", {p.RealFailed:N0} failed" : "") + (p.Gaps > 0 ? $", {p.Gaps:N0} unusable in the game files" : "") + (p.Running ? ", interrupted (will resume)" : "") + (p.Scope != "all" ? ", partial run" : "")
                    + (finished && !current ? ", built for another load order" : "");
        return new StageState(p.Done, p.Total, current && outputsPresent, label);
    }

    public static string? ReadMeshFormat(string root)
    {
        var path = Path.Combine(root, MeshFormatFile);
        try { return File.Exists(path) && ReadShared(path).Trim() is { Length: > 0 } text ? text : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static StageState Grass(string root, string? records)
    {
        var floraDir = Path.Combine(root, GrassStageWriter.FloraFolder);
        var state = Tracked(root, "grass", "worldspaces", Exists(Path.Combine(floraDir, GrassStageWriter.TableFileName)), records);
        if (!state.Complete) return state;
        try
        {
            foreach (var mapPath in Directory.EnumerateFiles(floraDir, $"{GrassStageWriter.MapFilePrefix}*.bin"))
            {
                if (!GrassMap.HasCurrentVersion(mapPath))
                    return state with { Complete = false, Label = state.Label + ", outdated grass maps" };
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return state with { Complete = false, Label = state.Label + ", grass maps unreadable" };
        }
        return state;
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

    private static StageState Seamless(string root)
    {
        if (StageProgress.Read(root, "seamless") is not { } p) return new StageState(0, null, false, "not run yet");
        var label = $"{p.Done:N0} seamless interiors" + (p.Note.Length > 0 ? $", {p.Note}" : "");
        var cells = StageProgress.PathFor(root, "cells");
        if (File.Exists(cells) && File.GetLastWriteTimeUtc(cells) > File.GetLastWriteTimeUtc(StageProgress.PathFor(root, "seamless")))
            return new StageState(p.Done, p.Total, false, label + ", older than the cells");
        var folder = Path.Combine(root, SeamlessInteriorRegistry.CacheFolder);
        bool baked = p is { Running: false, Failed: 0, Scope: "all" } && p.Done >= p.Total
            && (p.Done == 0 || Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*_" + SeamlessInteriorRegistry.FileName).Any());
        return new StageState(p.Done, p.Total, baked, label);
    }

    public static bool IsAllWorldspaces(string? worldspace) =>
        string.Equals(worldspace?.Trim(), AllWorldspaces, StringComparison.OrdinalIgnoreCase);

    private static StageState AllWorldspacesState(string root, string? records)
    {
        var p = StageProgress.Read(root, "worldspace");
        if (p is not { Cursor: > 0 }) return new StageState(0, null, false, p is not { Total: > 0 } ? "not run yet" : "only one worldspace built");
        var worldPacks = GpakCacheDiscovery.DiscoverStagePacks(root, "world");
        if (!InspectStagePacks(worldPacks, out _, out string? corruptWorld))
            return new StageState(0, null, false, $"corrupt world .gpak archive: {corruptWorld}");
        if (DamagedWorldPack(worldPacks) is { } damaged) return damaged;
        bool matchesOrder = StageProgress.IsComplete(p, records);
        bool hasTerrainLod = StageProgress.HasTerrainLod(p);
        string worlds = WorldspacePackLayout.FolderPath(root);
        bool damagedHlod = Directory.Exists(worlds) && Directory.EnumerateDirectories(worlds).Any(WorldspacePackLayout.HlodIsDamaged);
        var looseWorlds = Directory.Exists(worlds) ? Directory.EnumerateDirectories(worlds).Select(dir => Path.GetFileName(dir)) : [];
        bool oldWater = records != null && worldPacks.SelectMany(GpakArchiveFile.ListEntries)
            .Select(entry => entry.Split('/'))
            .Where(parts => parts.Length == 4 && parts[2] == WaterConstants.DirName && parts[3] == WaterConstants.IndexFile)
            .Select(parts => parts[1])
            .Concat(looseWorlds)
            .Any(world => WorldspacePackLayout.WaterIsOutdated(root, world)
                && !WorldspacePackLayout.PackIsFromAnotherLoadOrder(root, world, records)
                && !WorldspacePackLayout.LooseIsFromAnotherLoadOrder(root, world, records)
                && !WorldspacePackLayout.WaterPacksAreFromAnotherLoadOrder(root, world, records));
        var current = matchesOrder && hasTerrainLod && !damagedHlod && !oldWater;
        var label = $"{p.Done / WorldspaceUnits:N0}/{p.Cursor:N0} worldspaces" + (p.Failed > 0 ? $", {p.Failed:N0} failed" + (string.IsNullOrEmpty(p.Note) ? "" : $": {p.Note}") : "")
                    + (p.Running ? ", running or interrupted" : "") + (StageProgress.IsAllScope(p.Scope) ? "" : ", partial run")
                    + (StageProgress.IsComplete(p) && !matchesOrder ? ", built for another load order" : "")
                    + (matchesOrder && !hasTerrainLod ? ", missing terrain LOD" : "")
                    + (damagedHlod ? ", missing HLOD" : "")
                    + (oldWater ? ", water built by an older algorithm" : "");
        return new StageState(p.Done, p.Total, current, label);
    }

    private static string WorldspaceStaleSuffix(StageProgressData? progress, ConvertExpectation? expected, string worldspace, bool hasHlodArtifact, out bool matchesRecords)
    {
        if (expected?.Records is not { } records)
        {
            matchesRecords = true;
            return "";
        }
        if (progress == null || !StageProgress.IsComplete(progress))
        {
            matchesRecords = false;
            return ", progress missing or incomplete";
        }
        if (!StageProgress.IsComplete(progress, records))
        {
            matchesRecords = false;
            return ", built for another load order";
        }
        if (!StageProgress.HasTerrainLod(progress))
        {
            matchesRecords = false;
            return ", missing terrain LOD";
        }
        if (expected.ObjectHlod && !hasHlodArtifact && !StageProgress.HasHlodFor(progress, worldspace))
        {
            matchesRecords = false;
            return ", missing HLOD";
        }
        matchesRecords = true;
        return "";
    }

    private static StageState? TryRunningWorldspace(string root, string progressKey, string name, StageProgressData? progress)
    {
        if (progress is not { Running: true, Total: > 0 } live) return null;
        if (DateTime.UtcNow - File.GetLastWriteTimeUtc(StageProgress.PathFor(root, progressKey)) > TimeSpan.FromMinutes(10)) return null;
        var liveLabel = $"{name}, {live.Done:N0}/{live.Total:N0} cells" + (live.Failed > 0 ? $", {live.Failed:N0} failed" : "");
        return new StageState(live.Done, live.Total, false, liveLabel);
    }

    private static StageState CountManifestCells(string manifest, string name, StageProgressData? progress, ConvertExpectation? expected)
    {
        long have = 0, want = 0;
        using var doc = JsonDocument.Parse(ReadShared(manifest));
        if (!doc.RootElement.TryGetProperty("cells", out var cells) || cells.ValueKind != JsonValueKind.Array)
            return new StageState(0, null, false, "manifest has no cells");
        bool hasHlodArtifact = doc.RootElement.TryGetProperty("hlod", out var hlod)
            && hlod.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(hlod.GetString());
        bool damagedHlod = WorldspacePackLayout.HlodIsDamaged(Path.GetDirectoryName(manifest)!);
        string staleSuffix = WorldspaceStaleSuffix(progress, expected, name, hasHlodArtifact, out bool matchesRecords);
        if (matchesRecords && damagedHlod) (matchesRecords, staleSuffix) = (false, ", missing HLOD");
        foreach (var c in cells.EnumerateArray())
        {
            bool hasLand = c.TryGetProperty("hasLand", out var land) && land.ValueKind == JsonValueKind.True;
            bool hasRefs = c.TryGetProperty("refCount", out var rc) && rc.ValueKind == JsonValueKind.Number && rc.GetInt64() > 0;
            if (!hasLand && !hasRefs) continue;
            want++;
            if (c.TryGetProperty("scene", out var scene) && scene.ValueKind == JsonValueKind.String) have++;
        }
        return new StageState(have, want, want > 0 && have >= want && matchesRecords, $"{name}, {have:N0}/{want:N0} cells compiled{staleSuffix}");
    }

    private static StageState Worldspaces(string root, string dir, string? worldspace, string progressKey = "worldspace", ConvertExpectation? expected = null)
    {
        var name = string.IsNullOrWhiteSpace(worldspace) ? DefaultWorldspace : worldspace.Trim();
        if (Path.GetFileName(name) != name) return new StageState(0, null, false, "invalid worldspace name");
        var progress = StageProgress.Read(root, progressKey);
        if (TryRunningWorldspace(root, progressKey, name, progress) is { } running) return running;
        if (!InspectStagePacks(GpakCacheDiscovery.DiscoverStagePacks(root, "world"), out _, out string? corruptWorld))
            return new StageState(0, null, false, $"corrupt world .gpak archive: {corruptWorld}");
        var namedWorldPacks = GpakCacheDiscovery.DiscoverWorldspacePacks(root, name);
        if (DamagedWorldPack(namedWorldPacks) is { } damaged) return damaged;
        if (expected?.Records != null && WorldspacePackLayout.WaterIsOutdated(root, name))
            return new StageState(0, null, false, $"{name}, water built by an older algorithm");
        InspectStagePacks(namedWorldPacks, out long packedEntries, out _);
        var manifest = Path.Combine(dir, name, "worldspace.json");
        if (File.Exists(manifest)) return CountManifestCells(manifest, name, progress, expected);
        if (namedWorldPacks.Count > 0)
        {
            bool hasPackedHlod = HasEntryInPacks(namedWorldPacks, $"worldspaces/{name}/hlod/index.hlod");
            string staleSuffix = WorldspaceStaleSuffix(progress, expected, name, hasPackedHlod, out bool matchesRecords);
            if (matchesRecords && expected?.Records is { } records
                && namedWorldPacks.Any(pack => WorldspacePackLayout.PackIsFromAnotherLoadOrder(root, name, records, unmarkedIsOther: false, pack)))
                (matchesRecords, staleSuffix) = (false, ", pack built for another load order");
            return new StageState(packedEntries, packedEntries, packedEntries > 0 && matchesRecords, $"{name}, {packedEntries:N0} entries ({namedWorldPacks.Count} .gpak){staleSuffix}");
        }
        return new StageState(0, null, false, "none compiled");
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

    private static bool InspectStagePacks(IReadOnlyList<string> packs, out long totalEntries, out string? corruptPackName)
    {
        totalEntries = 0;
        corruptPackName = null;
        for (int i = 0; i < packs.Count; i++)
        {
            string pack = packs[i];
            if (!GpakArchiveInspector.Verify(pack) || GpakArchiveInspector.Inspect(pack) is not { } summary)
            {
                corruptPackName = Path.GetFileName(pack);
                return false;
            }
            totalEntries += summary.EntryCount;
        }
        return true;
    }

    private static StageState? DamagedWorldPack(IReadOnlyList<string> packs) =>
        packs.FirstOrDefault(WorldspacePackLayout.IsDamagedPack) is { } pack
            ? new StageState(0, null, false, $"corrupt world .gpak archive: {Path.GetFileName(pack)}")
            : null;

    private static bool Exists(string path) => File.Exists(path);

    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        return sr.ReadToEnd();
    }
}
