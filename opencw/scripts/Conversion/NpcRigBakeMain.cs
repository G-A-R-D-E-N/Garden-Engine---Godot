using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

public partial class NpcRigBakeMain : Node
{
    internal sealed class Args
    {
        public string? Manifest;
        public int CenterX, CenterY, Radius = -1;
        public bool CenterSet;
        public readonly List<string> Scenes = new();
        public readonly List<string> Expect = new();
        public int Passes = 1;
        public string? Error;
    }

    internal static Args ParseArgs(string[] raw)
    {
        var a = new Args();
        string? parseError = OptionSet.Parse(raw, a, onUnknown: token => a.Error ??= $"unknown argument {token}.");
        a.Error ??= parseError;
        if (a.Error == null && a.Manifest == null && a.Scenes.Count == 0) a.Error = "give --manifest and/or --scenes.";
        if (a.Error == null && (a.Radius >= 0 || a.CenterSet) && a.Manifest == null) a.Error = "--center/--radius need --manifest.";
        if (a.Error == null && a.Radius >= 0 != a.CenterSet) a.Error = "--center and --radius go together.";
        return a;
    }

    private static readonly CliOptionSet<Args> OptionSet = BuildOptionSet();

    private static CliOptionSet<Args> BuildOptionSet() =>
        new CliOptionSet<Args>()
            .String("--manifest", (a, v) => a.Manifest = v, "--manifest is missing its value.")
            .String("--scenes", (a, v) => a.Scenes.AddRange(Split(v)), "--scenes is missing its value.")
            .String("--expect", (a, v) => a.Expect.AddRange(Split(v)), "--expect is missing its value.")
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
        NpcStrandHair.Disabled = true;
        int code;
        try { code = Run(ParseArgs(OS.GetCmdlineUserArgs())); }
        catch (Exception ex) { GD.PrintErr($"[NpcBake] {ex}"); code = 1; }
        GetTree().Quit(code);
    }

    private (int Markers, int Spawned)? BakeScene(string path, HashSet<string> spawnedKeys, HashSet<string> markerKeys)
    {
        var packed = ResourceLoader.Load<PackedScene>(path);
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

    private int Run(Args a)
    {
        if (a.Error != null) { GD.PrintErr($"[NpcBake] {a.Error}"); return 2; }
        if (GameLoader.ActiveRecords == null) GameLoader.BuildEnvironment();
        var scenes = new List<string>();
        if (a.Manifest != null) scenes.AddRange(ManifestScenes(File.ReadAllText(a.Manifest), Path.GetDirectoryName(Path.GetFullPath(a.Manifest))!, a.CenterX, a.CenterY, a.Radius));
        scenes.AddRange(a.Scenes);
        var results = new Dictionary<string, (int Markers, int Spawned)>();
        var spawnedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var markerKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int loadFailed = 0;
        for (int pass = 1; pass <= a.Passes; pass++)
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
        int markers = results.Values.Sum(r => r.Markers), spawned = results.Values.Sum(r => r.Spawned);

        var missing = a.Expect.Where(k => !spawnedKeys.Contains(k)).ToList();
        foreach (var k in a.Expect) GD.Print($"[NpcBake] expect {k}: marker {(markerKeys.Contains(k) ? "found" : "absent")}, puppet {(spawnedKeys.Contains(k) ? "spawned" : "not spawned")}.");
        GD.Print($"[NpcBake] SUMMARY cells={scenes.Count} loadFailed={loadFailed} markers={markers} spawned={spawned} expectMissing={missing.Count}");
        return scenes.Count == 0 || loadFailed > 0 || missing.Count > 0 ? 1 : 0;
    }
}
