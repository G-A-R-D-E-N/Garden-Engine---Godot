using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

public partial class NpcRigBakeMain : Node
{
    public sealed class Args
    {
        public string? ManifestArg;
        public int CenterX, CenterY, Radius = -1;
        public bool CenterSet;
        public readonly List<string> Scenes = new();
        public readonly List<string> Expect = new();
        public readonly List<string> Npcs = new();
        public string? Mo2;
        public string? Profile;
        public string? DataFolder;
        public string? CacheRoot;
        public bool SkipExisting;
        public bool AllNpcs;
        public int Limit;
        public int Passes = 1;
        public string? Error;
    }

    public static Args ParseArgs(string[] raw)
    {
        var a = new Args();
        string? parseError = OptionSet.Parse(raw, a, onUnknown: token => a.Error ??= $"unknown argument {token}.");
        a.Error ??= parseError;
        if (a.Error == null && a.ManifestArg == null && a.Scenes.Count == 0 && a.Npcs.Count == 0 && !a.AllNpcs) a.Error = "give --manifest, --scenes, --npc, and/or --all-npcs.";
        if (a.Error == null && (a.Radius >= 0 || a.CenterSet) && a.ManifestArg == null) a.Error = "--center/--radius need --manifest.";
        if (a.Error == null && a.Radius >= 0 != a.CenterSet) a.Error = "--center and --radius go together.";
        return a;
    }

    private static readonly CliOptionSet<Args> OptionSet = BuildOptionSet();

    private static CliOptionSet<Args> BuildOptionSet() =>
        new CliOptionSet<Args>()
            .String("--manifest", (a, v) => a.ManifestArg = v, "--manifest is missing its value.")
            .String("--scenes", (a, v) => a.Scenes.AddRange(Split(v)), "--scenes is missing its value.")
            .String("--expect", (a, v) => a.Expect.AddRange(Split(v)), "--expect is missing its value.")
            .String("--npc", (a, v) => a.Npcs.AddRange(Split(v)), "--npc is missing its value.")
            .String("--mo2", (a, v) => a.Mo2 = v, "--mo2 is missing its value.")
            .String("--profile", (a, v) => a.Profile = v, "--profile is missing its value.")
            .String("--data-folder", (a, v) => a.DataFolder = v, "--data-folder is missing its value.")
            .String("--cache-root", (a, v) => a.CacheRoot = v, "--cache-root is missing its value.")
            .Flag("--skip-existing", a => a.SkipExisting = true)
            .Flag("--all-npcs", a => a.AllNpcs = true)
            .Int("--limit", (a, v) => a.Limit = v, "--limit expects a non-negative integer.", min: 0)
            .String("--parent-pid", (_, _) => { })
            .String("--max-memory-mb", (_, _) => { })
            .Int("--passes", (a, v) => a.Passes = v, "--passes expects an integer of 1 or more.", min: 1)
            .Int("--radius", (a, v) => a.Radius = v, "--radius expects a non-negative integer.", min: 0)
            .IntPair("--center", (a, x, y) => { a.CenterX = x; a.CenterY = y; a.CenterSet = true; }, "--center expects x,y, e.g. 4,-3.");

