using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Materials;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

internal static class NpcBakeQueue
{
    private static readonly HashSet<string> Failed = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SpawnRetryBudget SpawnRetries = new(2);
    private static readonly Queue<Node3D> PendingBakes = new();
    private static readonly ConditionalWeakTable<Node3D, object> Queued = new();
    private static string? _failedKey;
    private static bool _pumping;
    private static Func<Node3D, bool>? _pumpHandler;

    internal static int PendingCount => PendingBakes.Count;
    internal static string? LastFailedKey => _failedKey;

    internal static void ResetLastFailure() => _failedKey = null;

    internal static void Reset()
    {
        Failed.Clear();
        SpawnRetries.Clear();
    }

    internal static void ResetRetry(string baseKey) => SpawnRetries.Reset(baseKey);

    internal static bool IsQueued(Node3D marker) => Queued.TryGetValue(marker, out _);

    internal static bool NeedsBake(string npcKey, ulong seed) =>
        !NpcRigBaker.Unavailable && !Failed.Contains(npcKey) && GameLoader.TryParseKey(npcKey, out var key)
        && Path.GetFileName(key.Plugin) == key.Plugin && !NpcRigSharing.IsCurrentScene(NpcRigSharing.SeededPath(key, seed))
        && (NpcRigSharing.IsDependent(npcKey) || !NpcRigSharing.IsCurrentScene(NpcRigSharing.SharedPath(key)));

    internal static PackedScene? AcquireRigScene(RadicleKey key, string npcKey, ulong seed, ushort level, bool dynamic)
    {
        if (NpcRigSharing.IsDependent(npcKey)) NpcRigSharing.RetireShared(key);
        var packed = Load(NpcRigSharing.SharedPath(key)) ?? Load(NpcRigSharing.SeededPath(key, seed));
        if (packed == null && (dynamic || !NpcRigBaker.Unavailable && !Failed.Contains(npcKey)))
        {
            SkinScatterBake.Enabled = ProjectSettings.GetSetting("garden/skin/npc_scatter", false).AsBool();
            if (NpcRigBaker.Bake(key, npcKey, seed, level) is { } baked) packed = Load(baked);
            else
            {
                Failed.Add(npcKey);
                _failedKey = npcKey;
            }
        }
        return packed;
    }

    internal static void RetrySpawn(Node3D marker, string? failedKey, string baseKey, Func<Node3D, bool> pumpHandler)
    {
        if (!GodotObject.IsInstanceValid(marker) || !marker.IsInsideTree()) return;
        if (!SpawnRetries.TryTake(baseKey))
        {
            GD.PrintErr($"[NpcSpawn] {marker.Name}: spawn failed {SpawnRetries.Max + 1} times; giving up (see the error above).");
            return;
        }
        if (failedKey != null) Failed.Remove(failedKey);
        GD.Print($"[NpcSpawn] {marker.Name}: spawn failed; retry {SpawnRetries.Used(baseKey)} of {SpawnRetries.Max} queued.");
        Enqueue(marker, pumpHandler);
    }

    internal static void Enqueue(Node3D marker, Func<Node3D, bool> pumpHandler)
    {
        _pumpHandler = pumpHandler;
        if (Queued.TryGetValue(marker, out _)) return;
        Queued.Add(marker, new object());
        PendingBakes.Enqueue(marker);
        if (!_pumping && Engine.GetMainLoop() is SceneTree tree)
        {
            tree.ProcessFrame += PumpFrame;
            _pumping = true;
        }
    }

    internal static void Pump(Func<Node3D, bool> pumpHandler)
    {
        _pumpHandler = pumpHandler;
        PumpFrame();
    }

    private static void PumpFrame()
    {
        while (PendingBakes.TryDequeue(out var marker))
        {
            Queued.Remove(marker);
            if (_pumpHandler?.Invoke(marker) == true) break;
        }
        if (PendingBakes.Count == 0 && _pumping && Engine.GetMainLoop() is SceneTree tree)
        {
            tree.ProcessFrame -= PumpFrame;
            _pumping = false;
        }
    }

    private static PackedScene? Load(string path) => NpcRigSharing.IsCurrentScene(path) ? GD.Load<PackedScene>(path) : null;
}

public sealed class SpawnRetryBudget(int max)
{
    private readonly Dictionary<string, int> _used = new(StringComparer.OrdinalIgnoreCase);

    public int Max { get; } = max;

    public bool TryTake(string key)
    {
        _used.TryGetValue(key, out var used);
        if (used >= Max) return false;
        _used[key] = used + 1;
        return true;
    }

    public int Used(string key) => _used.GetValueOrDefault(key);

    public void Reset(string key) => _used.Remove(key);

    public void Clear() => _used.Clear();
}

internal static class NpcRigBaker
{
    internal static bool Unavailable { get; private set; }

    internal static void Reset() => Unavailable = false;

    private static string? MarkUnavailable(string reason)
    {
        if (!Unavailable) GD.Print($"[NpcSpawn] cannot build NPC rigs: {reason}. Markers that have no baked scene stay inert.");
        Unavailable = true;
        return null;
    }

