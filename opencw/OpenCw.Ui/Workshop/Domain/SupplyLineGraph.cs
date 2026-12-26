using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Ui.Workshop;

public sealed record SupplyLink(string Id, string EndA, string EndB, string ProvisionerId);

public sealed record SettlementSurplus(double Food, double Water);

public static class SupplyLineGate
{
    public const string CaravanKeywordEditorId = "WorkshopCaravanKeyword";
    public const string AssignCaravanActionEditorId = "WorkshopAssignCaravan";
    public const string AssignHomeActionEditorId = "WorkshopAssignHome";
    public const string LocalLeaderPerkEditorId = "LocalLeader01";
    public const string LocalLeaderText = "A supply line needs the Local Leader perk.";

    public static bool CanAssign(IRecordReader? reader, Func<string, int> rankOf)
    {
        ArgumentNullException.ThrowIfNull(rankOf);
        if (reader is null) return false;
        var perk = reader.FindEditorId(LocalLeaderPerkEditorId, "PERK");
        return perk is not null && rankOf(perk) > 0;
    }
}

public sealed class SupplyLineGraph
{
    public const string SectionName = "workshop.supply.json";

    private readonly List<SupplyLink> _links = [];

    public static SupplyLineGraph Current { get; } = new();

    public bool IsEmpty => _links.Count == 0;

    public long Revision { get; private set; }

    public IReadOnlyList<SupplyLink> Links => _links;

    public static string RouteId(string endA, string endB, string provisionerId) =>
        "supply:" + string.Join("|", new[] { endA, endB, provisionerId }.OrderBy(part => part, StringComparer.Ordinal));

    internal static string EdgeKey(string endA, string endB) =>
        string.Join("|", new[] { endA, endB }.OrderBy(part => part, StringComparer.OrdinalIgnoreCase)).ToUpperInvariant();

    private static string ExactEdgeKey(string endA, string endB) =>
        string.Join("|", new[] { endA, endB }.OrderBy(part => part, StringComparer.Ordinal));

