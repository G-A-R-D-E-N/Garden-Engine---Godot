using Godot;
using OpenCommonwealth.Services.Interaction;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal static class WorkshopNodeMotion
{
    public static Node3D? NodeOf(string refKey) => ActorRegistry.Find(refKey)?.Node ?? ReferenceEnable.Find(refKey);

    public static Node3D? NamedNode(Node3D root, string name) =>
        string.IsNullOrEmpty(name) || root.Name == name ? root : root.FindChild(name, true, false) as Node3D;

    public static bool InPlayerSpace(Node3D target)
    {
        var pending = target.HasMeta(CompanionFollower.PendingMeta);
        if (PlayerCellLocation.CellKeyOf(target) is not { } cell) return !pending;
        var player = PlayerCellLocation.CellKey();
        return PlayTravelRouter.SharesSpace(player, player is null ? null : RadicleCellFacts.IsInterior(player), cell, RadicleCellFacts.IsInterior(cell), pending);
    }

    public static void Move(string refKey, Node3D node, Vector3 at, float yaw)
    {
        if (node is PlayerController player)
        {
            PapyrusReferenceMovementHost.TeleportPlayer(player, at, yaw, carryCompanions: false);
            return;
        }
        var isActor = ActorRegistry.Find(refKey) is not null;
        var previous = isActor ? null : NavObstacleBinder.MeasureWorldBounds(node);
        node.GlobalPosition = at;
        node.GlobalRotation = new Vector3(node.GlobalRotation.X, yaw, node.GlobalRotation.Z);
        if (isActor) CompanionCarry.ScriptMoved(node);
        else NavService.NotifyNodeMoved(node, PlayTravelRouter.NormalizeKey(refKey), previous);
    }
}
