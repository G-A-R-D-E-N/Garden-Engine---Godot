using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Water;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Interaction;

public sealed class RadicleDoorFacts(IRecordReader records, Func<string, DoorDestination?> leg, Func<string, bool> holdsItem,
    Func<string, IReadOnlyList<string>>? random = null, Func<string, string?>? space = null, Func<string, RandomDoorCandidate?>? self = null,
    Func<string, IReadOnlyList<RandomDoorCandidate>>? candidates = null)
    : RadicleLockFacts(records, holdsItem, linkedDoor: refKey => leg(refKey)?.DoorKey), IDoorFacts
{
    public DoorDestination? Destination(string refKey) => leg(refKey);

    public IReadOnlyList<string> RandomDestinations(string refKey) => random?.Invoke(refKey) ?? [];

    public string? DoorSpace(string refKey) => space?.Invoke(refKey);

    public RandomDoorCandidate? RandomSelf(string refKey) => self?.Invoke(refKey);

    public IReadOnlyList<RandomDoorCandidate> RandomCandidates(string entryKey) => candidates?.Invoke(entryKey) ?? [];
}

public static class RadicleDoorLegs
{
    public static DoorBase? Base(FormKey key)
    {
        using var hold = LoadSession.Hold();
        var records = LoadSession.Records;
        try
        {
            return records.Winner(key) is { } record ? DoorBase.Read(records.Environment, records.Strings, record) : null;
        }
        catch (RadicleException ex)
        {
            Godot.GD.PushWarning($"RadicleDoorLegs.Base record read failed: {ex.Message}");
            return null;
        }
    }

    public static DoorDestination? Read(string refKey)
    {
        if (!GameLoader.TryParseKey(refKey, out var door)) return null;
        return PlayRecordAccess.TryReadRecords(records =>
        {
            var leg = records.Environment.DoorTeleportLeg(door, false, false);
            return new DoorDestination(RecordKey.Format(leg.DestinationDoor), leg.DestinationCell is { } cell ? RecordKey.Format(cell) : null);
        }, out var destination, ex => Godot.GD.PushWarning($"RadicleDoorLegs.Read record read failed: {ex.Message}")) ? destination : null;
    }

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

public static class RadicleRandomDoors
{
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
        var signature = env.Info(entry).Signature;
        var cell = signature == "CELL" ? key : signature == "WRLD" ? WorldspaceService.TopCellKey(env, key) : (Radicle.Interop.FormKey?)null;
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
    public static DefaultObjectManagerRecord? DefaultObjects(RecordSource records, FormKey key)
    {
        if (records.Winner(key) is not { } record || records.Info(record).Signature != "DOBJ") return null;
        return records.Environment.DefaultObjectManager(record);
    }

    public static IdleMarkerRecord? IdleMarker(RecordSource records, FormKey reference)
    {
        if (records.Winner(reference) is not { } placed || records.Info(placed).Signature != "REFR") return null;
        if (records.Environment.PlacedReference(placed).Base is not { } baseKey || records.Winner(baseKey) is not { } record
            || records.Info(record).Signature != "IDLM") return null;
        return records.Environment.IdleMarker(record);
    }
}

public static class GameInteractionRecords
{
    public static OpenCommonwealth.Services.Papyrus.Actors.DefaultObjectRoles Roles(string key) => new(() => DefaultObjects(key));

    public static OpenCommonwealth.Services.Papyrus.Actors.IdleMarkerRecords Markers(OpenCommonwealth.Services.Papyrus.Actors.IdleMarkerRuntime runtime) => new(runtime, IdleMarker);

    public static DefaultObjectManagerRecord? DefaultObjects(string key)
    {
        if (!GameLoader.TryParseKey(key, out var form)) return null;
        return PlayRecordAccess.TryReadRecords(records => RadicleInteractionRecords.DefaultObjects(records, form), out var objects, ex => Godot.GD.PushWarning($"GameInteractionRecords.DefaultObjects record read failed: {ex.Message}")) ? objects : null;
    }

