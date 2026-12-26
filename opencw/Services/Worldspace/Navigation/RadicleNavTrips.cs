using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Radicle.Interop;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Services.Navigation;

public static class RadicleNavTrips
{
    private static readonly ConditionalWeakTable<RadicleEnvironment, NavTripGraph> Graphs = new();

    public static NavTripGraph GraphOf(RadicleEnvironment env) => Graphs.GetValue(env, ReadGraph);

    private static NavTripGraph ReadGraph(RadicleEnvironment env)
    {
        var skipped = new List<string>();
        var (infos, paths) = Ui.Records.RadicleNavGlobalMapReader.ReadNavi(env, skipped);
        foreach (var reason in skipped) Godot.GD.PushWarning($"[Nav] trip graph skipped: {reason}");
        var nodes = infos.Select(info => new NavTripNode(
            info.Navmesh!.Value.ToString(), info.Location.X, info.Location.Y, info.Location.Z,
            Keys(info.Edges.Concat(info.PreferredEdges)),
            info.Doors.Where(d => d.Door != null).Select(d => d.Door!.Value.ToString()).ToArray()));
        return new NavTripGraph(nodes, paths.Select(Keys));
    }

    public static RadicleKey? CellOfReference(RadicleEnvironment env, RadicleKey reference) =>
        env.Winner(reference) is { } record ? env.Container(record).Cell : null;

    public static NavSpot? Locate(RadicleEnvironment env, RadicleKey cell, float x, float y, float z)
    {
        NavSpot? bestSpot = null;
        var bestHit = NavTriangleHit.None;
        foreach (var record in env.CellNavmeshes(cell))
        {
            if (env.NavmeshWalk(record, NavWalkImport.LinkReach) is not { } view) continue;
            var key = env.Info(record).FormKey.ToString();
            var hit = NavTriangleLocator.FindBest(NavWalkImport.ToData(RadicleNavWalk.Plain(key, view)), x, y, z);
            if (NavTriangleLocator.IsBetterHit(hit, bestHit))
            {
                bestHit = hit;
                bestSpot = new NavSpot(key, hit.Triangle);
            }
        }
        return bestSpot;
    }

