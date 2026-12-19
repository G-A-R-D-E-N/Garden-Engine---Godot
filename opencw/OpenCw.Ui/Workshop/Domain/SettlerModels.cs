using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.Workshop;

public enum SettlerJob
{
    Unassigned,
    Food,
    Defense,
    Provisioner,
    Scavenger,
    Vendor,
    Other,
}

public enum SettlerChange
{
    Home,
    Job,
    Route,
    Unassigned,
}

public sealed record SettlementMetric(string Label, double? Value, int Rating);

public sealed record SettlementInfo(string Id, string Name, IReadOnlyList<SettlementMetric> Metrics, int Rating = 0, bool Raiders = false);

public sealed record SettlerInfo(string Id, string Name, string HomeId, SettlerJob Job = SettlerJob.Unassigned)
{
    public string WorkObject { get; init; } = string.Empty;

    public string BedObject { get; init; } = string.Empty;

    public string RouteId { get; init; } = string.Empty;

    public bool CanCommand { get; init; } = true;

    public string CommandReason { get; init; } = string.Empty;

    public bool CanMove { get; init; } = true;

    public string MoveReason { get; init; } = string.Empty;

    public bool CanCaravan { get; init; } = true;

    public string CaravanReason { get; init; } = string.Empty;
}

public sealed record RouteInfo(string Id, string EndA, string EndB, string SettlerId);

public sealed record JobTarget(string ObjectId, string Name, bool NeedsWorker, string TakenBy = "");

public sealed record WorkObject(string Id, string Name, bool RequiresActor, bool IsBed, bool AllowAssignment = true);

public interface ISettlerRoster
{
    event Action? Changed;

    IReadOnlyList<SettlementInfo> Settlements { get; }

    IReadOnlyList<SettlerInfo> Settlers { get; }

    IReadOnlyList<WorkObject> Objects(string settlerId);
}

public sealed class WorkshopRoster(SettlementInfo settlement, Func<IReadOnlyList<SettlerInfo>> settlers, Func<IReadOnlyList<WorkObject>> objects, Func<IReadOnlyList<SettlementInfo>>? settlements = null)
    : ISettlerRoster
{
    private IReadOnlyList<SettlerInfo>? _settlers;
    private IReadOnlyList<WorkObject>? _objects;

    public event Action? Changed;

    public IReadOnlyList<SettlementInfo> Settlements => Merge(settlement, settlements?.Invoke());

    public IReadOnlyList<SettlerInfo> Settlers => SettlerList();

    private IReadOnlyList<SettlerInfo> SettlerList()
    {
        var found = _settlers ??= settlers();
        if (settlement.Id.Length == 0 || found.All(settler => settler.HomeId.Length > 0)) return found;
        return found.Select(settler => settler.HomeId.Length > 0 ? settler : settler with { HomeId = settlement.Id }).ToArray();
    }

    private static IReadOnlyList<SettlementInfo> Merge(SettlementInfo home, IReadOnlyList<SettlementInfo>? extra)
    {
        if (extra is null || extra.Count == 0) return new[] { home };
        var settlements = new List<SettlementInfo> { home };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { home.Id };
        foreach (var known in extra)
            if (known.Id.Length > 0 && seen.Add(known.Id)) settlements.Add(known);
        return settlements;
    }

    public IReadOnlyList<WorkObject> Objects(string settlerId) => _objects ??= objects();

    public void Refresh()
    {
        _settlers = null;
        _objects = null;
        Changed?.Invoke();
    }
}

public sealed class SettlerAssignments
{
    public const string SectionName = "workshop.settlers.json";

    private readonly Dictionary<string, string> _work = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _beds = new(StringComparer.OrdinalIgnoreCase);

    public static SettlerAssignments Current { get; } = new();

    public long Revision { get; private set; }

    public bool IsEmpty => _work.Count == 0 && _beds.Count == 0;

    public string? OwnerOf(string objectId) =>
        _work.TryGetValue(objectId, out var work) ? work : _beds.TryGetValue(objectId, out var bed) ? bed : null;

    public IReadOnlyList<string> OwnedBy(IEnumerable<WorkObject> objects, Func<string, bool> isOwner) =>
        objects.Where(item => OwnerOf(item.Id) is { } owner && isOwner(owner)).Select(item => item.Id).ToArray();

    public IReadOnlyList<string> AssignedObjects => _work.Keys.ToArray();

    public string? WorkObjectOf(string settlerId) => FindObject(_work, settlerId);

    public string? BedOf(string settlerId) => FindObject(_beds, settlerId);

