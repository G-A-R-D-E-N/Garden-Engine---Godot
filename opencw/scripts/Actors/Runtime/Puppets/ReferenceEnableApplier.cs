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

    internal static void Collect(Node node, List<Node3D> found)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
        {
            var child = node.GetChild(i);
            if (!GodotObject.IsInstanceValid(child) || child.Name == NpcPuppetMeta.PuppetsName || child.IsQueuedForDeletion()) continue;
            if (child is Node3D item && item.HasMeta(CellTscnWriter.FormKeyMeta) && !item.IsInGroup(NpcPuppetMeta.MarkerGroup)) found.Add(item);
            Collect(child, found);
        }
    }

    internal static string ReadFormKey(Node3D node)
    {
        if (!GodotObject.IsInstanceValid(node) || !node.HasMeta(CellTscnWriter.FormKeyMeta)) return string.Empty;
        using var meta = node.GetMeta(CellTscnWriter.FormKeyMeta);
        return meta.AsString();
    }

    internal static IDisposable RegisterLink(EnableStateRegistry<string> registry, string key, Node3D node, Action<int> onChanged)
    {
        EnableLink<string> link;
        if (ActorEnableState.SafeLink(key) is { } existing)
        {
            link = existing;
        }
        else
        {
            using var disabledMeta = node.GetMeta(ActorEnableState.DisabledMeta, false);
            using var parentMeta = node.GetMeta(ActorEnableState.ParentMeta, "");
            using var oppositeMeta = node.GetMeta(ActorEnableState.OppositeMeta, false);
            link = EnableLink<string>.Of(disabledMeta.AsBool(), parentMeta.AsString(), oppositeMeta.AsBool());
        }
        return registry.Register(key, link, enabled =>
        {
            if (GodotObject.IsInstanceValid(node)) onChanged(Apply(node, enabled));
        });
    }

    internal static void SyncActorAudio(string key) =>
        RefLoopAudio.Apply(key, ActorEnableState.StateOf(key) == true);

    internal static void DisableBodiesForDisabledNode(Node node)
    {
        if (!GodotObject.IsInstanceValid(node) || node.ProcessMode != Node.ProcessModeEnum.Disabled) return;
        if (node is CollisionObject3D self) SetBody(self, false);
        foreach (var child in node.FindChildren("*", "CollisionObject3D", true, false))
            if (child is CollisionObject3D body) SetBody(body, false);
    }

    internal static int ApplyCurrent(Node3D node) =>
        GodotObject.IsInstanceValid(node) ? Apply(node, ActorEnableState.IsEnabled(ReadFormKey(node))) : 0;

    private static int Apply(Node3D node, bool withOverrides)
    {
        if (!GodotObject.IsInstanceValid(node)) return 0;
        bool applied = node.HasMeta(AppliedMeta);
        string key = ReadFormKey(node);
        bool? appliedOverride = null;
        bool wasVisible = node.Visible;
        var wasProcess = node.ProcessMode;
        if (applied)
        {
            using var appliedMeta = node.GetMeta(AppliedMeta);
            appliedOverride = appliedMeta.AsBool();
            using var visMeta = node.GetMeta(WasVisibleMeta);
            wasVisible = visMeta.AsBool();
            using var procMeta = node.GetMeta(WasProcessMeta);
            wasProcess = (Node.ProcessModeEnum)procMeta.AsInt32();
        }
        var snapshot = new ReferenceEnableSnapshot(
            appliedOverride,
            wasVisible,
            wasProcess == Node.ProcessModeEnum.Disabled,
            ActorEnableState.IsEnabled(node, false),
            ActorEnableState.StateOf(key) != null,
            withOverrides,
            node is Light3D);
        var decision = ReferenceEnableApplyPolicy.Decide(snapshot, node.IsInGroup("furniture"));
        if (decision.ShouldEvictFurniture) FurnitureOccupancy.Shared.Evict(FurnitureLookup.OccupancyKey(node));
        if (decision.Action == ReferenceEnableAction.RestoreOriginal) return Restore(node, wasVisible, wasProcess);
        if (decision.Action == ReferenceEnableAction.NoChange) return 0;
        if (decision.ShouldSaveOriginals)
        {
            node.SetMeta(WasVisibleMeta, wasVisible);
            node.SetMeta(WasProcessMeta, (int)wasProcess);
        }
        node.SetMeta(AppliedMeta, decision.WantEnabled);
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
        node.RemoveMeta(AppliedMeta);
        node.RemoveMeta(WasVisibleMeta);
        node.RemoveMeta(WasProcessMeta);
        return 1;
    }

    private static void SetBodies(Node3D node, bool enabled)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        if (node is CollisionObject3D self) SetBody(self, enabled);
        foreach (var child in node.FindChildren("*", "CollisionObject3D", true, false))
            if (child is CollisionObject3D body) SetBody(body, enabled);
    }

    private static void SetBody(CollisionObject3D body, bool enabled)
    {
        if (!GodotObject.IsInstanceValid(body)) return;
        var action = ReferenceEnableApplyPolicy.DecideBodyAction(enabled, body.HasMeta(WasLayerMeta));
        if (action == CollisionBodyAction.NoChange) return;
        if (action == CollisionBodyAction.RestoreSaved)
        {
            using var layerMeta = body.GetMeta(WasLayerMeta);
            using var maskMeta = body.GetMeta(WasMaskMeta);
            body.CollisionLayer = layerMeta.AsUInt32();
            body.CollisionMask = maskMeta.AsUInt32();
            body.RemoveMeta(WasLayerMeta);
            body.RemoveMeta(WasMaskMeta);
            return;
        }
        if (action == CollisionBodyAction.SaveAndDisable)
        {
            body.SetMeta(WasLayerMeta, (long)body.CollisionLayer);
            body.SetMeta(WasMaskMeta, (long)body.CollisionMask);
        }
        body.CollisionLayer = 0;
        body.CollisionMask = 0;
    }
}
