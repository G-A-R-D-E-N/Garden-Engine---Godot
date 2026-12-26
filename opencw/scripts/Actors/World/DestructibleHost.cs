using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Destruction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal readonly record struct Destructible(string RefKey, string BaseKey, Node3D Node, DestructibleData Data);

// Requires: main thread. Stage events are queued and sent from Advance, so a handler that damages again does not recurse.
internal static class DestructibleHost
{
    private static readonly StringName FormKeyMeta = new(NpcPuppetMeta.RefKeyMeta);
    private static readonly StringName BaseKeyMeta = new(NpcPuppetMeta.BaseKeyMeta);
    private const string SwapNodeName = "DestructionModel";
    private static readonly StringName SwapMeta = new("fo4_destruction_swap");
    private static readonly StringName HiddenMeta = new("fo4_destruction_hidden");
    private static readonly StringName SwappedGroup = new("fo4_destruction_swapped");
    private static readonly Dictionary<string, DestructibleData?> ByBase = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, IReadOnlyList<string>> DebrisByKey = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, IReadOnlyList<OpenCommonwealth.Services.MaterialSubstitutionInfo>> SwapsByKey = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<ulong, Dictionary<(ulong MeshId, int Surface), (MeshInstance3D Mesh, Material? Original)>> OriginalMaterials = new();
    private static readonly Dictionary<string, string> Causes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, float> ActorHealthSeen = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<(PapyrusOwnerId Owner, int Old, int Current)> Changed = new();
    private const int MaxDebrisPerStage = 12;
    private const double DebrisLifetimeSeconds = 8.0;
    private static int _records = -1;
    private static GameSession? _session;

    public static DestructibleData? DataOf(string baseKey)
    {
        if (_records != PlayRecordAccess.RecordSessionId)
        {
            ByBase.Clear();
            DebrisByKey.Clear();
            SwapsByKey.Clear();
            _records = PlayRecordAccess.RecordSessionId;
        }
        if (ByBase.TryGetValue(baseKey, out var known)) return known;
        if (!PlayRecordAccess.TryParseFormKey(baseKey, out var key)) return null;
        var failed = false;
        if (!PlayRecordAccess.TryReadRecords(
                records => records.Winner(key) is { } record ? DestructionRecords.Read(records.Environment, record) : null,
                out var data, ex =>
                {
                    failed = true;
                    GD.PushWarning($"[Destruction] {baseKey}: destruction data not read: {ex.Message}");
                }))
            return failed ? ByBase[baseKey] = null : null;
        return ByBase[baseKey] = data;
    }

    public static bool IsDestructible(Node node)
    {
        if (!node.HasMeta(BaseKeyMeta)) return false;
        using var meta = node.GetMeta(BaseKeyMeta);
        return DataOf(meta.AsString()) is not null;
    }

    public static bool TryGet(GodotObject? collider, out Destructible target)
    {
        target = default;
        for (var node = collider as Node; node is not null; node = node.GetParent())
        {
            if (node is PlayerController || node is Node3D body && ActorCombat.Of(body) is not null) return false;
            if (node is not Node3D holder || !holder.HasMeta(FormKeyMeta) || !holder.HasMeta(BaseKeyMeta)) continue;
            using var refMeta = holder.GetMeta(FormKeyMeta);
            using var baseMeta = holder.GetMeta(BaseKeyMeta);
            var (refKey, baseKey) = (refMeta.AsString(), baseMeta.AsString());
            if (refKey.Length == 0 || DataOf(baseKey) is not { } data) return false;
            target = new Destructible(refKey, baseKey, holder, data);
            return true;
        }
        return false;
    }

    public static bool TryFind(string refKey, out Destructible target)
    {
        target = default;
        var node = ReferenceEnable.Find(refKey) ?? NifAnimationClipSource.NodeOf(refKey);
        return node is not null && TryGet(node, out target);
    }

    public static string? CauseOf(string refKey) => Causes.GetValueOrDefault(refKey);

    public static int StageOf(string refKey)
    {
        if (NativeWorldState.Current.Destruction.Of(refKey) is { } saved && DataOf(saved.BaseKey) is { } data)
            return DestructionRules.StageCount(data, saved.Health, data.Health);
        return TryFind(refKey, out _) ? 0 : -1;
    }

