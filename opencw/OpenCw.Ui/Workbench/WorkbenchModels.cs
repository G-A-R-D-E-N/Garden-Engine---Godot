using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Workshop;

namespace OpenCommonwealth.Services.Ui.Workbench;

public enum WorkbenchView
{
    Targets,
    Slots,
    Options,
    Confirm,
}

public sealed record BenchRow(string Key, string Text);

public enum WorkbenchOptionState
{
    Available,
    Installed,
    LackingMaterials,
    PerkRequired,
    Unavailable,
}

public sealed record WorkbenchTarget(string Id, string Name)
{
    public string Description { get; init; } = string.Empty;

    public string LegendaryDescription { get; init; } = string.Empty;
}

public sealed record WorkbenchSlot(string Id, string Name)
{
    public string Current { get; init; } = string.Empty;
}

public sealed record WorkbenchOption(string Id, string Name)
{
    public string Description { get; init; } = string.Empty;

    public IReadOnlyList<WorkshopPerk> Perks { get; init; } = Array.Empty<WorkshopPerk>();
}

public sealed record BenchArtRow(string Text, bool Dim = false);

public sealed record BenchNeed(string Name, int Have, int Needed, bool Tagged = false, string ComponentId = "");

public sealed record BenchArtColumn(IReadOnlyList<BenchArtRow> Rows, int Selected = -1, int Scroll = 0);

public sealed record BenchArtState(
    WorkbenchView View,
    string Item,
    BenchArtColumn LeftColumn,
    BenchArtColumn RightColumn,
    IReadOnlyList<BenchNeed> Needs)
{
    public IReadOnlyList<BenchArtRow> Left => LeftColumn.Rows;

    public int LeftSelected => LeftColumn.Selected;

    public int LeftScroll => LeftColumn.Scroll;

    public IReadOnlyList<BenchArtRow> Right => RightColumn.Rows;

    public int RightSelected => RightColumn.Selected;

    public int RightScroll => RightColumn.Scroll;

    public string Question { get; init; } = string.Empty;

    public IReadOnlyList<CardEntry> CardEntries { get; init; } = [];
    public IReadOnlyList<WorkshopPerk> Perks { get; init; } = Array.Empty<WorkshopPerk>();

    public string Legendary { get; init; } = string.Empty;
}
