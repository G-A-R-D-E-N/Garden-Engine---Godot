using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Workshop;

namespace OpenCommonwealth.Services.Ui.Workbench;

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

    IReadOnlyList<CardEntry> CardEntriesOf(string targetId, string slotId = "", string optionId = "") => [];
}

public interface IWorkbenchRename
{
    int MaxNameLength { get; }

    bool CanRename(string targetId);

    string CurrentName(string targetId);

    string? Validate(string name);

    ActionResult Rename(string targetId, string name);
}

public interface IWorkbenchScrap
{
    bool CanScrap(string targetId);

    ScrapPreview PreviewScrap(string targetId);

    ActionResult ScrapItem(string targetId);
}

internal interface IWorkbenchConditionStamp
{
    string ConditionStamp { get; }
}

internal interface IWorkbenchCardRetry
{
    bool CardReadFailed { get; }
}

public interface IWorkbenchRenameCompletion
{
    void Complete(string? text);
}

internal sealed class CallbackRenameCompletion : IWorkbenchRenameCompletion
{
    private readonly Action<string?> _onComplete;
    private bool _done;

    internal CallbackRenameCompletion(Action<string?> onComplete) => _onComplete = onComplete;

    public void Complete(string? text)
    {
        if (_done) return;
        _done = true;
        _onComplete(text);
    }
}

public sealed record RenameRequest(string Title, string Prompt, TextPromptModel Model, IWorkbenchRenameCompletion Completion)
{
    internal static RenameRequest Create(string title, string prompt, TextPromptModel model, Action<string?> onComplete) =>
        new(title, prompt, model, new CallbackRenameCompletion(onComplete));

    public void Complete(string? text) => Completion.Complete(text);
}