    public static void Clear(string refKey)
    {
        var saved = NativeWorldState.Current.Destruction.Of(refKey);
        var loaded = TryFind(refKey, out var target);
        var data = loaded ? target.Data : saved is null ? null : DataOf(saved.BaseKey);
        if (data is null) return;
        int oldStage = saved is not null ? DestructionRules.StageCount(data, saved.Health, data.Health) : 0;
        if (NativeWorldState.Current.Destruction.Remove(refKey)) DestroyedReferences.Current.Set(refKey, false);
        Causes.Remove(refKey);
        if (loaded)
        {
            RestoreOriginalMaterials(target.Node);
            ShowModel(target.Node, null, -1, null, null);
            ApplyDamageStageVisibility(target.Node, 0);
        }
        if (!ActorEnableState.IsEnabled(refKey) && ActorEnableState.SafeLink(refKey) is not { HasParent: true }) SpawnService.QueueEnabled(refKey, true);
        if (loaded && ActorRegistry.TryOwner(target.Node, out var owner)) Changed.Enqueue((owner, oldStage, 0));
    }

    public static void Repair(string refKey)
    {
        Clear(refKey);
        DestroyedReferences.Current.Set(refKey, false);
        if (Engine.GetMainLoop() is SceneTree tree) PapyrusRuntime.Find(tree.Root)?.ReferencePlayback.SendGraphEvent(refKey, "Reset");
    }

    // Typed damage is applied before the physical part.
    public static void Strike(in Destructible target, IReadOnlyList<TypedDamageChannel>? channels, double physical, string? causeRefKey)
    {
        if (channels is not { Count: > 0 }) channels = [new TypedDamageChannel(DamageType.Ballistic, physical)];
        foreach (var channel in channels.OrderBy(channel => channel.Type == DamageType.Ballistic))
            Damage(target, channel.Amount, channel.Type, bypass: false, causeRefKey);
    }

    public static bool Damage(in Destructible target, double amount, DamageType type, bool bypass, string? causeRefKey, double? actorHealth = null)
    {
        if (!GodotObject.IsInstanceValid(target.Node) || !target.Node.IsInsideTree() || !ActorEnableState.IsEnabled(target.Node)) return false;
        var saved = NativeWorldState.Current.Destruction.Of(target.RefKey);
        var step = DestructionRules.Damage(target.Data, target.Data.Health, saved?.Health,
            DestructionRules.Mitigate(target.Data, amount, type), bypass, DestroyedReferences.Current.Contains(target.RefKey), actorHealth);
        if (step is null) return false;
        if (!string.IsNullOrEmpty(causeRefKey)) Causes[target.RefKey] = causeRefKey;
        NativeWorldState.Current.Destruction.Set(target.RefKey, new DestructionState(step.Health, target.BaseKey, saved?.SwapStage ?? -1));
        if (step.Destroyed) DestroyedReferences.Current.Set(target.RefKey, true);
        if (step.NewCount > step.OldCount) RunStages(target, step);
        return true;
    }

    private static void RunStages(in Destructible target, DestructionStep step)
    {
        var runtime = Engine.GetMainLoop() is SceneTree tree ? PapyrusRuntime.Find(tree.Root) : null;
        var activeStageIndex = DestructionRules.StageIndexAt(target.Data, step.Health, target.Data.Health);
        ApplyDamageStageVisibility(target.Node, activeStageIndex);
        foreach (var position in step.Reached)
        {
            var stage = target.Data.Stages[position];
            if (stage.ModelPath is { } replacement && ActorCombat.Of(target.Node) is null && NativeWorldState.Current.Destruction.Of(target.RefKey) is { } state)
            {
                NativeWorldState.Current.Destruction.Set(target.RefKey, state with { SwapStage = position });
                ShowModel(target.Node, replacement, position, stage.MaterialSwapKey, stage.ColorRemap);
            }
            else if (stage.MaterialSwapKey is not null || stage.ColorRemap is not null)
            {
                var swapModel = target.Node.GetNodeOrNull<Node3D>(SwapNodeName);
                var applyTo = swapModel ?? target.Node;
                var materialOwner = swapModel is null ? target.Node : null;
                if (swapModel is null && NativeWorldState.Current.Destruction.Of(target.RefKey) is { } matState)
                {
                    NativeWorldState.Current.Destruction.Set(target.RefKey, matState with { SwapStage = position });
                    target.Node.SetMeta(SwapMeta, position);
                }
                ApplyMaterialSwap(applyTo, stage.MaterialSwapKey, materialOwner);
                ApplyColorRemap(applyTo, stage.ColorRemap, materialOwner);
            }
            if (stage.Has(DestructionStageFlags.Disable)) SpawnService.QueueEnabled(target.RefKey, false);
            if (stage.ExplosionKey is { } explosion)
            {
                var anchor = ActorRegistry.Player?.RefKey ?? target.RefKey;
                runtime?.Hazards.PlaceAtPosition(anchor, target.RefKey, explosion, BlastOriginOf(target.Node));
            }
            if (stage.DebrisKey is { } debrisKey && stage.DebrisCount > 0)
                SpawnDebris(target.Node, debrisKey, stage.DebrisCount);
            if (stage.SequenceName is { } sequence && runtime is not null && !runtime.ReferencePlayback.SendGraphEvent(target.RefKey, sequence))
                PlaySequence(target.Node, sequence);
        }
        if (ActorRegistry.TryOwner(target.Node, out var owner)) Changed.Enqueue((owner, step.OldCount, step.NewCount));
    }

