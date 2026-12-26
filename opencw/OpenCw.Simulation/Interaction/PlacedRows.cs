using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Interaction;

public sealed record SpawnedActorRow(string Token, string Cell, string NpcKey, string BaseKey, ulong Seed,
    double X, double Y, double Z, double Qx, double Qy, double Qz, double Qw)
{
    public const string DynamicPrefix = "Dynamic:";
}

public sealed record SpawnedObjectRow(string Token, string Cell, string BaseKey, string Signature,
    double X, double Y, double Z, double Qx, double Qy, double Qz, double Qw, uint DynamicFormId = 0);

public sealed record PlacedMineRow(string Token, string Cell, string Owner, string WeaponKey, string ProjectileKey,
    IReadOnlyList<string> Mods, double Condition, int Rank, string? CustomName, double X, double Y, double Z,
    string? StolenOwner = null, double? Charge = null, string? Enchantment = null, bool IsQuestItem = false, string? FromAlias = null);

public sealed class PlacedRows<TRow> where TRow : class
{
    private readonly Dictionary<string, TRow> _rows = new(StringComparer.Ordinal);
    private readonly string _sectionName;
    private readonly Func<TRow, string?> _tokenOf;

    internal PlacedRows(string sectionName, Func<TRow, string?> tokenOf)
    {
        _sectionName = sectionName;
        _tokenOf = tokenOf;
    }

    public bool IsEmpty => _rows.Count == 0;

    public IReadOnlyCollection<TRow> All => _rows.Values;

    public void Add(TRow row)
    {
        if (_tokenOf(row) is { } token) _rows[token] = row;
    }

    public TRow? Find(string token) => _rows.GetValueOrDefault(token);

    public void Remove(string token) => _rows.Remove(token);

    public void Clear() => _rows.Clear();

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_rows.Count == 0) return new Dictionary<string, byte[]>();
        var ordered = _rows.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value).ToArray();
        return new Dictionary<string, byte[]> { [_sectionName] = JsonSerializer.SerializeToUtf8Bytes(ordered) };
    }

    public void Validate(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(_sectionName, out var payload)) return;
        TRow?[]? rows;
        try { rows = JsonSerializer.Deserialize<TRow?[]>(payload); }
        catch (JsonException ex) { throw new FormatException($"{_sectionName} is malformed", ex); }
        if (rows is null || rows.Any(row => row is null || _tokenOf(row) is null))
            throw new FormatException($"{_sectionName} has a row that cannot be restored");
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        _rows.Clear();
        if (!sections.TryGetValue(_sectionName, out var payload)) return;
        JsonArray? rows;
        try { rows = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonArray; }
        catch (JsonException) { return; }
        if (rows is null) return;
        foreach (var node in rows)
        {
            try
            {
                if (node?.Deserialize<TRow>() is { } row) Add(row);
            }
            catch (JsonException) { continue; }
        }
    }
}

public static class PlacedRows
{
    public static PlacedRows<SpawnedActorRow> Actors { get; } = NewActors();

    public static PlacedRows<SpawnedObjectRow> Objects { get; } = NewObjects();

    public static PlacedRows<PlacedMineRow> Mines { get; } = NewMines();

    public static PlacedRows<SpawnedActorRow> NewActors() => new("actors.spawned.json", row =>
        Filled(row.Token, row.Cell, row.NpcKey, row.BaseKey) && Finite(row.X, row.Y, row.Z, row.Qx, row.Qy, row.Qz, row.Qw) ? row.Token : null);

    public static PlacedRows<SpawnedObjectRow> NewObjects() => new("objects.spawned.json", row =>
        Filled(row.Token, row.Cell, row.BaseKey) && row.Signature is not null && Finite(row.X, row.Y, row.Z, row.Qx, row.Qy, row.Qz, row.Qw) ? row.Token : null);

    public static PlacedRows<PlacedMineRow> NewMines() => new("combat.mines.json", row =>
        Filled(row.Token, row.Cell, row.Owner, row.ProjectileKey) && row.WeaponKey is not null && row.Mods is not null && Finite(row.X, row.Y, row.Z) ? row.Token : null);

    private static bool Filled(params string?[] values) => values.All(value => !string.IsNullOrWhiteSpace(value));

    private static bool Finite(params double[] values) => values.All(double.IsFinite);
}