    private static string[] Split(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    internal static List<string> ManifestScenes(string manifestJson, string manifestDir, int centerX, int centerY, int radius)
    {
        if (WorldspaceManifest.Parse(manifestJson, out var error) is not { } manifest)
            throw new InvalidDataException($"invalid manifest: {error}");
        return manifest.CellScenePaths(centerX, centerY, radius)
            .Select(scene => Path.Combine(manifestDir, scene))
            .ToList();
    }

    public override void _Ready()
    {
        NpcStrandHair.HairDisabled = true;
        var raw = OS.GetCmdlineUserArgs();
        ChildGuard.Start(raw);
        int code;
        try { code = Run(ParseArgs(raw), ChildGuard.Parse(raw)); }
        catch (Exception ex) { GD.PrintErr($"[NpcBake] {ex}"); code = 1; }
        GetTree().Quit(code);
    }

    private (int Markers, int Spawned)? BakeScene(string path, HashSet<string> spawnedKeys, HashSet<string> markerKeys)
    {
        using var packed = ResourceLoader.Load<PackedScene>(path);
        if (packed?.Instantiate<Node3D>() is not { } root) return null;
        try { AddChild(root); }
        catch (Exception ex) { GD.PrintErr($"[NpcBake] {path}: {ex.Message}"); root.Free(); return null; }
        var found = new List<Node3D>();
        foreach (var node in GetTree().GetNodesInGroup(NpcPuppetSpawner.MarkerGroup))
            if (node is Node3D m && root.IsAncestorOf(m)) found.Add(m);
        foreach (var m in found) markerKeys.Add(m.GetMeta(NpcPuppetSpawner.BaseKeyMeta, "").AsString());
        int enabled = found.Count(ActorEnableState.IsEnabled);
        int n = NpcPuppetSpawner.SpawnCell(root);
        if (root.GetNodeOrNull(NpcPuppetSpawner.PuppetsName) is { } puppets)
            foreach (var puppet in puppets.GetChildren())
            {
                spawnedKeys.Add(puppet.GetMeta(NpcPuppetSpawner.BaseKeyMeta, "").AsString());
                spawnedKeys.Add(puppet.GetMeta(NpcPuppetSpawner.ResolvedMeta, "").AsString());
            }
        GD.Print($"[NpcBake] {Path.GetFileName(path)}: {n} of {enabled} enabled marker(s) spawned ({found.Count} total).");
        RemoveChild(root);
        root.Free();
        return (enabled, n);
    }

    private int Run(Args a, ChildGuardOptions guard)
    {
        if (a.Error != null) { GD.PrintErr($"[NpcBake] {a.Error}"); return 2; }
        if (!string.IsNullOrWhiteSpace(a.CacheRoot))
            ProjectSettings.SetSetting("garden/assets/cache_root", ProjectSettings.GlobalizePath(a.CacheRoot));
        var source = EnsureRecordsLoaded(a);
        var spawnedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var markerKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int npcFailed = BakeDirectNpcs(a, spawnedKeys);
        int allNpcTotal = 0;
        if (a.AllNpcs)
        {
            string? recordsStamp = source is not null && ConvertFingerprint.Records(source) is { } records ? ConvertFingerprint.Stamp(records) : null;
            if (BakeAllNpcs(a, guard, recordsStamp, spawnedKeys, out allNpcTotal))
                return ChildExit.ChunkDone;
        }
        var scenes = CollectScenes(a);
        var results = RunScenePasses(a, scenes, spawnedKeys, markerKeys, out int loadFailed);
        int markers = results.Values.Sum(r => r.Markers), spawned = results.Values.Sum(r => r.Spawned);
        var missing = ReportExpected(a.Expect, spawnedKeys, markerKeys);
        GD.Print($"[NpcBake] SUMMARY cells={scenes.Count} npcs={a.Npcs.Count} allNpcs={allNpcTotal} npcFailed={npcFailed} loadFailed={loadFailed} markers={markers} spawned={spawned} expectMissing={missing.Count}");
        return (scenes.Count == 0 && a.Npcs.Count == 0 && !a.AllNpcs) || npcFailed > 0 || loadFailed > 0 || missing.Count > 0 ? 1 : 0;
    }

    private static GameDataSource? EnsureRecordsLoaded(Args a)
    {
        if (GameLoader.ActiveRecords != null) return null;
        var source = GameDataSource.Resolve(a.Mo2, a.Profile, a.DataFolder, ToolPaths.Fallout4Root);
        if (source != null)
        {
            source.Load();
            GameLoader.ApplyAssetRoots(ConvertStageMain.AssetRoots(source));
        }
        else GameLoader.BuildEnvironment();
        return source;
    }

    private static List<string> CollectScenes(Args a)
    {
        var scenes = new List<string>();
        if (a.ManifestArg != null)
            scenes.AddRange(ManifestScenes(File.ReadAllText(a.ManifestArg), Path.GetDirectoryName(Path.GetFullPath(a.ManifestArg))!, a.CenterX, a.CenterY, a.Radius));
        scenes.AddRange(a.Scenes);
        return scenes;
    }

    private Dictionary<string, (int Markers, int Spawned)> RunScenePasses(Args a, List<string> scenes, HashSet<string> spawnedKeys, HashSet<string> markerKeys, out int loadFailed)
    {
        var results = new Dictionary<string, (int Markers, int Spawned)>();
        loadFailed = 0;
        for (int pass = 1; pass <= a.Passes && scenes.Count > 0; pass++)
        {
            var todo = scenes.Where(path => !results.TryGetValue(path, out var r) || r.Spawned < r.Markers).ToList();
            if (todo.Count == 0) break;
            NpcPuppetSpawner.ResetBakeState();
            loadFailed = 0;
            int gained = 0;
            foreach (var path in todo)
            {
                if (BakeScene(path, spawnedKeys, markerKeys) is not { } now) { GD.PrintErr($"[NpcBake] cannot load {path}"); loadFailed++; continue; }
                int before = results.TryGetValue(path, out var prev) ? prev.Spawned : -1;
                gained += Math.Max(0, now.Spawned - Math.Max(before, 0));
                results[path] = (now.Markers, Math.Max(now.Spawned, before));
            }
            GD.Print($"[NpcBake] pass {pass}: {todo.Count} cell(s), {gained} more spawned.");
            if (gained == 0 && pass > 1) break;
        }
        return results;
    }

    private static List<string> ReportExpected(List<string> expected, HashSet<string> spawnedKeys, HashSet<string> markerKeys)
    {
        foreach (var k in expected)
        {
            string markerState = markerKeys.Contains(k) ? "present" : "absent";
            string puppetState = spawnedKeys.Contains(k) ? "spawned" : "not spawned";
            GD.Print($"[NpcBake] expect {k}: marker {markerState}, puppet {puppetState}.");
        }
        return expected.Where(k => !spawnedKeys.Contains(k)).ToList();
    }

    private static bool BakeAllNpcs(Args a, ChildGuardOptions guard, string? recordsStamp, HashSet<string> spawnedKeys, out int totalNpcs)
    {
        totalNpcs = 0;
        if (GameLoader.ActiveRecords?.Environment is not { } env)
        {
            GD.PrintErr("[NpcBake] --all-npcs: active Radicle records are not loaded.");
            return false;
        }
        var keys = env.LiveWinnersOf("NPC_")
            .Select(record => env.Info(record).FormKey)
            .Select(fk => (Key: fk, Formatted: RecordKey.Format(fk)))
            .GroupBy(item => item.Formatted, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(item => item.Formatted, StringComparer.OrdinalIgnoreCase)
            .ToList();
        totalNpcs = keys.Count;
        int targetCount = a.Limit > 0 ? Math.Min(a.Limit, totalNpcs) : totalNpcs;
        GD.Print($"[NpcBake] --all-npcs: {targetCount:N0} of {totalNpcs:N0} winning NPC_ records queued.");
        string rootAbs = !string.IsNullOrWhiteSpace(a.CacheRoot)
            ? ProjectSettings.GlobalizePath(a.CacheRoot)
            : ProjectSettings.GlobalizePath("user://garden/cache");
        string stampAbs = Path.Combine(rootAbs, ConvertCacheProbe.AllNpcsStampFile);
        string? expectedStamp = ConvertCacheProbe.AllNpcsStamp(recordsStamp);
        bool loadOrderChanged = expectedStamp is not null
            && File.Exists(stampAbs)
            && !string.Equals(File.ReadAllText(stampAbs), expectedStamp, StringComparison.Ordinal);
        bool effectiveSkip = a.SkipExisting && !loadOrderChanged;
        if (loadOrderChanged)
            GD.Print("[NpcBake] --all-npcs: load order changed; ignoring --skip-existing to rebuild stale rigs.");
        NpcPuppetSpawner.ResetBakeState();
        int baked = 0, skipped = 0, unbakeable = 0;
        for (int i = 0; i < targetCount; i++)
        {
            var (key, npcKey) = keys[i];
            if (effectiveSkip && !NpcBakeQueue.NeedsBake(npcKey, 0))
            {
                skipped++;
                spawnedKeys.Add(npcKey);
                continue;
            }
            if (baked > 0 && ChildGuard.NearCeiling(ChildGuard.WorkingSetMb(), guard.MaxMemoryMb))
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                if (ChildGuard.NearCeiling(ChildGuard.WorkingSetMb(), guard.MaxMemoryMb))
                {
                    GD.Print($"[NpcBake] --all-npcs paused at {i}/{targetCount} (baked={baked}, skipped={skipped}, unbakeable={unbakeable}); restarting to release memory ({ChildGuard.WorkingSetMb():N0} MB).");
                    return true;
                }
            }
            try
            {
                if (NpcRigBaker.Bake(key, npcKey, 0, 1) is not null)
                {
                    baked++;
                    spawnedKeys.Add(npcKey);
                }
                else
                {
                    unbakeable++;
                }
            }
            catch (Exception ex)
            {
                unbakeable++;
                GD.PushWarning($"[NpcBake] {npcKey}: skipped due to error ({ex.Message}).");
            }
            int processed = baked + unbakeable;
            if (processed > 0 && processed % 50 == 0)
            {
                GD.Print($"[NpcBake] --all-npcs progress {i + 1}/{targetCount} (baked={baked}, skipped={skipped}, unbakeable={unbakeable}, {ChildGuard.WorkingSetMb():N0} MB)");
                if (processed % 250 == 0) GC.Collect();
            }
        }
        GD.Print($"[NpcBake] --all-npcs finished: {baked} baked, {skipped} skipped, {unbakeable} unbakeable/stub of {targetCount}.");
        if (a.Limit <= 0 && expectedStamp is { } stamp)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stampAbs)!);
            File.WriteAllText(stampAbs, stamp);
        }
        return false;
    }

    private static int BakeDirectNpcs(Args a, HashSet<string> spawnedKeys)
    {
        if (a.Npcs.Count == 0) return 0;
        NpcPuppetSpawner.ResetBakeState();
        int failed = 0;
        foreach (var npcKey in a.Npcs)
        {
            if (!GameLoader.TryParseKey(npcKey, out var key) || Path.GetFileName(key.Plugin) != key.Plugin)
            {
                GD.PrintErr($"[NpcBake] invalid NPC form key '{npcKey}'.");
                failed++;
                continue;
            }
            if (a.SkipExisting && !NpcBakeQueue.NeedsBake(npcKey, 0))
            {
                GD.Print($"[NpcBake] {npcKey} already baked; skipped.");
                spawnedKeys.Add(npcKey);
                continue;
            }
            if (NpcRigBaker.Bake(key, npcKey, 0, 1) is { } baked)
            {
                GD.Print($"[NpcBake] {npcKey} -> {baked}.");
                spawnedKeys.Add(npcKey);
            }
            else
            {
                GD.PrintErr($"[NpcBake] {npcKey}: failed to bake.");
                failed++;
            }
        }
        return failed;
    }
}
