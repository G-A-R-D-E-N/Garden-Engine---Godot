using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Services.Worldspace;
using Slot = OpenCommonwealth.Services.Worldspace.CellResidency.Slot;

namespace OpenCommonwealth;

internal sealed class HlodCellRetirement
{
    private static readonly StringName RetireFormKeyMeta = CellTscnWriter.FormKeyMeta;
    private readonly HashSet<int> _owned = new();

    public void RetireSlot(
        Action<Node> detachCellScripts,
        HlodRenderer? hlod,
        HlodSlotResidency<Slot> residency,
        bool fadeFullDetail,
        double clock,
        int generation,
        HlodOwner owner,
        Slot slot,
        Dictionary<Vector2I, Slot> cellSlots,
        Dictionary<Vector2I, Slot> persSlots,
        Action<Slot> discardSlot,
        Action<Node3D> releaseActors,
        Action<Slot> onSlotDiscarded)
    {
        if (hlod == null || slot.Root == null || hlod.FadeSeconds <= 0 || !residency.HlodPresent.Contains(slot))
        {
            discardSlot(slot);
            return;
        }
        var dict = slot.IsPersistent ? persSlots : cellSlots;
        if (dict.TryGetValue(slot.Key, out var current) && ReferenceEquals(current, slot)) dict.Remove(slot.Key);
        detachCellScripts(slot.Root);
        if (!Engine.IsEditorHint()) StreamedCellHooks.NotifyCellRemembering(slot.Root);
        releaseActors(slot.Root);
        ReferenceEnable.Forget(slot.Root);
        PackageRefIndex.Forget(slot.Root);
        slot.Root.ProcessMode = Node.ProcessModeEnum.Disabled;
        DisableRetiringPhysicsAndNav(slot.Root);
        onSlotDiscarded(slot);
        if (fadeFullDetail) StartFullFade(hlod, residency, clock, generation, owner, slot, fadeIn: false);
        slot.HlodGeometry = null;
        residency.Retirements.Add(slot, clock + hlod.FullRetireDelay(owner), clock);
    }

    public static void FinishRetiring(
        HlodRenderer? hlod,
        HlodSlotResidency<Slot> residency,
        double clock,
        bool force,
        Func<Slot, HlodOwner> ownerOf,
        Action<Slot> releaseScene)
    {
        residency.Retirements.Finish(force, clock,
            (slot, started) => hlod != null && !hlod.FullSettled(ownerOf(slot))
                && clock - started < hlod.WorstCaseFullDelay + 1,
            slot => hlod!.FullRetireDelay(ownerOf(slot)), 1.0 / HlodState.TicksPerSecond,
            slot =>
            {
                if (slot.Root != null && GodotObject.IsInstanceValid(slot.Root)) slot.Root.QueueFree();
                slot.Root = null;
                releaseScene(slot);
            },
            maxPerFrame: force ? int.MaxValue : 1);
    }

    private static void DisableRetiringPhysicsAndNav(Node root)
    {
        int count = root.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = root.GetChild(i);
            if (child is CollisionShape3D or OccluderInstance3D or Light3D or ReflectionProbe or MultiMeshInstance3D)
                continue;
            if (child is CollisionObject3D body)
            {
                body.CollisionLayer = 0;
                body.CollisionMask = 0;
            }
            else if (child is NavigationRegion3D region)
                region.Enabled = false;
            else if (child is NavigationLink3D link)
                link.Enabled = false;
            if (child.GetChildCount() > 0)
                DisableRetiringPhysicsAndNav(child);
        }
    }

    public void StartFullFade(HlodRenderer hlod, HlodSlotResidency<Slot> residency, double clock, int generation, HlodOwner owner, Slot slot, bool fadeIn)
    {
        var geometry = GeometryOf(hlod, generation, owner, slot);
        residency.StartFade(slot.Root!, geometry.Instances, geometry.Objects, fadeIn, clock, hlod);
    }

    private HlodGeometry GeometryOf(HlodRenderer hlod, int generation, HlodOwner owner, Slot slot)
    {
        if (slot.HlodGeometry is { } cached && cached.Generation == generation && cached.Root == slot.Root) return cached;
        var geometry = new HlodGeometry { Generation = generation, Root = slot.Root };
        var owned = hlod.ObjectsOf(owner);
        _owned.Clear();
        for (int i = 0; i < owned.Count; i++) _owned.Add(owned[i]);
        CollectGeometry(hlod, slot.Root!, geometry, -1, slot);
        _owned.Clear();
        return slot.HlodGeometry = geometry;
    }

    private void CollectGeometry(HlodRenderer hlod, Node node, HlodGeometry geometry, int obj, Slot slot)
    {
        if (obj < 0)
        {
            obj = ObjectOf(hlod, node, out bool reference);
            if (obj < 0 && reference) return;
        }
        if (obj >= 0 && node is GeometryInstance3D g)
        {
            geometry.Instances.Add(g.GetInstance());
            geometry.Objects.Add(obj);
        }
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = node.GetChild(i);
            if (child is Node3D walked and not (PhysicsBody3D or CollisionShape3D or OccluderInstance3D or NavigationRegion3D or Light3D or ReflectionProbe or MultiMeshInstance3D))
                CollectGeometry(hlod, walked, geometry, obj, slot);
            if (child != slot.TerrainMesh && child != slot.TerrainBody) NodeWrappers.Release(child);
        }
    }

    private int ObjectOf(HlodRenderer hlod, Node node, out bool reference)
    {
        string? key;
        reference = node.HasMeta(RetireFormKeyMeta);
        if (reference)
        {
            using var meta = node.GetMeta(RetireFormKeyMeta);
            key = meta.AsString();
        }
        else key = RefNodeName.FormKey(node.Name);
        if (key == null) return -1;
        var objects = hlod.ObjectIndices(key);
        for (int k = 0; k < objects.Count; k++)
            if (_owned.Contains(objects[k])) return objects[k];
        return -1;
    }
}
