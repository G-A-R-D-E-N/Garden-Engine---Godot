using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Materials.OpenPbr;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public readonly record struct GoreSpawnRequest(Node Puppet, DismemberHit Hit, GoreEffectPlan Plan, Vector3 Position, Vector3 Velocity);

public readonly record struct SeverOptions(
    Vector3 HitVelocity = default,
    bool Silent = false,
    RaceGoreData? RaceGore = null,
    Action<GoreSpawnRequest>? GoreSpawner = null);

public static class ActorRagdollDismemberment
{
    public const string SeveredPropMeta = "severed_limb_prop";
    public const string CapTextureSetMeta = "gore_cap_texture_set";
    public const string CollarTextureSetMeta = "gore_collar_texture_set";
    public const float DefaultSeparationSpeed = 2.8f;
    private const float MinPropExtent = 0.04f;
    private const double DefaultGibDurationSeconds = 6.0;
    private const int MaxGenericDebrisSpawn = 12;

    private static readonly ConditionalWeakTable<Skeleton3D, List<(int Bone, (int Parent, Transform3D RestPose, Transform3D Pose) State)>> StaticSeveredRest = new();

    public static bool TryRecordSeveredBone<T>(List<(int Bone, T State)> records, int bone, T state)
    {
        for (int i = 0; i < records.Count; i++)
            if (records[i].Bone == bone) return false;
        records.Add((bone, state));
        return true;
    }

    public static bool ShouldSpawnSeveredProp(DismemberHit hit) =>
        hit is not null && hit.Kind == DismemberKind.Severed && !hit.IsTorso;

    public static bool ShouldDiscardIntactLimb(DismemberHit hit) =>
        hit is not null && hit.Kind == DismemberKind.Exploded;

    public static Vector3 ComputeSeparationVelocity(Vector3 direction, Vector3 hitVelocity, float separationSpeed = DefaultSeparationSpeed)
    {
        var sepDir = direction.IsFinite() && direction.LengthSquared() > 1e-6f
            ? direction.Normalized()
            : Vector3.Up;
        var baseVel = sepDir * (float.IsFinite(separationSpeed) && separationSpeed > 0f ? separationSpeed : 0f);
        var inherited = hitVelocity.IsFinite() ? hitVelocity : Vector3.Zero;
        return baseVel + inherited + Vector3.Up * 1.1f;
    }

    public static bool Sever(Node puppet, DismemberHit hit) => Sever(puppet, hit, default);

    public static bool Sever(Node puppet, DismemberHit hit, SeverOptions options)
    {
        if (hit is null || !hit.IsDismember || !GodotObject.IsInstanceValid(puppet)) return false;

        var plan = GoreEffectPlanner.Plan(hit, options.RaceGore);
        var skeleton = ActorRagdoll.FindSkeletonFor(puppet);
        int boneIndex = FindBoneForPart(puppet, skeleton, hit.PartType);
        Transform3D boneWorld = ResolveBoneWorldTransform(puppet, skeleton, boneIndex);
        Vector3 separationDir = ResolveSeparationDirection(puppet, boneWorld, options.HitVelocity);
        Vector3 launchVelocity = ComputeSeparationVelocity(separationDir, options.HitVelocity);

        bool spawnedProp = false;
        if (plan.SpawnSeveredProp && !options.Silent)
            spawnedProp = SpawnSeveredLimbProp(puppet, skeleton, boneIndex, boneWorld, hit, plan, launchVelocity);

        bool cut = false;
        if (hit.GeometrySegmentIndex is { } segment)
        {
            NifSkinSegments.Sever(puppet, segment);
            cut = true;
        }

        if (plan.HideSeparateHeadParts)
        {
            int hiddenHeadParts = NifSkinSegments.HideSeparateHeadParts(puppet);
            if (hiddenHeadParts > 0) cut = true;
        }

        bool released = ReleaseBoneForPart(puppet, hit.PartType, allowTorso: plan.ExplodeTorso);
        ApplyGoreTextureMeta(puppet, plan);
        ApplyGoreTextureSets(puppet, plan);

        if (!options.Silent && (cut || released || spawnedProp || plan.ExplodeTorso))
        {
            var request = new GoreSpawnRequest(puppet, hit, plan, boneWorld.Origin, launchVelocity);
            if (options.GoreSpawner is { } spawner) spawner(request);
            else SpawnGoreEffects(request);
        }

        return released || cut || spawnedProp;
    }

