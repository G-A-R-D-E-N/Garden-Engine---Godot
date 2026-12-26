namespace OpenCommonwealth.Services.Ui.Flow
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Services.Ui.Lists;

public enum PauseFlowState
{
    Closed,
    Pause,
    Settings,
    Load,
    Save,
    Character,
    Appearance,
    Gallery,
    ConfirmQuit,
    Services,
    LoadOrder,
    ModConfig,
    GameEditor,
    Mods,
}

public enum PauseAction
{
    SaveGame,
    LoadGame,
    Settings,
    Character,
    Appearance,
    Gallery,
    Quit,
    Services,
    LoadOrder,
    ModConfig,
    GameEditor,
    Mods,
}

public sealed record PauseEntry(PauseAction Action, string Label, bool Enabled, string DisabledReason = "");

public sealed class PauseFlowModel
{
    public const string NoSaves = "No saved games";
    public const string LoadKey = "$LOAD";
    public const string SettingsKey = "$SETTINGS";
    public const string ModsKey = "MODS";
    public const string SaveKey = "$SAVE";
    public const string QuitKey = "$QUIT";

    private readonly bool _includeGallery;
    private readonly bool _includeServices;
    private readonly bool _includeCharacter;
    private PauseEntry[] _entries = Array.Empty<PauseEntry>();

    public PauseFlowModel(bool includeGallery = false, bool includeServices = false, bool includeCharacter = true)
    {
        _includeGallery = includeGallery;
        _includeServices = includeServices;
        _includeCharacter = includeCharacter;
        Refresh(false);
    }

    public bool LoadAvailable { get; set; } = true;

    public bool SaveAvailable { get; set; }

    public string SaveDisabledReason { get; set; } = string.Empty;

    public bool LoadOrderAvailable { get; set; }

    public bool ModConfigAvailable { get; set; }

    public bool GameEditorAvailable { get; set; }

    public bool ModsAvailable { get; set; }

    public PauseFlowState State { get; private set; }

    public bool IsOpen => State != PauseFlowState.Closed;

    public bool QuitRequested { get; private set; }

    public IReadOnlyList<PauseEntry> Entries => _entries;

    public int SelectedIndex { get; private set; }

    public PauseEntry Selected => _entries[SelectedIndex];

    public bool Open(bool hasSaves)
    {
        if (State != PauseFlowState.Closed) return false;
        QuitRequested = false;
        State = PauseFlowState.Pause;
        Refresh(hasSaves);
        SelectedIndex = FirstEnabled();
        return true;
    }

    public void Refresh(bool hasSaves)
    {
        var previous = _entries.Length == 0 ? (PauseAction?)null : Selected.Action;
        var loadReason = !LoadAvailable ? "Loading unavailable here" : hasSaves ? "" : NoSaves;
        var entries = new List<PauseEntry>
        {
            new(PauseAction.LoadGame, LoadKey, loadReason.Length == 0, loadReason),
            new(PauseAction.Settings, SettingsKey, true),
        };
        if (LoadOrderAvailable) entries.Add(new PauseEntry(PauseAction.LoadOrder, "Load Order", true));
        if (ModsAvailable) entries.Add(new PauseEntry(PauseAction.Mods, ModsKey, true));
        if (SaveAvailable) entries.Insert(0, new PauseEntry(PauseAction.SaveGame, SaveKey, SaveDisabledReason.Length == 0, SaveDisabledReason));
        var topInsert = 0;
        if (ModConfigAvailable)
        {
            entries.Insert(topInsert, new PauseEntry(PauseAction.ModConfig, "Mod Configuration", true));
            topInsert++;
        }
        if (GameEditorAvailable)
        {
            entries.Insert(topInsert, new PauseEntry(PauseAction.GameEditor, "Game Editor", true));
        }
        if (_includeCharacter)
        {
            entries.Add(new PauseEntry(PauseAction.Character, "Character", true));
            entries.Add(new PauseEntry(PauseAction.Appearance, "Appearance", true));
        }
        if (_includeServices) entries.Add(new PauseEntry(PauseAction.Services, "Mods and Setup", true));
        if (_includeGallery) entries.Add(new PauseEntry(PauseAction.Gallery, "UI Gallery", true));
        entries.Add(new PauseEntry(PauseAction.Quit, QuitKey, true));
        _entries = entries.ToArray();
        var keep = previous is { } p ? Array.FindIndex(_entries, e => e.Action == p && e.Enabled) : -1;
        SelectedIndex = keep >= 0 ? keep : FirstEnabled();
    }

    public void Move(CursorMove move)
    {
        switch (move)
        {
            case CursorMove.Up: Step(-1); break;
            case CursorMove.Down: Step(1); break;
            case CursorMove.Home or CursorMove.PageUp: SelectedIndex = Array.FindIndex(_entries, e => e.Enabled); break;
            case CursorMove.End or CursorMove.PageDown: SelectedIndex = Array.FindLastIndex(_entries, e => e.Enabled); break;
        }
    }

