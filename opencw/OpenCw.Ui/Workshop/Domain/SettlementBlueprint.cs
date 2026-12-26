using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace OpenCommonwealth.Services.Ui.Workshop;

/// <summary>
/// Native Transfer Settlements-compatible JSON blueprint schema for exporting
/// and importing built workshop layouts directly to and from <see cref="BuiltObjectLedger"/>.
/// </summary>
public sealed record SettlementBlueprintObject(
    string Recipe,
    string Base,
    double X,
    double Y,
    double Z,
    double Yaw,
    double Pitch = 0.0,
    double Roll = 0.0,
    double Scale = 1.0,
    string Layer = BuiltObjectLedger.DefaultLayer,
    bool Locked = false,
    bool StaticPhysics = false);

public sealed record SettlementBlueprint(
    int SchemaVersion,
    string Name,
    string Cell,
    string Author,
    IReadOnlyList<SettlementBlueprintObject> Objects)
{
    public const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    public static SettlementBlueprint Export(BuiltObjectLedger ledger, string cell, string name, string author = "")
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentException.ThrowIfNullOrWhiteSpace(cell);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var items = ledger.InCell(cell)
            .Select(o => new SettlementBlueprintObject(o.Recipe, o.Base, o.X, o.Y, o.Z, o.Yaw, o.Pitch, o.Roll, o.Scale, o.Layer, o.Locked, o.StaticPhysics))
            .ToList();

        return new SettlementBlueprint(CurrentSchemaVersion, name.Trim(), cell.Trim(), author?.Trim() ?? string.Empty, items);
    }

    public static int Import(BuiltObjectLedger ledger, SettlementBlueprint blueprint, bool clearCellFirst = false) =>
        ImportObjects(ledger, blueprint.Cell, blueprint, clearCellFirst).Count;

    public static IReadOnlyList<BuiltObject> ImportObjects(BuiltObjectLedger ledger, string targetCell, SettlementBlueprint blueprint, bool clearCellFirst = false)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(blueprint);
        var cell = string.IsNullOrWhiteSpace(targetCell) ? blueprint.Cell : targetCell;

        if (clearCellFirst)
        {
            var existingTokens = ledger.InCell(cell).Select(o => o.Token).ToList();
            foreach (var token in existingTokens)
                ledger.Remove(token);
        }

        var imported = new List<BuiltObject>(blueprint.Objects.Count);
        foreach (var obj in blueprint.Objects)
        {
            if (string.IsNullOrWhiteSpace(obj.Recipe) || string.IsNullOrWhiteSpace(obj.Base))
                continue;
            imported.Add(ledger.Add(cell, obj.Recipe, obj.Base, obj.X, obj.Y, obj.Z, obj.Yaw, obj.Pitch, obj.Roll, obj.Scale, obj.Layer, obj.Locked, obj.StaticPhysics));
        }

        return imported;
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static bool TryFromJson(string? json, out SettlementBlueprint? blueprint, out string? error)
    {
        blueprint = null;
        error = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "Blueprint JSON is empty.";
            return false;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<SettlementBlueprint>(json, JsonOptions);
            if (parsed is null)
            {
                error = "Blueprint JSON deserialized to null.";
                return false;
            }
            if (parsed.SchemaVersion != CurrentSchemaVersion)
            {
                error = $"Unsupported blueprint schemaVersion {parsed.SchemaVersion}; expected {CurrentSchemaVersion}.";
                return false;
            }
            if (string.IsNullOrWhiteSpace(parsed.Name) || string.IsNullOrWhiteSpace(parsed.Cell))
            {
                error = "Blueprint must define non-empty 'name' and 'cell'.";
                return false;
            }

            blueprint = parsed with { Objects = parsed.Objects ?? Array.Empty<SettlementBlueprintObject>() };
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Invalid blueprint JSON: {ex.Message}";
            return false;
        }
    }
}
