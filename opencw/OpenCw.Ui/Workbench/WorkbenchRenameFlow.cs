using System;
using System.Linq;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.Workbench;

internal sealed class WorkbenchRenameFlow
{
    private readonly IWorkbenchRecipes _recipes;
    private readonly IWorkbenchRename? _rename;
    private readonly Func<bool> _isFinished;
    private readonly Action<string> _say;
    private readonly Action<string> _sound;
    private readonly Action _onRenamed;
    private readonly Action<string> _updateStamp;

    internal WorkbenchRenameFlow(
        IWorkbenchRecipes recipes,
        IWorkbenchRename? rename,
        Func<bool> isFinished,
        Action<string> say,
        Action<string> sound,
        Action onRenamed,
        Action<string> updateStamp)
    {
        _recipes = recipes;
        _rename = rename;
        _isFinished = isFinished;
        _say = say;
        _sound = sound;
        _onRenamed = onRenamed;
        _updateStamp = updateStamp;
    }

    internal const string ChangedText = "That changed.";
    internal const string FailedText = "That didn't work.";
    internal const string RenamedText = "Renamed.";
    internal const string RenameTitle = "Rename";
    internal const string RenamePrompt = "Enter a new name.";

    internal bool CanRename(WorkbenchView view, BenchRow? selected)
    {
        if (view != WorkbenchView.Targets || _rename is null || selected is null) return false;
        try
        {
            return _rename.CanRename(selected.Key);
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal void RequestRename(BenchRow? selected, Action<RenameRequest>? handler)
    {
        if (_rename is null || handler is null || selected is null)
        {
            _sound("menu.blocked");
            return;
        }
        var targetId = selected.Key;
        string current;
        int maxLength;
        try
        {
            current = _rename.CurrentName(targetId) ?? string.Empty;
            maxLength = Math.Max(1, _rename.MaxNameLength);
        }
        catch (Exception)
        {
            _say(FailedText);
            _sound("menu.blocked");
            return;
        }
        var options = new TextPromptOptions
        {
            MaxLength = maxLength,
            Trim = TrimMode.Ends,
            Validator = name =>
            {
                try
                {
                    return _rename.Validate(name);
                }
                catch (Exception)
                {
                    return FailedText;
                }
            },
        };
        _sound("menu.forward");
        handler(RenameRequest.Create(RenameTitle, RenamePrompt, new TextPromptModel(current, options),
            text => CompleteRename(targetId, current, text)));
    }

    private void CompleteRename(string targetId, string current, string? text)
    {
        if (_isFinished() || _rename is null || text is null) return;
        var name = text.Trim();
        if (name.Length == 0 || string.Equals(name, current, StringComparison.Ordinal)) return;
        if (_recipes.Targets.All(t => t.Id != targetId))
        {
            _say(ChangedText);
            _sound("menu.blocked");
            return;
        }
        ActionResult result;
        try
        {
            result = _rename.Rename(targetId, name);
        }
        catch (Exception)
        {
            result = new ActionResult(false, FailedText);
        }
        if (_isFinished()) return;
        _updateStamp(_recipes.Stamp);
        if (result.Ok)
        {
            _onRenamed();
            _say(RenamedText);
            _sound("menu.confirm");
            return;
        }
        _say(result.Reason.Length > 0 ? result.Reason : FailedText);
        _sound("menu.blocked");
    }
}