    // Requires: main thread. The baked parts are hidden rather than freed, so a repair or an older save can bring them back.
    private static void ShowModel(Node3D holder, string? modelPath, int stage, string? materialSwapKey, float? colorRemap)
    {
        holder.SetMeta(SwapMeta, stage);
        Node3D? model = null;
        if (modelPath is not null)
        {
            var path = PlacedModels.BakedTscnPath(modelPath, AssetCachePaths.Root);
            if (ResourceLoader.Exists(path)) model = GD.Load<PackedScene>(path)?.Instantiate() as Node3D;
            if (model is null)
            {
                GD.PushWarning($"[Destruction] {modelPath} is not converted, the object keeps its model");
                return;
            }
        }
        if (holder.GetNodeOrNull(SwapNodeName) is { } previous)
        {
            holder.RemoveChild(previous);
            previous.QueueFree();
        }
        foreach (var child in holder.GetChildren())
            if (child is Node3D part && part.Owner == holder)
                SetShown(part, model is null);
        if (model is null) return;
        model.Name = SwapNodeName;
        ApplyMaterialSwap(model, materialSwapKey, null);
        ApplyColorRemap(model, colorRemap, null);
        holder.AddChild(model);
        holder.AddToGroup(SwappedGroup);
    }

    private static void ApplyDamageStageVisibility(Node3D root, int activeStageIndex)
    {
        foreach (var child in root.FindChildren("*", nameof(Node3D), true, false))
        {
            if (child is not Node3D part || !DestructionRules.TryParseDamageStageNodeName(part.Name.ToString(), out var nodeStage)) continue;
            bool shouldShow = activeStageIndex == 0 ? nodeStage == 0 : nodeStage == activeStageIndex;
            SetShown(part, shouldShow);
        }
    }

    private static Vector3 BlastOriginOf(Node3D node)
    {
        foreach (var child in node.FindChildren("*", nameof(Node3D), true, false))
            if (child is Node3D marker && marker.IsInsideTree() && DestructionRules.IsBlastNodeName(marker.Name.ToString()))
                return marker.GlobalPosition;
        return PointWithin(node);
    }

