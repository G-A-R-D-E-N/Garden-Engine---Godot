using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Water;
using Radicle.Interop;
using LockKind = Radicle.Interop.Native.LockKind;

namespace OpenCommonwealth.Services.Interaction;

public class RadicleLockFacts(IRecordReader records, Func<string, bool> holdsItem) : ILockFacts
{
    public LockKind Lock(string refKey) => Read(refKey) is { } data ? (data.HasLockData ? data.Kind : LockKind.None) : LockKind.Inaccessible;

    public int? Level(string refKey) => Read(refKey) is { } data ? (data.HasLockData ? data.Level : 0) : null;

    public bool HasKey(string refKey) =>
        Read(refKey) is { Key: { } key } && holdsItem(RecordKey.Format(key));

    private LockData? Read(string refKey)
    {
        var take = !GameLoader.EnvLifetime.IsReadLockHeld;
        if (take) GameLoader.EnvLifetime.EnterReadLock();
        try { return records.Lock(refKey); }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException or ObjectDisposedException) { return null; }
        finally { if (take) GameLoader.EnvLifetime.ExitReadLock(); }
    }
}

public sealed class RadicleDoorFacts(IRecordReader records, Func<string, DoorDestination?> leg, Func<string, bool> holdsItem,
    Func<string, IReadOnlyList<string>>? random = null, Func<string, string?>? space = null, Func<string, RandomDoorCandidate?>? self = null,
    Func<string, IReadOnlyList<RandomDoorCandidate>>? candidates = null)
    : RadicleLockFacts(records, holdsItem), IDoorFacts
{
    public DoorDestination? Destination(string refKey) => leg(refKey);

    public IReadOnlyList<string> RandomDestinations(string refKey) => random?.Invoke(refKey) ?? [];

    public string? DoorSpace(string refKey) => space?.Invoke(refKey);

    public RandomDoorCandidate? RandomSelf(string refKey) => self?.Invoke(refKey);

    public IReadOnlyList<RandomDoorCandidate> RandomCandidates(string entryKey) => candidates?.Invoke(entryKey) ?? [];
}

public static class RadicleDoorLegs
{
    // Constraint: every call runs under GameLoader.EnvLifetime's read lock; a door with no load order or no teleport data yields null.
    public static DoorDestination? Read(string refKey)
    {
        if (!GameLoader.TryParseKey(refKey, out var door)) return null;
        return PlayRecordAccess.TryReadRecords(records =>
        {
            var leg = records.Environment.DoorTeleportLeg(door, false, false);
            return new DoorDestination(RecordKey.Format(leg.DestinationDoor), leg.DestinationCell is { } cell ? RecordKey.Format(cell) : null);
        }, out var destination, ex => Godot.GD.PushWarning($"RadicleDoorLegs.Read record read failed: {ex.Message}")) ? destination : null;
    }

    // Constraint: reads the base DOOR of the placed reference under GameLoader.EnvLifetime read lock; an unreadable door yields an empty list.
    public static IReadOnlyList<string> RandomDestinations(string refKey)
    {
        if (!GameLoader.TryParseKey(refKey, out var door)) return [];
        return PlayRecordAccess.TryReadRecords<IReadOnlyList<string>>(records =>
        {
            if (records.Winner(door) is not { } placed || records.Environment.PlacedReference(placed).Base is not { } baseKey
                || records.Winner(baseKey) is not { } baseRecord) return [];
            return DoorBase.Read(records.Environment, records.Strings, baseRecord)?.RandomDestinations ?? [];
        }, out var destinations, ex => Godot.GD.PushWarning($"RadicleDoorLegs.RandomDestinations record read failed: {ex.Message}")) ? destinations : [];
    }
}

public static class RadicleCellFacts
{
    // Constraint: runs under GameLoader.EnvLifetime's read lock; a CELL with no DATA flags is exterior; null means unclassifiable (unparsable key, not in the load order, not a CELL, unreadable), never exterior.
    public static bool? IsInterior(string cellKey)
    {
        return PlayRecordAccess.TryReadRecords(records => Classify(cellKey, key =>
            records.Winner(key) is { } cell && records.Environment.Info(cell).Signature == "CELL" ? (ushort?)(records.Environment.Cell(cell).Flags ?? 0) : null), out var interior, ex => Godot.GD.PushWarning($"RadicleCellFacts.IsInterior record read failed: {ex.Message}")) ? interior : null;
    }

    // Constraint: cellFlags returns the winning CELL's DATA flags (0 when it has none), or null when the key is not a CELL in the load order.
    public static bool? Classify(string cellKey, Func<Radicle.Interop.FormKey, ushort?> cellFlags) =>
        GameLoader.TryParseKey(cellKey, out var key) && cellFlags(key) is { } flags ? (flags & CellWaterFlags.IsInteriorBit) != 0 : null;
}