    public static int RestoreSeveredPartsSilent(Node puppet, IReadOnlyCollection<byte>? partTypes, IRagdollDismemberService? service = null)
    {
        if (!GodotObject.IsInstanceValid(puppet) || partTypes is null || partTypes.Count == 0) return 0;
        var resolvedService = service ?? ActorHealth.RagdollService();
        var identity = ActorCombat.Of(puppet)?.Identity;
        var combat = ActorCombat.Of(puppet);
        int restored = 0;
        foreach (var partType in partTypes)
        {
            var part = identity is not null ? resolvedService.PartFor(identity.NpcKey, partType) : null;
            var kind = partType == BodyPartData.TorsoPartType ? DismemberKind.Exploded : DismemberKind.Severed;
            var hit = new DismemberHit(kind, partType, part?.GeometrySegmentIndex, 0f, part?.Gore);
            if (Sever(puppet, hit, new SeverOptions(Silent: true)))
            {
                combat?.SeveredPartTypes.Add(partType);
                restored++;
            }
            else if (combat is not null)
            {
                combat.SeveredPartTypes.Add(partType);
            }
        }
        return restored;
    }

    public static void ApplyImpulse(Node puppet, float magnitude, Vector3 origin, bool lethal)
    {
        if (!float.IsFinite(magnitude) || magnitude <= 0f || !GodotObject.IsInstanceValid(puppet)) return;
        var ragdoll = ActorRagdoll.Of(puppet);
        if (ragdoll is null && lethal) ragdoll = ActorRagdoll.Begin(puppet);
        if (ragdoll is not { Simulating: true }) return;
        Kick(ragdoll.Simulator, origin, magnitude);
    }

    public static void ResetSeveredState(Node puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return;
        NifSkinSegments.RestoreAllSegments(puppet);
        if (ActorRagdoll.Of(puppet) is { } ragdoll)
            RestoreSeveredBones(ragdoll);
        else if (ActorRagdoll.FindSkeletonFor(puppet) is { } skeleton)
            RestoreStaticSeveredBones(skeleton);
        if (puppet.HasMeta(CapTextureSetMeta)) puppet.RemoveMeta(CapTextureSetMeta);
        if (puppet.HasMeta(CollarTextureSetMeta)) puppet.RemoveMeta(CollarTextureSetMeta);
        ActorCombat.Of(puppet)?.SeveredPartTypes.Clear();
    }

    public static void RestoreSeveredBones(ActorRagdoll ragdoll)
    {
        var skeleton = ragdoll.Skeleton;
        if (!GodotObject.IsInstanceValid(skeleton)) return;
        RestoreEntries(skeleton, ragdoll.SeveredRest, ragdoll.SeveredBones);
        RestoreStaticSeveredBones(skeleton);
    }

    public static void RestoreStaticSeveredBones(Skeleton3D skeleton)
    {
        if (!GodotObject.IsInstanceValid(skeleton) || !StaticSeveredRest.TryGetValue(skeleton, out var entries)) return;
        foreach (var severed in entries)
            RestoreBone(skeleton, severed.Bone, severed.State.Parent, severed.State.RestPose, severed.State.Pose);
        entries.Clear();
    }

