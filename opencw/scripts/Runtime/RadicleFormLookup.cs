using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Water;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

internal static class RadicleFormLookup
{
    // Requires: main thread; the load order check and the read both happen under the EnvLifetime read lock, so a swap must not escape as an exception.
    public static (string Key, string? Signature)? Resolve(string key) => Read<(string, string?)?>(key, (records, parsed) =>
        records.Winner(parsed) is { } record ? (key, records.Info(record).Signature) : null);

    /* Invariant: a persistent exterior reference is filed under the worldspace's persistent cell, so its grid cell comes from its position. */
    public static string? GridCellKey(string key) => PlacedRows.Actors.All.FirstOrDefault(row => row.Token == key)?.Cell ?? Read<string>(key, (records, parsed) =>
    {
        if (records.Winner(parsed) is not { } record || records.Info(record).Signature is not ("REFR" or "ACHR")) return null;
        var container = records.Container(record);
        var cell = container.Cell;
        if (container.Worldspace is { } world && records.PlacedReference(record).Position is { } at)
            cell = records.Environment.FindCellAtGrid(world, (int)Math.Floor(at.X / Services.Worldspace.WorldGrid.CellSizeFo4),
                (int)Math.Floor(at.Y / Services.Worldspace.WorldGrid.CellSizeFo4)) ?? cell;
        return cell is { } found ? RecordKey.Format(found) : null;
    });

    public static int? GoldValue(string key) => Read<int?>(key, (records, parsed) =>
    {
        if (records.Winner(parsed) is null) return null;
        var reader = new RadicleRecordReader(records) { OnFailure = ex => Godot.GD.PushWarning($"RadicleFormLookup.GoldValue record decode failed: {ex.Message}") };
        var item = new RecordItems(reader).Find(RecordKey.Format(parsed));
        if (reader.FailureCount > 0) return null;
        return item?.Value ?? -1;
    });

    public static double? GameSettingFloat(string name)
    {
        if (!PlayRecordAccess.TryReadActiveRecords(records => GmstSettings.Float(
                    new RadicleRecordReader(records) { OnFailure = ex => Godot.GD.PushWarning($"RadicleFormLookup.GameSettingFloat: {name} record decode failed: {ex.Message}") },
                    name, float.NaN), out var value,
                ex => Godot.GD.PushWarning($"RadicleFormLookup.GameSettingFloat: {name} was not read: {ex.Message}"))) return null;
        return float.IsFinite(value) ? value : null;
    }

    public static OpenCommonwealth.Services.Papyrus.Natives.EquipSlot? EquipSlot(string key) =>
        Read<OpenCommonwealth.Services.Papyrus.Natives.EquipSlot?>(key, (records, parsed) =>
            records.Winner(parsed) is { } record
                ? OpenCommonwealth.Services.Papyrus.Natives.RadicleEquipSlots.Effective(records.EquipSlot(record), OpenCommonwealth.Services.Combat.ThrowHold.UserDelay() is not null)
                : null);

    public static double? GlobalValue(string key) => Read(key, (records, parsed) =>
        records.Winner(parsed) is { } record && records.Info(record).Signature == "GLOB"
            ? records.GlobalValue(record, constantOnly: false)
            : null);

    // Requires: the box shows the body text, or the title when the record has no body; a missing or non-MESG record answers null.
    public static string? MessageText(string key) => Read<string>(key, (records, parsed) =>
    {
        if (records.Winner(parsed) is not { } record || records.Info(record).Signature != "MESG") return null;
        var message = records.Message(record, records.Strings);
        return string.IsNullOrEmpty(message.Body) ? message.Title : message.Body;
    });

    public static IReadOnlyList<string>? MessageButtons(string key) => Read<IReadOnlyList<string>>(key, (records, parsed) =>
        records.Winner(parsed) is { } record && records.Info(record).Signature == "MESG"
            ? records.Message(record, records.Strings).Buttons
            : null);

    public static IReadOnlyList<(string Text, int ButtonIndex)>? MessageChoices(string key) => Read<IReadOnlyList<(string, int)>>(key, (records, parsed) =>
    {
        if (records.Winner(parsed) is not { } record || records.Info(record).Signature != "MESG") return null;
        return MessageChoicesFor(records, record);
    });

