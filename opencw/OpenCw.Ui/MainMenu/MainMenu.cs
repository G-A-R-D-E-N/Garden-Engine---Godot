namespace OpenCommonwealth.Services.Ui.MainMenuFlow
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Lists;
using global::OpenCommonwealth.Services.Ui.Menus;

public enum MainMenuAction
{
    NewGame,
    Continue,
    Load,
    Settings,
    Mods,
    Extras,
    Quit,
    Credits,
    Save,
    Quicksave,
}

public enum MainMenuMode
{
    Title,
    Pause,
}

public sealed record MainMenuEntry(MainMenuAction Action, string Label, bool Enabled, string DisabledReason = "",
                                   bool NeedsConfirmation = false, string ConfirmPrompt = "");

public sealed class MainMenuModel
{
    private const string NoSaves = "No saved games";

    public const string NewKey = "$NEW";
    public const string ContinueKey = "$CONTINUE";
    public const string LoadKey = global::OpenCommonwealth.Services.Ui.Flow.PauseFlowModel.LoadKey;
    public const string SettingsKey = global::OpenCommonwealth.Services.Ui.Flow.PauseFlowModel.SettingsKey;
    public const string ModsKey = "MODS";
    public const string CreditsKey = "$CREW";
    public const string QuitKey = global::OpenCommonwealth.Services.Ui.Flow.PauseFlowModel.QuitKey;
    public const string QuicksaveKey = "$QUICKSAVE";
    public const string SaveKey = global::OpenCommonwealth.Services.Ui.Flow.PauseFlowModel.SaveKey;
    public const string NewPromptKey = "$ConfirmNew";
    public const string ContinuePromptKey = "$ConfirmContinue";
    public const string QuitPromptKey = "$Quit to desktop?";

    private readonly ISaveSource _saves;
    private readonly string? _extrasLabel;
    private readonly bool _showCredits;
    private readonly bool _showMods;
    private readonly ICanSaveQuery? _canSave;
    private readonly ISaveWriter? _writer;
    private MainMenuEntry[] _entries = Array.Empty<MainMenuEntry>();
    private bool _interactionBlocked;
    private string _blockedNotice = string.Empty;

    public MainMenuModel(ISaveSource saves, string? extrasLabel = null, bool showCredits = false,
                         MainMenuMode mode = MainMenuMode.Title, ICanSaveQuery? canSave = null, ISaveWriter? writer = null,
                         bool showMods = false)
    {
        _saves = saves;
        _extrasLabel = extrasLabel;
        _showCredits = showCredits;
        _showMods = showMods;
        Mode = mode;
        _canSave = canSave;
        _writer = writer;
        Refresh();
    }

    public MainMenuMode Mode { get; }

    public bool ResumesOnBack => Mode == MainMenuMode.Pause;

    public string Notice { get; private set; } = string.Empty;

    public IReadOnlyList<MainMenuEntry> Entries => _entries;

    public SaveSlotInfo? LastSave { get; private set; }

    public int SelectedIndex { get; private set; }

    public MainMenuEntry Selected => _entries[SelectedIndex];

    public bool InteractionBlocked => _interactionBlocked;

    public void SetInteractionBlocked(bool blocked, string? notice = null)
    {
        _interactionBlocked = blocked;
        _blockedNotice = blocked ? (notice ?? string.Empty) : string.Empty;
        Notice = blocked ? _blockedNotice : string.Empty;
        Refresh();
    }

    public void Refresh()
    {
        var saves = _saves.List();
        LastSave = SaveResolution.MostRecentLoadable(_saves);
        var any = saves.Count > 0;
        var entries = Mode == MainMenuMode.Pause ? PauseEntries(any) : TitleEntries(any);
        if (_interactionBlocked)
        {
            entries = entries.Select(e => e with { Enabled = false, DisabledReason = _blockedNotice }).ToList();
            Notice = _blockedNotice;
        }

        var previous = _entries.Length == 0 ? (MainMenuAction?)null : Selected.Action;
        _entries = entries.ToArray();
        var keep = previous is { } p ? Array.FindIndex(_entries, e => e.Action == p && e.Enabled) : -1;
        SelectedIndex = keep >= 0 ? keep : DefaultIndex();
    }

