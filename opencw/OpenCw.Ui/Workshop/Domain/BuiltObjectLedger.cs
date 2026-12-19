namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

public sealed record BuiltObject(string Token, string Cell, string Recipe, string Base)
{
    public double X { get; init; }
    public double Y { get; init; }
    public double Z { get; init; }
    public double Yaw { get; init; }
    public string Workshop { get; init; } = "";
}

public sealed record BuiltReconcile(IReadOnlyList<string> Free, IReadOnlyList<BuiltObject> Spawn);

public interface IWorkshopWorld
{
    WorkshopAim Aim { get; }

    PlacementStatus Placement { get; }

    int PlacedCount => -1;

    int ScrappedCount => -1;

    WorkshopTarget? Target { get; }

    WorkshopSettlerCard? Settler { get; }

    bool OutsideBuildArea { get; }

    WorkshopSettlement? Settlement { get; }

    WireResult? LastWire => null;
}

public enum BuiltChange
{
    Placed,
    Moved,
    Grabbed,
    Destroyed,
    Reset,
}

public sealed class BuiltObjectLedger
{
    public const string SectionName = "workshop.built.json";
    public const string TokenPrefix = "Built:";

    private readonly List<BuiltObject> _objects = [];

    public static BuiltObjectLedger Current { get; } = new();

    public IReadOnlyList<BuiltObject> All => _objects;

    public long Revision { get; private set; }

    public event Action<BuiltChange, string>? Changed;

    public bool IsEmpty => _objects.Count == 0;

    public BuiltObject Add(string cell, string recipe, string baseKey, double x, double y, double z, double yaw)
    {
        string token;
        do token = TokenPrefix + Random.Shared.Next(1, int.MaxValue).ToString("D6", CultureInfo.InvariantCulture);
        while (Contains(token));
        var built = new BuiltObject(token, cell, recipe, baseKey) { X = x, Y = y, Z = z, Yaw = yaw };
        _objects.Add(built);
        Publish(BuiltChange.Placed, built.Token);
        return built;
    }

    public void Claim(string token, string workshop)
    {
        var index = _objects.FindIndex(built => string.Equals(built.Token, token, StringComparison.Ordinal));
        if (index >= 0) _objects[index] = _objects[index] with { Workshop = workshop };
    }

    public void Grab(string token)
    {
        if (_objects.Exists(built => string.Equals(built.Token, token, StringComparison.Ordinal)))
            Changed?.Invoke(BuiltChange.Grabbed, token);
    }

    public bool Remove(string token)
    {
        if (_objects.RemoveAll(built => string.Equals(built.Token, token, StringComparison.Ordinal)) <= 0) return false;
        Publish(BuiltChange.Destroyed, token);
        return true;
    }

    public bool Contains(string token) => _objects.Any(built => string.Equals(built.Token, token, StringComparison.Ordinal));

    public bool TryMove(string token, double x, double y, double z, double yaw)
    {
        var index = _objects.FindIndex(built => string.Equals(built.Token, token, StringComparison.Ordinal));
        if (index < 0 || !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z) || !double.IsFinite(yaw)) return false;
        _objects[index] = _objects[index] with { X = x, Y = y, Z = z, Yaw = yaw };
        Publish(BuiltChange.Moved, token);
        return true;
    }

    public IEnumerable<BuiltObject> InCell(string cell) =>
        _objects.Where(built => string.Equals(built.Cell, cell, StringComparison.OrdinalIgnoreCase));

    public BuiltReconcile Reconcile(string cell, IReadOnlyCollection<string> liveTokens, Func<string, bool> isTaken)
    {
        var free = liveTokens.Where(token => !Contains(token) || isTaken(token)).ToArray();
        var spawn = InCell(cell).Where(built => !liveTokens.Contains(built.Token, StringComparer.Ordinal) && !isTaken(built.Token)).ToArray();
        return new BuiltReconcile(free, spawn);
    }

    public void Clear()
    {
        _objects.Clear();
        Publish(BuiltChange.Reset, string.Empty);
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_objects.Count == 0) return new Dictionary<string, byte[]>();
        var rows = new JsonArray(_objects.Select(Row).ToArray());
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(rows.ToJsonString()) };
    }

    private static JsonNode Row(BuiltObject built)
    {
        var row = new JsonObject
        {
            ["token"] = built.Token, ["cell"] = built.Cell, ["recipe"] = built.Recipe, ["base"] = built.Base,
            ["x"] = built.X, ["y"] = built.Y, ["z"] = built.Z, ["yaw"] = built.Yaw,
        };
        if (built.Workshop.Length > 0) row["workshop"] = built.Workshop;
        return row;
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var loaded = new List<BuiltObject>();
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                foreach (var node in JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonArray ?? throw new FormatException("built objects are not a list"))
                {
                    var token = Text(node, "token");
                    if (!token.StartsWith(TokenPrefix, StringComparison.Ordinal) || !int.TryParse(token.AsSpan(TokenPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out _)
                        || loaded.Any(built => built.Token == token))
                        throw new FormatException("built object token is malformed");
                    loaded.Add(new BuiltObject(token, Text(node, "cell"), Text(node, "recipe"), Text(node, "base"))
                    {
                        X = Number(node, "x"),
                        Y = Number(node, "y"),
                        Z = Number(node, "z"),
                        Yaw = Number(node, "yaw"),
                        Workshop = node?["workshop"]?.GetValue<string>() ?? "",
                    });
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("built objects are malformed", ex); }
        }
        _objects.Clear();
        _objects.AddRange(loaded);
        Publish(BuiltChange.Reset, string.Empty);
    }

    private void Publish(BuiltChange change, string token)
    {
        Revision++;
        Changed?.Invoke(change, token);
    }

    private static string Text(JsonNode? node, string name) =>
        node?[name]?.GetValue<string>() is { Length: > 0 } text ? text : throw new FormatException($"built object {name} is missing");

    private static double Number(JsonNode? node, string name) =>
        node?[name]?.GetValue<double>() is { } value && double.IsFinite(value) ? value : throw new FormatException($"built object {name} is not a number");
}
}
