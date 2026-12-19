using System;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Navigation;

namespace OpenCommonwealth;

internal interface IPackageFleeHost
{
    Node3D FleePuppet { get; }
    PackageMovement FleeMovement { get; }
    Vector3? ResolveFleePosition(PackageAnchor anchor);
    Vector3? ResolveFleePlacedRefuge(PackageAnchor anchor);
    bool WalkFleeTo(Vector3 target);
    bool DoorTripFleeTo(Vector3 target);
    void SetFleeHome(Vector3 home);
    void ArriveFromFlee();
    void BlockFromFlee(string reason);
}

internal sealed class PackageFleeAct
{
    private Vector3? _goal;
    private float _timer;

    internal void Reset()
    {
        _goal = null;
        _timer = 0f;
    }

    internal void Begin(ActivePackage package, IPackageFleeHost host)
    {
        Reset();
        if (package.Flee is not { } flee)
        {
            host.BlockFromFlee("flee package has no resolvable threat or refuge");
            return;
        }
        var refuge = flee.Area is { } area ? host.ResolveFleePosition(area) : null;
        if (refuge is { } there)
        {
            host.SetFleeHome(there);
            float reach = flee.RadiusMeters > 0f ? flee.RadiusMeters : NavMapState.ReachTolerance;
            if (host.FleePuppet.GlobalPosition.DistanceTo(there) <= reach) { host.ArriveFromFlee(); return; }
            if (host.WalkFleeTo(there)) return;
            if (host.DoorTripFleeTo(there)) return;
            host.BlockFromFlee("no navmesh route to the flee refuge");
            return;
        }
        if (flee.Area is { } refugeAnchor
            && host.ResolveFleePlacedRefuge(refugeAnchor) is { } refugePlaced
            && host.DoorTripFleeTo(refugePlaced))
            return;
        var threat = flee.Threat is { } who ? host.ResolveFleePosition(who) : null;
        if (threat is { } from && TryWalkAway(host, from, flee.RadiusMeters)) return;
        host.BlockFromFlee(threat is null ? "flee package has no resolvable threat" : "no navmesh route away from the threat");
    }

    internal void Step(ActivePackage? current, PackagePhase phase, float delta, IPackageFleeHost host)
    {
        if (current is not { Kind: PackageProcedureKind.Flee, Flee: { } flee } || phase != PackagePhase.ToAnchor) return;
        if (RefugeOf(flee, host) is { } there)
        {
            float reach = flee.RadiusMeters > 0f ? flee.RadiusMeters : NavMapState.ReachTolerance;
            if (host.FleePuppet.GlobalPosition.DistanceTo(there) <= reach)
            {
                host.FleeMovement.PauseAndRelease(host.FleePuppet);
                host.ArriveFromFlee();
            }
            return;
        }
        if (flee.Area is not null && _goal is null) return;
        if (flee.Threat is not { } who || host.ResolveFleePosition(who) is not { } threat) return;
        _timer -= delta;
        if (_timer > 0f) return;
        _timer = PackageRunner.EscortCheckSeconds;
        var goal = _goal ?? host.FleePuppet.GlobalPosition;
        if (CombatSteeringCandidates.ShouldReplanFlee(_goal.HasValue, true,
                (float)host.FleePuppet.GlobalPosition.X, (float)host.FleePuppet.GlobalPosition.Z,
                (float)goal.X, (float)goal.Z, (float)threat.X, (float)threat.Z, 1f)
            && !TryWalkAway(host, threat, flee.RadiusMeters))
            host.BlockFromFlee("no navmesh route away from the threat");
    }

    internal bool ContinueAfterArrival(ActivePackage? current, IPackageFleeHost host)
    {
        if (current is not { Kind: PackageProcedureKind.Flee, Flee: { } fleeing }
            || RefugeOf(fleeing, host) is not null
            || fleeing.Threat is not { } who
            || host.ResolveFleePosition(who) is not { } from)
            return false;
        if (!TryWalkAway(host, from, fleeing.RadiusMeters))
            host.BlockFromFlee("no navmesh route away from the threat");
        return true;
    }

    private static Vector3? RefugeOf(PackageFlee flee, IPackageFleeHost host) =>
        flee.Area is { } area ? host.ResolveFleePosition(area) : null;

    private bool TryWalkAway(IPackageFleeHost host, Vector3 threat, float radiusMeters)
    {
        if (host.FleePuppet.GetWorld3D() is not { } world) return false;
        float distance = radiusMeters > 0f ? radiusMeters : 15f;
        Span<(float X, float Y, float Z)> candidates = stackalloc (float, float, float)[CombatSteeringCandidates.MaxFleeCandidates];
        int count = CombatSteeringCandidates.BuildFleeCandidates(
            (float)host.FleePuppet.GlobalPosition.X, (float)host.FleePuppet.GlobalPosition.Y, (float)host.FleePuppet.GlobalPosition.Z,
            (float)threat.X, (float)threat.Z, distance, candidates);
        var navMap = world.NavigationMap;
        if (!NavMapState.IsMapReady(navMap)) return false;
        for (int i = 0; i < count; i++)
        {
            var c = candidates[i];
            var goal = new Vector3(c.X, c.Y, c.Z);
            var snapped = NavigationServer3D.MapGetClosestPoint(navMap, goal);
            if (snapped.DistanceTo(goal) > PackageAnchorResolver.DefaultMaxSnapMeters) continue;
            if (!CombatSteeringCandidates.IsSnapOnFloor((float)host.FleePuppet.GlobalPosition.Y, (float)snapped.Y)) continue;
            if (host.WalkFleeTo(snapped))
            {
                _goal = snapped;
                return true;
            }
        }
        return false;
    }
}
