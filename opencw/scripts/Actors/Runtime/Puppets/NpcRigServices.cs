using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text;
using System;
using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services;
using Radicle.Interop;
using JsonConvert = Newtonsoft.Json.JsonConvert;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;
using RadicleKey = Radicle.Interop.FormKey;
using ScriptAttachment = OpenCommonwealth.Services.Papyrus.ScriptAttachment;
using ScriptAttachments = OpenCommonwealth.Services.Papyrus.ScriptAttachments;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public static class NpcRigSharing
{
    public const int ProbeSeeds = 32;
    public const string CacheFolder = "npc12";
    private static readonly HashSet<string> Dependent = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Regex NamedScene = new(@"^[0-9A-F]{8}_.+\.tscn$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SeededScene = new(@"_[0-9A-F]{16}\.tscn$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal const string SceneStamp = "facegen visuals 5 skin sss 1 eye optics 1";
    internal static string SceneStampPath(string absoluteScenePath) => absoluteScenePath + ".eye_stamp";
    internal static bool IsCurrentStamp(string path)
    {
        try { return File.Exists(path) && File.ReadAllText(path) == SceneStamp; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
    internal static bool IsCurrentScene(string path)
        => ResourceLoader.Exists(path) && IsCurrentStamp(SceneStampPath(ProjectSettings.GlobalizePath(path)));
    internal static void InvalidateScene(string path) => File.Delete(SceneStampPath(ProjectSettings.GlobalizePath(path)));
    internal static void StampScene(string path) => File.WriteAllText(SceneStampPath(ProjectSettings.GlobalizePath(path)), SceneStamp);

    public static string Stem(RadicleKey key) => $"{key.LocalId:X8}_{key.Plugin.ToLowerInvariant()}";

    public static string SharedPath(RadicleKey key) => AssetCachePaths.Resolve($"{CacheFolder}/{Stem(key)}_shared.tscn");

    public static string SeededPath(RadicleKey key, ulong seed) => AssetCachePaths.Resolve($"{CacheFolder}/{Stem(key)}_{seed:X16}.tscn");

    public static string LegacyPath(RadicleKey key) => AssetCachePaths.Resolve($"{CacheFolder}/{Stem(key)}.tscn");

    public static void Reset() => Dependent.Clear();

    public static bool IsDependent(string baseKey) => Dependent.Contains(baseKey);

    public static bool IsShared(string baseKey, NpcVisual first, Func<ulong, NpcVisual> decode)
    {
        if (Dependent.Contains(baseKey)) return false;
        if (first.SeedDependent)
        {
            Dependent.Add(baseKey);
            return false;
        }
        for (int i = 1; i <= ProbeSeeds; i++)
        {
            var probe = decode(ProbeSeed(i));
            if (probe.SeedDependent || !SameVisual(first, probe))
            {
                Dependent.Add(baseKey);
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
        int removed = 0;
        foreach (var file in SceneFiles("*.tscn"))
        {
            string name = Path.GetFileName(file);
            bool legacy = NamedScene.IsMatch(name) && !name.EndsWith("_shared.tscn", StringComparison.OrdinalIgnoreCase) && !SeededScene.IsMatch(name);
            if (legacy && TryDelete(file)) removed++;
        }
        return removed;
    }

    public static int RetireSeeded(RadicleKey key)
    {
        var seeded = new Regex("^" + Regex.Escape(Stem(key)) + @"_[0-9A-F]{16}\.tscn$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        int removed = 0;
        foreach (var file in SceneFiles(Stem(key) + "_*.tscn"))
            if (seeded.IsMatch(Path.GetFileName(file)) && TryDelete(file)) removed++;
        return removed;
    }

    public static bool RetireShared(RadicleKey key) => CacheFileExists(SharedPath(key)) && TryDelete(ProjectSettings.GlobalizePath(SharedPath(key)));

    private static bool CacheFileExists(string path) => File.Exists(ProjectSettings.GlobalizePath(path));

    private static string[] SceneFiles(string pattern)
    {
        var dir = ProjectSettings.GlobalizePath(AssetCachePaths.Resolve(CacheFolder));
        return Directory.Exists(dir) ? Directory.GetFiles(dir, pattern) : Array.Empty<string>();
    }

    private static bool TryDelete(string file)
    {
        try { File.Delete(file); File.Delete(SceneStampPath(file)); return true; }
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
    public const string HumanSkeletonEntry = "meshes/actors/character/characterassets/skeleton.hkx";
    public const string HumanSkeletonScene = "meshes/actors/character/characterassets/skeleton.tscn";

    public static bool IsSafeEntry(string entry) => NpcHeadParts.IsSafeEntry(entry);

    public static string SkeletonScenePath(string skeletonEntry, Func<string, string>? resolve = null)
    {
        resolve ??= AssetCachePaths.Resolve;
        return resolve(skeletonEntry.Equals(HumanSkeletonEntry, StringComparison.OrdinalIgnoreCase)
            ? HumanSkeletonScene
            : Path.ChangeExtension(skeletonEntry, ".tscn"));
    }

    public static ActorRig? Build(string name, string skeletonEntry, string skeletonScenePath, IReadOnlyList<string> meshEntries,
        float[]? skinTint, string dataDir, string temp, Func<string, string?> findMesh, float[]? hairTint = null, ActorFaceGenData? faceGen = null)
    {
        var skeletonBytes = Ba2ExtractorService.ReadEntry(skeletonEntry);
        if (!ResourceLoader.Exists(skeletonScenePath))
        {
            var skel = PlainRigBuilder.Skeleton(RadicleHkxPlain.Skeleton(skeletonBytes));
            var skelScene = new PackedScene();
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
            var skeleton = GD.Load<PackedScene>(skeletonScenePath).Instantiate<Skeleton3D>();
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
        }
        catch
        {
            root.Free();
            throw;
        }
        if (skinned == 0) { root.Free(); return null; }
        return new ActorRig(root, skeletonBytes, skinned, built);
    }

    public static int AddMissingSkinBones(Skeleton3D skeleton)
    {
        int bodyBones = skeleton.GetBoneCount();
        var added = 0;
        foreach (var mesh in skeleton.GetChildren())
        {
            if (mesh is not MeshInstance3D { Skin: { } skin }) continue;
            for (int i = 0; i < skin.GetBindCount(); i++)
            {
                string bone = skin.GetBindName(i);
                if (string.IsNullOrEmpty(bone) || skeleton.FindBone(bone) >= 0) continue;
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
}

public static class PlainRigBuilder
{
    public const string SkeletonNodeName = "Skeleton3D";
    public const string AuthoredSpeedMeta = "authored_speed";
    public const string AuthoredTurnRateMeta = "authored_turn_rate";
    public const float MinAuthoredSpeed = 0.2f;

    public static Skeleton3D Skeleton(PlainSkeleton plain)
    {
        int count = plain.BoneNames.Length;
        if (plain.Parents.Length != count || plain.Rest.Length != count)
            throw new InvalidDataException($"Plain skeleton has {count} bones but {plain.Parents.Length} parents and {plain.Rest.Length} rest poses.");
        var skeleton = new Skeleton3D { Name = SkeletonNodeName };
        for (int i = 0; i < count; i++)
        {
            int bone = skeleton.AddBone(plain.BoneNames[i]);
            if (plain.Parents[i] >= 0 && plain.Parents[i] < i) skeleton.SetBoneParent(bone, plain.Parents[i]);
            var rest = plain.Rest[i];
            skeleton.SetBoneRest(bone, new Transform3D(new Basis(rest.Rotation).Scaled(rest.Scale), rest.Translation));
            skeleton.SetBonePosePosition(bone, rest.Translation);
            skeleton.SetBonePoseRotation(bone, rest.Rotation);
            skeleton.SetBonePoseScale(bone, rest.Scale);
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
        }
        return animation;
    }

    public static float? AuthoredTurnRate(Animation? clip) =>
        clip != null && clip.HasMeta(AuthoredTurnRateMeta) && clip.GetMeta(AuthoredTurnRateMeta).AsSingle() is var rate && float.IsFinite(rate) ? rate : null;

    public static float? AuthoredSpeed(Animation? clip) =>
        clip != null && clip.HasMeta(AuthoredSpeedMeta) && clip.GetMeta(AuthoredSpeedMeta).AsSingle() is var speed
        && float.IsFinite(speed) && speed >= MinAuthoredSpeed ? speed : null;
}

/* Constraint: every value is already in engine axes and metres, as Radicle's plain HKX calls return it; nothing here converts. */
public readonly record struct PlainPose(Vector3 Translation, Quaternion Rotation, Vector3 Scale);

public sealed record PlainSkeleton(string[] BoneNames, int[] Parents, PlainPose[] Rest);

public sealed record PlainTrack(int Bone, Vector3[] Translations, Quaternion[] Rotations, Vector3[] Scales);

public sealed record PlainEvent(float Time, string Name);

public sealed record PlainRootMotion(bool Available, float MeanPlanarSpeed, float MeanTurnRate, Vector4[] Deltas);

public sealed record PlainClip(float Length, float Rate, bool Loop, int KeyCount, PlainTrack[] Tracks, PlainEvent[] Events, PlainRootMotion RootMotion);

public sealed record PlainClipRole(string Role, string Entry, bool Loop, float PlaybackSpeed);

public static class PlainRigExport
{
    public const string DefaultSkeletonSceneName = "Fallout4Skeleton";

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
        foreach (var marker in new[] { "/meshes/", "/actors/", "/textures/", "/animations/" })
        {
            if (lowerSource.StartsWith(marker.TrimStart('/'), StringComparison.Ordinal)) { idx = 0; break; }
            idx = lowerSource.IndexOf(marker, StringComparison.Ordinal);
            if (idx != -1) { relative = normSource.Substring(idx + 1); break; }
        }
        if (idx == -1 && Path.IsPathRooted(normSource)) relative = Path.GetFileName(normSource);

        string relativeDir = Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? "";
        string relativeFileName = Path.GetFileNameWithoutExtension(relative) + targetExtension;
        string subPath = string.IsNullOrEmpty(relativeDir) ? relativeFileName : $"{relativeDir.TrimEnd('/')}/{relativeFileName}";
        subPath = CachePathCase.Spell(ProjectSettings.GlobalizePath(targetResFolder), subPath);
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
        var library = new AnimationLibrary();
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
        var scene = new PackedScene();
        var err = scene.Pack(rootNode);
        rootNode.Free();
        if (err != Error.Ok) throw new IOException($"Failed to pack skeleton scene: {err}");
        return SaveResource(scene, targetResPath);
    }
}

public static class RadicleHkxPlain
{
    public static PlainSkeleton Skeleton(ReadOnlySpan<byte> skeletonFile)
    {
        var bones = Radicle.Interop.HkxFile.FromBytes(skeletonFile).Skeleton?.Bones
            ?? throw new InvalidOperationException("Radicle found no skeleton in the HKX file.");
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

public sealed record NpcClipSet(string? Idle, string? Walk = null, string? Run = null, string? TurnLeft = null, string? TurnRight = null, string? Sit = null, string? Sleep = null, string? Use = null, string? Source = null)
{
    public const string WalkRole = "walk";
    public const string RunRole = "run";
    public const string TurnLeftRole = "turn_left";
    public const string TurnRightRole = "turn_right";

    /* Constraint: Radicle's clip role table never emits furniture roles; furniture clips come per arrival from FurnitureClipSource, so these stay null. */
    public const string SitRole = "sit";
    public const string SleepRole = "sleep";
    public const string UseRole = "use";

    public const string SourceKey = "source";

    public const string PlainIdleRole = "idle";
    public const string PlainTurnLeftRole = "turn_left_90";
    public const string PlainTurnRightRole = "turn_right_90";

    public static NpcClipSet FromVisual(Radicle.Interop.NpcVisual visual) => new(visual.IdleClipEntry);

    /* Constraint: the idle Radicle's NPC visual names wins; the 180 degree turn roles are not used yet. */
    public static NpcClipSet FromRoles(string? idle, IEnumerable<PlainClipRole> roles)
    {
        var set = new NpcClipSet(string.IsNullOrEmpty(idle) ? null : idle);
        foreach (var role in roles)
        {
            if (string.IsNullOrEmpty(role.Entry)) continue;
            set = role.Role switch
            {
                PlainIdleRole when set.Idle == null => set with { Idle = role.Entry },
                WalkRole => set with { Walk = role.Entry },
                RunRole => set with { Run = role.Entry },
                PlainTurnLeftRole => set with { TurnLeft = role.Entry },
                PlainTurnRightRole => set with { TurnRight = role.Entry },
                SitRole => set with { Sit = role.Entry },
                SleepRole => set with { Sleep = role.Entry },
                UseRole => set with { Use = role.Entry },
                _ => set,
            };
        }
        return set;
    }

    public bool Loops(string entry) =>
        new[] { Idle, Walk, Run, Sit, Sleep, Use }.Any(e => string.Equals(e, entry, StringComparison.OrdinalIgnoreCase));

    /* Constraint: a rig with a run clip and no walk clip (the robot) has one forward gait, so it fills the walk slot that NpcLocomotion and NavWalker speed read. */
    public NpcClipSet PromoteRunToWalk() => string.IsNullOrEmpty(Walk) && !string.IsNullOrEmpty(Run) ? this with { Walk = Run, Run = null } : this;

    public static readonly string[] RoleNames = [WalkRole, RunRole, TurnLeftRole, TurnRightRole, SitRole, SleepRole, UseRole];

    public bool HasLocomotion => !string.IsNullOrEmpty(Walk) || !string.IsNullOrEmpty(Run);

    public IEnumerable<string> Entries =>
        new[] { Idle, Walk, Run, TurnLeft, TurnRight, Sit, Sleep, Use }.OfType<string>().Where(e => e.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);

    public string Serialize() =>
        string.Join('\n', new[] { (WalkRole, Walk), (RunRole, Run), (TurnLeftRole, TurnLeft), (TurnRightRole, TurnRight), (SitRole, Sit), (SleepRole, Sleep), (UseRole, Use) }
            .Where(r => !string.IsNullOrEmpty(r.Item2)).Select(r => $"{r.Item1}={r.Item2}")
            .Concat(string.IsNullOrEmpty(Source) ? [] : [$"{SourceKey}={Source}"]));

    public static NpcClipSet Parse(string? idle, string? serialized)
    {
        var set = new NpcClipSet(string.IsNullOrEmpty(idle) ? null : idle);
        foreach (var line in (serialized ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = line.IndexOf('=');
            if (eq <= 0 || eq == line.Length - 1) continue;
            string entry = line[(eq + 1)..].Trim();
            set = line[..eq].Trim() switch
            {
                WalkRole => set with { Walk = entry },
                RunRole => set with { Run = entry },
                TurnLeftRole => set with { TurnLeft = entry },
                TurnRightRole => set with { TurnRight = entry },
                SitRole => set with { Sit = entry },
                SleepRole => set with { Sleep = entry },
                UseRole => set with { Use = entry },
                SourceKey => set with { Source = entry },
                _ => set,
            };
        }
        return set;
    }
}