    public string? Assign(string settlerId, string objectId, bool bed)
    {
        ArgumentException.ThrowIfNullOrEmpty(settlerId);
        ArgumentException.ThrowIfNullOrEmpty(objectId);
        if (Conflicts(objectId, bed)) throw new InvalidOperationException("the object is already assigned as " + (bed ? "a work object" : "a bed"));
        var table = bed ? _beds : _work;
        table.TryGetValue(objectId, out var previous);
        if (string.Equals(previous, settlerId, StringComparison.OrdinalIgnoreCase)) return null;
        foreach (var held in table.Where(pair => string.Equals(pair.Value, settlerId, StringComparison.OrdinalIgnoreCase)).Select(pair => pair.Key).ToList()) table.Remove(held);
        table[objectId] = settlerId;
        Revision++;
        return previous is not null && !string.Equals(previous, settlerId, StringComparison.OrdinalIgnoreCase) ? previous : null;
    }

    public bool Conflicts(string objectId, bool bed) => (bed ? _work : _beds).ContainsKey(objectId);

    public bool Unassign(string settlerId)
    {
        var held = _work.Where(pair => string.Equals(pair.Value, settlerId, StringComparison.OrdinalIgnoreCase)).Select(pair => pair.Key).ToList();
        foreach (var objectId in held) _work.Remove(objectId);
        return Changed(held.Count > 0);
    }

    public bool UnassignBed(string settlerId)
    {
        var held = _beds.Where(pair => string.Equals(pair.Value, settlerId, StringComparison.OrdinalIgnoreCase)).Select(pair => pair.Key).ToList();
        foreach (var objectId in held) _beds.Remove(objectId);
        return Changed(held.Count > 0);
    }

    public bool ObjectGone(string objectId) => Changed(_work.Remove(objectId) | _beds.Remove(objectId));

    public bool SettlerGone(string settlerId) => Unassign(settlerId) | UnassignBed(settlerId);

    private bool Changed(bool changed)
    {
        if (changed) Revision++;
        return changed;
    }

    public void Clear()
    {
        if (IsEmpty) return;
        Revision++;
        _work.Clear();
        _beds.Clear();
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (IsEmpty) return new Dictionary<string, byte[]>();
        var rows = new JsonArray(_work.Select(pair => (pair.Key, pair.Value, Bed: false)).Concat(_beds.Select(pair => (pair.Key, pair.Value, Bed: true)))
            .OrderBy(row => row.Key, StringComparer.Ordinal).Select(row => Row(row.Key, row.Value, row.Bed)).ToArray());
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(rows.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var (work, beds) = ParseSections(sections);
        if (work.Count == _work.Count && beds.Count == _beds.Count &&
            work.All(pair => string.Equals(_work.GetValueOrDefault(pair.Key), pair.Value, StringComparison.OrdinalIgnoreCase)) &&
            beds.All(pair => string.Equals(_beds.GetValueOrDefault(pair.Key), pair.Value, StringComparison.OrdinalIgnoreCase))) return;
        Revision++;
        _work.Clear();
        _beds.Clear();
        foreach (var pair in work) _work[pair.Key] = pair.Value;
        foreach (var pair in beds) _beds[pair.Key] = pair.Value;
    }

    private static (Dictionary<string, string> Work, Dictionary<string, string> Beds) ParseSections(IReadOnlyDictionary<string, byte[]> sections)
    {
        var work = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var beds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!sections.TryGetValue(SectionName, out var payload)) return (work, beds);
        var exactWork = new Dictionary<string, string>(StringComparer.Ordinal);
        var exactBeds = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            foreach (var node in JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonArray ?? throw new FormatException("settler assignments are not a list"))
            {
                var settler = Text(node, "settler");
                var objectId = Text(node, "object");
                var isBed = node?["bed"]?.GetValue<bool>() == true;
                var exactTable = isBed ? exactBeds : exactWork;
                if (exactTable.ContainsKey(objectId) || exactTable.ContainsValue(settler))
                    throw new FormatException("settler assignment is duplicated");
                exactTable[objectId] = settler;
                var table = isBed ? beds : work;
                var other = isBed ? work : beds;
                if (table.ContainsKey(objectId) || other.ContainsKey(objectId)
                    || table.Values.Any(held => string.Equals(held, settler, StringComparison.OrdinalIgnoreCase)))
                    continue;
                table[objectId] = settler;
            }
            if (exactWork.Keys.Any(exactBeds.ContainsKey)) throw new FormatException("settler assignment object is both a work object and a bed");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("settler assignments are malformed", ex); }
        return (work, beds);
    }

    private static string? FindObject(Dictionary<string, string> table, string settlerId) =>
        table.Where(pair => string.Equals(pair.Value, settlerId, StringComparison.OrdinalIgnoreCase)).Select(pair => pair.Key).FirstOrDefault();

    private static JsonObject Row(string objectId, string settlerId, bool bed) =>
        new() { ["settler"] = settlerId, ["object"] = objectId, ["bed"] = bed };

    private static string Text(JsonNode? node, string name) =>
        node?[name]?.GetValue<string>() is { Length: > 0 } text ? text : throw new FormatException($"settler assignment {name} is missing");
}
