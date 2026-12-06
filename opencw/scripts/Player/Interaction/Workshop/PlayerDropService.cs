using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.PipBoy;

namespace OpenCommonwealth;

internal static class PlayerDropService
{
    internal static bool Spawn(CharacterBody3D player, Camera3D camera, DroppedItem drop)
    {
        if (BuiltObjectSpawner.SceneOf(drop.Id) is not { } scene || BuiltObjectSpawner.Instance(scene) is not { } node)
        {
            GD.PushWarning($"[Drop] {drop.Id}: no converted model to place; the item stays carried");
            return false;
        }
        var forward = -camera.GlobalTransform.Basis.Z;
        var (aheadX, aheadZ) = DropPlacement.Ahead(player.GlobalPosition.X, player.GlobalPosition.Z, forward.X, forward.Z);
        var ahead = new Vector3((float)aheadX, player.GlobalPosition.Y, (float)aheadZ);
        if ((DropGround(player, ahead) ?? DropGround(player, player.GlobalPosition)) is not { } hit || WorkshopScene.CellOf(hit.Collider) is not { } cell)
        {
            GD.PushWarning($"[Drop] {drop.Id}: no ground inside a cell within reach; the item stays carried");
            node.Free();
            return false;
        }
        var token = DroppedItemStates.Current.Remember(drop.State);
        var placed = false;
        try
        {
            DroppedRefSpawner.Mark(node, token, drop.Id, drop.BaseType, drop.Count);
            var restY = (float)DropPlacement.RestY(hit.Point.Y, DroppedRefSpawner.ModelMinY(node));
            cell.AddChild(node);
            node.GlobalPosition = new Vector3(hit.Point.X, restY, hit.Point.Z);
            node.GlobalRotation = new Vector3(0f, camera.GlobalRotation.Y, 0f);
            var local = cell.ToLocal(node.GlobalPosition);
            DroppedItemStates.Current.Place(new DroppedRef(token, cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString(), drop.Id, drop.BaseType, drop.Count, drop.State,
                local.X, local.Y, local.Z, node.GlobalRotation.Y - cell.GlobalRotation.Y));
            placed = true;
        }
        catch (ArgumentException ex)
        {
            GD.PushWarning($"[Drop] {drop.Id}: {ex.Message}; the item stays carried");
            return false;
        }
        finally
        {
            if (!placed)
            {
                DroppedItemStates.Current.Take(token);
                if (GodotObject.IsInstanceValid(node))
                {
                    node.GetParent()?.RemoveChild(node);
                    node.Free();
                }
            }
        }
        InteractionSounds.Play(player, drop.Id, InteractionSound.PutDown, drop.BaseType);
        return true;
    }

    private static (Vector3 Point, Node? Collider)? DropGround(CharacterBody3D player, Vector3 at)
    {
        var query = PhysicsRayQueryParameters3D.Create(at + Vector3.Up * (float)DropPlacement.ProbeUpMeters, at + Vector3.Down * (float)DropPlacement.ProbeDownMeters);
        query.Exclude = new Godot.Collections.Array<Rid> { player.GetRid() };
        query.CollisionMask = PhysicsLayers.FlightMask;
        var hit = player.GetWorld3D().DirectSpaceState.IntersectRay(query);
        return hit.Count == 0 ? null : ((Vector3)hit["position"], hit["collider"].As<Node>());
    }
}