    public static NavTrip? Plan(RadicleEnvironment env, NavSpot from, NavSpot to, RadicleKey? race = null, RadicleKey? actorKey = null)
    {
        var graph = GraphOf(env);
        var actorRecord = actorKey is { } actor ? ResolveNpcRecord(env, actor) : null;
        var resolvedRace = race ?? (actorRecord is { } npcRec ? TryReadRace(env, npcRec) : null);
        var actorItems = actorRecord is { } invRec ? TryReadInventoryKeys(env, invRec) : null;
        var teleports = new Dictionary<string, NavTeleportLeg?>(StringComparer.OrdinalIgnoreCase);
        if (graph.Route(from.Navmesh, to.Navmesh, door => TeleportOf(env, teleports, door, actorItems)?.Navmesh?.ToString()) is not { } hops) return null;
        var segments = NavTripGraph.Split(from.Navmesh, to.Navmesh, hops);
        var options = new NavmeshPathOptions(
            ForbiddenClass: env.WalkAgentProfile(resolvedRace).ForbiddenClass,
            Doors: LockedDoors(env, graph, from, to, hops, actorItems));
        var legs = new List<NavTripLeg>();
        var entry = from;
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            NavSpot exit;
            NavTeleportLeg? across = null;
            if (segment.ExitDoor is { } door)
            {
                if (TeleportOf(env, teleports, door, actorItems) is not { Navmesh: not null, Triangle: not null } leg) return null;
                across = leg;
                if (DoorTriangle(env, segment.ToNavmesh, door) is not { } doorTriangle) return null;
                exit = new NavSpot(segment.ToNavmesh, doorTriangle);
            }
            else exit = to;
            if (!GameLoader.TryParseKey(entry.Navmesh, out var start) || !GameLoader.TryParseKey(exit.Navmesh, out var goal)) return null;
            var found = env.FindNavmeshPath(start, entry.Triangle, goal, exit.Triangle, options);
            if (!found.Found) return null;
            legs.Add(new NavTripLeg(entry, exit, found.Nodes.Select(n => new NavSpot(n.Navmesh.ToString(), n.Triangle)).ToArray(), found.Cost,
                segment.ExitDoor, found.Nodes.Any(n => n.NeedsOpening),
                across?.DestinationDoor.ToString(), across?.DestinationCell?.ToString()));
            if (across is { } crossed) entry = new NavSpot(crossed.Navmesh!.Value.ToString(), crossed.Triangle!.Value);
        }
        return new NavTrip(legs);
    }

    private static string[] Keys(IEnumerable<RadicleKey?> keys) => keys.Where(k => k != null).Select(k => k!.Value.ToString()).ToArray();

    public static (bool Locked, bool HasKey) ResolveTeleportDoorLock(
        bool sourceLocked,
        bool hasSourceKey,
        bool destinationLocked,
        bool hasDestinationKey)
    {
        if (sourceLocked && destinationLocked)
            return (true, hasSourceKey && hasDestinationKey);
        if (sourceLocked)
            return (true, hasSourceKey);
        if (destinationLocked)
            return (true, hasDestinationKey);
        return (false, hasSourceKey);
    }

    private static NavTeleportLeg? TeleportOf(
        RadicleEnvironment env,
        Dictionary<string, NavTeleportLeg?> cache,
        string door,
        HashSet<RadicleKey>? actorItems)
    {
        if (cache.TryGetValue(door, out var known)) return known;
        if (!GameLoader.TryParseKey(door, out var key))
        {
            cache[door] = null;
            return null;
        }
        NavTeleportLeg? result = null;
        try
        {
            bool sourceLocked = RadicleNavWalk.DoorLocked(env, key);
            bool hasSourceKey = HasDoorKey(env, actorItems, key);
            var leg = env.DoorTeleportLeg(key, sourceLocked, hasSourceKey);
            if (leg.Verdict != NavVerdict.Blocked && RadicleNavWalk.DoorLocked(env, leg.DestinationDoor))
            {
                bool hasDestKey = HasDoorKey(env, actorItems, leg.DestinationDoor);
                var (effectiveLocked, effectiveHasKey) = ResolveTeleportDoorLock(sourceLocked, hasSourceKey, true, hasDestKey);
                leg = env.DoorTeleportLeg(key, effectiveLocked, effectiveHasKey);
            }
            result = leg.Verdict == NavVerdict.Blocked ? null : leg;
        }
        catch (RadicleException ex) { Godot.GD.PushWarning($"[Nav] door {door} teleport not read: {ex.Message}"); }
        cache[door] = result;
        return result;
    }

    private static int? DoorTriangle(RadicleEnvironment env, string navmesh, string door)
    {
        if (!GameLoader.TryParseKey(navmesh, out var key) || !GameLoader.TryParseKey(door, out var wanted) || env.Winner(key) is not { } record) return null;
        if (env.NavmeshWalk(record, NavWalkImport.LinkReach) is not { } view) return null;
        var match = view.Doors.FirstOrDefault(d => d.Door == wanted);
        return match is { Triangles.Length: > 0 } ? match.Triangles[0] : null;
    }

    private static List<NavmeshPathDoorState> LockedDoors(
        RadicleEnvironment env,
        NavTripGraph graph,
        NavSpot from,
        NavSpot to,
        IReadOnlyList<NavTripHop> hops,
        HashSet<RadicleKey>? actorItems)
    {
        var locked = new List<NavmeshPathDoorState>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mesh in hops.Select(h => h.From).Append(from.Navmesh).Append(to.Navmesh))
            foreach (var door in graph.DoorsOf(mesh))
                if (seen.Add(door) && GameLoader.TryParseKey(door, out var key) && RadicleNavWalk.DoorLocked(env, key))
                    locked.Add(new NavmeshPathDoorState(key, true, HasDoorKey(env, actorItems, key)));
        return locked;
    }

    private static Record? ResolveNpcRecord(RadicleEnvironment env, RadicleKey actorKey)
    {
        try
        {
            if (env.Winner(actorKey) is not { } record) return null;
            var signature = env.Info(record).Signature;
            if (string.Equals(signature, "NPC_", StringComparison.Ordinal)) return record;
            if (string.Equals(signature, "ACHR", StringComparison.Ordinal)
                && env.PlacedReference(record).Base is { } baseKey
                && env.Winner(baseKey) is { } baseRecord
                && string.Equals(env.Info(baseRecord).Signature, "NPC_", StringComparison.Ordinal))
                return baseRecord;
            return null;
        }
        catch (RadicleException ex)
        {
            Godot.GD.PushWarning($"[Nav] actor {actorKey} record not read: {ex.Message}");
            return null;
        }
    }

    private static RadicleKey? TryReadRace(RadicleEnvironment env, Record npcRecord)
    {
        try
        {
            return env.NpcGameplay(npcRecord).Race;
        }
        catch (RadicleException ex)
        {
            Godot.GD.PushWarning($"[Nav] actor race not read: {ex.Message}");
            return null;
        }
    }

    private static HashSet<RadicleKey>? TryReadInventoryKeys(RadicleEnvironment env, Record npcRecord)
    {
        try
        {
            var items = env.NpcInventory(npcRecord);
            if (items.Count == 0) return null;
            var set = new HashSet<RadicleKey>();
            for (int i = 0; i < items.Count; i++)
                if (items[i].Count > 0) set.Add(items[i].Item);
            return set.Count > 0 ? set : null;
        }
        catch (RadicleException ex)
        {
            Godot.GD.PushWarning($"[Nav] actor inventory keys not read: {ex.Message}");
            return null;
        }
    }

    private static bool HasDoorKey(RadicleEnvironment env, HashSet<RadicleKey>? actorItems, RadicleKey door)
    {
        if (actorItems is null || actorItems.Count == 0) return false;
        try
        {
            if (env.Winner(door) is not { } record) return false;
            var lockData = env.Lock(record);
            if (!lockData.HasLockData
                && env.PlacedReference(record).Teleport?.Door is { } linkedDoor
                && !linkedDoor.Equals(door)
                && env.Winner(linkedDoor) is { } linkedRecord)
            {
                lockData = env.Lock(linkedRecord);
            }
            return NavDoorKeyPolicy.ActorHasRequiredKey(lockData.HasLockData, lockData.Key, actorItems);
        }
        catch (RadicleException ex)
        {
            Godot.GD.PushWarning($"[Nav] door {door} lock key not read: {ex.Message}");
            return false;
        }
    }
}
