using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal static class WorkshopLocationRefs
{
    private const string RefTypesMeta = "fo4_location_ref_types";
    private const string FormKeyMeta = "fo4_form_key";
    private const string LocationMeta = "fo4_location_reference";

    public static IReadOnlyList<string> Placed(Node root, string location, string refType)
    {
        var found = new List<string>();
        Collect(root, false, Names(location), Names(refType), found);
        return found;
    }

    private static IReadOnlyList<string> Names(string refType)
    {
        var failed = false;
        var read = PlayRecordAccess.TryReadRecords(
            records => IRecordReader.EditorIdOrKey(new RadicleRecordReader(records) { OnFailure = ex => { failed = true; GD.PushWarning($"[Papyrus] location name lookup failed: {ex.Message}"); } }, refType),
            out var name, ex => GD.PushWarning($"[Papyrus] location name lookup failed: {ex.Message}"));
        return read && !failed && name is { Length: > 0 } ? [refType, name] : [refType];
    }

    private static void Collect(Node node, bool inLocation, IReadOnlyList<string> locationNames, IReadOnlyList<string> typeNames, List<string> found)
    {
        if (node is Node3D cell && PlayCellSceneSession.CellFormKeyOf(cell) is { } cellKey)
            inLocation = PlayerCellLocation.LocationOf(cellKey) is { Length: > 0 } cellLocation && Matches(cellLocation, locationNames);
        var here = PlacedLocationRule.InLocation(inLocation, node.HasMeta(LocationMeta) ? node.GetMeta(LocationMeta).AsString() : null, direct => Matches(direct, locationNames));
        if (here && node.HasMeta(RefTypesMeta) && node.HasMeta(FormKeyMeta)
            && node.GetMeta(RefTypesMeta).AsString().Split(", ", StringSplitOptions.RemoveEmptyEntries)
                .Any(type => Matches(type, typeNames)))
            found.Add(node.GetMeta(FormKeyMeta).AsString());
        foreach (var child in node.GetChildren()) Collect(child, inLocation, locationNames, typeNames, found);
    }

    private static bool Matches(string value, IReadOnlyList<string> names) =>
        names.Any(name => string.Equals(value, name, StringComparison.OrdinalIgnoreCase) || SceneActorLookup.SameForm(value, name));
}
