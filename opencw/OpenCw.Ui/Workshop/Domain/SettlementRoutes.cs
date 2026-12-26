namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Ui.Menus;

public sealed class SettlementRoutes
{
    public const string SectionName = "workshop.routes.json";
    public const string HomesSectionName = "workshop.homes.json";

    private readonly Dictionary<string, string> _homes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RouteInfo> _routes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seeded = new(StringComparer.Ordinal);

    public static SettlementRoutes Current { get; } = new();

    public long Revision { get; private set; }

    public bool IsEmpty => _routes.Count == 0 && !HasPersistedHomes;

    public bool HasPersistedHomes => _homes.Keys.Any(settlerId => !_seeded.Contains(settlerId));

    public string? HomeOf(string settlerId) =>
        _homes.GetValueOrDefault(settlerId);

    public int PopulationOf(string homeId) =>
        string.IsNullOrWhiteSpace(homeId) ? 0 : _homes.Values.Count(home => string.Equals(home, homeId, StringComparison.OrdinalIgnoreCase));

    public string HomeOr(string settlerId, string fallbackHomeId)
    {
        var home = _homes.GetValueOrDefault(settlerId);
        return string.IsNullOrWhiteSpace(home) ? fallbackHomeId : home;
    }

    public RouteInfo? RouteOf(string settlerId) =>
        _routes.Values.FirstOrDefault(route => route.SettlerId == settlerId);

    public RouteInfo? Route(string routeId) =>
        _routes.GetValueOrDefault(routeId);

    public IReadOnlyList<RouteInfo> AllRoutes =>
        _routes.Values.OrderBy(route => route.Id, StringComparer.Ordinal).ToArray();

    public bool MoveHome(string settlerId, string homeId, bool known)
    {
        if (!known || string.IsNullOrWhiteSpace(settlerId) || string.IsNullOrWhiteSpace(homeId)) return false;
        var priorHome = _homes.GetValueOrDefault(settlerId);
        if (priorHome == homeId)
        {
            if (_seeded.Remove(settlerId)) Revision++;
            return true;
        }
        _homes[settlerId] = homeId;
        _seeded.Remove(settlerId);
        RebaseRoutes(settlerId, priorHome, homeId);
        Revision++;
        return true;
    }

    private void RebaseRoutes(string settlerId, string? priorHome, string newHome)
    {
        foreach (var route in _routes.Values.Where(route => route.SettlerId == settlerId).ToList())
        {
            var endA = priorHome is null || route.EndA == priorHome ? newHome : route.EndA;
            var endB = route.EndB == priorHome ? newHome : route.EndB;
            if (string.IsNullOrWhiteSpace(endA) || string.IsNullOrWhiteSpace(endB) || endA == endB)
                _routes.Remove(route.Id);
            else if (endA != route.EndA || endB != route.EndB)
                _routes[route.Id] = route with { EndA = endA, EndB = endB };
        }
    }

    public bool NoteHome(string settlerId, string homeId, bool seeded = false)
    {
        if (string.IsNullOrWhiteSpace(settlerId) || string.IsNullOrWhiteSpace(homeId)) return false;
        if (_homes.GetValueOrDefault(settlerId) == homeId)
        {
            if (!seeded && _seeded.Remove(settlerId)) Revision++;
            return true;
        }
        if (seeded && _homes.ContainsKey(settlerId) && !_seeded.Contains(settlerId)) return true;
        _homes[settlerId] = homeId;
        if (seeded) _seeded.Add(settlerId); else _seeded.Remove(settlerId);
        Revision++;
        return true;
    }

    public bool AssignCaravan(string settlerId, string fromId, string toId, bool known)
    {
        if (!known || string.IsNullOrWhiteSpace(settlerId)
            || string.IsNullOrWhiteSpace(fromId) || string.IsNullOrWhiteSpace(toId)
            || string.Equals(fromId, toId, StringComparison.Ordinal)) return false;
        var routeId = "route:" + settlerId;
        if (_routes.TryGetValue(routeId, out var held)
            && held.EndA == fromId && held.EndB == toId) return true;
        _routes[routeId] = new RouteInfo(routeId, fromId, toId, settlerId);
        Revision++;
        return true;
    }

