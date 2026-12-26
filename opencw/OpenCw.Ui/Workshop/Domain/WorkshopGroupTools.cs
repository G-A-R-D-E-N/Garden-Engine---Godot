namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

public sealed class WorkshopSelectionGroup
{
    private readonly HashSet<string> _tokens = new(StringComparer.Ordinal);

    public event Action? Changed;

    public IReadOnlySet<string> Tokens => _tokens;

    public int Count => _tokens.Count;

    public bool IsEmpty => _tokens.Count == 0;

    public bool Contains(string token) => _tokens.Contains(token);

    public bool Toggle(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        var added = _tokens.Add(token);
        if (!added) _tokens.Remove(token);
        Changed?.Invoke();
        return added;
    }

    public void Clear()
    {
        if (_tokens.Count == 0) return;
        _tokens.Clear();
        Changed?.Invoke();
    }

    public IReadOnlyList<BuiltObject> Resolve(BuiltObjectLedger ledger) =>
        _tokens.Select(ledger.Find).OfType<BuiltObject>().ToArray();

    public int ApplyOffset(BuiltObjectLedger ledger, double dx, double dy, double dz)
    {
        var moved = 0;
        foreach (var built in Resolve(ledger))
        {
            if (built.Locked) continue;
            if (ledger.UpdateTransform(built.Token, built.X + dx, built.Y + dy, built.Z + dz, built.Yaw, built.Pitch, built.Roll, built.Scale))
                moved++;
        }
        return moved;
    }

    public int RotateAroundCenter(BuiltObjectLedger ledger, double deltaYaw)
    {
        var items = Resolve(ledger).Where(b => !b.Locked).ToArray();
        if (items.Length == 0) return 0;
        var cx = items.Average(b => b.X);
        var cz = items.Average(b => b.Z);
        var cos = Math.Cos(deltaYaw);
        var sin = Math.Sin(deltaYaw);
        var rotated = 0;
        foreach (var built in items)
        {
            var rx = built.X - cx;
            var rz = built.Z - cz;
            var nx = cx + rx * cos - rz * sin;
            var nz = cz + rx * sin + rz * cos;
            if (ledger.UpdateTransform(built.Token, nx, built.Y, nz, built.Yaw + deltaYaw, built.Pitch, built.Roll, built.Scale))
                rotated++;
        }
        return rotated;
    }

    public IReadOnlyList<BuiltObject> CloneGroup(BuiltObjectLedger ledger, string targetCell, double offsetX, double offsetY, double offsetZ)
    {
        var clones = new List<BuiltObject>();
        foreach (var built in Resolve(ledger))
        {
            var clone = ledger.Add(
                targetCell,
                built.Recipe,
                built.Base,
                built.X + offsetX,
                built.Y + offsetY,
                built.Z + offsetZ,
                built.Yaw,
                built.Pitch,
                built.Roll,
                built.Scale,
                built.Layer,
                locked: false,
                staticPhysics: built.StaticPhysics);
            clones.Add(clone);
        }
        return clones;
    }

    public int SetLayer(BuiltObjectLedger ledger, string layer)
    {
        var count = 0;
        foreach (var built in Resolve(ledger))
            if (ledger.SetLayer(built.Token, layer)) count++;
        return count;
    }

    public int SetLocked(BuiltObjectLedger ledger, bool locked)
    {
        var count = 0;
        foreach (var built in Resolve(ledger))
            if (ledger.SetLocked(built.Token, locked)) count++;
        return count;
    }
}

public sealed record WorkshopPrefabStamp(
    int Version,
    string Name,
    string CreatedUtc,
    IReadOnlyList<SettlementBlueprintObject> Items)
{
    public const int CurrentVersion = 1;

    public static WorkshopPrefabStamp FromGroup(string name, IEnumerable<BuiltObject> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var list = items.ToArray();
        var cleanName = string.IsNullOrWhiteSpace(name) ? "Custom Prefab" : name.Trim();
        if (list.Length == 0)
            return new WorkshopPrefabStamp(CurrentVersion, cleanName, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture), Array.Empty<SettlementBlueprintObject>());

        var cx = list.Average(b => b.X);
        var minY = list.Min(b => b.Y);
        var cz = list.Average(b => b.Z);
        var relative = list.Select(b => new SettlementBlueprintObject(
            b.Recipe,
            b.Base,
            b.X - cx,
            b.Y - minY,
            b.Z - cz,
            b.Yaw,
            b.Pitch,
            b.Roll,
            b.Scale,
            b.Layer,
            Locked: false,
            StaticPhysics: b.StaticPhysics)).ToArray();

        return new WorkshopPrefabStamp(CurrentVersion, cleanName, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture), relative);
    }

    public string ToJson() =>
        new SettlementBlueprint(SettlementBlueprint.CurrentSchemaVersion, Name, "prefab", string.Empty, Items).ToJson();

    public static WorkshopPrefabStamp Parse(string json)
    {
        if (!SettlementBlueprint.TryFromJson(json, out var bp, out var error) || bp is null)
            throw new FormatException(error ?? "Prefab JSON is malformed.");
        return new WorkshopPrefabStamp(bp.SchemaVersion, bp.Name, string.Empty, bp.Objects);
    }

    public static IReadOnlyList<BuiltObject> StampInto(
        BuiltObjectLedger ledger,
        string targetCell,
        WorkshopPrefabStamp prefab,
        double originX,
        double originY,
        double originZ,
        double yawOffset = 0.0,
        string? layerOverride = null)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(prefab);
        var cos = Math.Cos(yawOffset);
        var sin = Math.Sin(yawOffset);
        var stamped = new List<BuiltObject>(prefab.Items.Count);
        foreach (var item in prefab.Items)
        {
            var rx = item.X * cos - item.Z * sin;
            var rz = item.X * sin + item.Z * cos;
            var built = ledger.Add(
                targetCell,
                item.Recipe,
                item.Base,
                originX + rx,
                originY + item.Y,
                originZ + rz,
                item.Yaw + yawOffset,
                item.Pitch,
                item.Roll,
                item.Scale,
                string.IsNullOrWhiteSpace(layerOverride) ? item.Layer : layerOverride,
                locked: false,
                staticPhysics: item.StaticPhysics);
            stamped.Add(built);
        }
        return stamped;
    }
}

public sealed record WorkshopSnapshot(string Cell, IReadOnlyList<BuiltObject> Objects)
{
    public static WorkshopSnapshot Capture(BuiltObjectLedger ledger, string cell)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        var copy = ledger.InCell(cell).Select(b => b with { }).ToArray();
        return new WorkshopSnapshot(cell, copy);
    }

    public static (IReadOnlyList<string> RemovedTokens, IReadOnlyList<BuiltObject> Restored) Restore(
        BuiltObjectLedger ledger, WorkshopSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(snapshot);
        var existing = ledger.InCell(snapshot.Cell).Select(b => b.Token).ToArray();
        foreach (var token in existing)
            ledger.Remove(token);

        var restored = new List<BuiltObject>(snapshot.Objects.Count);
        foreach (var item in snapshot.Objects)
        {
            var added = ledger.Add(
                snapshot.Cell,
                item.Recipe,
                item.Base,
                item.X,
                item.Y,
                item.Z,
                item.Yaw,
                item.Pitch,
                item.Roll,
                item.Scale,
                item.Layer,
                item.Locked,
                item.StaticPhysics);
            restored.Add(added);
        }
        return (existing, restored);
    }
}
}