    public static void ResetBonePosesKeepingSevered(Skeleton3D skeleton, IReadOnlyList<int> severedBones)
    {
        if (!GodotObject.IsInstanceValid(skeleton)) return;
        skeleton.ResetBonePoses();
        int boneCount = skeleton.GetBoneCount();
        for (int i = 0; i < severedBones.Count; i++)
        {
            int idx = severedBones[i];
            if (idx >= 0 && idx < boneCount)
                skeleton.SetBonePoseScale(idx, Vector3.Zero);
        }
        if (StaticSeveredRest.TryGetValue(skeleton, out var entries))
        {
            for (int i = 0; i < entries.Count; i++)
            {
                int idx = entries[i].Bone;
                if (idx >= 0 && idx < boneCount)
                    skeleton.SetBonePoseScale(idx, Vector3.Zero);
            }
        }
    }

    private static void RestoreEntries(
        Skeleton3D skeleton,
        List<(int Bone, int Parent, Transform3D RestPose, Transform3D Pose)> entries,
        List<int>? severedBones)
    {
        foreach (var severed in entries)
        {
            if (RestoreBone(skeleton, severed.Bone, severed.Parent, severed.RestPose, severed.Pose))
                severedBones?.Remove(severed.Bone);
        }
        entries.Clear();
    }

    private static bool RestoreBone(Skeleton3D skeleton, int bone, int parent, Transform3D restPose, Transform3D pose)
    {
        if (bone < 0 || bone >= skeleton.GetBoneCount()) return false;
        skeleton.SetBoneParent(bone, parent);
        skeleton.SetBoneRest(bone, restPose);
        skeleton.SetBonePose(bone, pose);
        if (skeleton.GetBonePoseScale(bone).LengthSquared() < 1e-8f)
            skeleton.SetBonePoseScale(bone, pose.Basis.Scale);
        return true;
    }

    private static int FindBoneForPart(Node puppet, Skeleton3D? skeleton, byte partType)
    {
        if (skeleton is null) return -1;
        var service = ActorHealth.RagdollService();
        var identity = ActorCombat.Of(puppet)?.Identity;
        string? nodeName = identity is not null ? service.PartFor(identity.NpcKey, partType)?.Node : null;
        return !string.IsNullOrWhiteSpace(nodeName) ? skeleton.FindBone(nodeName) : -1;
    }

    private static bool ReleaseBoneForPart(Node puppet, byte partType, bool allowTorso = false)
    {
        if ((partType == BodyPartData.TorsoPartType && !allowTorso) || ActorRagdoll.FindSkeletonFor(puppet) is not { } skeleton)
            return false;
        int index = FindBoneForPart(puppet, skeleton, partType);
        if (index < 0) return false;
        var ragdoll = ActorRagdoll.Of(puppet);
        return ragdoll is not null ? DetachBone(ragdoll, skeleton, index) : DetachBoneStatic(skeleton, index);
    }

    private static Transform3D ResolveBoneWorldTransform(Node puppet, Skeleton3D? skeleton, int boneIndex)
    {
        if (skeleton is not null && boneIndex >= 0 && boneIndex < skeleton.GetBoneCount())
        {
            var skelWorld = skeleton.IsInsideTree() ? skeleton.GlobalTransform : skeleton.Transform;
            return skelWorld * skeleton.GetBoneGlobalPose(boneIndex);
        }
        return puppet is Node3D n3d
            ? (n3d.IsInsideTree() ? n3d.GlobalTransform : n3d.Transform)
            : Transform3D.Identity;
    }

    private static Vector3 ResolveSeparationDirection(Node puppet, Transform3D boneWorld, Vector3 hitVelocity)
    {
        if (hitVelocity.IsFinite() && hitVelocity.LengthSquared() > 1e-4f)
            return hitVelocity.Normalized();
        if (puppet is Node3D n3d)
        {
            var origin = n3d.IsInsideTree() ? n3d.GlobalPosition : n3d.Position;
            var delta = boneWorld.Origin - origin;
            if (delta.LengthSquared() > 1e-4f) return delta.Normalized();
        }
        return Vector3.Up;
    }