    private static void ApplyMaterialSwap(Node3D root, string? swapKey, Node3D? materialOwner)
    {
        if (string.IsNullOrWhiteSpace(swapKey)) return;
        if (!SwapsByKey.TryGetValue(swapKey, out var subs))
        {
            if (!PlayRecordAccess.TryParseFormKey(swapKey, out var key)) return;
            if (!PlayRecordAccess.TryReadRecords(
                    records => records.Winner(key) is { } rec
                        ? records.Environment.MaterialSwap(rec)
                            .Select(s => new MaterialSubstitutionInfo(s.OriginalMaterial, s.ReplacementMaterial, s.ColorRemappingIndex))
                            .ToList()
                        : null,
                    out var loaded))
            {
                return;
            }
            subs = loaded ?? [];
            SwapsByKey[swapKey] = subs;
        }
        if (subs.Count == 0) return;
        foreach (var child in root.FindChildren("*", nameof(MeshInstance3D), true, false))
        {
            if (child is not MeshInstance3D mesh || mesh.Mesh is null) continue;
            for (int s = 0; s < mesh.Mesh.GetSurfaceCount(); s++)
            {
                var mat = mesh.GetActiveMaterial(s);
                if (mat is null) continue;
                var name = mat.ResourceName;
                foreach (var sub in subs)
                {
                    if (string.IsNullOrEmpty(sub.Original) || !name.Contains(sub.Original, StringComparison.OrdinalIgnoreCase)) continue;
                    var working = mat;
                    if (sub.ColorRemappingIndex is { } remap
                        && ApplyColorRemapToMaterial(materialOwner, mesh, s, mat, remap) is { } remapped)
                    {
                        working = remapped;
                    }
                    if (!string.IsNullOrEmpty(sub.Replacement) && TextureService.ResolveMaterial("", sub.Replacement, "") is OpenCommonwealth.Services.Materials.BgsmData bgsm
                        && !string.IsNullOrEmpty(bgsm.DiffuseTexture))
                    {
                        var dds = TextureService.ResolveDdsPath("", bgsm.DiffuseTexture, "");
                        if (TextureBuild.FromDds(dds, bgsm.DiffuseTexture, TextureRole.Albedo) is { } tex)
                        {
                            var copy = ReferenceEquals(working, mat) ? mat.Duplicate() as Material : working;
                            if (copy is StandardMaterial3D std) std.AlbedoTexture = tex;
                            else if (copy is ShaderMaterial sh) sh.SetShaderParameter("albedo_tex", tex);
                            if (copy is not null)
                            {
                                SaveOriginalMaterial(materialOwner, mesh, s);
                                mesh.SetSurfaceOverrideMaterial(s, copy);
                            }
                        }
                    }
                    break;
                }
            }
        }
    }

    private static void ApplyColorRemap(Node3D root, float? colorRemap, Node3D? materialOwner)
    {
        if (colorRemap is not { } remap || !float.IsFinite(remap)) return;
        foreach (var child in root.FindChildren("*", nameof(MeshInstance3D), true, false))
        {
            if (child is not MeshInstance3D mesh || mesh.Mesh is null) continue;
            for (int s = 0; s < mesh.Mesh.GetSurfaceCount(); s++)
                if (mesh.GetActiveMaterial(s) is { } mat)
                    ApplyColorRemapToMaterial(materialOwner, mesh, s, mat, remap);
        }
    }

    private static Material? ApplyColorRemapToMaterial(Node3D? owner, MeshInstance3D mesh, int surface, Material mat, float remap)
    {
        if (mat.Duplicate() is not Material copy) return null;
        float t = Math.Clamp(remap, 0f, 1f);
        var tint = new Color(1f - 0.35f * t, 1f - 0.4f * t, 1f - 0.45f * t);
        if (copy is ShaderMaterial shader)
            shader.SetShaderParameter("color_remap_index", remap);
        else if (copy is StandardMaterial3D std)
            std.AlbedoColor *= tint;
        SaveOriginalMaterial(owner, mesh, surface);
        mesh.SetSurfaceOverrideMaterial(surface, copy);
        return copy;
    }

    private static void SaveOriginalMaterial(Node3D? owner, MeshInstance3D mesh, int surface)
    {
        if (owner is null || !GodotObject.IsInstanceValid(owner) || !GodotObject.IsInstanceValid(mesh)) return;
        var ownerId = owner.GetInstanceId();
        if (!OriginalMaterials.TryGetValue(ownerId, out var saved))
            OriginalMaterials[ownerId] = saved = new();
        var key = (mesh.GetInstanceId(), surface);
        if (saved.TryGetValue(key, out var existing) && GodotObject.IsInstanceValid(existing.Mesh)) return;
        saved[key] = (mesh, mesh.GetSurfaceOverrideMaterial(surface));
    }

    private static void PruneOriginalMaterials()
    {
        if (OriginalMaterials.Count == 0) return;
        List<ulong>? deadOwners = null;
        foreach (var (ownerId, saved) in OriginalMaterials)
        {
            if (GodotObject.InstanceFromId(ownerId) is not Node3D owner || !GodotObject.IsInstanceValid(owner))
            {
                (deadOwners ??= new()).Add(ownerId);
                continue;
            }
            List<(ulong MeshId, int Surface)>? deadMeshes = null;
            foreach (var (key, entry) in saved)
                if (!GodotObject.IsInstanceValid(entry.Mesh))
                    (deadMeshes ??= new()).Add(key);
            if (deadMeshes is not null)
                foreach (var key in deadMeshes)
                    saved.Remove(key);
            if (saved.Count == 0)
                (deadOwners ??= new()).Add(ownerId);
        }
        if (deadOwners is not null)
            foreach (var ownerId in deadOwners)
                OriginalMaterials.Remove(ownerId);
    }

