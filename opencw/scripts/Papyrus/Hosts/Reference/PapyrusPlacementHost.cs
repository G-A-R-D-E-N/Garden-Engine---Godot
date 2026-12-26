using System;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal sealed class PapyrusPlacementHost(PapyrusRuntime runtime) : IScriptPlacementHost
{
    public string? ResolveAlias(string questKey, int aliasId) => runtime.Session?.ResolveQuestAlias?.Invoke(questKey, aliasId);

    public void Warn(string message) => PapyrusBinderLog.Warn(message);

    private LiveFormPlacer Placer =>
        (runtime.Session?.Services?.ScriptHostState as LiveScriptHostState)?.FormPlacer as LiveFormPlacer
        ?? throw new InvalidOperationException("no form placer is connected");

    public ScriptPlacement? PlaceActor(string anchorKey, string actorBaseKey) =>
        PlaceActor(anchorKey, actorBaseKey, 4, null);

    public ScriptPlacement? PlaceActor(string anchorKey, string actorBaseKey, int levelMod, string? encounterZoneKey)
    {
        var placer = Placer;
        if (placer.ScriptType(actorBaseKey) != "Actor") throw new InvalidOperationException($"{actorBaseKey} is not an actor base");
        if (levelMod != 4)
            Warn($"ObjectReference.PlaceActorAtMe: level modifier {levelMod} for {actorBaseKey} is not applied before actor spawn");
        if (!string.IsNullOrWhiteSpace(encounterZoneKey))
            Warn($"ObjectReference.PlaceActorAtMe: encounter zone {encounterZoneKey} for {actorBaseKey} is not applied before actor spawn");
        var holder = Inventory().ReferenceHolding(anchorKey)?.Holder;
        if (placer.PlaceAt(NodeOf(holder ?? anchorKey), actorBaseKey, 1) is not { } token) return null;
        return new ScriptPlacement(actorBaseKey, token, "Actor");
    }

    public ScriptPlacement? PlaceAtNode(string anchorKey, string node, string formKey, int count, bool disabled) =>
        PlaceAtNode(anchorKey, node, formKey, count, false, disabled, false, false);

    public ScriptPlacement? PlaceAtNode(string anchorKey, string node, string formKey, int count, bool forcePersist, bool disabled, bool deleteWhenAble, bool attach)
    {
        if (forcePersist && attach)
            throw new InvalidOperationException("ObjectReference.PlaceAtNode cannot force persistence on an attached object");
        var self = NodeOf(anchorKey);
        var at = NodeTransform(self, node) ?? throw new InvalidOperationException($"{anchorKey} has no node named {node}");
        var placer = Placer;
        if (!placer.Supports(formKey)) throw new InvalidOperationException($"{formKey} cannot be placed");
        var parent = attach ? self : self.GetParent() as Node3D ?? throw new InvalidOperationException($"{anchorKey} is not placed in a scene");
        var anchor = new Node3D();
        parent.AddChild(anchor);
        anchor.GlobalTransform = new Transform3D(at.Basis.Orthonormalized(), at.Origin);
        var ammo = RadicleFormLookup.Resolve(formKey)?.Signature == "AMMO";
        var clamped = Math.Min(count, PlaceAtMeNativeAdapters.MaxCount);
        string? last = null;
        for (var i = 0; i < (ammo ? 1 : clamped); i++)
            if (placer.PlaceAt(anchor, formKey, ammo ? count : 1, attach) is { } token)
            {
                if (disabled) Disable(token);
                if (ReferenceEnable.Find(token) is { } spawned)
                {
                    if (forcePersist) spawned.SetMeta("fo4_persistent", true);
                    if (deleteWhenAble) spawned.SetMeta("fo4_delete_when_able", true);
                }
                last = token;
            }
        anchor.QueueFree();
        if (last is null) Warn($"ObjectReference.PlaceAtNode: {formKey} could not be placed at {node}");
        return last is null ? null : new ScriptPlacement(formKey, last, placer.ScriptType(formKey) ?? "ObjectReference");
    }

    public ScriptPlacement? Drop(string holderKey, string? itemKey, int count, bool disabled)
    {
        var inventory = runtime.Session?.Services?.Inventory ?? throw new InvalidOperationException("no inventory service is connected");
        var anchor = NodeOf(holderKey);
        var entries = Inventory().EntriesOf(holderKey) ?? [];
        var item = itemKey ?? entries.FirstOrDefault().Item;
        if (item is null) return null;
        var signature = RadicleFormLookup.Resolve(item)?.Signature;
        if (ItemRecordTypes.PickupBaseType(signature) is not { } baseType) return null;
        var wholeStack = itemKey is null && signature == "AMMO";
        ScriptPlacement? last = null;
        var left = count;
        while (left > 0)
        {
            var stacks = (Inventory().EntriesOf(holderKey) ?? [])
                .Where(entry => string.Equals(entry.Item, item, StringComparison.OrdinalIgnoreCase) && entry.Count > 0).ToArray();
            if (stacks.Length == 0) break;
            var stack = stacks.OrderBy(entry => (entry.State as ItemState)?.IsPlain == false ? 1 : 0).First();
            var taken = wholeStack ? stack.Count : Math.Min(left, stack.Count);
            if (PutDown(anchor, item, baseType, stack.State as ItemState ?? ItemState.Plain, taken) is not { } token) break;
            if (!inventory.RemoveItem(holderKey, item, taken))
            {
                Remove(token);
                break;
            }
            if (disabled) Disable(token);
            last = new ScriptPlacement(item, token, "ObjectReference");
            left = wholeStack ? 0 : left - taken;
        }
        return last;
    }

    private string? PutDown(Node3D anchor, string item, string baseType, ItemState state, int count)
    {
        var node = DroppedRefSpawner.Instantiate(item, state.Mods);
        if (node is null)
        {
            Warn($"ObjectReference.DropObject: {item} has no converted model; it stays carried");
            return null;
        }
        var cell = WorkshopScene.CellOf(anchor);
        var at = anchor.GlobalPosition;
        if (cell is null && Ground(anchor) is { } ground)
        {
            cell = WorkshopScene.CellOf(ground.Collider);
            at = ground.Point;
        }
        if (cell is null)
        {
            node.Free();
            Warn($"ObjectReference.DropObject: no cell to drop {item} into; it stays carried");
            return null;
        }
        var token = DroppedItemStates.Current.Remember(state);
        DroppedRefSpawner.Mark(node, token, item, baseType, count);
        cell.AddChild(node);
        node.GlobalPosition = new Vector3(at.X, (float)DropPlacement.RestY(at.Y, DroppedRefSpawner.ModelMinY(node)), at.Z);
        var local = cell.ToLocal(node.GlobalPosition);
        using var cellKey = cell.GetMeta(CellCompiler.CellFormKeyMetadata);
        try
        {
            DroppedItemStates.Current.Place(new DroppedRef(token, cellKey.AsString(), item, baseType, count, state,
                local.X, local.Y, local.Z, node.GlobalRotation.Y - cell.GlobalRotation.Y));
        }
        catch (ArgumentException ex)
        {
            Warn($"ObjectReference.DropObject: {item}: {ex.Message}; it stays carried");
            DroppedItemStates.Current.Take(token);
            cell.RemoveChild(node);
            node.Free();
            return null;
        }
        ReferenceEnable.Register(cell);
        DroppedRefSpawner.PromoteClutter(node);
        return token;
    }

    private void Remove(string token)
    {
        var node = ReferenceEnable.Find(token);
        DroppedItemStates.Current.Take(token);
        node?.QueueFree();
    }

    private static (Vector3 Point, Node? Collider)? Ground(Node3D anchor)
    {
        if (anchor.GetWorld3D()?.DirectSpaceState is not { } space) return null;
        var from = anchor.GlobalPosition;
        using var query = PhysicsRayQueryParameters3D.Create(from + Vector3.Up * (float)DropPlacement.ProbeUpMeters,
            from + Vector3.Down * (float)DropPlacement.ProbeDownMeters);
        if (anchor is CollisionObject3D body) query.Exclude = new Godot.Collections.Array<Rid> { body.GetRid() };
        query.CollisionMask = PhysicsLayers.FlightMask;
        using var hit = space.IntersectRay(query);
        if (hit.Count == 0) return null;
        using var position = hit["position"];
        using var collider = hit["collider"];
        return (position.AsVector3(), collider.As<Node>());
    }

    private static Transform3D? NodeTransform(Node3D root, string name)
    {
        if (root.FindChild(name, true, false) is Node3D child) return child.GlobalTransform;
        foreach (var skeleton in root.FindChildren("*", nameof(Skeleton3D), true, false).OfType<Skeleton3D>())
            if (skeleton.FindBone(name) is var bone && bone >= 0) return skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(bone);
        return null;
    }

    private void Disable(string token) => runtime.Session?.Services?.WorldMutation.SetReferenceEnabled(token, false, false);

    private IReferenceInventoryAccess Inventory() => PapyrusInventoryHost.AccessInventory(runtime.IsPlayerReference);

    private Node3D NodeOf(string refKey)
    {
        var node = runtime.IsPlayerReference(refKey)
            ? PapyrusReferenceLookup.FindPlayer(runtime.GetTree().Root)
            : ActorRegistry.Find(refKey)?.Node ?? ReferenceEnable.Find(refKey);
        return node is not null && GodotObject.IsInstanceValid(node) && node.IsInsideTree()
            ? node
            : throw new InvalidOperationException($"{refKey} is not loaded");
    }
}