    public bool RemoveRoute(string routeId)
    {
        if (string.IsNullOrWhiteSpace(routeId) || !_routes.Remove(routeId)) return false;
        Revision++;
        return true;
    }

    public bool SettlerGone(string settlerId)
    {
        var changed = false;
        _seeded.Remove(settlerId);
        if (_homes.Remove(settlerId)) changed = true;
        foreach (var routeId in _routes.Values.Where(route => route.SettlerId == settlerId).Select(route => route.Id).ToList())
            if (_routes.Remove(routeId)) changed = true;
        if (changed) Revision++;
        return changed;
    }

    public void Clear()
    {
        if (_homes.Count == 0 && _routes.Count == 0) return;
        Revision++;
        _homes.Clear();
        _seeded.Clear();
        _routes.Clear();
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        var sections = new Dictionary<string, byte[]>();
        if (_routes.Count > 0)
        {
            var rows = new JsonArray(AllRoutes.Select(route => (JsonNode)new JsonObject
            {
                ["id"] = route.Id,
                ["from"] = route.EndA,
                ["to"] = route.EndB,
                ["settler"] = route.SettlerId,
            }).ToArray());
            sections[SectionName] = Encoding.UTF8.GetBytes(rows.ToJsonString());
        }
        if (HasPersistedHomes)
        {
            var rows = new JsonArray(_homes.Where(pair => !_seeded.Contains(pair.Key)).OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => (JsonNode)new JsonObject { ["settler"] = pair.Key, ["home"] = pair.Value }).ToArray());
            sections[HomesSectionName] = Encoding.UTF8.GetBytes(rows.ToJsonString());
        }
        return sections;
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var routes = ReadRoutes(sections);
        var homes = ReadHomes(sections);
        if (routes.Count == _routes.Count && homes.Count == _homes.Count
            && _seeded.Count == 0
            && routes.All(pair => _routes.GetValueOrDefault(pair.Key) == pair.Value)
            && homes.All(pair => _homes.GetValueOrDefault(pair.Key) == pair.Value)) return;
        Revision++;
        _routes.Clear();
        foreach (var pair in routes) _routes[pair.Key] = pair.Value;
        _homes.Clear();
        _seeded.Clear();
        foreach (var pair in homes) _homes[pair.Key] = pair.Value;
    }

    private static Dictionary<string, RouteInfo> ReadRoutes(IReadOnlyDictionary<string, byte[]> sections)
    {
        var routes = new Dictionary<string, RouteInfo>(StringComparer.Ordinal);
        if (!sections.TryGetValue(SectionName, out var payload)) return routes;
        try
        {
            var rows = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonArray
                ?? throw new FormatException("settlement routes are not a list");
            foreach (var node in rows)
            {
                var route = new RouteInfo(
                    Text(node, "id"), Text(node, "from"), Text(node, "to"), Text(node, "settler"));
                if (route.EndA == route.EndB || !routes.TryAdd(route.Id, route))
                    throw new FormatException("settlement route is duplicated or degenerate");
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            throw ex is FormatException ? ex : new FormatException("settlement routes are malformed", ex);
        }
        return routes;
    }

    private static Dictionary<string, string> ReadHomes(IReadOnlyDictionary<string, byte[]> sections)
    {
        var homes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!sections.TryGetValue(HomesSectionName, out var payload)) return homes;
        try
        {
            var rows = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonArray
                ?? throw new FormatException("settlement homes are not a list");
            foreach (var node in rows)
                if (!homes.TryAdd(Text(node, "settler"), Text(node, "home")))
                    throw new FormatException("settlement home is duplicated");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            throw ex is FormatException ? ex : new FormatException("settlement homes are malformed", ex);
        }
        return homes;
    }

    private static string Text(JsonNode? node, string name) =>
        node?[name]?.GetValue<string>() is { Length: > 0 } text && !string.IsNullOrWhiteSpace(text) ? text : throw new FormatException($"settlement row {name} is missing");
}
}
