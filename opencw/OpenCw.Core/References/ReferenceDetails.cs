using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using OpenCommonwealth.Services;

namespace OpenCommonwealth;

public sealed record DetailRow(string Label, string? Value);

public sealed record LockInfo(int Level, string LevelName, string? Key, bool Leveled);

public sealed record ExtraDataInfo(int? Count, int? HealthPercent, float? HeadTrackingWeight, string? ActivateFlags);

public sealed record LightDataInfo(float? Fov, float? Fade, float? EndDistanceCap, float? ShadowDepthBias, float? NearClip,
    float? VolumetricIntensity, float? Radius, int? AlphaCutoff, int? AlphaBase);

public sealed record ReferenceDetails
{
    public LockInfo? Lock { get; init; }
    public ExtraDataInfo? Extra { get; init; }
    public LightDataInfo? LightData { get; init; }
    public string? Emittance { get; init; }
    public string? LevelModifier { get; init; }
}

public sealed record UsedByEntry(string Record, string? Type, string Plugin, string Subrecord);

public sealed record UsedByInfo(IReadOnlyList<UsedByEntry> Entries, int Total);

public sealed record CellDetails
{
    public bool Interior { get; init; }
    public string? Owner { get; init; }
    public int? OwnerRank { get; init; }
    public string? LockList { get; init; }
    public IReadOnlyList<string> Flags { get; init; } = [];
    public int? GridX { get; init; }
    public int? GridY { get; init; }
    public string? Worldspace { get; init; }
    public IReadOnlyList<string> Regions { get; init; } = [];
    public string? SkyWeatherRegion { get; init; }
    public IReadOnlyList<string> LandFlags { get; init; } = [];
    public string? Water { get; init; }
    public float? WaterHeight { get; init; }
    public string? Location { get; init; }
    public string? EncounterZone { get; init; }
    public string? ImageSpace { get; init; }
    public string? AcousticSpace { get; init; }
    public string? MusicType { get; init; }
}

public static class ReferenceDetailRows
{
    private static readonly (string Meta, string Label)[] ListFlagKeys =
    [
        ("fo4_initially_disabled", "Disabled"),
        ("fo4_teleport_door", "Teleport"),
        ("fo4_map_marker_type", "Map marker"),
        ("fo4_linked_refs", "Linked"),
        ("fo4_enable_parent", "Enable parent"),
        ("fo4_owner", "Owned"),
        ("fo4_scripts", "Scripted"),
    ];

    public static string ListFlags(Func<string, bool> hasMeta)
    {
        StringBuilder? sb = null;
        for (int i = 0; i < ListFlagKeys.Length; i++)
        {
            if (!hasMeta(ListFlagKeys[i].Meta)) continue;
            if (sb is null) sb = new StringBuilder();
            else sb.Append(", ");
            sb.Append(ListFlagKeys[i].Label);
        }
        return sb is null ? "" : sb.ToString();
    }

    public static IReadOnlyList<DetailRow> Lock(LockInfo info) =>
    [
        new("Lock Level", $"{info.LevelName} ({info.Level})"),
        new("Key", info.Key),
        new("Leveled Lock", YesNo(info.Leveled)),
    ];

    public static IReadOnlyList<DetailRow> Extra(ExtraDataInfo? info, string? levelModifier, bool openByDefault, bool ignoredBySandbox) =>
    [
        new("Item Count", Number(info?.Count)),
        new("Health %", Number(info?.HealthPercent)),
        new("Head Tracking", Number(info?.HeadTrackingWeight)),
        new("Activate Flags", info?.ActivateFlags),
        new("Level Modifier", levelModifier),
        new("Open By Default", YesNo(openByDefault)),
        new("Ignored By Sandbox", YesNo(ignoredBySandbox)),
    ];

    public static IReadOnlyList<DetailRow> Light(LightDataInfo? info) =>
    [
        new("FOV", Number(info?.Fov)),
        new("Fade", Number(info?.Fade)),
        new("End Distance Cap", Number(info?.EndDistanceCap)),
        new("Shadow Depth Bias", Number(info?.ShadowDepthBias)),
        new("Near Clip", Number(info?.NearClip)),
        new("Volumetric Intensity", Number(info?.VolumetricIntensity)),
        new("Radius", Number(info?.Radius)),
        new("Alpha Cutoff", Number(info?.AlphaCutoff)),
        new("Alpha Base", Number(info?.AlphaBase)),
    ];

    public static IReadOnlyList<DetailRow> Marker(MapMarkerInfo info) =>
    [
        new("Name", info.Name),
        new("Type", info.Type),
        new("Visible", YesNo(info.Visible)),
        new("Can Travel To", YesNo(info.CanTravelTo)),
    ];

    public static IReadOnlyList<DetailRow> UsedBy(UsedByInfo info)
    {
        var entries = info.Entries;
        var rows = new DetailRow[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            rows[i] = new DetailRow($"{e.Type ?? "?"} {e.Subrecord}", $"{e.Record} [{e.Plugin}]");
        }
        return rows;
    }

    public static string UsedBySummary(UsedByInfo info) =>
        info.Total == 0 ? "Nothing links to this record."
        : info.Total > info.Entries.Count ? $"Showing {info.Entries.Count} of {info.Total} links."
        : info.Total == 1 ? "1 link." : $"{info.Total} links.";

    public static IReadOnlyList<DetailRow> CellOwnership(CellDetails cell) =>
    [
        new("Owner", cell.Owner),
        new("Owner Rank", Number(cell.OwnerRank)),
        new("Lock List", cell.LockList),
        new("Flags", Join(cell.Flags)),
    ];

    public static IReadOnlyList<DetailRow> CellArea(CellDetails cell)
    {
        var rows = new List<DetailRow>();
        if (!cell.Interior)
        {
            rows.Add(new("Grid", cell.GridX is { } x && cell.GridY is { } y ? $"{x}, {y}" : null));
            rows.Add(new("Worldspace", cell.Worldspace));
            rows.Add(new("Regions", Join(cell.Regions)));
            rows.Add(new("Sky / Weather Region", cell.SkyWeatherRegion));
            rows.Add(new("Land Flags", Join(cell.LandFlags)));
        }
        rows.Add(new("Water", cell.Water));
        rows.Add(new("Water Height", Number(cell.WaterHeight)));
        rows.Add(new("Location", cell.Location));
        rows.Add(new("Encounter Zone", cell.EncounterZone));
        rows.Add(new("Image Space", cell.ImageSpace));
        rows.Add(new("Acoustic Space", cell.AcousticSpace));
        rows.Add(new("Music", cell.MusicType));
        return rows;
    }

    public static IReadOnlyList<DetailRow> CellSummary(CellDetails cell)
    {
        var ownership = CellOwnership(cell);
        var area = CellArea(cell);
        var rows = new List<DetailRow>(ownership.Count + area.Count);
        for (int i = 0; i < ownership.Count; i++)
            if (ownership[i].Value != null) rows.Add(ownership[i]);
        for (int i = 0; i < area.Count; i++)
            if (area[i].Value != null) rows.Add(area[i]);
        return rows;
    }

    private static string? Join(IReadOnlyList<string> items) => items.Count == 0 ? null : string.Join(", ", items);

    private static string YesNo(bool value) => value ? "yes" : "no";

    private static string? Number(float? value) => value?.ToString("0.###", CultureInfo.InvariantCulture);

    private static string? Number(int? value) => value?.ToString(CultureInfo.InvariantCulture);
}
