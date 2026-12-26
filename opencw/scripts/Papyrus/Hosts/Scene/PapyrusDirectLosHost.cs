using System;
using Godot;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth;

internal static class PapyrusDirectLosHost
{
    internal static bool HasDirectLos(
        Node hostNode,
        Func<string, bool> isPlayerReference,
        string viewer,
        string target,
        string sourceNode,
        string targetNode)
    {
        if (!hostNode.IsInsideTree() || hostNode.GetTree() is not { } tree) return false;
        var viewerNode = PapyrusReferenceLookup.LiveTravelTarget(tree, isPlayerReference, viewer);
        var targetNode3D = PapyrusReferenceLookup.LiveTravelTarget(tree, isPlayerReference, target);
        var viewerSubject = ToSubject(viewer, viewerNode, isPlayerReference);
        var targetSubject = ToSubject(target, targetNode3D, isPlayerReference);
        return DirectLosEvaluator.Evaluate(
            viewerSubject,
            targetSubject,
            sourceNode,
            targetNode,
            (key, name) => ResolveNodePoint(key == viewer ? viewerNode : targetNode3D, name),
            (from, to) => CastLosRay(viewerNode!, targetNode3D!, from, to));
    }

    private static LosSubject? ToSubject(string key, Node3D? node, Func<string, bool> isPlayerReference)
    {
        if (node is null || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree()) return null;
        var pos = node.GlobalPosition;
        bool isActor = node is PlayerController || isPlayerReference(key) || ActorRegistry.Find(key) is not null;
        return new LosSubject(key, new LosPoint(pos.X, pos.Y, pos.Z), isActor, true);
    }

    private static LosPoint? ResolveNodePoint(Node3D? root, string nodeName)
    {
        if (root is null || !GodotObject.IsInstanceValid(root) || string.IsNullOrWhiteSpace(nodeName)) return null;
        if (FindNamedNode3D(root, nodeName) is { } named)
        {
            var p = named.GlobalPosition;
            return new LosPoint(p.X, p.Y, p.Z);
        }
        return FindBonePoint(root, nodeName);
    }

    private static Node3D? FindNamedNode3D(Node node, string name)
    {
        if (node is Node3D n3d && string.Equals(n3d.Name.ToString(), name, StringComparison.OrdinalIgnoreCase))
            return n3d;
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            if (FindNamedNode3D(node.GetChild(i), name) is { } found) return found;
        return null;
    }

    private static LosPoint? FindBonePoint(Node node, string boneName)
    {
        if (node is Skeleton3D skeleton)
        {
            int idx = skeleton.FindBone(boneName);
            if (idx >= 0)
            {
                var p = skeleton.ToGlobal(skeleton.GetBoneGlobalPose(idx).Origin);
                return new LosPoint(p.X, p.Y, p.Z);
            }
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            if (FindBonePoint(node.GetChild(i), boneName) is { } found) return found;
        return null;
    }

    private static LosHitKind CastLosRay(Node3D viewer, Node3D target, LosPoint from, LosPoint to)
    {
        if (viewer.GetWorld3D()?.DirectSpaceState is not { } space) return LosHitKind.Obstruction;
        var query = PhysicsRayQueryParameters3D.Create(
            new Vector3((float)from.X, (float)from.Y, (float)from.Z),
            new Vector3((float)to.X, (float)to.Y, (float)to.Z));
        query.Exclude = ActorDetection.Colliders(viewer);
        var hit = space.IntersectRay(query);
        if (hit.Count == 0) return LosHitKind.Clear;
        return hit["collider"].AsGodotObject() is Node collider && (collider == target || target.IsAncestorOf(collider))
            ? LosHitKind.Target
            : LosHitKind.Obstruction;
    }
}
