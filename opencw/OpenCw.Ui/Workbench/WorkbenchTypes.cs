using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Menus;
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

public interface IWorkbenchRecipes
{
    string Title { get; }

    string ApplyVerb { get; }

    string Stamp { get; }

    IReadOnlyList<WorkbenchTarget> Targets { get; }

    IReadOnlyList<WorkbenchSlot> SlotsOf(string targetId);

    IReadOnlyList<WorkbenchOption> OptionsOf(string targetId, string slotId);

    WorkbenchOptionState StateOf(string targetId, string slotId, string optionId);

    IReadOnlyList<WorkshopMaterial> Requirements(string targetId, string slotId, string optionId);

    int AvailableCount(string materialId);

    ActionResult Craft(string targetId, string slotId, string optionId);
}

public interface IWorkbenchRename
{
    int MaxNameLength { get; }

    bool CanRename(string targetId);

    string CurrentName(string targetId);

    string? Validate(string name);

    ActionResult Rename(string targetId, string name);
}

public interface IWorkbenchRenameCompletion
{
    void Complete(string? text);
}

public sealed record RenameRequest(string Title, string Prompt, TextPromptModel Model, IWorkbenchRenameCompletion Completion)
{
    public void Complete(string? text) => Completion.Complete(text);
}
