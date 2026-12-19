using Godot;
using OpenCommonwealth.Services.Ui.Workshop;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal static class ProvisionerTravel
{
    internal const string PackagePrefix = "provisioner-route:";

    internal static long Revision => SettlementRoutes.Current.Revision + SupplyLineGraph.Current.Revision;

    internal static ActivePackage? Apply(Node scope, Vector3? editorLocation, ActorIdentity actor, ActivePackage? scheduled)
    {
        if (scheduled?.Kind == PackageProcedureKind.Sleep) return scheduled;
        var link = SupplyLineGraph.Current.RouteOf(actor.RefKey);
        var route = link is null ? SettlementRoutes.Current.RouteOf(actor.RefKey) : new RouteInfo(link.Id, link.EndA, link.EndB, link.ProvisionerId);
        var destination = ProvisionerLegs.Current.Destination(
            actor.RefKey, route, key => DistanceTo(scope, editorLocation, actor, key), PackageAnchorResolver.DefaultMaxIndoorSnapMeters);
        return destination is null ? scheduled : new ActivePackage(PackagePrefix + destination, PackageProcedureKind.Travel, new PackageAnchor(RefKey: destination));
    }

    private static double? DistanceTo(Node scope, Vector3? editorLocation, ActorIdentity actor, string settlementKey)
    {
        if (!GodotObject.IsInstanceValid(actor.Node) || !actor.Node.IsInsideTree() || scope.GetTree()?.Root is not { } root) return null;
        var anchor = new PackageAnchor(RefKey: settlementKey);
        var at = PackageAnchorResolver.ResolvePosition(root, editorLocation, actor.RefKey, anchor, scope) ?? PackageRefIndex.PlacedPositions(settlementKey);
        return at is { } place ? actor.Node.GlobalPosition.DistanceTo(place) : null;
    }
}
