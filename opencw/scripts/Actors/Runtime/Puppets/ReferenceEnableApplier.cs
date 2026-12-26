using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Placement;

namespace OpenCommonwealth;

internal static class ReferenceEnableApplier
{
    internal const string AppliedMeta = "fo4_enable_applied";
    private const string WasVisibleMeta = "fo4_enable_was_visible";
    private const string WasProcessMeta = "fo4_enable_was_process";
    private const string WasLayerMeta = "fo4_enable_was_layer";
    private const string WasMaskMeta = "fo4_enable_was_mask";
    internal static readonly StringName AppliedMetaSn = new(AppliedMeta);
    private static readonly StringName WasVisibleMetaSn = new(WasVisibleMeta);
    private static readonly StringName WasProcessMetaSn = new(WasProcessMeta);
    internal static readonly StringName WasLayerMetaSn = new(WasLayerMeta);
    internal static readonly StringName WasMaskMetaSn = new(WasMaskMeta);
    private static readonly StringName FurnitureGroupSn = new("furniture");
    private static StringName? _formKeyMetaSn;
    private static StringName? _puppetsNameSn;
    private static StringName? _markerGroupSn;
    private static StringName? _disabledMetaSn;
    private static StringName? _parentMetaSn;
    private static StringName? _oppositeMetaSn;
    private static StringName? _popInMetaSn;
    private static StringName FormKeyMetaSn => _formKeyMetaSn ??= new(CellTscnWriter.FormKeyMeta);
    private static StringName PuppetsNameSn => _puppetsNameSn ??= new(NpcPuppetMeta.PuppetsName);
    private static StringName MarkerGroupSn => _markerGroupSn ??= new(NpcPuppetMeta.MarkerGroup);
    private static StringName DisabledMetaSn => _disabledMetaSn ??= new(ActorEnableState.DisabledMeta);
    private static StringName ParentMetaSn => _parentMetaSn ??= new(ActorEnableState.ParentMeta);
    private static StringName OppositeMetaSn => _oppositeMetaSn ??= new(ActorEnableState.OppositeMeta);
    private static StringName PopInMetaSn => _popInMetaSn ??= new(ActorEnableState.PopInMeta);

    internal static bool IsSwitchedOff(Node node)
    {
        using var applied = node.GetMeta(AppliedMetaSn, true);
        return !applied.AsBool();
    }