    private static void RestoreOriginalMaterials(Node3D owner)
    {
        if (!OriginalMaterials.Remove(owner.GetInstanceId(), out var saved)) return;
        foreach (var (key, entry) in saved)
            if (GodotObject.IsInstanceValid(entry.Mesh))
                entry.Mesh.SetSurfaceOverrideMaterial(key.Surface, entry.Original);
    }

    private static void SpawnDebris(Node3D target, string debrisKey, int count)
    {
        var models = DebrisModelsOf(debrisKey);
        if (models.Count == 0 || target.GetTree()?.CurrentScene is not Node3D scene) return;
        int spawnCount = Math.Clamp(count, 1, MaxDebrisPerStage);
        var origin = BlastOriginOf(target);
        for (int i = 0; i < spawnCount; i++)
        {
            var modelPath = models[i % models.Count];
            var packedPath = PlacedModels.BakedTscnPath(modelPath, AssetCachePaths.Root);
            if (!ResourceLoader.Exists(packedPath) || GD.Load<PackedScene>(packedPath)?.Instantiate() is not Node3D piece) continue;
            piece.Name = $"DestructionDebris{i}";
            scene.AddChild(piece);
            var jitter = new Vector3((GD.Randf() - 0.5f) * 0.4f, GD.Randf() * 0.3f, (GD.Randf() - 0.5f) * 0.4f);
            piece.GlobalPosition = origin + jitter;
            var dir = new Vector3(GD.Randf() - 0.5f, 0.5f + GD.Randf() * 0.6f, GD.Randf() - 0.5f).Normalized();
            var impulse = dir * (2.5f + GD.Randf() * 3.5f);
            if (piece is RigidBody3D rb)
            {
                rb.ApplyCentralImpulse(impulse);
            }
            else if (piece.FindChildren("*", nameof(RigidBody3D), true, false).FirstOrDefault() is RigidBody3D childRb)
            {
                childRb.ApplyCentralImpulse(impulse);
            }
            var timer = scene.GetTree()?.CreateTimer(DebrisLifetimeSeconds);
            if (timer is not null) timer.Timeout += () => { if (GodotObject.IsInstanceValid(piece)) piece.QueueFree(); };
        }
    }

    private static IReadOnlyList<string> DebrisModelsOf(string debrisKey)
    {
        if (DebrisByKey.TryGetValue(debrisKey, out var cached)) return cached;
        if (!PlayRecordAccess.TryParseFormKey(debrisKey, out var key)) return [];
        if (!PlayRecordAccess.TryReadRecords(
                records => records.Winner(key) is { } rec
                    ? DestructionRules.ParseDebrisModels(records.Environment.ReadPayload(rec).Subrecords)
                    : null,
                out var parsed))
        {
            return [];
        }
        IReadOnlyList<string> models = parsed ?? [];
        DebrisByKey[debrisKey] = models;
        return models;
    }

    private static void SetShown(Node3D part, bool shown)
    {
        if (part is CollisionShape3D shape)
        {
            if (!shown && !shape.Disabled)
            {
                shape.Disabled = true;
                shape.SetMeta(HiddenMeta, true);
            }
            else if (shown && shape.HasMeta(HiddenMeta))
            {
                shape.Disabled = false;
                shape.RemoveMeta(HiddenMeta);
            }
            return;
        }
        if (!shown && part.Visible)
        {
            part.Visible = false;
            part.SetMeta(HiddenMeta, true);
        }
        else if (shown && part.HasMeta(HiddenMeta))
        {
            part.Visible = true;
            part.RemoveMeta(HiddenMeta);
        }
        foreach (var found in part.FindChildren("*", nameof(CollisionShape3D), true, false))
            if (found is CollisionShape3D nested)
                SetShown(nested, shown);
    }

