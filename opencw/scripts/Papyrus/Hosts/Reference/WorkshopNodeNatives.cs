using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using Vector3 = Godot.Vector3;
using static OpenCommonwealth.WorkshopNativeArgs;
using static OpenCommonwealth.WorkshopNodeMotion;

namespace OpenCommonwealth;

internal sealed class WorkshopNodeNatives(WorkshopNativeContext ctx)
{
    public void Bind()
    {
        ctx.Reg("ObjectReference", "HasNode", (r, a) => PapyrusValue.FromBool(HasNode(ctx.Self(r), Text(a, 0))));
        ctx.Reg("ObjectReference", "MoveToNode", (r, a) => Done(() => MoveToNode(ctx.Self(r), a)));
        ctx.Reg("ObjectReference", "MoveToNearestNavmeshLocation", (r, _) => Done(() => MoveToNavmesh(ctx.Self(r))));
    }

    private static bool HasNode(string refKey, string name) =>
        name.Length > 0 && NodeOf(refKey) is { } node && NamedNode(node, name) is not null;

    private void MoveToNode(string mover, IReadOnlyList<PapyrusValue> arguments)
    {
        const string Key = "ObjectReference.MoveToNode";
        var moverNode = NodeOf(mover) ?? throw Refused(Key, $"{mover} is not loaded");
        var target = arguments.Count > 0 ? NativeReferenceKeys.RefKey(arguments[0], ctx.Owners.ResolveAlias) : throw Refused(Key, "the target is missing", RefusalReason.InvalidArgument);
        var targetNode = NodeOf(target) ?? throw Refused(Key, $"{target} is not loaded");
        var player = moverNode is PlayerController;
        if (!PlayTravelRouter.MoveToNodeAllowed(player, targetNode.HasMeta(CompanionFollower.PendingMeta), player && InPlayerSpace(targetNode)))
            throw Refused(Key, $"{target} is not in the player's active space or has not arrived yet");
        var anchor = NamedNode(targetNode, Text(arguments, 1)) ?? throw Refused(Key, $"{target} has no node {Text(arguments, 1)}");
        var yaw = (float)anchor.GlobalRotation.Y;
        var offset = Vector3.Zero;
        if (Text(arguments, 2) is { Length: > 0 } match)
            offset = (NamedNode(moverNode, match) ?? throw Refused(Key, $"{mover} has no node {match}")).GlobalPosition - moverNode.GlobalPosition;
        Move(mover, moverNode, anchor.GlobalPosition - offset.Rotated(Vector3.Up, yaw - (float)moverNode.GlobalRotation.Y), yaw);
    }

    private static void MoveToNavmesh(string refKey)
    {
        const string Key = "ObjectReference.MoveToNearestNavmeshLocation";
        var node = NodeOf(refKey) ?? throw Refused(Key, $"{refKey} is not loaded");
        if (!NavMapState.TryGetClosestPoint(node.GetWorld3D().NavigationMap, node.GlobalPosition, out var closest))
            throw Refused(Key, "the navigation map is not ready");
        Move(refKey, node, closest, (float)node.GlobalRotation.Y);
    }
}