    private static void ApplyGoreTextureMeta(Node puppet, GoreEffectPlan plan)
    {
        if (plan.CapTextureSetKey is not null)
            puppet.SetMeta(CapTextureSetMeta, plan.CapTextureSetKey);
        if (plan.CollarTextureSetKey is not null)
            puppet.SetMeta(CollarTextureSetMeta, plan.CollarTextureSetKey);
    }

    private static void ApplyGoreTextureSets(Node root, GoreEffectPlan plan)
    {
        if (!GodotObject.IsInstanceValid(root)) return;
        if (plan.CapTextureSetKey is null && plan.CollarTextureSetKey is null) return;
        if (!GameLoader.HasLoadOrder) return;
        var capTextures = plan.CapTextureSetKey is not null ? ResolveTextureSetTextures(plan.CapTextureSetKey) : null;
        var collarTextures = plan.CollarTextureSetKey is not null ? ResolveTextureSetTextures(plan.CollarTextureSetKey) : null;
        if (capTextures is null && collarTextures is null) return;
        ApplyGoreTexturesRecursive(root, capTextures, collarTextures);
    }

    private readonly record struct ResolvedGoreTextures(Texture2D? Diffuse, Texture2D? Normal);

    private static ResolvedGoreTextures? ResolveTextureSetTextures(string txstKey)
    {
        if (!RecordKey.TryParse(txstKey, out var plugin, out var local)) return null;
        if (!PlayRecordAccess.TryReadRecords(records => records.TextureSet(new FormKey(plugin, local)), out var set) || set is null)
            return null;
        var paths = OpenCommonwealth.Services.GameDataConversion.RigHairRecordResolver.ReadHeadPartTextures(set);
        if (paths is null) return null;
        Texture2D? diffuse = LoadGoreTexture(paths.Diffuse);
        Texture2D? normal = LoadGoreTexture(paths.Normal);
        return diffuse is null && normal is null ? null : new ResolvedGoreTextures(diffuse, normal);
    }

    private static Texture2D? LoadGoreTexture(string? relPath)
    {
        if (string.IsNullOrWhiteSpace(relPath)) return null;
        var image = PlayerAppearanceApplier.LoadDdsImage(relPath);
        return image is not null ? ImageTexture.CreateFromImage(image) : null;
    }

    private static void ApplyGoreTexturesRecursive(Node node, ResolvedGoreTextures? capTextures, ResolvedGoreTextures? collarTextures)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        if (node is MeshInstance3D { Mesh: { } mesh } instance)
        {
            ResolvedGoreTextures? target = null;
            if (capTextures is not null && instance.HasMeta(NifSkinConverter.DismemberCapMeta))
                target = capTextures;
            else if (collarTextures is not null && instance.Name.ToString().Contains("collar", StringComparison.OrdinalIgnoreCase))
                target = collarTextures;
            if (target is { } textures)
                ApplyTexturesToMesh(instance, mesh, textures);
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            ApplyGoreTexturesRecursive(node.GetChild(i), capTextures, collarTextures);
    }

    private static void ApplyTexturesToMesh(MeshInstance3D instance, Mesh mesh, ResolvedGoreTextures textures)
    {
        int surfaceCount = mesh.GetSurfaceCount();
        bool anyApplied = false;
        for (int s = 0; s < surfaceCount; s++)
        {
            var baseMaterial = instance.GetSurfaceOverrideMaterial(s) ?? mesh.SurfaceGetMaterial(s);
            if (baseMaterial is null) continue;
            var material = baseMaterial.HasMeta(NifSkinSegments.GoreMaterialOverrideMeta)
                ? baseMaterial
                : (Material)baseMaterial.Duplicate();
            if (!ApplyTexturesToMaterial(material, textures)) continue;
            if (!ReferenceEquals(material, baseMaterial))
            {
                material.SetMeta(NifSkinSegments.GoreMaterialOverrideMeta, true);
                instance.SetSurfaceOverrideMaterial(s, material);
            }
            anyApplied = true;
        }
        if (anyApplied)
            instance.SetMeta(NifSkinSegments.GoreMaterialOverrideMeta, true);
    }

