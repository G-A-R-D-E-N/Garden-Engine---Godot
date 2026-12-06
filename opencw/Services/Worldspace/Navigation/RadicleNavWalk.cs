using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Radicle.Interop;
using LockKind = Radicle.Interop.Native.LockKind;
using RadicleKey = Radicle.Interop.FormKey;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Navigation;

public static class RadicleNavWalk
{
    private static readonly ConditionalWeakTable<RadicleEnvironment, ConcurrentDictionary<RadicleKey, bool>> LockedDoors = new();

    private static bool StartsLocked(RadicleEnvironment env, RadicleKey door)
    {
        var cache = LockedDoors.GetOrCreateValue(env);
        if (cache.TryGetValue(door, out var known)) return known;
        try
        {
            var locked = env.Winner(door) is not { } record || env.Lock(record) is { HasLockData: true, Kind: not LockKind.None };
            cache[door] = locked;
            return locked;
        }
        catch (RadicleException) { return true; }
    }

    public static NavWalkResult Read(RadicleEnvironment env, RadicleKey cell)
    {
        var meshes = new List<NavmeshData>();
        var skipped = new List<string>();
        foreach (var child in env.CellChildren(cell))
        {
            string key = "unknown child";
            try
            {
                var info = env.Info(child.Record);
                key = info.FormKey.ToString();
                if (info.Signature != "NAVM") continue;
                if (env.NavmeshWalk(child.Record, NavmeshBuilder.LinkReach) is { } view) meshes.Add(NavWalkImport.ToData(Plain(key, view)));
            }
            catch (RadicleException ex) { skipped.Add($"{key}: {ex.Message}"); }
        }
        return new NavWalkResult(meshes, skipped);
    }

    public static uint LargeForbiddenClass(RadicleEnvironment env) => NavWalkImport.CachedForbiddenClass(env, () =>
    {
        uint mask = 0;
        foreach (var race in env.WinnersOf("RACE"))
        {
            RadicleKey? key = null;
            try { key = env.Info(race).FormKey; mask |= env.WalkAgentProfile(key).ForbiddenClass; }
            catch (RadicleException ex) { Godot.GD.PushWarning($"[Nav] race {key?.ToString() ?? "unknown"} forbidden class not read: {ex.Message}"); }
        }
        return mask;
    });

    public static NavProfile Profile(RadicleEnvironment env, RadicleKey? race)
    {
        var profile = env.WalkAgentProfile(race);
        return NavWalkImport.Profile(new PlainNavProfile(profile.Radius, profile.Height, profile.Large));
    }

    public static DoorVerdict DoorVerdictOf(string doorFormKey, string? npcKey)
    {
        if (npcKey is null && ContainerLedger.Current.IsLocked(doorFormKey)) return DoorVerdict.Blocked;
        if (!GameLoader.TryParseKey(doorFormKey, out var door)) return DoorVerdict.Unknown;
        RadicleKey? npc = npcKey != null && GameLoader.TryParseKey(npcKey, out var key) ? key : null;
        return PlayRecordAccess.TryReadActiveRecords(records =>
        {
            var env = records.Environment;
            var locked = ContainerLedger.Current.CurrentLock(doorFormKey, StartsLocked(env, door));
            if (npcKey is null && locked) return DoorVerdict.Blocked;
            return Verdict(env.DoorPassable(npc, door, locked, false));
        }, out var verdict, ex => Godot.GD.PushWarning($"RadicleNavWalk.DoorVerdictOf record read failed: {ex.Message}"))
            ? verdict
            : DoorVerdict.Unknown;
    }

    private static PlainNavView Plain(string key, NavmeshWalkView view) =>
        new(key, view.MetresPerUnit, view.Vertices.SelectMany(p => new[] { p.X, p.Y, p.Z }).ToArray(), view.Triangles, view.TriangleClass,
            view.Links.Select(l => new PlainNavLink(l.SourceTriangle, l.SourceEdge, l.TargetNavmesh?.ToString() ?? "", l.TargetTriangle, l.TargetEdge,
                [l.Start.X, l.Start.Y, l.Start.Z], [l.End.X, l.End.Y, l.End.Z], Verdict(l.Verdict))).ToArray(),
            view.Doors.Where(d => d.Door != null).Select(d => new PlainNavDoor(d.Door!.Value.ToString(), d.Triangles)).ToArray());

    private static DoorVerdict Verdict(NavVerdict verdict) => verdict switch
    {
        NavVerdict.Passable => DoorVerdict.Passable,
        NavVerdict.NeedsOpening => DoorVerdict.NeedsOpening,
        NavVerdict.Blocked => DoorVerdict.Blocked,
        _ => DoorVerdict.Unknown,
    };
}
