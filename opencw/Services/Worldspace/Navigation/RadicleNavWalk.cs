using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Radicle.Interop;
using LockKind = Radicle.Interop.Native.LockKind;
using RadicleKey = Radicle.Interop.FormKey;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Navigation;

public static class RadicleNavWalk
{
    private readonly record struct StaticDoorLock(bool HasLockData, bool Locked, RadicleKey? LinkedDoor);

    private static readonly ConditionalWeakTable<RadicleEnvironment, ConcurrentDictionary<RadicleKey, StaticDoorLock>> DoorLocks = new();

    public static bool ResolveDoorLockState(
        string doorKey,
        bool hasOwnLockData,
        bool ownStartsLocked,
        string? linkedDoorKey,
        Func<(bool HasLockData, bool StartsLocked)>? readLinkedLock,
        ContainerLedger? ledger = null,
        ScriptedLockLevels? scripted = null)
    {
        var state = ledger ?? ContainerLedger.Current;
        var levels = scripted ?? ScriptedLockLevels.Current;
        if (state.IsUnlocked(doorKey)) return false;
        if (state.IsLocked(doorKey)) return true;
        if (levels.TryGet(doorKey, out var ownScripted)) return ownScripted > 0;
        if (hasOwnLockData) return ownStartsLocked;
        if (!string.IsNullOrWhiteSpace(linkedDoorKey) && !string.Equals(linkedDoorKey, doorKey, StringComparison.OrdinalIgnoreCase))
        {
            if (state.IsUnlocked(linkedDoorKey)) return false;
            if (state.IsLocked(linkedDoorKey)) return true;
            if (levels.TryGet(linkedDoorKey, out var linkedScripted)) return linkedScripted > 0;
            if (readLinkedLock is not null)
            {
                var linked = readLinkedLock();
                if (linked.HasLockData) return linked.StartsLocked;
            }
        }
        return false;
    }

    internal static bool DoorLocked(RadicleEnvironment env, RadicleKey door)
    {
        var own = ReadStaticLock(env, door);
        return ResolveDoorLockState(
            door.ToString(),
            own.HasLockData,
            own.Locked,
            own.LinkedDoor?.ToString(),
            own.LinkedDoor is { } linked
                ? () =>
                {
                    var linkedLock = ReadStaticLock(env, linked);
                    return (linkedLock.HasLockData, linkedLock.Locked);
                }
                : null);
    }

    private static StaticDoorLock ReadStaticLock(RadicleEnvironment env, RadicleKey door)
    {
        var cache = DoorLocks.GetOrCreateValue(env);
        if (cache.TryGetValue(door, out var known)) return known;
        try
        {
            if (env.Winner(door) is not { } record)
            {
                var missing = new StaticDoorLock(true, true, null);
                cache[door] = missing;
                return missing;
            }
            var lockData = env.Lock(record);
            RadicleKey? linked = null;
            if (!lockData.HasLockData)
            {
                try { linked = env.PlacedReference(record).Teleport?.Door; }
                catch (RadicleException) { linked = null; }
            }
            var entry = new StaticDoorLock(lockData.HasLockData, lockData.HasLockData && lockData.Kind != LockKind.None, linked);
            cache[door] = entry;
            return entry;
        }
        catch (RadicleException ex)
        {
            var fallback = new StaticDoorLock(true, true, null);
            cache[door] = fallback;
            Godot.GD.PushWarning($"[Nav] door {door} lock state not read: {ex.Message}");
            return fallback;
        }
    }

    public readonly record struct CellNavmeshPayload(
        IReadOnlyList<NavmeshData> Meshes,
        float OriginX,
        float OriginY,
        uint LargeForbiddenClass);

