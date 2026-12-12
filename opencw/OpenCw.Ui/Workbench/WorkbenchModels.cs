using System.Collections.Generic;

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
}

public sealed record WorkbenchSlot(string Id, string Name)
{
    public string Current { get; init; } = string.Empty;
}

public sealed record WorkbenchOption(string Id, string Name)
{
    public string Description { get; init; } = string.Empty;
}

public sealed record BenchArtRow(string Text, bool Dim = false);

public sealed record BenchNeed(string Name, int Have, int Needed);

public sealed record BenchArtState(
    WorkbenchView View,
    string Item,
    IReadOnlyList<BenchArtRow> Left,
    int LeftSelected,
    int LeftScroll,
    IReadOnlyList<BenchArtRow> Right,
    int RightSelected,
    int RightScroll,
    IReadOnlyList<BenchNeed> Needs);