    public static IdleMarkerRecord? IdleMarker(string key)
    {
        if (!GameLoader.TryParseKey(key, out var form)) return null;
        return PlayRecordAccess.TryReadRecords(records => RadicleInteractionRecords.IdleMarker(records, form), out var marker, ex => Godot.GD.PushWarning($"GameInteractionRecords.IdleMarker record read failed: {ex.Message}")) ? marker : null;
    }
}

public sealed class WorldTravel(InteriorSceneMap map, Func<string, bool?>? isInteriorCell = null,
    Func<string?>? currentWorld = null, Func<string, string?>? worldOf = null, Func<string, string?>? manifestOf = null)
{
    private readonly Func<string, bool?> _isInterior = isInteriorCell ?? RadicleCellFacts.IsInterior;
    private readonly Func<string?> _currentWorld = currentWorld ?? (() => PlayTravelHost.CurrentWorld);
    private readonly Func<string, string?> _worldOf = worldOf ?? RadicleCellFacts.WorldspaceOf;
    private readonly Func<string, string?> _manifestOf = manifestOf ?? WorldspaceCatalog.ManifestFor;

    public InteriorSceneMap Map => map;
    public string? InteriorKey { get; private set; }
    public bool InInterior => InteriorKey != null;

    public TravelStep Plan(string? destinationCellKey)
    {
        if (map.TryGet(destinationCellKey, out var scene)) return new(TravelKind.EnterInterior, destinationCellKey, scene);
        if (destinationCellKey != null && _currentWorld() is { } here && _worldOf(destinationCellKey) is { } there && !PlayTravelRouter.KeysEqual(here, there))
            return _manifestOf(there) is { } manifest ? new(TravelKind.ReturnToExterior, destinationCellKey, ManifestPath: manifest) : new(TravelKind.Refuse, destinationCellKey);
        if (!InInterior)
            return destinationCellKey != null && _isInterior(destinationCellKey) == false && _currentWorld() != null && _worldOf(destinationCellKey) != null
                ? new(TravelKind.ReturnToExterior, destinationCellKey) : new(TravelKind.Refuse, destinationCellKey);
        return destinationCellKey != null && _isInterior(destinationCellKey) != false ? new(TravelKind.Refuse, destinationCellKey) : new(TravelKind.ReturnToExterior);
    }

    public void Apply(TravelStep step)
    {
        if (step.Kind == TravelKind.EnterInterior) InteriorKey = step.CellKey;
        else if (step.Kind == TravelKind.ReturnToExterior) InteriorKey = null;
    }
}

public static class RadicleCellFacts
{
    public static string? WorldspaceOf(string key)
    {
        if (!GameLoader.TryParseKey(key, out var form)) return null;
        var id = RecordKey.Format(form);
        Action<Exception> warn = ex => Godot.GD.PushWarning($"RadicleCellFacts.WorldspaceOf record read failed: {ex.Message}");
        return PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records) { OnFailure = warn };
            var signature = reader.Signature(id);
            if (signature == "WRLD") return id;
            return signature == "CELL" && reader.CellWorldspace(id) is { } world
                && RecordKey.TryParse(world, out _, out var local) && local != 0 ? world : null;
        }, out var found, warn) ? found : null;
    }

    public static bool? IsInterior(string cellKey)
    {
        return PlayRecordAccess.TryReadRecords(records => Classify(cellKey, key =>
            records.Winner(key) is { } cell && records.Environment.Info(cell).Signature == "CELL" ? (ushort?)(records.Environment.Cell(cell).Flags ?? 0) : null), out var interior, ex => Godot.GD.PushWarning($"RadicleCellFacts.IsInterior record read failed: {ex.Message}")) ? interior : null;
    }

    public static bool? Classify(string cellKey, Func<Radicle.Interop.FormKey, ushort?> cellFlags) =>
        GameLoader.TryParseKey(cellKey, out var key) && cellFlags(key) is { } flags ? (flags & global::OpenCommonwealth.Services.Water.CellWaterFlags.IsInteriorBit) != 0 : null;
}