    public bool TryAdd(string endA, string endB, string provisionerId, out SupplyLink? added, out string reason)
    {
        added = null;
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(endA) || string.IsNullOrWhiteSpace(endB) || string.IsNullOrWhiteSpace(provisionerId))
        {
            reason = "A supply line needs two settlements and a provisioner.";
            return false;
        }
        if (string.Equals(endA, endB, StringComparison.OrdinalIgnoreCase))
        {
            reason = "A supply line needs two different settlements.";
            return false;
        }
        if (_links.Any(link => string.Equals(link.ProvisionerId, provisionerId, StringComparison.OrdinalIgnoreCase)))
        {
            reason = "That provisioner already walks a supply line.";
            return false;
        }
        if (HasEdge(endA, endB))
        {
            reason = "Those settlements are already linked.";
            return false;
        }
        added = new SupplyLink(RouteId(endA, endB, provisionerId), endA, endB, provisionerId);
        _links.Add(added);
        Revision++;
        return true;
    }

    public bool HasEdge(string endA, string endB) =>
        _links.Any(link => string.Equals(EdgeKey(link.EndA, link.EndB), EdgeKey(endA, endB), StringComparison.OrdinalIgnoreCase));

    public bool Remove(string linkId)
    {
        var removed = _links.RemoveAll(link => string.Equals(link.Id, linkId, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed) Revision++;
        return removed;
    }

    public bool RemoveByProvisioner(string provisionerId)
    {
        var removed = _links.RemoveAll(link => string.Equals(link.ProvisionerId, provisionerId, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed) Revision++;
        return removed;
    }

    public SupplyLink? RouteOf(string provisionerId) =>
        _links.FirstOrDefault(link => string.Equals(link.ProvisionerId, provisionerId, StringComparison.OrdinalIgnoreCase));

    public bool SettlerGone(string settlerId) => RemoveByProvisioner(settlerId);

    public IReadOnlyList<string> ComponentOf(string workshopId)
    {
        var component = new List<string>();
        if (string.IsNullOrWhiteSpace(workshopId)) return component;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { workshopId };
        var queue = new Queue<string>();
        queue.Enqueue(workshopId);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            component.Add(current);
            foreach (var link in _links)
            {
                var other = OtherEnd(link, current);
                if (other is not null && seen.Add(other)) queue.Enqueue(other);
            }
        }
        return component.OrderBy(id => id, StringComparer.Ordinal).ToArray();
    }

    public bool IsConnected(string endA, string endB) =>
        !string.IsNullOrWhiteSpace(endA) && !string.IsNullOrWhiteSpace(endB) && ComponentOf(endA).Contains(endB, StringComparer.OrdinalIgnoreCase);

    public void Clear()
    {
        if (_links.Count == 0) return;
        Revision++;
        _links.Clear();
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_links.Count == 0) return new Dictionary<string, byte[]>();
        var rows = new JsonArray(_links.OrderBy(link => link.Id, StringComparer.Ordinal).Select(LinkRow).ToArray());
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(rows.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var loaded = Load(sections);
        if (loaded.Count == _links.Count && loaded.All(link => _links.Contains(link))) return;
        Revision++;
        _links.Clear();
        _links.AddRange(loaded);
    }

    private static List<SupplyLink> Load(IReadOnlyDictionary<string, byte[]> sections)
    {
        var loaded = new List<SupplyLink>();
        var exactProvisioners = new HashSet<string>(StringComparer.Ordinal);
        var exactEdges = new HashSet<string>(StringComparer.Ordinal);
        var provisioners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var edges = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!sections.TryGetValue(SectionName, out var payload)) return loaded;
        try
        {
            foreach (var node in JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonArray ?? throw new FormatException("supply lines are not a list"))
            {
                var endA = Text(node, "a");
                var endB = Text(node, "b");
                var provisioner = Text(node, "provisioner");
                var id = Text(node, "id");
                if (string.Equals(endA, endB, StringComparison.Ordinal)
                    || !string.Equals(id, RouteId(endA, endB, provisioner), StringComparison.OrdinalIgnoreCase)
                    || !exactProvisioners.Add(provisioner) || !exactEdges.Add(ExactEdgeKey(endA, endB)))
                    throw new FormatException("supply line is malformed");
                if (string.Equals(endA, endB, StringComparison.OrdinalIgnoreCase))
                    continue;
                var edgeKey = EdgeKey(endA, endB);
                if (provisioners.Contains(provisioner) || edges.Contains(edgeKey))
                    continue;
                provisioners.Add(provisioner);
                edges.Add(edgeKey);
                loaded.Add(new SupplyLink(id, endA, endB, provisioner));
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("supply lines are malformed", ex); }
        return loaded;
    }

    private static string? OtherEnd(SupplyLink link, string workshopId) =>
        string.Equals(link.EndA, workshopId, StringComparison.OrdinalIgnoreCase) ? link.EndB
        : string.Equals(link.EndB, workshopId, StringComparison.OrdinalIgnoreCase) ? link.EndA
        : null;

    private static JsonObject LinkRow(SupplyLink link) =>
        new() { ["id"] = link.Id, ["a"] = link.EndA, ["b"] = link.EndB, ["provisioner"] = link.ProvisionerId };

    private static string Text(JsonNode? node, string name) =>
        node?[name]?.GetValue<string>() is { Length: > 0 } text ? text : throw new FormatException($"supply line {name} is missing");
}

public static class SharedWorkshopPool
{
    public static IReadOnlyList<PlayerItems> OrderedStores(string workshopId, Func<string, IReadOnlyList<PlayerItems>> storesOf, SupplyLineGraph graph, IEnumerable<string>? alsoShared = null)
    {
        ArgumentNullException.ThrowIfNull(storesOf);
        ArgumentNullException.ThrowIfNull(graph);
        var local = StoresAt(workshopId, storesOf);
        var linked = graph.ComponentOf(workshopId)
            .Concat(alsoShared ?? [])
            .Where(id => !string.Equals(id, workshopId, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany(id => StoresAt(id, storesOf));
        return local.Concat(linked).Distinct().ToArray();
    }

    public static SettlementSurplus SurplusFor(string workshopId, Func<string, SettlementSurplus> surplusOf, SupplyLineGraph graph)
    {
        ArgumentNullException.ThrowIfNull(surplusOf);
        ArgumentNullException.ThrowIfNull(graph);
        var component = graph.ComponentOf(workshopId);
        if (component.Count == 0) component = new[] { workshopId };
        return new SettlementSurplus(
            component.Sum(id => surplusOf(id).Food),
            component.Sum(id => surplusOf(id).Water));
    }

    private static IReadOnlyList<PlayerItems> StoresAt(string workshopId, Func<string, IReadOnlyList<PlayerItems>> storesOf) =>
        workshopId is { Length: > 0 } ? storesOf(workshopId) : [];
}
