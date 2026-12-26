using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System;
using Godot;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services;
using NpcVisual = Radicle.Interop.NpcVisual;
using RadicleKey = Radicle.Interop.FormKey;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public static class NpcRigSharing
{
    public const int ProbeSeeds = 32;
    public const string CacheFolder = "npc12";
    private static readonly object DependentGate = new();
    private static readonly HashSet<string> Dependent = new(StringComparer.OrdinalIgnoreCase);
    private static readonly VerifiedScenePathCache VerifiedScenes = new();
    private static readonly NpcSeededSceneIndex SeededIndex = new();
    private static string? _cleanedLegacyDir;
    private static readonly System.Text.RegularExpressions.Regex NamedScene = new(@"^[0-9A-F]{8}_.+\.tscn$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    internal const string SceneStamp = OpenCommonwealth.Services.GameDataConversion.ConvertCacheProbe.NpcSceneStamp;
    internal static string SceneStampPath(string absoluteScenePath) => absoluteScenePath + ".eye_stamp";
    internal static bool IsCurrentStamp(string path)
    {
        try { return File.Exists(path) && File.ReadAllText(path) == SceneStamp; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
    internal static bool IsCurrentScene(string path)
    {
        if (VerifiedScenes.Contains(path)) return true;
        if (!ResourceLoader.Exists(path) || !IsCurrentStamp(SceneStampPath(ProjectSettings.GlobalizePath(path))))
            return false;
        VerifiedScenes.MarkVerified(path);
        return true;
    }
    internal static bool HasAnySceneFor(RadicleKey key) =>
        ResourceLoader.Exists(SharedPath(key)) || ResourceLoader.Exists(SeededPath(key, 0));
    internal static void InvalidateScene(string path)
    {
        VerifiedScenes.Invalidate(path);
        File.Delete(SceneStampPath(ProjectSettings.GlobalizePath(path)));
    }
    internal static void MarkUnsaved(string path) => VerifiedScenes.MarkVerified(path);
    internal static void StampScene(string path)
    {
        string abs = ProjectSettings.GlobalizePath(path);
        File.WriteAllText(SceneStampPath(abs), SceneStamp);
        VerifiedScenes.MarkVerified(path);
        SeededIndex.TrackFile(abs);
    }

    public static string Stem(RadicleKey key) => $"{key.LocalId:X8}_{key.Plugin.ToLowerInvariant()}";

    public static string SharedPath(RadicleKey key) => AssetCachePaths.Resolve($"{CacheFolder}/{Stem(key)}_shared.tscn");

    public static string SeededPath(RadicleKey key, ulong seed) => AssetCachePaths.Resolve($"{CacheFolder}/{Stem(key)}_{seed:X16}.tscn");

    public static string? DressedPath(RadicleKey key, string outfit, ulong seed) =>
        GameLoader.TryParseKey(outfit, out var clothes) && Path.GetFileName(clothes.Plugin) == clothes.Plugin
            ? AssetCachePaths.Resolve($"{CacheFolder}/{Stem(key)}_o{Stem(clothes)}_{seed:X16}.tscn")
            : null;

    internal static string? CurrentPath(RadicleKey key, string npcKey, ulong seed, string? outfit)
    {
        if (outfit != null)
            return DressedPath(key, outfit, seed) is { } dressed && IsCurrentScene(dressed) ? dressed : null;
        if (!IsDependent(npcKey) && IsCurrentScene(SharedPath(key))) return SharedPath(key);
        var seeded = SeededPath(key, seed);
        return IsCurrentScene(seeded) ? seeded : null;
    }

    public static string LegacyPath(RadicleKey key) => AssetCachePaths.Resolve($"{CacheFolder}/{Stem(key)}.tscn");

    public static void Reset()
    {
        lock (DependentGate) Dependent.Clear();
        VerifiedScenes.Clear();
        SeededIndex.Clear();
        _cleanedLegacyDir = null;
    }

    public static bool IsDependent(string baseKey)
    {
        lock (DependentGate) return Dependent.Contains(baseKey);
    }

    public static bool IsShared(string baseKey, NpcVisual first, Func<ulong, NpcVisual> decode)
    {
        if (IsDependent(baseKey)) return false;
        if (first.SeedDependent)
        {
            lock (DependentGate) Dependent.Add(baseKey);
            return false;
        }
        for (int i = 1; i <= ProbeSeeds; i++)
        {
            var probe = decode(ProbeSeed(i));
            if (probe.SeedDependent || !SameVisual(first, probe))
            {
                lock (DependentGate) Dependent.Add(baseKey);
                return false;
            }
        }
        return true;
    }

    public static ulong ProbeSeed(int index)
    {
        ulong z = (ulong)index * 0x9E3779B97F4A7C15UL + 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public static bool SameVisual(NpcVisual a, NpcVisual b) =>
        a.Npc == b.Npc && a.Race == b.Race && a.RaceEditorId == b.RaceEditorId && a.Female == b.Female
        && SameTint(a.SkinTint, b.SkinTint) && a.SkeletonHkxEntry == b.SkeletonHkxEntry && a.IdleClipEntry == b.IdleClipEntry
        && a.Parts.SequenceEqual(b.Parts) && a.Stubs.SequenceEqual(b.Stubs);

    private static bool SameTint(float[]? a, float[]? b) => a == null ? b == null : b != null && a.SequenceEqual(b);

    public static int CleanLegacy()
    {
        var dir = ProjectSettings.GlobalizePath(AssetCachePaths.Resolve(CacheFolder));
        if (!CellRegistrationCachePolicy.ShouldScanLegacyDirectory(_cleanedLegacyDir, dir)) return 0;
        _cleanedLegacyDir = dir;
        int removed = 0;
        foreach (var file in SceneFiles("*.tscn"))
        {
            string name = Path.GetFileName(file);
            bool legacy = NamedScene.IsMatch(name) && !name.EndsWith("_shared.tscn", StringComparison.OrdinalIgnoreCase) && !NpcSeededSceneIndex.IsSeededFileName(name);
            if (legacy && TryDelete(file)) removed++;
        }
        return removed;
    }

    public static int RetireSeeded(RadicleKey key)
    {
        string stem = Stem(key);
        var dir = ProjectSettings.GlobalizePath(AssetCachePaths.Resolve(CacheFolder));
        string[]? candidates = SeededIndex.TakeForStem(dir, stem);
        if (candidates == null || candidates.Length == 0) return 0;
        int removed = 0;
        foreach (var file in candidates)
        {
            if (TryDelete(file)) removed++;
            else SeededIndex.TrackFile(file);
        }
        return removed;
    }

    public static bool TryExtractSeededStem(string fileName, out string stem) =>
        NpcSeededSceneIndex.TryExtractSeededStem(fileName, out stem);

    public static bool RetireShared(RadicleKey key) => CacheFileExists(SharedPath(key)) && TryDelete(ProjectSettings.GlobalizePath(SharedPath(key)));

    private static bool CacheFileExists(string path) => File.Exists(ProjectSettings.GlobalizePath(path));

    private static string[] SceneFiles(string pattern)
    {
        var dir = ProjectSettings.GlobalizePath(AssetCachePaths.Resolve(CacheFolder));
        return Directory.Exists(dir) ? Directory.GetFiles(dir, pattern) : Array.Empty<string>();
    }

    private static bool TryDelete(string file)
    {
        try
        {
            VerifiedScenes.InvalidateByFileName(Path.GetFileName(file));
            File.Delete(file);
            File.Delete(SceneStampPath(file));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GD.PrintErr($"[NpcSpawn] could not delete the stale NPC scene {file}: {ex.Message}");
            return false;
        }
    }
}

public sealed record ActorRig(Node3D Root, byte[] SkeletonFile, int Skinned, IReadOnlyList<string> Built);

public static class ActorRigAssembly
{
    public const string HumanSkeletonEntry = OpenCommonwealth.Services.GameDataConversion.AnimationBakerWavePlan.HumanSkeletonEntry;
    public const string HumanSkeletonScene = OpenCommonwealth.Services.GameDataConversion.AnimationBakerWavePlan.HumanSkeletonScene;

    public static bool IsSafeEntry(string entry) => NpcHeadParts.IsSafeEntry(entry);

    public static string SkeletonScenePath(string skeletonEntry, Func<string, string>? resolve = null)
    {
        resolve ??= AssetCachePaths.Resolve;
        return resolve(OpenCommonwealth.Services.GameDataConversion.AnimationBakerWavePlan.SkeletonScenePath(skeletonEntry));
    }

    [ThreadStatic]
    internal static bool DeferNeckSeamWeld;

    private static readonly object SkeletonBytesGate = new();
    private static int _skeletonBytesSession = -1;
    private static readonly ConcurrentDictionary<string, byte[]> SkeletonBytesCache = new(StringComparer.OrdinalIgnoreCase);

    internal static void ClearSkeletonBytesCache() => SkeletonBytesCache.Clear();

    private static byte[] ReadSkeletonBytesCached(string skeletonEntry)
    {
        int session = GameLoader.SessionId;
        if (session != _skeletonBytesSession)
        {
            lock (SkeletonBytesGate)
            {
                if (session != _skeletonBytesSession)
                {
                    SkeletonBytesCache.Clear();
                    _skeletonBytesSession = session;
                }
            }
        }
        return SkeletonBytesCache.GetOrAdd(skeletonEntry, Ba2ExtractorService.ReadEntry);
    }

    public static ActorRig? Build(string name, string skeletonEntry, string skeletonScenePath, IReadOnlyList<string> meshEntries,
        float[]? skinTint, string dataDir, string temp, Func<string, string?> findMesh, float[]? hairTint = null, ActorFaceGenData? faceGen = null)
    {
        var skeletonBytes = ReadSkeletonBytesCached(skeletonEntry);
        if (!ResourceLoader.Exists(skeletonScenePath))
        {
            var skel = PlainRigBuilder.Skeleton(RadicleHkxPlain.Skeleton(skeletonBytes));
            using var skelScene = new PackedScene();
            skelScene.Pack(skel);
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(skeletonScenePath.GetBaseDir()));
            ResourceSaver.Save(skelScene, skeletonScenePath, ResourceSaver.SaverFlags.Compress);
            skel.Free();
            GD.Print($"[ActorRig] Built {skeletonScenePath}.");
        }

        var root = new Node3D { Name = name };
        string outRes = skeletonScenePath.GetBaseDir();
        int skinned = 0;
        var built = new List<string>();
        try
        {
            using var skeletonScene = GD.Load<PackedScene>(skeletonScenePath);
            var skeleton = skeletonScene.Instantiate<Skeleton3D>();
            root.AddChild(skeleton);
            skeleton.Owner = root;
            foreach (var entry in meshEntries)
            {
                if (findMesh(entry) is not { } nif) { GD.Print($"[ActorRig] {entry} is not in the archives; skipped."); continue; }
                int before = skinned;
                foreach (var mesh in NifSkinConverter.ConvertNif(nif, outRes, ProjectSettings.GlobalizePath(outRes), withSkin: true, dataRoot: dataDir, skinTint: skinTint, hairTint: hairTint, faceGen: faceGen, meshEntry: entry))
                {
                    if (mesh.Skin == null) { mesh.Free(); continue; }
                    skeleton.AddChild(mesh);
                    mesh.Owner = root;
                    mesh.Skeleton = new NodePath("..");
                    skinned++;
                }
                if (skinned > before) built.Add(entry);
            }
            AddMissingSkinBones(skeleton);
            if (!DeferNeckSeamWeld)
            {
                try { WeldNeckSeam(skeleton); }
                catch (Exception ex) { GD.PushWarning($"[ActorRig] Neck seam weld skipped: {ex.GetType().Name}: {ex.Message}"); }
            }
        }
        catch
        {
            root.Free();
            throw;
        }
        if (skinned == 0) { root.Free(); return null; }
        return new ActorRig(root, skeletonBytes, skinned, built);
    }

    internal static void WeldRigNeckSeam(Node3D root)
    {
        for (int i = 0, count = root.GetChildCount(); i < count; i++)
        {
            if (root.GetChild(i) is not Skeleton3D skeleton) continue;
            try { WeldNeckSeam(skeleton); }
            catch (Exception ex) { GD.PushWarning($"[ActorRig] Neck seam weld skipped: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    public static int AddMissingSkinBones(Skeleton3D skeleton)
    {
        int bodyBones = skeleton.GetBoneCount();
        var added = 0;
        int childCount = skeleton.GetChildCount();
        for (int c = 0; c < childCount; c++)
        {
            if (skeleton.GetChild(c) is not MeshInstance3D { Skin: { } skin }) continue;
            for (int i = 0; i < skin.GetBindCount(); i++)
            {
                string bone = skin.GetBindName(i);
                if (string.IsNullOrEmpty(bone) || skeleton.FindBone(bone) >= 0) continue;
                int ignoreCase = OpenCommonwealth.Services.Hkx.SkeletonBoneLookup.FindBoneIgnoreCase(skeleton, bone);
                if (ignoreCase >= 0)
                {
                    skin.SetBindName(i, skeleton.GetBoneName(ignoreCase));
                    continue;
                }
                var rest = skin.GetBindPose(i).AffineInverse();
                int parent = 0;
                double best = double.MaxValue;
                for (int b = 0; b < bodyBones; b++)
                {
                    double d = skeleton.GetBoneGlobalRest(b).Origin.DistanceSquaredTo(rest.Origin);
                    if (d < best) { best = d; parent = b; }
                }
                int index = skeleton.GetBoneCount();
                skeleton.AddBone(bone);
                skeleton.SetBoneParent(index, parent);
                skeleton.SetBoneRest(index, skeleton.GetBoneGlobalRest(parent).AffineInverse() * rest);
                skeleton.SetBonePose(index, skeleton.GetBoneRest(index));
                added++;
            }
        }
        return added;
    }

    private static void WeldNeckSeam(Skeleton3D skeleton)
    {
        if (!TryCollectSeamCandidates(skeleton, out var candidates)) return;

        var entries = new List<(MeshInstance3D Instance, ArrayMesh Mesh, int Surface, SeamSurfaceData Data, Godot.Collections.Array Arrays)>();
        var surfaces = new List<SeamSurfaceData>();
        try
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                var (instance, mesh, isHead) = candidates[i];
                CollectSeamSurfaces(instance, mesh, isHead, entries, surfaces);
            }
            if (surfaces.Count < 2 || NeckSeamWelder.WeldSeamNormals(surfaces) == 0) return;
            RebuildWeldedMeshes(entries);
        }
        finally
        {
            for (int i = 0; i < entries.Count; i++)
                entries[i].Arrays.Dispose();
        }
    }

    private static bool TryCollectSeamCandidates(
        Skeleton3D skeleton,
        out List<(MeshInstance3D Instance, ArrayMesh Mesh, bool IsHead)> candidates)
    {
        candidates = new List<(MeshInstance3D, ArrayMesh, bool)>();
        var bodyCandidates = new List<(MeshInstance3D Instance, ArrayMesh Mesh)>();
        bool hasHeadBounds = false;
        bool allHeadsBounded = true;
        Aabb headBounds = default;
        int childCount = skeleton.GetChildCount();
        for (int c = 0; c < childCount; c++)
        {
            if (skeleton.GetChild(c) is not MeshInstance3D { Mesh: ArrayMesh mesh } instance) continue;
            string shapeName = instance.Name.ToString();
            if (NeckSeamWelder.IsHeadSkinShape(shapeName))
            {
                candidates.Add((instance, mesh, true));
                var aabb = mesh.GetAabb();
                if (aabb.Size != Vector3.Zero)
                {
                    headBounds = hasHeadBounds ? headBounds.Merge(aabb) : aabb;
                    hasHeadBounds = true;
                }
                else allHeadsBounded = false;
            }
            else if (NeckSeamWelder.IsBodySkinShape(shapeName))
            {
                bodyCandidates.Add((instance, mesh));
            }
        }
        if (candidates.Count == 0 || bodyCandidates.Count == 0) return false;
        bool cullByHeadBounds = hasHeadBounds && allHeadsBounded;
        Aabb expandedHead = cullByHeadBounds
            ? headBounds.Grow(NeckSeamWelder.DefaultHeadBoundsCullMarginMeters)
            : default;
        int addedBodies = 0;
        for (int i = 0; i < bodyCandidates.Count; i++)
        {
            var (instance, mesh) = bodyCandidates[i];
            if (cullByHeadBounds)
            {
                var bodyAabb = mesh.GetAabb();
                if (bodyAabb.Size != Vector3.Zero && !BoundsOverlapInclusive(expandedHead, bodyAabb)) continue;
            }
            candidates.Add((instance, mesh, false));
            addedBodies++;
        }
        return addedBodies > 0;
    }

    private static bool BoundsOverlapInclusive(Aabb a, Aabb b) =>
        a.Position.X <= b.End.X && a.End.X >= b.Position.X &&
        a.Position.Y <= b.End.Y && a.End.Y >= b.Position.Y &&
        a.Position.Z <= b.End.Z && a.End.Z >= b.Position.Z;

    private static void CollectSeamSurfaces(
        MeshInstance3D instance,
        ArrayMesh mesh,
        bool isHead,
        List<(MeshInstance3D Instance, ArrayMesh Mesh, int Surface, SeamSurfaceData Data, Godot.Collections.Array Arrays)> entries,
        List<SeamSurfaceData> surfaces)
    {
        int surfaceCount = mesh.GetSurfaceCount();
        for (int s = 0; s < surfaceCount; s++)
        {
            var arrays = mesh.SurfaceGetArrays(s);
            bool retained = false;
            try
            {
                if (arrays.Count <= (int)Mesh.ArrayType.Normal) continue;
                var posVar = arrays[(int)Mesh.ArrayType.Vertex];
                var normVar = arrays[(int)Mesh.ArrayType.Normal];
                try
                {
                    if (posVar.VariantType == Variant.Type.Nil || normVar.VariantType == Variant.Type.Nil) continue;
                    var gPos = posVar.AsVector3Array();
                    var gNorm = normVar.AsVector3Array();
                    if (gPos.Length == 0 || gPos.Length != gNorm.Length) continue;
                    var pos = new System.Numerics.Vector3[gPos.Length];
                    var norm = new System.Numerics.Vector3[gNorm.Length];
                    for (int i = 0; i < gPos.Length; i++)
                    {
                        pos[i] = new System.Numerics.Vector3((float)gPos[i].X, (float)gPos[i].Y, (float)gPos[i].Z);
                        norm[i] = new System.Numerics.Vector3((float)gNorm[i].X, (float)gNorm[i].Y, (float)gNorm[i].Z);
                    }
                    float[]? tan = ReadSurfaceTangents(arrays);
                    var data = new SeamSurfaceData(pos, norm, tan, isHead);
                    entries.Add((instance, mesh, s, data, arrays));
                    surfaces.Add(data);
                    retained = true;
                }
                finally
                {
                    normVar.Dispose();
                    posVar.Dispose();
                }
            }
            finally
            {
                if (!retained) arrays.Dispose();
            }
        }
    }

    private static float[]? ReadSurfaceTangents(Godot.Collections.Array arrays)
    {
        if (arrays.Count <= (int)Mesh.ArrayType.Tangent) return null;
        var tanVar = arrays[(int)Mesh.ArrayType.Tangent];
        try { return tanVar.VariantType != Variant.Type.Nil ? tanVar.AsFloat32Array() : null; }
        finally { tanVar.Dispose(); }
    }

    private static void RebuildWeldedMeshes(
        List<(MeshInstance3D Instance, ArrayMesh Mesh, int Surface, SeamSurfaceData Data, Godot.Collections.Array Arrays)> entries)
    {
        var byInstance = new Dictionary<MeshInstance3D, Dictionary<int, (SeamSurfaceData Data, Godot.Collections.Array Arrays)>>();
        foreach (var entry in entries)
        {
            if (!entry.Data.Modified) continue;
            if (!byInstance.TryGetValue(entry.Instance, out var map))
                byInstance[entry.Instance] = map = new Dictionary<int, (SeamSurfaceData, Godot.Collections.Array)>();
            map[entry.Surface] = (entry.Data, entry.Arrays);
        }
        foreach (var (instance, modifiedSurfaces) in byInstance)
        {
            if (instance.Mesh is not ArrayMesh oldMesh) continue;
            instance.Mesh = RebuildWeldedMesh(oldMesh, modifiedSurfaces);
        }
    }

    private static ArrayMesh RebuildWeldedMesh(ArrayMesh oldMesh, Dictionary<int, (SeamSurfaceData Data, Godot.Collections.Array Arrays)> modifiedSurfaces)
    {
        var rebuilt = new ArrayMesh
        {
            CustomAabb = oldMesh.CustomAabb,
            BlendShapeMode = oldMesh.BlendShapeMode,
        };
        int blendShapeCount = oldMesh.GetBlendShapeCount();
        for (int b = 0; b < blendShapeCount; b++)
            rebuilt.AddBlendShape(oldMesh.GetBlendShapeName(b));
        int surfaceCount = oldMesh.GetSurfaceCount();
        for (int s = 0; s < surfaceCount; s++)
            CopyWeldedSurface(oldMesh, rebuilt, s, blendShapeCount, modifiedSurfaces);
        CopyShadowMeta(oldMesh, rebuilt);
        return rebuilt;
    }

    private static void CopyWeldedSurface(
        ArrayMesh oldMesh,
        ArrayMesh rebuilt,
        int surface,
        int blendShapeCount,
        Dictionary<int, (SeamSurfaceData Data, Godot.Collections.Array Arrays)> modifiedSurfaces)
    {
        bool hasMod = modifiedSurfaces.TryGetValue(surface, out var mod);
        var arrays = hasMod ? mod.Arrays : oldMesh.SurfaceGetArrays(surface);
        var blendArrays = blendShapeCount > 0 ? oldMesh.SurfaceGetBlendShapeArrays(surface) : null;
        try
        {
            if (hasMod)
            {
                var data = mod.Data;
                var gNorm = new Vector3[data.Normals.Length];
                for (int i = 0; i < data.Normals.Length; i++)
                    gNorm[i] = new Vector3(data.Normals[i].X, data.Normals[i].Y, data.Normals[i].Z);
                arrays[(int)Mesh.ArrayType.Normal] = gNorm;
                if (data.Tangents is not null) arrays[(int)Mesh.ArrayType.Tangent] = data.Tangents;
            }
            rebuilt.AddSurfaceFromArrays(
                oldMesh.SurfaceGetPrimitiveType(surface),
                arrays,
                blendArrays,
                null,
                oldMesh.SurfaceGetFormat(surface));
            rebuilt.SurfaceSetName(surface, oldMesh.SurfaceGetName(surface));
            if (oldMesh.SurfaceGetMaterial(surface) is { } mat) rebuilt.SurfaceSetMaterial(surface, mat);
        }
        finally
        {
            if (!hasMod) arrays.Dispose();
        }
    }

    private static void CopyShadowMeta(ArrayMesh oldMesh, ArrayMesh rebuilt)
    {
        string key = OpenCommonwealth.Services.Materials.ShadowCasting.MeshMetaKey;
        if (!oldMesh.HasMeta(key)) return;
        var shadowMeta = oldMesh.GetMeta(key);
        try { rebuilt.SetMeta(key, shadowMeta); }
        finally { shadowMeta.Dispose(); }
    }
}

public static class PlainRigBuilder
{
    public const string SkeletonNodeName = "Skeleton3D";
    public const string AuthoredSpeedMeta = "authored_speed";
    public const string AuthoredTurnRateMeta = "authored_turn_rate";
    public const string RootMotionMeta = "root_motion_deltas";
    public const float MinAuthoredSpeed = 0.2f;

    public static Skeleton3D Skeleton(PlainSkeleton plain)
    {
        ArgumentNullException.ThrowIfNull(plain);
        var resolved = plain.ResolveBones();
        var skeleton = new Skeleton3D { Name = SkeletonNodeName };
        for (int i = 0; i < resolved.Length; i++)
        {
            var entry = resolved[i];
            int bone = skeleton.AddBone(entry.Name);
            if (entry.Parent >= 0) skeleton.SetBoneParent(bone, entry.Parent);
            skeleton.SetBoneRest(bone, entry.RestTransform);
            skeleton.SetBonePosePosition(bone, entry.Rest.Translation);
            skeleton.SetBonePoseRotation(bone, entry.Rest.Rotation);
            skeleton.SetBonePoseScale(bone, entry.Rest.Scale);
        }
        return skeleton;
    }

    /* Constraint: events go in the same "behavior_events" meta NpcAnimationEvents.Wire reads for converted clips. */
    public static Animation Clip(PlainClip clip, string[] boneNames)
    {
        if (clip.KeyCount < 1 || !float.IsFinite(clip.Length) || clip.Length < 0f)
            throw new InvalidDataException("Plain clip has no keys or an invalid length.");
        var animation = new Animation { Length = clip.Length > 0f ? clip.Length : 1f };
        double spacing = clip.KeyCount > 1 ? clip.Length / (clip.KeyCount - 1) : 0.0;
        if (spacing > 0.0) animation.Step = (float)spacing;
        foreach (var track in clip.Tracks)
        {
            if (track.Bone < 0 || track.Bone >= boneNames.Length)
                throw new InvalidDataException($"Plain clip track binds bone {track.Bone} of {boneNames.Length}.");
            if (track.Translations.Length != clip.KeyCount || track.Rotations.Length != clip.KeyCount || track.Scales.Length != clip.KeyCount)
                throw new InvalidDataException($"Plain clip track for bone {boneNames[track.Bone]} does not have {clip.KeyCount} keys.");
            var path = $"{SkeletonNodeName}:{boneNames[track.Bone]}";
            int position = animation.AddTrack(Animation.TrackType.Position3D);
            int rotation = animation.AddTrack(Animation.TrackType.Rotation3D);
            int scale = animation.AddTrack(Animation.TrackType.Scale3D);
            animation.TrackSetPath(position, path);
            animation.TrackSetPath(rotation, path);
            animation.TrackSetPath(scale, path);
            for (int key = 0; key < clip.KeyCount; key++)
            {
                double time = key * spacing;
                animation.PositionTrackInsertKey(position, time, track.Translations[key]);
                animation.RotationTrackInsertKey(rotation, time, track.Rotations[key]);
                animation.ScaleTrackInsertKey(scale, time, track.Scales[key]);
            }
        }

        var events = new Godot.Collections.Array<Godot.Collections.Dictionary>();
        foreach (var plain in clip.Events)
        {
            if (!float.IsFinite(plain.Time) || plain.Time < 0f || plain.Time > animation.Length)
                throw new InvalidDataException("Plain clip event time is outside the clip.");
            events.Add(new Godot.Collections.Dictionary { ["time"] = plain.Time, ["name"] = plain.Name });
        }
        animation.SetMeta(NpcAnimationEvents.EventsMeta, events);
        if (clip.RootMotion.Available)
        {
            animation.SetMeta(AuthoredSpeedMeta, clip.RootMotion.MeanPlanarSpeed);
            animation.SetMeta(AuthoredTurnRateMeta, clip.RootMotion.MeanTurnRate);
            animation.SetMeta(RootMotionMeta, RootMotionMetaData.FromDeltas(clip.RootMotion.Deltas, clip.Length));
        }
        return animation;
    }

    public static float? AuthoredTurnRate(Animation? clip)
    {
        if (clip == null || !GodotObject.IsInstanceValid(clip) || !clip.HasMeta(AuthoredTurnRateMeta)) return null;
        using var meta = clip.GetMeta(AuthoredTurnRateMeta);
        float rate = meta.AsSingle();
        return float.IsFinite(rate) ? rate : null;
    }

    public static float? AuthoredSpeed(Animation? clip)
    {
        if (clip == null || !GodotObject.IsInstanceValid(clip) || !clip.HasMeta(AuthoredSpeedMeta)) return null;
        using var meta = clip.GetMeta(AuthoredSpeedMeta);
        float speed = meta.AsSingle();
        return float.IsFinite(speed) && speed >= MinAuthoredSpeed ? speed : null;
    }
}

/* Constraint: every value is already in engine axes and metres, as Radicle's plain HKX calls return it; nothing here converts. */
public readonly record struct PlainPose(Vector3 Translation, Quaternion Rotation, Vector3 Scale);

public readonly record struct PlainSkeletonBone(string Name, int Parent, PlainPose Rest, Transform3D RestTransform);

public sealed record PlainSkeleton(string[] BoneNames, int[] Parents, PlainPose[] Rest)
{
    public PlainSkeletonBone[] ResolveBones()
    {
        int count = BoneNames.Length;
        if (Parents.Length != count || Rest.Length != count)
            throw new InvalidDataException($"Plain skeleton has {count} bones but {Parents.Length} parents and {Rest.Length} rest poses.");
        var result = new PlainSkeletonBone[count];
        for (int i = 0; i < count; i++)
        {
            var rest = Rest[i];
            int parent = Parents[i] >= 0 && Parents[i] < i ? Parents[i] : -1;
            var restTransform = new Transform3D(new Basis(rest.Rotation).Scaled(rest.Scale), rest.Translation);
            result[i] = new PlainSkeletonBone(BoneNames[i], parent, rest, restTransform);
        }
        return result;
    }
}

public sealed record PlainTrack(int Bone, Vector3[] Translations, Quaternion[] Rotations, Vector3[] Scales);

public sealed record PlainEvent(float Time, string Name);

public sealed record PlainRootMotion(bool Available, float MeanPlanarSpeed, float MeanTurnRate, Vector4[] Deltas);

public sealed record PlainClip(float Length, float Rate, bool Loop, int KeyCount, PlainTrack[] Tracks, PlainEvent[] Events, PlainRootMotion RootMotion);

public sealed record PlainClipRole(string Role, string Entry, bool Loop, float PlaybackSpeed);

public static class PlainRigExport
{
    public const string DefaultSkeletonSceneName = "Fallout4Skeleton";
    private static readonly string[] PathMarkers = ["/meshes/", "/actors/", "/textures/", "/animations/"];

    public static string EnsureDirectory(string resPath)
    {
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(resPath));
        return resPath;
    }

    public static string PreserveFallout4Path(string sourceFilePath, string targetResFolder, string targetExtension)
    {
        string normSource = sourceFilePath.Replace('\\', '/');
        if (Array.IndexOf(normSource.Split('/'), "..") >= 0) throw new InvalidDataException($"'{sourceFilePath}' has a parent segment and would leave '{targetResFolder}'");
        string relative = normSource;
        string lowerSource = normSource.ToLowerInvariant();
        int idx = -1;
        foreach (var marker in PathMarkers)
        {
            if (lowerSource.StartsWith(marker.TrimStart('/'), StringComparison.Ordinal)) { idx = 0; break; }
            idx = lowerSource.IndexOf(marker, StringComparison.Ordinal);
            if (idx != -1) { relative = normSource.Substring(idx + 1); break; }
        }
        if (idx == -1 && Path.IsPathRooted(normSource)) relative = Path.GetFileName(normSource);

        string relativeDir = Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? "";
        string relativeFileName = Path.GetFileNameWithoutExtension(relative) + targetExtension;
        string subPath = string.IsNullOrEmpty(relativeDir) ? relativeFileName : $"{relativeDir.TrimEnd('/')}/{relativeFileName}";
        subPath = CachePathCase.Spell(subPath);
        string fullRes = (targetResFolder.EndsWith('/') ? $"{targetResFolder}{subPath}" : $"{targetResFolder}/{subPath}").Replace('\\', '/');
        if (!PathContainment.IsInside(ProjectSettings.GlobalizePath(targetResFolder), ProjectSettings.GlobalizePath(fullRes)))
            throw new InvalidDataException($"'{sourceFilePath}' resolves outside '{targetResFolder}'");
        int lastSlash = fullRes.LastIndexOf('/');
        EnsureDirectory(lastSlash != -1 ? fullRes.Substring(0, lastSlash) : fullRes);
        return fullRes;
    }

    public static string SaveResource(Resource resource, string targetResPath)
    {
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(targetResPath.GetBaseDir()));
        var err = ResourceSaver.Save(resource, targetResPath, ResourceSaver.SaverFlags.Compress);
        if (err != Error.Ok) throw new IOException($"Failed to save {targetResPath}: {err}");
        return targetResPath;
    }

    public static string SaveLibrary(Animation animation, string name, string targetResPath)
    {
        using var library = new AnimationLibrary();
        library.AddAnimation(name, animation);
        return SaveResource(library, targetResPath);
    }

    public static string SaveSkeletonScene(PlainSkeleton plain, string targetResPath)
    {
        var rootNode = new Node3D { Name = DefaultSkeletonSceneName };
        var skeleton = PlainRigBuilder.Skeleton(plain);
        rootNode.AddChild(skeleton);
        skeleton.Owner = rootNode;
        var animPlayer = new AnimationPlayer { Name = "AnimationPlayer" };
        rootNode.AddChild(animPlayer);
        animPlayer.Owner = rootNode;
        using var scene = new PackedScene();
        var err = scene.Pack(rootNode);
        rootNode.Free();
        if (err != Error.Ok) throw new IOException($"Failed to pack skeleton scene: {err}");
        return SaveResource(scene, targetResPath);
    }
}

public static class RadicleHkxPlain
{
    public static PlainSkeleton Skeleton(ReadOnlySpan<byte> skeletonFile) =>
        TrySkeleton(skeletonFile) ?? throw new InvalidOperationException("Radicle found no skeleton in the HKX file.");

    public static PlainSkeleton? TrySkeleton(ReadOnlySpan<byte> skeletonFile)
    {
        if (OpenCommonwealth.Services.GameDataConversion.NifSkeleton.IsNif(skeletonFile))
        {
            var nif = OpenCommonwealth.Services.GameDataConversion.NifSkeleton.Read(skeletonFile);
            return new PlainSkeleton(nif.Names, nif.Parents, Array.ConvertAll(nif.Rest, r => new PlainPose(Vec(r.Translation), Quat(r.Rotation), Vec(r.Scale))));
        }
        var file = Radicle.Interop.HkxFile.FromBytes(skeletonFile);
        if (file.SkeletonError is { } error) throw new InvalidDataException(error);
        var bones = file.Skeleton?.Bones;
        if (bones == null) return null;
        var rest = Radicle.Interop.HkxPlain.SkeletonRest(skeletonFile);
        if (rest.Length != bones.Length) throw new InvalidOperationException($"Radicle returned {rest.Length} rest poses for {bones.Length} bones.");
        var names = new string[bones.Length];
        var parents = new int[bones.Length];
        var poses = new PlainPose[bones.Length];
        for (int i = 0; i < bones.Length; i++)
        {
            names[i] = bones[i].Name;
            parents[i] = bones[i].ParentIndex;
            poses[i] = new PlainPose(Vec(rest[i].Translation), Quat(rest[i].Rotation), Vec(rest[i].Scale));
        }
        return new PlainSkeleton(names, parents, poses);
    }

    public static PlainClip Clip(ReadOnlySpan<byte> skeletonFile, ReadOnlySpan<byte> clipFile, bool loop)
    {
        var sampled = Radicle.Interop.HkxPlain.Sample(skeletonFile, clipFile, 0f, loop);
        var tracks = new PlainTrack[sampled.Tracks.Length];
        for (int i = 0; i < tracks.Length; i++)
        {
            var track = sampled.Tracks[i];
            tracks[i] = new PlainTrack(track.Bone, Array.ConvertAll(track.Translations, Vec), Array.ConvertAll(track.Rotations, Quat), Array.ConvertAll(track.Scales, Vec));
        }
        var events = Array.ConvertAll(sampled.Events, e => new PlainEvent(e.Time, e.Name));
        var motion = sampled.RootMotion;
        var root = new PlainRootMotion(motion.Kind == Radicle.Interop.HkxMotionKind.Default, motion.MeanPlanarSpeed, motion.MeanTurnRate,
            Array.ConvertAll(motion.Deltas, d => new Vector4(d.X, d.Y, d.Z, d.W)));
        return new PlainClip(sampled.Length, sampled.Rate, sampled.Loop, sampled.KeyCount, tracks, events, root);
    }

    public static string? PickSkeleton(IReadOnlyList<string> candidates, byte[] clipFile, Func<string, byte[]> skeletonFile)
    {
        var file = Radicle.Interop.HkxFile.FromBytes(clipFile);
        var binding = file.Binding ?? throw new InvalidDataException($"Radicle read no animation binding from the clip: {file.BindingError ?? "no reason given"}");
        var clip = new ClipBinding(binding.OriginalSkeletonName, Array.ConvertAll(binding.TransformTrackToBoneIndices, i => (int)i));
        return SkeletonTieBreak.Pick(candidates, clip, path =>
        {
            var read = Radicle.Interop.HkxFile.FromBytes(skeletonFile(path));
            var skeleton = read.Skeleton ?? throw new InvalidDataException($"Radicle read no skeleton from candidate {path}: {read.SkeletonError ?? "no reason given"}");
            return new SkeletonIdentity(skeleton.Name, skeleton.Bones.Length);
        });
    }

    public static PlainClipRole[] Roles(ReadOnlySpan<byte> behaviorFile, string? animationRoot, string? directory) =>
        Array.ConvertAll(Radicle.Interop.HkxPlain.ClipRoles(behaviorFile, animationRoot, directory), r => new PlainClipRole(r.Role, r.Entry, r.Loop, r.PlaybackSpeed));

    public static string[] BehaviorAnimations(ReadOnlySpan<byte> behaviorFile) =>
        Array.ConvertAll(Radicle.Interop.HkxFile.FromBytes(behaviorFile).Behavior?.Clips ?? [], c => c.Animation);

    private static Vector3 Vec(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    private static Quaternion Quat(System.Numerics.Quaternion q) => new(q.X, q.Y, q.Z, q.W);
}