    private static bool ApplyTexturesToMaterial(Material material, ResolvedGoreTextures textures)
    {
        if (material is ShaderMaterial shaderMat)
        {
            string shaderPath = shaderMat.Shader?.ResourcePath ?? string.Empty;
            if (OpenPbrShaderVariant.TryParse(shaderPath, out _, out _, out _))
            {
                if (textures.Diffuse is not null)
                {
                    shaderMat.SetShaderParameter("base_color_opacity_texture", textures.Diffuse);
                    shaderMat.SetShaderParameter("use_base_color_opacity_texture", true);
                    shaderMat.SetShaderParameter("base_color_texture_tint", Colors.White);
                }
                if (textures.Normal is not null)
                {
                    shaderMat.SetShaderParameter("normal_texture", textures.Normal);
                    shaderMat.SetShaderParameter("use_normal_texture", true);
                }
                return true;
            }
            if (textures.Diffuse is not null)
            {
                shaderMat.SetShaderParameter("albedo_tex", textures.Diffuse);
                shaderMat.SetShaderParameter("has_albedo", true);
            }
            if (textures.Normal is not null)
            {
                shaderMat.SetShaderParameter("normal_tex", textures.Normal);
                shaderMat.SetShaderParameter("has_normal", true);
            }
            return true;
        }
        if (material is StandardMaterial3D standard)
        {
            if (textures.Diffuse is not null) standard.AlbedoTexture = textures.Diffuse;
            if (textures.Normal is not null)
            {
                standard.NormalTexture = textures.Normal;
                standard.NormalEnabled = true;
            }
            return true;
        }
        return false;
    }