    private static void Reload(string refKey, int swapStage, DestructibleData data)
    {
        if (ReferenceEnable.Find(refKey) is not { } node) return;
        if (swapStage >= 0 && swapStage < data.Stages.Count)
        {
            using var shown = node.GetMeta(SwapMeta, -1);
            if (shown.AsInt32() != swapStage)
            {
                var stage = data.Stages[swapStage];
                if (stage.ModelPath is not null)
                {
                    ShowModel(node, stage.ModelPath, swapStage, stage.MaterialSwapKey, stage.ColorRemap);
                }
                else if (stage.MaterialSwapKey is not null || stage.ColorRemap is not null)
                {
                    node.SetMeta(SwapMeta, swapStage);
                    ApplyMaterialSwap(node, stage.MaterialSwapKey, node);
                    ApplyColorRemap(node, stage.ColorRemap, node);
                }
            }
        }
        if (node.GetNodeOrNull(SwapNodeName) is null && NativeWorldState.Current.Destruction.Of(refKey) is { } state)
            ApplyDamageStageVisibility(node, DestructionRules.StageIndexAt(data, state.Health, data.Health));
    }

    private static Vector3 PointWithin(Node3D node)
    {
        var area = BoundsOf(node);
        return area.Position + new Vector3(area.Size.X * GD.Randf(), area.Size.Y * GD.Randf(), area.Size.Z * GD.Randf());
    }

    public static Aabb BoundsOf(Node3D node)
    {
        Aabb? bounds = null;
        foreach (var child in node.FindChildren("*", nameof(VisualInstance3D), true, false))
            if (child is GeometryInstance3D mesh && mesh.IsInsideTree())
            {
                var box = mesh.GlobalTransform * mesh.GetAabb();
                bounds = bounds is { } held ? held.Merge(box) : box;
            }
        return bounds ?? new Aabb(node.GlobalPosition, Vector3.Zero);
    }

    private static void PlaySequence(Node3D node, string sequence)
    {
        foreach (var child in node.FindChildren("*", nameof(AnimationPlayer), true, false))
            if (child is AnimationPlayer player)
                foreach (var name in player.GetAnimationList())
                    if (string.Equals(name, sequence, StringComparison.OrdinalIgnoreCase))
                        player.Play(name);
    }

    public static void Advance(double delta, GameSession session)
    {
        if (!ReferenceEquals(_session, session))
        {
            if (_session is not null) Reset();
            _session = session;
        }
        PruneOriginalMaterials();
        BurnDown(delta);
        WatchActors();
        while (Changed.TryDequeue(out var change))
            session.SendToReferenceAndAliases("OnDestructionStageChanged", change.Owner,
                [PapyrusValue.FromInt(change.Old), PapyrusValue.FromInt(change.Current)]);
    }

    private static void BurnDown(double delta)
    {
        foreach (var (refKey, state) in NativeWorldState.Current.Destruction.All())
        {
            if (DataOf(state.BaseKey) is not { } data) continue;
            Reload(refKey, state.SwapStage, data);
            var rate = DestructionRules.SelfDamageAt(data, state.Health, data.Health);
            if (rate > 0 && TryFind(refKey, out var target)) Damage(target, rate * delta, DamageType.Ballistic, bypass: true, null);
        }
    }

    private static void WatchActors()
    {
        foreach (var actor in ActorRegistry.Npcs())
        {
            if (DataOf(actor.NpcKey) is not { } data || !GodotObject.IsInstanceValid(actor.Node)) continue;
            if (ActorCombat.Of(actor.Node) is not { State: { Health: { } health, MaxHealth: > 0 and var max } }) continue;
            var seen = ActorHealthSeen.GetValueOrDefault(actor.RefKey, health);
            ActorHealthSeen[actor.RefKey] = health;
            if (health < seen)
                Damage(new Destructible(actor.RefKey, actor.NpcKey, actor.Node, data), data.Health * (double)(seen - health) / max,
                    DamageType.Ballistic, bypass: true, null, data.Health * (double)Math.Max(0, health) / max);
        }
    }

    private static void Reset()
    {
        foreach (var saved in OriginalMaterials.Values)
            foreach (var (key, entry) in saved)
                if (GodotObject.IsInstanceValid(entry.Mesh))
                    entry.Mesh.SetSurfaceOverrideMaterial(key.Surface, entry.Original);
        OriginalMaterials.Clear();
        if (Engine.GetMainLoop() is SceneTree tree)
            foreach (var node in tree.GetNodesInGroup(SwappedGroup))
                if (node is Node3D holder)
                    ShowModel(holder, null, -1, null, null);
        Changed.Clear();
        Causes.Clear();
        ActorHealthSeen.Clear();
    }
}