    internal static string? Bake(RadicleKey key, string npcKey, ulong seed, ushort level)
    {
        var fo4 = ToolPaths.Fallout4Root();
        if (fo4 == null) return MarkUnavailable("the Fallout 4 install was not found");
        string dataDir = Path.Combine(fo4, "Data");

        Radicle.Interop.RadicleEnvironment env;
        Radicle.Interop.Record record;
        Radicle.Interop.NpcVisual visual;
        string scenePath;
        try
        {
            env = GameLoader.Records.Environment;
            if (env.Winner(key) is not { } foundRecord)
            {
                GD.PrintErr($"[NpcSpawn] {key}: no winning NPC_ record in the load order; no puppet.");
                return null;
            }
            record = foundRecord;
            visual = env.NpcVisual(record, level, seed);
            bool shared = NpcRigSharing.IsShared(npcKey, visual, probe => env.NpcVisual(record, level, probe));
            scenePath = shared ? NpcRigSharing.SharedPath(key) : NpcRigSharing.SeededPath(key, seed);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[NpcSpawn] {key}: {ex.GetType().Name}: {ex.Message}; no puppet.");
            return null;
        }

        if (visual.SkeletonHkxEntry is not { } skeletonEntry || !ActorRigAssembly.IsSafeEntry(skeletonEntry))
        {
            GD.Print($"[NpcSpawn] {key}: stub, Radicle returned no usable skeleton for race {visual.RaceEditorId ?? "?"}; no puppet.");
            foreach (var stub in visual.Stubs) GD.Print($"[NpcSpawn] {key}: stub, {stub}");
            return null;
        }

        string temp = Path.Combine(Path.GetTempPath(), "OCNpcRig_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            GameLoader.EnsureAssetRoots(dataDir);
            var entries = NpcHeadParts.ResolveEntries(
                env,
                record,
                visual,
                level,
                seed,
                entry => TextureService.FindNifData(entry) != null || TextureService.ResolveNif(entry) != null,
                unsafeEntry => GD.PrintErr($"[NpcSpawn] {key}: mesh entry '{unsafeEntry}' is not a relative archive path; skipped."));
            if (entries.Count == 0)
            {
                GD.Print($"[NpcSpawn] {key}: stub, no body parts from Radicle for race {visual.RaceEditorId ?? "?"}; no puppet.");
                foreach (var stub in visual.Stubs) GD.Print($"[NpcSpawn] {key}: stub, {stub}");
                return null;
            }
            var tint = visual.SkinTint is { Length: >= 3 } skinTint ? skinTint : null;
            Radicle.Interop.NpcFaceGen? decodedFaceGen = null;
            try { decodedFaceGen = env.NpcFaceGen(record, level, seed); }
            catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException)
            {
                GD.Print($"[NpcSpawn] {key}: FaceGen decode fallback ({ex.Message})");
            }
            var hairTint = NpcHeadParts.HairTintFromColorForm(decodedFaceGen?.HairColor);
            var faceGenData = OpenCommonwealth.Services.Hkx.ActorFaceGenData.FromNpcFaceGen(decodedFaceGen);
            var rig = ActorRigAssembly.Build($"Npc_{key.LocalId:X8}", skeletonEntry, ActorRigAssembly.SkeletonScenePath(skeletonEntry),
                entries, tint, dataDir, temp, TextureService.ResolveNif, hairTint, faceGenData);
            if (rig == null) { GD.PrintErr($"[NpcSpawn] {key}: no skinned meshes came out of {entries.Count} part(s); no puppet."); return null; }

            var clips = NpcIdle.ResolveClips(NpcClipSet.FromVisual(visual), skeletonEntry, dataDir, temp, visual.Female);
            NpcIdle.Ensure(clips, skeletonEntry, dataDir, temp);
            rig.Root.SetMeta(NpcPuppetMeta.IdleMeta, clips.Idle ?? "");
            rig.Root.SetMeta(NpcPuppetMeta.ClipsMeta, clips.Serialize());
            rig.Root.SetMeta(NpcPuppetMeta.SkeletonMeta, skeletonEntry);
            rig.Root.SetMeta(NpcPuppetMeta.StubsMeta, string.Join('\n', visual.Stubs));
            var scene = new PackedScene();
            var err = scene.Pack(rig.Root);
            rig.Root.Free();
            if (err != Error.Ok) { GD.PrintErr($"[NpcSpawn] {key}: pack failed: {err}"); return null; }
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(scenePath.GetBaseDir()));
            NpcRigSharing.InvalidateScene(scenePath);
            err = ResourceSaver.Save(scene, scenePath, ResourceSaver.SaverFlags.Compress);
            if (err != Error.Ok) { GD.PrintErr($"[NpcSpawn] {key}: save failed: {err}"); return null; }
            ResourceLoader.Load<PackedScene>(scenePath, "", ResourceLoader.CacheMode.Replace);
            NpcRigSharing.StampScene(scenePath);
            if (scenePath == NpcRigSharing.SharedPath(key)) NpcRigSharing.RetireSeeded(key);
            else NpcRigSharing.RetireShared(key);
            GD.Print($"[NpcSpawn] Baked {scenePath} ({rig.Skinned} skinned meshes, race {visual.RaceEditorId ?? "?"}, female {visual.Female}).");
            return scenePath;
        }
        finally
        {
            try { Directory.Delete(temp, true); }
            catch (Exception ex) { GD.Print($"[NpcSpawn] {key}: temp folder {temp} was not removed ({ex.Message})."); }
        }
    }
}