    public static CellNavmeshPayload? ReadCellPayload(RecordSource records, string cellKey)
    {
        if (!GameLoader.TryParseKey(cellKey, out var formKey)) return null;
        var env = records.Environment;
        var walk = Read(env, formKey);
        if (NavmeshCache.HasFatalSkips(walk.Skipped))
        {
            Godot.GD.PushWarning($"[Nav] {cellKey}: runtime NAVM skipped fatal record(s): {string.Join("; ", walk.Skipped)}");
            return null;
        }
        if (walk.Meshes.Count == 0) return null;
        var (originX, originY) = NavPrecutDoorway.CellOrigin(env, formKey);
        return new CellNavmeshPayload(walk.Meshes, originX, originY, LargeForbiddenClass(env));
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
                if (env.NavmeshWalk(child.Record, NavWalkImport.LinkReach) is { } view)
                {
                    var plain = Plain(key, view);
                    NavmeshGeometry? geom = null;
                    try
                    {
                        geom = env.Navmesh(child.Record);
                        if (geom is { OpaqueTail.Length: > 0 } && env.NavmeshCovers(child.Record) is { } covers)
                        {
                            var flat = new List<float>(geom.Vertices.Count * 3);
                            float toWalk = view.MetresPerUnit > 0f ? view.MetresPerUnit : 1f;
                            foreach (var p in geom.Vertices) flat.AddRange(new[] { p.X * toWalk, p.Z * toWalk, -p.Y * toWalk });
                            plain = plain with { CoverNodes = NavCoverRules.FromCovers(key, covers, flat.ToArray()) };
                        }
                    }
                    catch (RadicleException ex)
                    {
                        /* Constraint: a geometry or cover-read failure drops covers (and flags when geometry failed), never the walk mesh. */
                        Godot.GD.PushWarning($"[Nav] {key}: cover nodes not read: {ex.Message}");
                    }
                    var data = NavWalkImport.ToData(plain);
                    var flags = geom is null ? null : TriangleFlags(geom, data.Triangles);
                    meshes.Add(flags is null ? data : data with { TriangleFlags = flags });
                }
            }
            catch (RadicleException ex) { skipped.Add($"{key}: {ex.Message}"); }
        }
        return new NavWalkResult(meshes, skipped);
    }

    private static uint[]? TriangleFlags(NavmeshGeometry geom, int[] walkTriangles)
    {
        int expectedTriangles = walkTriangles.Length / 3;
        if (expectedTriangles <= 0 || geom.Triangles.Count != expectedTriangles) return null;
        var raw = new (int A, int B, int C, uint Flags)[expectedTriangles];
        for (int i = 0; i < expectedTriangles; i++)
        {
            var tri = geom.Triangles[i];
            if (tri.Vertices.Length < 3) return null;
            raw[i] = (tri.Vertices[0], tri.Vertices[1], tri.Vertices[2], tri.Flags);
        }
        if (!NavTriangleRules.TryAlignTriangleFlags(walkTriangles, raw, out var flags))
        {
            Godot.GD.PushWarning("[Nav] Navmesh and NavmeshWalk triangle vertex order diverged; skipping triangle cost flags.");
            return null;
        }
        return flags;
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
        if (npcKey is null && !ContainerLedger.Current.IsUnlocked(doorFormKey)
            && ScriptedLockLevels.Current.TryGet(doorFormKey, out var scriptedLevel) && scriptedLevel > 0)
            return DoorVerdict.Blocked;
        if (!GameLoader.TryParseKey(doorFormKey, out var door)) return DoorVerdict.Unknown;
        RadicleKey? npc = npcKey != null && GameLoader.TryParseKey(npcKey, out var key) ? key : null;
        return PlayRecordAccess.TryReadActiveRecords(records =>
        {
            var env = records.Environment;
            var locked = DoorLocked(env, door);
            if (npcKey is null && locked) return DoorVerdict.Blocked;
            return Verdict(env.DoorPassable(npc, door, locked, false));
        }, out var verdict, ex => Godot.GD.PushWarning($"RadicleNavWalk.DoorVerdictOf record read failed: {ex.Message}"))
            ? verdict
            : DoorVerdict.Unknown;
    }

    internal static PlainNavView Plain(string key, NavmeshWalkView view) =>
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