    internal static void Collect(Node node, List<Node3D> found, List<Node3D>? markers = null)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        var puppets = PuppetsNameSn;
        var formKey = FormKeyMetaSn;
        var marker = MarkerGroupSn;
        CollectRecursive(node, found, markers, puppets, formKey, marker, depth: 0);
    }

    internal static bool IsNonFormKeyLeaf(Node child, StringName formKey) =>
        child is CollisionShape3D or OccluderInstance3D or NavigationRegion3D or NavigationObstacle3D
            or MultiMeshInstance3D or ReflectionProbe or AudioStreamPlayer3D or GpuParticles3D
            or AnimationPlayer or Skeleton3D
            || (child is StaticBody3D && !child.HasMeta(formKey));

    private static void CollectRecursive(Node node, List<Node3D> found, List<Node3D>? markers, StringName puppets, StringName formKey, StringName marker, int depth)
    {
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
        {
            var child = node.GetChild(i);
            if (!GodotObject.IsInstanceValid(child) || child.IsQueuedForDeletion()) continue;
            if (IsNonFormKeyLeaf(child, formKey)) continue;
            if (depth == 0 && child.Name == puppets) continue;
            if (child is Node3D item && item.HasMeta(formKey))
            {
                if (!item.IsInGroup(marker)) found.Add(item);
                else markers?.Add(item);
                CollectKeyedLightChildren(item, found, formKey);
                continue;
            }
            if (child.GetChildCount() > 0) CollectRecursive(child, found, markers, puppets, formKey, marker, depth + 1);
        }
    }

    private static void CollectKeyedLightChildren(Node3D parent, List<Node3D> found, StringName formKey)
    {
        for (int i = 0, count = parent.GetChildCount(); i < count; i++)
        {
            if (parent.GetChild(i) is Light3D light && GodotObject.IsInstanceValid(light)
                && !light.IsQueuedForDeletion() && light.HasMeta(formKey))
            {
                found.Add(light);
            }
        }
    }

    internal static string ReadFormKey(Node3D node)
    {
        if (!GodotObject.IsInstanceValid(node) || !node.HasMeta(FormKeyMetaSn)) return string.Empty;
        using var meta = node.GetMeta(FormKeyMetaSn);
        return meta.AsString();
    }

    internal static IDisposable RegisterLink(EnableStateRegistry<string> registry, string key, ReferenceEnable.WorldRefHandle handle) =>
        RegisterLink(registry, key, handle, ActorEnableState.TrySafeLink(key) ?? ReadLinkFromMeta(handle.Node));

    internal static IDisposable RegisterLink(EnableStateRegistry<string> registry, string key, ReferenceEnable.WorldRefHandle handle, EnableLink<string> link)
    {
        var node = handle.Node;
        return registry.Register(key, link, enabled =>
        {
            if (GodotObject.IsInstanceValid(node)) handle.Changed += Apply(node, key, link, enabled);
        });
    }

    internal static EnableLink<string> ReadLinkFromMeta(Node3D node)
    {
        bool disabled = false;
        if (node.HasMeta(DisabledMetaSn))
        {
            using var disabledMeta = node.GetMeta(DisabledMetaSn);
            disabled = disabledMeta.AsBool();
        }
        string parent = "";
        if (node.HasMeta(ParentMetaSn))
        {
            using var parentMeta = node.GetMeta(ParentMetaSn);
            parent = parentMeta.AsString();
        }
        bool opposite = false;
        if (parent.Length > 0 && node.HasMeta(OppositeMetaSn))
        {
            using var oppositeMeta = node.GetMeta(OppositeMetaSn);
            opposite = oppositeMeta.AsBool();
        }
        bool popIn = false;
        if (parent.Length > 0 && node.HasMeta(PopInMetaSn))
        {
            using var popInMeta = node.GetMeta(PopInMetaSn);
            popIn = popInMeta.AsBool();
        }
        return EnableLink<string>.Of(disabled, parent, opposite, popIn);
    }

    internal static void SyncActorAudio(string key) =>
        RefLoopAudio.Apply(key, ActorEnableState.StateOf(key) == true);

    internal static void DisableBodiesForDisabledNode(Node node)
    {
        if (!GodotObject.IsInstanceValid(node) || node.ProcessMode != Node.ProcessModeEnum.Disabled) return;
        SetBodiesInSubtree(node, false);
    }

    internal static int ApplyCurrent(Node3D node)
    {
        if (!GodotObject.IsInstanceValid(node)) return 0;
        string key = ReadFormKey(node);
        return Apply(node, key, null, ActorEnableState.IsEnabled(key));
    }

    private static int Apply(Node3D node, string key, EnableLink<string>? knownLink, bool withOverrides)
    {
        if (!GodotObject.IsInstanceValid(node)) return 0;
        bool applied = node.HasMeta(AppliedMetaSn);
        bool? ownOverride = ActorEnableState.StateOf(key);
        bool wasVisible = node.Visible;
        var wasProcess = node.ProcessMode;
        if (!applied && withOverrides && ownOverride == null && wasVisible && wasProcess != Node.ProcessModeEnum.Disabled
            && knownLink is { HasParent: false, InitiallyDisabled: false })
            return 0;
        bool? appliedOverride = null;
        if (applied)
        {
            using var appliedMeta = node.GetMeta(AppliedMetaSn);
            appliedOverride = appliedMeta.AsBool();
            using var visMeta = node.GetMeta(WasVisibleMetaSn);
            wasVisible = visMeta.AsBool();
            using var procMeta = node.GetMeta(WasProcessMetaSn);
            wasProcess = (Node.ProcessModeEnum)procMeta.AsInt32();
        }
        bool enabledByMeta = knownLink is { HasParent: false } flatLink
            ? !flatLink.InitiallyDisabled
            : ActorEnableState.IsEnabled(node, false);
        var snapshot = new ReferenceEnableSnapshot(
            appliedOverride,
            wasVisible,
            wasProcess == Node.ProcessModeEnum.Disabled,
            enabledByMeta,
            ownOverride != null,
            withOverrides,
            node is Light3D);
        bool checkFurniture = !withOverrides || !wasVisible || wasProcess == Node.ProcessModeEnum.Disabled || !enabledByMeta;
        var decision = ReferenceEnableApplyPolicy.Decide(snapshot, checkFurniture && node.IsInGroup(FurnitureGroupSn));
        if (decision.ShouldEvictFurniture) FurnitureOccupancy.Shared.Evict(FurnitureLookup.OccupancyKey(node));
        if (decision.Action == ReferenceEnableAction.RestoreOriginal) return Restore(node, wasVisible, wasProcess);
        if (decision.Action == ReferenceEnableAction.NoChange) return 0;
        if (decision.ShouldSaveOriginals)
        {
            node.SetMeta(WasVisibleMetaSn, wasVisible);
            node.SetMeta(WasProcessMetaSn, (int)wasProcess);
        }
        node.SetMeta(AppliedMetaSn, decision.WantEnabled);
        ActorRegistry.InvalidateNpcSnapshot();
        node.Visible = decision.WantEnabled;
        node.ProcessMode = decision.WantEnabled ? Node.ProcessModeEnum.Inherit : Node.ProcessModeEnum.Disabled;
        SetBodies(node, decision.WantEnabled);
        return 1;
    }

    private static int Restore(Node3D node, bool wasVisible, Node.ProcessModeEnum wasProcess)
    {
        node.Visible = wasVisible;
        node.ProcessMode = wasProcess;
        SetBodies(node, wasProcess != Node.ProcessModeEnum.Disabled);
        node.RemoveMeta(AppliedMetaSn);
        ActorRegistry.InvalidateNpcSnapshot();
        node.RemoveMeta(WasVisibleMetaSn);
        node.RemoveMeta(WasProcessMetaSn);
        return 1;
    }

    private static void SetBodies(Node3D node, bool enabled)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        SetBodiesInSubtree(node, enabled);
    }

    private static void SetBodiesInSubtree(Node node, bool enabled)
    {
        if (node is CollisionObject3D self) SetBody(self, enabled);
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
        {
            var child = node.GetChild(i);
            if (GodotObject.IsInstanceValid(child)) SetBodiesInSubtree(child, enabled);
        }
    }

    internal static event Action<Area3D>? TriggerVolumeDisabled;

    private static void SetBody(CollisionObject3D body, bool enabled)
    {
        if (!GodotObject.IsInstanceValid(body)) return;
        var action = ReferenceEnableApplyPolicy.DecideBodyAction(enabled, body.HasMeta(WasLayerMetaSn));
        if (action == CollisionBodyAction.NoChange) return;
        if (action == CollisionBodyAction.RestoreSaved)
        {
            using var layerMeta = body.GetMeta(WasLayerMetaSn);
            using var maskMeta = body.GetMeta(WasMaskMetaSn);
            body.CollisionLayer = layerMeta.AsUInt32();
            body.CollisionMask = maskMeta.AsUInt32();
            body.RemoveMeta(WasLayerMetaSn);
            body.RemoveMeta(WasMaskMetaSn);
            return;
        }
        if (action == CollisionBodyAction.SaveAndDisable)
        {
            body.SetMeta(WasLayerMetaSn, (long)body.CollisionLayer);
            body.SetMeta(WasMaskMetaSn, (long)body.CollisionMask);
        }
        body.CollisionLayer = 0;
        body.CollisionMask = 0;
        if (body is Area3D volume) TriggerVolumeDisabled?.Invoke(volume);
    }
}
