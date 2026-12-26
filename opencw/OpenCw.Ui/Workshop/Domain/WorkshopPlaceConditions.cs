using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workbench;
using FormKey = global::Radicle.Interop.FormKey;

namespace OpenCommonwealth.Services.Ui.Workshop;

// Constraint: a null member is unknown; Location is empty when the cell has none; Built holds one base key per object standing in this workshop.
public sealed record WorkshopPlace(string? Cell, string? Location, bool? Interior, IReadOnlyList<string>? Built, Func<FormKey, bool?>? IsIn = null);

public static class WorkshopPlaceSource
{
    public static Func<WorkshopPlace?>? Provider { get; set; }

    public static Func<string?>? Key { get; set; }
}

public static class WorkshopPlaceConditions
{
    private static readonly ushort? InCell = RadicleConditionIds.Id("GetInCell");
    private static readonly ushort? HasLocationKeyword = RadicleConditionIds.Id("LocationHasKeyword");
    private static readonly ushort? InInterior = RadicleConditionIds.Id("IsInInterior");
    private static readonly ushort? InWorldspace = RadicleConditionIds.Id("GetInWorldspace");
    private static readonly ushort? InLocation = RadicleConditionIds.Id("GetInCurrentLocation");
    private static readonly ushort? BuiltCount = RadicleConditionIds.Id("GetWorkshopObjectCount");

    public static bool Reads(IReadOnlyList<RecordCondition>? conditions) =>
        conditions is not null && conditions.Any(c => IsPlaceRow(c.Row.Function));

    // Invariant: used while listing recipes, before the place is read, so each place row takes whichever answer satisfies it.
    public static Func<RecordCondition, double?> Assumed(IRecipeFacts? facts) =>
        RecipeConditionGate.Answered(IsPlaceRow, null, facts);

    public static Func<RecordCondition, double?> At(IRecordReader reader, WorkshopPlace? place, IRecipeFacts? facts) =>
        RecipeConditionGate.Answered(IsPlaceRow, c => place is null ? null : Value(reader, place, c), facts);

    private static bool IsPlaceRow(ushort function) =>
        function == InCell || function == HasLocationKeyword || function == InInterior
        || function == InWorldspace || function == InLocation || function == BuiltCount;

    private static double? Value(IRecordReader reader, WorkshopPlace place, RecordCondition condition)
    {
        var function = condition.Row.Function;
        if (function == InInterior) return Flag(place.Interior);
        if (condition.Param1 is not { } form) return null;
        if (function == InWorldspace || function == InLocation) return Flag(place.IsIn?.Invoke(form));
        var wanted = RecordKey.Format(form);
        if (function == InCell) return Flag(place.Cell is { } cell ? Same(cell, wanted) : null);
        if (function == BuiltCount) return place.Built?.Count(built => Same(built, wanted));
        if (place.Location is not { } location) return null;
        if (location.Length == 0) return 0;
        var before = reader.FailureCount;
        var keywords = reader.FormLinks(location, "KWDA");
        return reader.FailureCount == before ? Flag(keywords.Contains(wanted, StringComparer.OrdinalIgnoreCase)) : null;
    }

    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static double? Flag(bool? value) => value is { } known ? known ? 1.0 : 0.0 : null;
}