public static class RadicleRandomDoors
{
    // Constraint: every call runs under GameLoader.EnvLifetime's read lock; unreadable data yields null or an empty list.
    public static string? Space(string refKey) => Read(refKey, (records, key) =>
    {
        var env = records.Environment;
        if (records.Winner(key) is not { } placed || env.Container(placed).Cell is not { } cellKey || records.Winner(cellKey) is not { } cell) return null;
        return ((env.Cell(cell).Flags ?? 0) & CellWaterFlags.IsInteriorBit) != 0 ? RecordKey.Format(cellKey)
            : env.Container(placed).Worldspace is { } world ? RecordKey.Format(world) : null;
    });

    public static RandomDoorCandidate? Self(string refKey) => Read(refKey, (records, key) => records.Winner(key) is { } placed ? Describe(records, placed) : null);

    public static IReadOnlyList<RandomDoorCandidate> Candidates(string entryKey) => Read(entryKey, (records, key) =>
    {
        var env = records.Environment;
        if (records.Winner(key) is not { } entry) return null;
        var cell = env.Info(entry).Signature switch { "CELL" => key, "WRLD" => WorldspaceService.TopCellKey(env, key), _ => (Radicle.Interop.FormKey?)null };
        return cell is { } cellKey ? env.CellChildren(cellKey).Select(child => TryDescribe(records, child.Record)).OfType<RandomDoorCandidate>().ToArray() : null;
    }) ?? [];

    private static T? Read<T>(string key, Func<RecordSource, FormKey, T?> read) where T : class
    {
        if (!GameLoader.TryParseKey(key, out var parsed)) return null;
        return PlayRecordAccess.TryReadRecords(records => read(records, parsed), out var found, ex => Godot.GD.PushWarning($"RadicleRandomDoors.Read record read failed: {ex.Message}")) ? found : null;
    }

    private static RandomDoorCandidate? TryDescribe(RecordSource records, Record placed)
    {
        try { return Describe(records, placed); }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException) { return null; }
    }

    // Constraint: only placed REFR on a DOOR base count; form flags are the on-disk record flags with Deleted folded into bit 0x20.
    private static RandomDoorCandidate? Describe(RecordSource records, Record placed)
    {
        var env = records.Environment;
        var info = env.Info(placed);
        if (info.Signature != "REFR") return null;
        var reference = env.PlacedReference(placed);
        if (reference.Base is not { } baseKey || records.Winner(baseKey) is not { } baseRecord || env.Info(baseRecord).Signature != DoorBase.RecordSignature) return null;
        var door = env.Door(baseRecord, records.Strings);
        return new RandomDoorCandidate(RecordKey.Format(info.FormKey), env.Container(placed).Cell is { } cell ? RecordKey.Format(cell) : null, RecordKey.Format(baseKey),
            door.RandomDestinations.Select(RecordKey.Format).ToArray(), door.Flags ?? 0, info.RecordFlags | (info.Deleted ? 0x20u : 0u), reference.Teleport is not null,
            reference.Position is { } position ? new Vec3(position.X, position.Y, position.Z) : null,
            reference.Rotation is { } rotation ? new Vec3(rotation.X, rotation.Y, rotation.Z) : null);
    }
}

public static class RadicleInteractionRecords
{
    public static DefaultObjectManagerRecord? DefaultObjects(RadicleEnvironment env, FormKey key)
    {
        if (env.Winner(key) is not { } record || env.Info(record).Signature != "DOBJ") return null;
        return env.DefaultObjectManager(record);
    }

    public static IdleMarkerRecord? IdleMarker(RadicleEnvironment env, FormKey reference)
    {
        if (env.Winner(reference) is not { } placed || env.Info(placed).Signature != "REFR") return null;
        if (env.PlacedReference(placed).Base is not { } baseKey || env.Winner(baseKey) is not { } record
            || env.Info(record).Signature != "IDLM") return null;
        return env.IdleMarker(record);
    }
}

public static class GameInteractionRecords
{
    public static OpenCommonwealth.Services.Papyrus.Actors.DefaultObjectRoles Roles(string key) => new(() => DefaultObjects(key));

    public static OpenCommonwealth.Services.Papyrus.Actors.IdleMarkerRecords Markers(OpenCommonwealth.Services.Papyrus.Actors.IdleMarkerRuntime runtime) => new(runtime, IdleMarker);

    public static DefaultObjectManagerRecord? DefaultObjects(string key)
    {
        if (!GameLoader.TryParseKey(key, out var form)) return null;
        return PlayRecordAccess.TryReadRecords(records => RadicleInteractionRecords.DefaultObjects(records.Environment, form), out var objects, ex => Godot.GD.PushWarning($"GameInteractionRecords.DefaultObjects record read failed: {ex.Message}")) ? objects : null;
    }

    public static IdleMarkerRecord? IdleMarker(string key)
    {
        if (!GameLoader.TryParseKey(key, out var form)) return null;
        return PlayRecordAccess.TryReadRecords(records => RadicleInteractionRecords.IdleMarker(records.Environment, form), out var marker, ex => Godot.GD.PushWarning($"GameInteractionRecords.IdleMarker record read failed: {ex.Message}")) ? marker : null;
    }
}