    public ActionResult Quicksave()
    {
        Notice = string.Empty;
        var reason = string.Empty;
        ActionResult result;
        if (_writer is null)
            result = new ActionResult(false, SaveListController.FailedText);
        else if (_canSave is null || !_canSave.CanSave(out reason))
            result = new ActionResult(false, string.IsNullOrEmpty(reason) ? SaveListController.CannotSaveText : reason);
        else
            result = Write(_writer);
        if (!result.Ok) Notice = result.Reason.Length > 0 ? result.Reason : SaveListController.FailedText;
        Refresh();
        return result;
    }

    public void Move(CursorMove move)
    {
        if (_interactionBlocked)
        {
            Notice = _blockedNotice;
            return;
        }
        Notice = string.Empty;
        if (MoveTable.TryGetValue(move, out var step)) step();
    }

    private Dictionary<CursorMove, Action>? _moveTable;

    private Dictionary<CursorMove, Action> MoveTable => _moveTable ??= new()
    {
        [CursorMove.Up] = () => Step(-1),
        [CursorMove.Down] = () => Step(1),
        [CursorMove.Home] = SelectFirstEnabled,
        [CursorMove.PageUp] = SelectFirstEnabled,
        [CursorMove.End] = SelectLastEnabled,
        [CursorMove.PageDown] = SelectLastEnabled,
    };

    private void SelectFirstEnabled() => SelectedIndex = Array.FindIndex(_entries, e => e.Enabled);

    private void SelectLastEnabled() => SelectedIndex = Array.FindLastIndex(_entries, e => e.Enabled);

    public bool Select(MainMenuAction action)
    {
        if (_interactionBlocked) return false;
        Notice = string.Empty;
        var index = Array.FindIndex(_entries, e => e.Action == action && e.Enabled);
        if (index < 0) return false;
        SelectedIndex = index;
        return true;
    }

    public MainMenuEntry? Activate() => !_interactionBlocked && Selected.Enabled ? Selected : null;

    private static ActionResult Write(ISaveWriter writer)
    {
        try
        {
            return writer.Quicksave();
        }
        catch (Exception ex)
        {
            return new ActionResult(false, ex.Message);
        }
    }

    private List<MainMenuEntry> TitleEntries(bool any)
    {
        var entries = new List<MainMenuEntry>();
        if (LastSave is not null) entries.Add(new(MainMenuAction.Continue, ContinueKey, true, "", true, ContinuePromptKey));
        entries.Add(new(MainMenuAction.NewGame, NewKey, true, "", any, NewPromptKey));
        entries.Add(new(MainMenuAction.Load, LoadKey, any, any ? "" : NoSaves));
        entries.Add(new(MainMenuAction.Settings, SettingsKey, true));
        if (_showMods) entries.Add(new(MainMenuAction.Mods, ModsKey, true));
        if (_extrasLabel is not null) entries.Add(new(MainMenuAction.Extras, _extrasLabel, true));
        if (_showCredits) entries.Add(new(MainMenuAction.Credits, CreditsKey, true));
        entries.Add(new(MainMenuAction.Quit, QuitKey, true, NeedsConfirmation: true, ConfirmPrompt: QuitPromptKey));
        return entries;
    }

    private List<MainMenuEntry> PauseEntries(bool any)
    {
        var reason = string.Empty;
        var canSave = _canSave is not null && _canSave.CanSave(out reason);
        var why = canSave ? string.Empty : reason ?? string.Empty;
        return new List<MainMenuEntry>
        {
            new(MainMenuAction.Quicksave, QuicksaveKey, canSave, why),
            new(MainMenuAction.Save, SaveKey, canSave, why),
            new(MainMenuAction.Load, LoadKey, any, any ? "" : NoSaves),
            new(MainMenuAction.Settings, SettingsKey, true),
            new(MainMenuAction.Quit, QuitKey, true, NeedsConfirmation: true, ConfirmPrompt: QuitPromptKey),
        };
    }