    private static IReadOnlyList<(string, int)> MessageChoicesFor(RecordSource records, Radicle.Interop.Record record)
    {
        var message = records.Message(record, records.Strings);
        records.PrimePlayer(EngineLiveState.Store);
        var rows = records.Conditions(record);
        var rules = rows.Select(row => new CtdaRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference)).ToArray();
        var live = new StoreLiveState(EngineLiveState.Store, StoreLiveState.PackageSubjects(LiveStateStore.PlayerKey, _ => null), knownQuestsOnly: true);
        var inputs = records.ConditionInputs(record, rows, live).Select(v => new CtdaInput(v.Known, v.Value, v.GlobalKnown, v.GlobalValue, v.ResolvedRunOn, v.ResolvedReference)).ToArray();
        var model = MessageBoxModel.FromMesg(message.Body, message.Buttons.Select(b => (string?)b).ToArray(), rules, inputs);
        return model.Choices;
    }

    public static bool IsMessageHidden(string key) => Read<bool?>(key, (records, parsed) =>
    {
        if (records.Winner(parsed) is not { } record || records.Info(record).Signature != "MESG") return null;
        records.PrimePlayer(EngineLiveState.Store);
        var rows = records.Conditions(record);
        var rules = rows.Select(row => new CtdaRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference)).ToArray();
        var live = new StoreLiveState(EngineLiveState.Store, StoreLiveState.PackageSubjects(LiveStateStore.PlayerKey, _ => null), knownQuestsOnly: true);
        var inputs = records.ConditionInputs(record, rows, live).Select(v => new CtdaInput(v.Known, v.Value, v.GlobalKnown, v.GlobalValue, v.ResolvedRunOn, v.ResolvedReference)).ToArray();
        return !MessageBoxModel.Passes(rules, inputs);
    }) == true;

    public static bool IsCornerMessage(string key) => Read<bool?>(key, (records, parsed) =>
        records.Winner(parsed) is { } record && records.Info(record).Signature == "MESG"
            ? !records.Message(record, records.Strings).IsMessageBox
            : null) == true;

    // Requires: a placed reference answers the keywords of itself and of its base record.
    public static IReadOnlyCollection<string>? Keywords(string key) => Read<IReadOnlyCollection<string>>(key, (records, parsed) =>
    {
        if (records.Winner(parsed) is not { } record) return null;
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var keyword in records.Keywords(record)) found.Add(keyword.ToString());
        if (records.Info(record).Signature is "REFR" or "ACHR" && records.PlacedReference(record).Base is { } baseKey
            && records.Winner(baseKey) is { } baseRecord)
            foreach (var keyword in records.Keywords(baseRecord)) found.Add(keyword.ToString());
        return found;
    });

    public static Radicle.Interop.Idle? Idle(string key) => Read<Radicle.Interop.Idle>(key, (records, parsed) =>
        records.Winner(parsed) is { } record && records.Info(record).Signature == "IDLE"
            ? records.Idle(record)
            : null);

    public static (Radicle.Interop.Vector3 Position, float Heading)? Placement(string key) => Read<(Radicle.Interop.Vector3, float)?>(key, (records, parsed) =>
        records.Winner(parsed) is { } record && records.Info(record).Signature is "REFR" or "ACHR"
            && records.PlacedReference(record) is { Position: { } position } placed
            ? (position, placed.Rotation?.Z ?? 0f)
            : null);

    public static string? ActorBase(string key) => Read<string>(key, (records, parsed) =>
        records.Winner(parsed) is { } record && records.Info(record).Signature == "ACHR"
            && records.PlacedReference(record).Base is { } baseKey
            ? RecordKey.Format(baseKey)
            : null);

    public static string? QuestObjectiveText(string questKey, int objective) => Read<string>(questKey, (records, parsed) =>
    {
        if (records.Winner(parsed) is not { } winner || records.Info(winner).Signature != "QUST") return null;
        if (records.ReadQuestStructure(parsed) is not { } read) return null;
        var pluginIndex = records.Info(winner).PluginIndex;
        var definition = new QuestDefinition(parsed, false, read.Structure);
        foreach (var entry in definition.ObjectiveTexts(records.Strings, pluginIndex))
            if (entry.Index == objective)
                return entry.Text.Trim();
        return null;
    });

    public static IReadOnlyList<int>? QuestObjectiveAliases(string questKey, int objective) => Read<IReadOnlyList<int>>(questKey, (records, parsed) =>
        records.ReadQuestStructure(parsed) is { } read
            ? read.Structure.Objectives.Where(entry => entry.Index == objective)
                .SelectMany(entry => entry.Targets).Select(target => target.Alias).Where(alias => alias >= 0).ToArray()
            : null);

    // Requires: main thread.
    public static string? QuestStartMarker(string questKey) => Read<string>(questKey, (records, parsed) =>
        OpenCommonwealth.Services.Papyrus.RadicleQuestStartup.StartMarkerOf(records, questKey));

    public static bool IsDoor(string key) => Read<bool?>(key, (records, parsed) =>
    {
        if (records.Winner(parsed) is not { } record) return null;
        if (records.Info(record).Signature == DoorBase.RecordSignature) return true;
        if (records.Info(record).Signature is not ("REFR" or "ACHR") || records.PlacedReference(record).Base is not { } baseKey) return false;
        return records.Winner(baseKey) is { } baseRecord && records.Info(baseRecord).Signature == DoorBase.RecordSignature;
    }) == true;

    public static PlacementLocation? PlacementWithCell(string key) => Read<PlacementLocation?>(key, (records, parsed) =>
    {
        if (records.Winner(parsed) is not { } record || records.Info(record).Signature is not ("REFR" or "ACHR")) return null;
        var placed = records.PlacedReference(record);
        if (placed.Position is not { } position) return null;
        var container = records.Container(record);
        string? cellKey = container.Cell is { } cell ? RecordKey.Format(cell) : null;
        bool? isInterior = container.Cell is { } cellId && records.Winner(cellId) is { } cellRecord && records.Info(cellRecord).Signature == "CELL"
            ? ((records.Cell(cellRecord).Flags ?? 0) & CellWaterFlags.IsInteriorBit) != 0
            : null;
        string? worldspaceKey = container.Worldspace is { } world ? RecordKey.Format(world) : null;
        return new PlacementLocation(position.X, position.Y, position.Z, placed.Rotation?.Z ?? 0f, cellKey, isInterior, worldspaceKey);
    });

    public static IReadOnlyList<string> LinkedDoors(string cellKey) => Read<IReadOnlyList<string>>(cellKey, (records, parsed) =>
    {
        var linked = new List<string>();
        foreach (var child in records.Environment.CellChildren(parsed))
            if (records.Info(child.Record).Signature == "REFR" && records.PlacedReference(child.Record).Teleport?.Door is { } door)
                linked.Add(RecordKey.Format(door));
        return linked;
    }) ?? [];

    private static T? Read<T>(string key, Func<RecordSource, RadicleKey, T?> read) =>
        PlayRecordAccess.TryReadRecords(records => GameLoader.TryParseKey(key, out var parsed) ? read(records, parsed) : default, out var value, ex => Godot.GD.PushWarning($"RadicleFormLookup.Read record read failed: {ex.Message}")) ? value : default;
}
