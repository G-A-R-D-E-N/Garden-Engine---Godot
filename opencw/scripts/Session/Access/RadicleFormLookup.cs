using System;
using System.Collections.Generic;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Water;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

internal static class RadicleFormLookup
{
    // Requires: main thread; the load order check and the read both happen under the EnvLifetime read lock, so a swap must not escape as an exception.
    public static (string Key, string? Signature)? Resolve(string key) => Read<(string, string?)?>(key, (records, parsed) =>
        records.Winner(parsed) is { } record ? (key, records.Info(record).Signature) : null);

    public static OpenCommonwealth.Services.Papyrus.Natives.EquipSlot? EquipSlot(string key) =>
        Read<OpenCommonwealth.Services.Papyrus.Natives.EquipSlot?>(key, (records, parsed) =>
            records.Winner(parsed) is { } record
                ? OpenCommonwealth.Services.Papyrus.Natives.RadicleEquipSlots.Read(records.Environment, record)
                : null);

    public static double? GlobalValue(string key) => Read(key, (records, parsed) =>
        records.Winner(parsed) is { } record && records.Info(record).Signature == "GLOB"
            ? records.Environment.GlobalValue(record, constantOnly: false).Value
            : (double?)null);

    // Requires: the box shows the body text, or the title when the record has no body; a missing or non-MESG record answers null.
    public static string? MessageText(string key) => Read<string>(key, (records, parsed) =>
    {
        if (records.Winner(parsed) is not { } record || records.Info(record).Signature != "MESG") return null;
        var message = records.Environment.Message(record, records.Strings);
        return string.IsNullOrEmpty(message.Body) ? message.Title : message.Body;
    });

    // Requires: a placed reference answers the keywords of itself and of its base record.
    public static IReadOnlyCollection<string>? Keywords(string key) => Read<IReadOnlyCollection<string>>(key, (records, parsed) =>
    {
        if (records.Winner(parsed) is not { } record) return null;
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var keyword in records.Keywords(record)) found.Add(keyword.ToString());
        if (records.Info(record).Signature is "REFR" or "ACHR" && records.Environment.PlacedReference(record).Base is { } baseKey
            && records.Winner(baseKey) is { } baseRecord)
            foreach (var keyword in records.Keywords(baseRecord)) found.Add(keyword.ToString());
        return found;
    });

    public static Radicle.Interop.Idle? Idle(string key) => Read<Radicle.Interop.Idle>(key, (records, parsed) =>
        records.Winner(parsed) is { } record && records.Info(record).Signature == "IDLE"
            ? records.Environment.Idle(record)
            : null);

    public static (Radicle.Interop.Vector3 Position, float Heading)? Placement(string key) => Read<(Radicle.Interop.Vector3, float)?>(key, (records, parsed) =>
        records.Winner(parsed) is { } record && records.Info(record).Signature is "REFR" or "ACHR"
            && records.Environment.PlacedReference(record) is { Position: { } position } placed
            ? (position, placed.Rotation?.Z ?? 0f)
            : null);

    public static string? QuestObjectiveText(string questKey, int objective) => Read<string>(questKey, (records, parsed) =>
    {
        if (records.Winner(parsed) is not { } winner || records.Info(winner).Signature != "QUST") return null;
        if (Radicle.Interop.QuestStructure.ReadEnv(records.Environment, parsed) is not { } read) return null;
        var pluginIndex = records.Environment.Info(winner).PluginIndex;
        var definition = new QuestDefinition(parsed, false, read.Structure);
        foreach (var entry in definition.ObjectiveTexts(records.Strings, pluginIndex, GameLoader.Cp1252))
            if (entry.Index == objective)
                return entry.Text.Trim();
        return null;
    });

    public static PlacementLocation? PlacementWithCell(string key) => Read<PlacementLocation?>(key, (records, parsed) =>
    {
        var env = records.Environment;
        if (records.Winner(parsed) is not { } record || env.Info(record).Signature is not ("REFR" or "ACHR")) return null;
        var placed = env.PlacedReference(record);
        if (placed.Position is not { } position) return null;
        var container = env.Container(record);
        string? cellKey = container.Cell is { } cell ? RecordKey.Format(cell) : null;
        bool? isInterior = container.Cell is { } cellId && records.Winner(cellId) is { } cellRecord && env.Info(cellRecord).Signature == "CELL"
            ? ((env.Cell(cellRecord).Flags ?? 0) & CellWaterFlags.IsInteriorBit) != 0
            : null;
        string? worldspaceKey = container.Worldspace is { } world ? RecordKey.Format(world) : null;
        return new PlacementLocation(position.X, position.Y, position.Z, placed.Rotation?.Z ?? 0f, cellKey, isInterior, worldspaceKey);
    });

    private static T? Read<T>(string key, Func<RecordSource, RadicleKey, T?> read) =>
        PlayRecordAccess.TryReadRecords(records => GameLoader.TryParseKey(key, out var parsed) ? read(records, parsed) : default, out var value, ex => Godot.GD.PushWarning($"RadicleFormLookup.Read record read failed: {ex.Message}")) ? value : default;
}