    private int DefaultIndex()
    {
        var preferred = Mode == MainMenuMode.Pause ? MainMenuAction.Save : MainMenuAction.Continue;
        var index = Array.FindIndex(_entries, e => e.Action == preferred && e.Enabled);
        if (index < 0) index = Array.FindIndex(_entries, e => e.Enabled);
        return index >= 0 ? index : 0;
    }

    private void Step(int delta)
    {
        for (var i = 1; i <= _entries.Length; i++)
        {
            var index = ((SelectedIndex + delta * i) % _entries.Length + _entries.Length) % _entries.Length;
            if (!_entries[index].Enabled) continue;
            SelectedIndex = index;
            return;
        }
    }
}
}

namespace OpenCommonwealth.Services.Ui.MainMenuFlow
{
public enum PendingSceneVerdict
{
    None,
    Forget,
    Free,
}

public sealed class PendingSceneLease
{
    private ulong _instanceId;
    private bool _inFlight;

    public bool IsArmed => _instanceId != 0;

    public ulong PendingId => _instanceId;

    public bool ChangeInFlight => _inFlight;

    public void HandToEngine(ulong instanceId)
    {
        _instanceId = instanceId;
        _inFlight = instanceId != 0;
    }

    public void Adopted()
    {
        _instanceId = 0;
        _inFlight = false;
    }

    public void AdoptThen(Action next)
    {
        Adopted();
        next();
    }

    public void Settled()
    {
        _inFlight = false;
    }

    public PendingSceneVerdict ReleaseOrphan(bool instanceValid, bool insideTree)
    {
        if (_instanceId == 0) return PendingSceneVerdict.None;
        if (_inFlight && instanceValid) return PendingSceneVerdict.None;
        return Resolve(instanceValid && !insideTree);
    }

    public PendingSceneVerdict ReleaseOnExit(bool instanceValid, bool insideTree) =>
        _inFlight ? PendingSceneVerdict.None : ReleaseOrphan(instanceValid, insideTree);

    private PendingSceneVerdict Resolve(bool orphan)
    {
        _instanceId = 0;
        _inFlight = false;
        return orphan ? PendingSceneVerdict.Free : PendingSceneVerdict.Forget;
    }
}
}

namespace OpenCommonwealth.Services.Ui.MainMenuFlow
{
public readonly struct TitleLoadConsumeResult
{
    public string? Slot { get; init; }
    public string Directory { get; init; }
    public bool Applied { get; init; }

    public bool HadPending => Slot is not null;
}

public enum TitleLoadReadiness { Loading, Ready, Failed }

public enum TitleLoadPoll { Idle, Waiting, Applied, Failed }

public static class TitleLoadHandoff
{
    public const string DefaultSaveDirectory = "user://saves";

    private static string? _slot;
    private static string _directory = DefaultSaveDirectory;

    public static bool IsArmed => _slot is not null;

    public static string PendingDirectory => _directory;

    public static bool TryArm(string slot, string directory = DefaultSaveDirectory)
    {
        if (!SaveInfoFile.IsValidId(slot))
            return false;
        _slot = slot;
        _directory = directory;
        return true;
    }

    public static void Clear()
    {
        _slot = null;
        _directory = DefaultSaveDirectory;
    }

    public static void AbandonIfArmed() => Clear();

    public static TitleLoadConsumeResult TryConsume(Func<string, string, bool> load)
    {
        if (_slot is not { } slot)
            return default;
        var directory = _directory;
        Clear();
        var applied = load(slot, directory);
        return new TitleLoadConsumeResult { Slot = slot, Directory = directory, Applied = applied };
    }

    public static TitleLoadPoll Poll(TitleLoadReadiness readiness, Func<string, string, bool> load, out string? slot)
    {
        slot = _slot;
        if (_slot is null)
            return TitleLoadPoll.Idle;
        if (readiness == TitleLoadReadiness.Loading)
            return TitleLoadPoll.Waiting;
        if (readiness == TitleLoadReadiness.Failed)
        {
            Clear();
            return TitleLoadPoll.Failed;
        }
        return TryConsume(load).Applied ? TitleLoadPoll.Applied : TitleLoadPoll.Failed;
    }
}
}