    private static bool SpawnSeveredLimbProp(
        Node puppet,
        Skeleton3D? skeleton,
        int boneIndex,
        Transform3D boneWorld,
        DismemberHit hit,
        GoreEffectPlan plan,
        Vector3 launchVelocity)
    {
        var parent = puppet.GetParent();
        if (parent is null || !GodotObject.IsInstanceValid(parent)) return false;

        var clonedMeshes = new List<MeshInstance3D>();
        var totalBounds = new Aabb();
        bool hasBounds = false;

        Transform3D meshToBone = skeleton is not null && boneIndex >= 0 && boneIndex < skeleton.GetBoneCount()
            ? skeleton.GetBoneGlobalRest(boneIndex).AffineInverse()
            : Transform3D.Identity;

        if (hit.GeometrySegmentIndex is { } segment)
            CollectSegmentMeshClones(puppet, segment, meshToBone, clonedMeshes, ref totalBounds, ref hasBounds);

        if (plan.HideSeparateHeadParts)
        {
            foreach (var headPart in NifSkinSegments.CollectSeparateHeadParts(puppet))
            {
                if (headPart.Mesh is not ArrayMesh source) continue;
                var clone = CloneRigidMeshInstance(headPart, source, null, meshToBone, ref totalBounds, ref hasBounds);
                if (clone is not null) clonedMeshes.Add(clone);
            }
        }

        if (clonedMeshes.Count == 0) return false;

        var center = hasBounds ? totalBounds.GetCenter() : Vector3.Zero;
        var size = hasBounds ? totalBounds.Size : new Vector3(0.2f, 0.2f, 0.2f);
        size = new Vector3(
            Math.Max(MinPropExtent, (float)size.X),
            Math.Max(MinPropExtent, (float)size.Y),
            Math.Max(MinPropExtent, (float)size.Z));

        Transform3D desiredWorld = new(boneWorld.Basis, boneWorld * center);
        Transform3D localTransform = puppet is Node3D puppet3D && puppet3D.IsInsideTree()
            && parent is Node3D parent3D && parent3D.IsInsideTree()
                ? parent3D.GlobalTransform.AffineInverse() * desiredWorld
                : desiredWorld;

        var prop = new RigidBody3D
        {
            Name = $"SeveredPart_{hit.PartType}",
            Mass = hit.IsHead ? 4.5f : 3.0f,
            CollisionLayer = PhysicsLayers.Bit(PhysicsLayers.Debris),
            CollisionMask = PhysicsLayers.PlayerMask,
            Transform = localTransform,
            LinearVelocity = launchVelocity,
            AngularVelocity = new Vector3(
                (Random.Shared.NextSingle() - 0.5f) * 6f,
                (Random.Shared.NextSingle() - 0.5f) * 6f,
                (Random.Shared.NextSingle() - 0.5f) * 6f),
        };
        prop.SetMeta(SeveredPropMeta, true);
        if (plan.CapTextureSetKey is not null) prop.SetMeta(CapTextureSetMeta, plan.CapTextureSetKey);
        if (plan.CollarTextureSetKey is not null) prop.SetMeta(CollarTextureSetMeta, plan.CollarTextureSetKey);

        foreach (var mesh in clonedMeshes)
        {
            mesh.Position -= center;
            prop.AddChild(mesh);
        }
        ApplyGoreTextureSets(prop, plan);

        prop.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size } });
        parent.AddChild(prop);
        return true;
    }

    private static void CollectSegmentMeshClones(
        Node node,
        int segment,
        Transform3D meshToBone,
        List<MeshInstance3D> output,
        ref Aabb bounds,
        ref bool hasBounds)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        if (node is MeshInstance3D { Mesh: ArrayMesh source } instance
            && NifSkinSegments.HasSegmentMetadata(instance)
            && !instance.HasMeta(NifSkinConverter.DismemberCapMeta)
            && !NifSkinSegments.IsWeaponAttachment(instance))
        {
            var extracted = ExtractSegmentMesh(instance, source, segment, out var segmentBounds);
            if (extracted is not null)
            {
                var clone = CloneRigidMeshInstance(instance, extracted, segmentBounds, meshToBone, ref bounds, ref hasBounds);
                if (clone is not null) output.Add(clone);
            }
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            CollectSegmentMeshClones(node.GetChild(i), segment, meshToBone, output, ref bounds, ref hasBounds);
    }

    public static bool TryComputeIndexedBounds(Vector3[] vertices, int[] indices, out Aabb bounds)
    {
        bounds = default;
        if (vertices.Length == 0 || indices.Length == 0) return false;
        bool initialized = false;
        Vector3 min = default;
        Vector3 max = default;
        for (int i = 0; i < indices.Length; i++)
        {
            int idx = indices[i];
            if ((uint)idx >= (uint)vertices.Length) continue;
            var v = vertices[idx];
            if (!v.IsFinite()) continue;
            if (!initialized)
            {
                min = max = v;
                initialized = true;
            }
            else
            {
                min = new Vector3(Math.Min(min.X, v.X), Math.Min(min.Y, v.Y), Math.Min(min.Z, v.Z));
                max = new Vector3(Math.Max(max.X, v.X), Math.Max(max.Y, v.Y), Math.Max(max.Z, v.Z));
            }
        }
        if (!initialized) return false;
        bounds = new Aabb(min, max - min);
        return true;
    }

    private static ArrayMesh? ExtractSegmentMesh(MeshInstance3D instance, ArrayMesh source, int segment, out Aabb? segmentBounds)
    {
        ArrayMesh? built = null;
        segmentBounds = null;
        int surfaceCount = source.GetSurfaceCount();
        bool multi = instance.HasMeta(BodySegmentTable.SurfaceCountMetaKey);
        for (int s = 0; s < surfaceCount; s++)
        {
            var key = multi ? BodySegmentTable.SurfaceMetaKey(s) : BodySegmentTable.MetaKey;
            if (!instance.HasMeta(key)) continue;
            int[] flat;
            using (var metaVar = instance.GetMeta(key))
                flat = metaVar.AsInt32Array();
            using var arrays = source.SurfaceGetArrays(s);
            int[] indices;
            using (var indexVar = arrays[(int)Mesh.ArrayType.Index])
                indices = indexVar.AsInt32Array();
            if (BodySegmentTable.ExtractSegmentIndices(flat, indices, segment) is not { } segIndices) continue;
            using (var vertexVar = arrays[(int)Mesh.ArrayType.Vertex])
            {
                var vertices = vertexVar.AsVector3Array();
                if (TryComputeIndexedBounds(vertices, segIndices, out var surfBounds))
                    segmentBounds = segmentBounds is { } existing ? existing.Merge(surfBounds) : surfBounds;
            }
            arrays[(int)Mesh.ArrayType.Index] = segIndices;
            built ??= new ArrayMesh { BlendShapeMode = source.BlendShapeMode };
            int targetSurface = built.GetSurfaceCount();
            built.AddSurfaceFromArrays(source.SurfaceGetPrimitiveType(s), arrays);
            if (built.GetSurfaceCount() > targetSurface)
                built.SurfaceSetMaterial(targetSurface, source.SurfaceGetMaterial(s));
        }
        return built;
    }

    private static MeshInstance3D? CloneRigidMeshInstance(
        MeshInstance3D original,
        ArrayMesh mesh,
        Aabb? localBounds,
        Transform3D meshToBone,
        ref Aabb bounds,
        ref bool hasBounds)
    {
        if (mesh.GetSurfaceCount() == 0) return null;
        var aabb = localBounds ?? mesh.GetAabb();
        var transformed = meshToBone * aabb;
        bounds = hasBounds ? bounds.Merge(transformed) : transformed;
        hasBounds = true;
        return new MeshInstance3D
        {
            Name = $"{original.Name}_Severed",
            Mesh = mesh,
            Transform = meshToBone,
            CastShadow = original.CastShadow,
        };
    }

    private static void SpawnGoreEffects(GoreSpawnRequest request)
    {
        var (puppet, _, plan, position, _) = request;
        if (!GodotObject.IsInstanceValid(puppet) || !position.IsFinite()) return;

        if (!string.IsNullOrWhiteSpace(plan.SpecialDebrisModel))
            SpawnModelEffect(plan.SpecialDebrisModel!, position, DefaultGibDurationSeconds, plan.SpecialDebrisScale);

        if (!string.IsNullOrWhiteSpace(plan.DebrisKey) && plan.DebrisCount > 0)
            SpawnDebrisSet(plan.DebrisKey!, position, Math.Min(plan.DebrisCount, MaxGenericDebrisSpawn), plan.DebrisScale);

        if (!string.IsNullOrWhiteSpace(plan.ExplosionKey))
            SpawnDismemberExplosion(puppet, plan.ExplosionKey!, position);

        if (!string.IsNullOrWhiteSpace(plan.ImpactDataSetKey) && plan.DecalCount > 0)
            DynamicDecalHost.Ensure(puppet).PlaceImpactSet(plan.ImpactDataSetKey!, position, Vector3.Up, plan.DecalCount);

        if (!string.IsNullOrWhiteSpace(plan.BloodArtKey))
            SpawnArtObject(plan.BloodArtKey!, position);
    }

    private static void SpawnModelEffect(string modelPath, Vector3 position, double durationSeconds, float scale = 1f)
    {
        var normalized = modelPath.Replace('\\', '/');
        LiveVisualEffects.Active?.PlayWorldModel(normalized, position, durationSeconds, scale);
    }

    private static void SpawnDebrisSet(string debrisKey, Vector3 position, int count, float scale = 1f)
    {
        if (!GameLoader.HasLoadOrder) return;
        if (!PlayRecordAccess.TryReadRecords(records => new RadicleRecordReader(records).DebrisModels(debrisKey), out var models)
            || models is null || models.Count == 0)
            return;
        for (int i = 0; i < count; i++)
        {
            var picked = PickDebrisModel(models, Random.Shared.Next(100));
            if (string.IsNullOrWhiteSpace(picked)) continue;
            var offset = new Vector3(
                (Random.Shared.NextSingle() - 0.5f) * 0.35f,
                Random.Shared.NextSingle() * 0.25f,
                (Random.Shared.NextSingle() - 0.5f) * 0.35f);
            SpawnModelEffect(picked, position + offset, DefaultGibDurationSeconds, scale);
        }
    }

    private static string? PickDebrisModel(IReadOnlyList<(int Percentage, string Model)> models, int roll)
    {
        int total = 0;
        for (int i = 0; i < models.Count; i++)
        {
            total += Math.Max(0, models[i].Percentage);
            if (roll < total) return models[i].Model;
        }
        return models[0].Model;
    }

    private static void SpawnDismemberExplosion(Node puppet, string explosionKey, Vector3 position)
    {
        DynamicDecalHost.Ensure(puppet).PlaceExplosion(explosionKey, position);
        if (puppet is Node3D puppet3D)
            CombatSounds.PlayExplosion(puppet3D, position, explosionKey);
        if (HazardRecordAccess.TryReadExplosion(explosionKey) is { Force: > 0f } blast)
            ApplyImpulse(puppet, ActorCombatDismemberment.ScaleExplosionImpulse(blast.Force), position, lethal: false);
    }

    private static void SpawnArtObject(string artObjectKey, Vector3 position)
    {
        if (!GameLoader.HasLoadOrder) return;
        if (PlayRecordAccess.TryReadRecords(records => new RadicleRecordReader(records).Scalar(artObjectKey, "ARTO\\Model"), out var model)
            && !string.IsNullOrWhiteSpace(model))
        {
            SpawnModelEffect(model, position, 3.0);
        }
    }

    private static bool DetachBoneStatic(Skeleton3D skeleton, int index)
    {
        var entries = StaticSeveredRest.GetOrCreateValue(skeleton);
        TryRecordSeveredBone(entries, index, (skeleton.GetBoneParent(index), skeleton.GetBoneRest(index), skeleton.GetBonePose(index)));
        var global = skeleton.GetBoneGlobalPose(index);
        skeleton.SetBoneParent(index, -1);
        skeleton.SetBoneRest(index, global);
        skeleton.SetBonePosePosition(index, global.Origin);
        skeleton.SetBoneGlobalPose(index, global);
        skeleton.SetBonePoseScale(index, Vector3.Zero);
        return true;
    }

    private static bool DetachBone(ActorRagdoll ragdoll, Skeleton3D skeleton, int index)
    {
        if (!ReferenceEquals(skeleton, ragdoll.Skeleton)) return DetachBoneStatic(skeleton, index);
        if (!ragdoll.SeveredBones.Contains(index))
        {
            ragdoll.SeveredRest.Add((index, skeleton.GetBoneParent(index), skeleton.GetBoneRest(index), skeleton.GetBonePose(index)));
            DetachBoneStatic(skeleton, index);
            ragdoll.SeveredBones.Add(index);
        }
        return true;
    }

    private static void Kick(PhysicalBoneSimulator3D simulator, Vector3 origin, float magnitude)
    {
        foreach (var child in simulator.GetChildren())
        {
            if (child is not PhysicalBone3D body || !GodotObject.IsInstanceValid(body)) continue;
            var away = body.GlobalPosition - origin;
            if (away.LengthSquared() < 1e-6f) away = Vector3.Up;
            body.ApplyCentralImpulse(away.Normalized() * magnitude);
        }
    }
}