    public bool Select(PauseAction action)
    {
        var index = Array.FindIndex(_entries, e => e.Action == action && e.Enabled);
        if (index < 0) return false;
        SelectedIndex = index;
        return true;
    }

    public PauseEntry? Activate()
    {
        if (State != PauseFlowState.Pause || !Selected.Enabled) return null;
        var entry = Selected;
        if (entry.Action == PauseAction.SaveGame) State = PauseFlowState.Save;
        else if (entry.Action == PauseAction.LoadGame) State = PauseFlowState.Load;
        else if (entry.Action == PauseAction.Settings) State = PauseFlowState.Settings;
        else if (entry.Action == PauseAction.Character) State = PauseFlowState.Character;
        else if (entry.Action == PauseAction.Appearance) State = PauseFlowState.Appearance;
        else if (entry.Action == PauseAction.Gallery) State = PauseFlowState.Gallery;
        else if (entry.Action == PauseAction.Services) State = PauseFlowState.Services;
        else if (entry.Action == PauseAction.LoadOrder) State = PauseFlowState.LoadOrder;
        else if (entry.Action == PauseAction.ModConfig) State = PauseFlowState.ModConfig;
        else if (entry.Action == PauseAction.GameEditor) State = PauseFlowState.GameEditor;
        else if (entry.Action == PauseAction.Mods) State = PauseFlowState.Mods;
        else State = PauseFlowState.ConfirmQuit;
        return entry;
    }

    public bool Back()
    {
        if (State == PauseFlowState.Pause)
        {
            State = PauseFlowState.Closed;
            return true;
        }
        if (State == PauseFlowState.Settings
            || State == PauseFlowState.Load
            || State == PauseFlowState.Save
            || State == PauseFlowState.Character
            || State == PauseFlowState.Appearance
            || State == PauseFlowState.Gallery
            || State == PauseFlowState.ConfirmQuit
            || State == PauseFlowState.Services
            || State == PauseFlowState.LoadOrder
            || State == PauseFlowState.ModConfig
            || State == PauseFlowState.GameEditor
            || State == PauseFlowState.Mods)
        {
            State = PauseFlowState.Pause;
            return true;
        }
        return false;
    }

    public bool LoadChosen()
    {
        if (State != PauseFlowState.Load) return false;
        State = PauseFlowState.Closed;
        return true;
    }

    public bool ConfirmQuit(bool confirmed)
    {
        if (State != PauseFlowState.ConfirmQuit) return false;
        QuitRequested = confirmed;
        State = confirmed ? PauseFlowState.Closed : PauseFlowState.Pause;
        return true;
    }

    public bool Close()
    {
        if (State == PauseFlowState.Closed) return false;
        State = PauseFlowState.Closed;
        return true;
    }

    private int FirstEnabled() => Math.Max(0, Array.FindIndex(_entries, e => e.Enabled));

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

public enum ModalChange
{
    None,
    Entered,
    Exited,
    ExitedRestoreCapture,
}

public sealed class ModalSession
{
    private bool _restoreCapture;

    public bool Active { get; private set; }

    public ModalChange Update(bool menusOpen, bool mouseCaptured)
    {
        if (menusOpen == Active) return ModalChange.None;
        Active = menusOpen;
        if (menusOpen)
        {
            _restoreCapture = mouseCaptured;
            return ModalChange.Entered;
        }
        var restore = _restoreCapture;
        _restoreCapture = false;
        return restore ? ModalChange.ExitedRestoreCapture : ModalChange.Exited;
    }
}
}

namespace OpenCommonwealth.Services.Ui.Flow
{
public enum UiInputAction
{
    Pause,
    Gallery,
    PipBoy,
}

public enum UiRoute
{
    None,
    OpenPause,
    OpenGallery,
    OpenPipBoy,
    ClosePipBoy,
}

public readonly record struct UiInputContext(
    bool Headless,
    bool PlayerRegistered,
    bool MenuOpen,
    bool ModalOverlayOpen,
    bool LoadingVisible,
    bool Blocked,
    bool PipBoyOnTop)
{
    public bool Occupied => MenuOpen || ModalOverlayOpen || LoadingVisible || Blocked || PipBoyOnTop;
}

public static class UiInputRouter
{
    public static UiRoute Route(UiInputAction action, UiInputContext context)
    {
        if (context.Headless) return UiRoute.None;
        if (action == UiInputAction.PipBoy)
        {
            if (context.PipBoyOnTop) return context.ModalOverlayOpen ? UiRoute.None : UiRoute.ClosePipBoy;
            return context.PlayerRegistered && !context.Occupied ? UiRoute.OpenPipBoy : UiRoute.None;
        }
        if (context.Occupied) return UiRoute.None;
        return action == UiInputAction.Pause ? UiRoute.OpenPause : UiRoute.OpenGallery;
    }
}
}
