namespace OpenCommonwealth.Services.Ui.Character
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Menus;

public sealed class PerkChartController
{
    public const int AttributeColumns = PerkChartProjection.AttributeColumns;
    public const int OtherColumn = PerkChartProjection.OtherColumn;
    public const double ErrorSeconds = 2.0;
    public const double ChoiceTimeoutSeconds = 3.0;
    public const string NoPerksMessage = PerkChartProjection.NoPerksMessage;
    public const string NothingAvailableMessage = PerkChartProjection.NothingAvailableMessage;

    private static readonly IReadOnlyDictionary<MenuInputAction, Action<PerkChartController>> InputCommands =
        new Dictionary<MenuInputAction, Action<PerkChartController>>
        {
            [MenuInputAction.Up] = c => c.Move(0, -1),
            [MenuInputAction.Down] = c => c.Move(0, 1),
            [MenuInputAction.Left] = c => c.Move(-1, 0),
            [MenuInputAction.Right] = c => c.Move(1, 0),
            [MenuInputAction.TabPrev] = c => c.ViewRank(-1),
            [MenuInputAction.TabNext] = c => c.ViewRank(1),
            [MenuInputAction.Compare] = c => c.ToggleAvailableOnly(),
            [MenuInputAction.Favourite] = c => c.ToggleAvailableOnly(),
            [MenuInputAction.SwitchView] = c => c.ToggleZoom(),
            [MenuInputAction.Accept] = c => c.Accept(),
            [MenuInputAction.Back] = c => c.CloseRequested?.Invoke(),
        };

    private readonly HashSet<string> _newIds = new();
    private readonly HashSet<string> _reported = new();
    private PerkChartSnapshot? _snapshot;
    private List<PerkChartEntry> _valid = new();
    private List<ChartColumn> _columns = new();
    private string? _selectedId;
    private int _viewed = 1;
    private bool _availableOnly;
    private bool _zoomedOut;
    private bool _confirming;
    private bool _awaiting;
    private double _awaitLeft;
    private double _errorLeft;
    private string? _awaitId;
    private int _awaitRank;

    public PerkChartController(PerkChartMode mode = PerkChartMode.Spend) => Mode = mode;

    public event Action<string, int>? ChoiceRequested;
    public event Action<string>? SelectionChanged;
    public event Action<string?>? PerkSoundChanged;
    public event Action? CloseRequested;
    public event Action<string>? SoundRequested;
    public event Action<string>? EntryRejected;
    public event Action? Changed;

    public PerkChartMode Mode { get; private set; }
    public int Revision => _snapshot?.Revision ?? -1;
    public int Level => _snapshot?.Level ?? 0;
    public int PerkPoints => _snapshot?.PerkPoints ?? 0;
    public IReadOnlyList<ChartColumn> Columns => _columns;
    public string? SelectedId => _selectedId;
    public bool IsConfirming => _confirming;
    public bool IsAwaitingModel => _awaiting;
    public bool AvailableOnly => _availableOnly;
    public bool IsZoomedOut => _zoomedOut;
    public int ViewedRank => _viewed;
    public string ErrorLine { get; private set; } = string.Empty;
    public PerkChartEntry? Selected => _selectedId is null ? null : _valid.Find(e => e.Id == _selectedId);
    public string? SelectedPerkSoundId => PerkChartProjection.PerkSoundOf(Selected);
    public string HeaderLine => PerkChartProjection.F($"Level {Level}");
    public string? PointsLine => Mode == PerkChartMode.Browse && PerkPoints <= 0 ? null : PerkChartProjection.F($"Perk points: {PerkPoints}");
    public string? EmptyMessage => PerkChartProjection.EmptyMessage(_valid, _availableOnly);
    public bool CanChoose => Mode == PerkChartMode.Spend && !_awaiting && !_confirming && PerkChartProjection.StillConfirmable(Selected, _viewed, PerkPoints);
    public string DetailName => Selected?.Name.ToUpperInvariant() ?? string.Empty;
    public string DetailDescription => Selected is { } e && _viewed >= 1 && _viewed <= e.MaxRank ? e.Ranks[_viewed - 1].Description : string.Empty;
    public string ConfirmPrompt => PerkChartProjection.ConfirmPrompt(Selected, _viewed, PerkPoints);
    public string? ViewingLine => PerkChartProjection.ViewingLine(Selected, _viewed);
    public IReadOnlyList<string> RequirementLines => PerkChartProjection.RequirementLines(Selected, _viewed, _confirming, PerkPoints);
    public IReadOnlyList<PipState> Pips => PerkChartProjection.BuildPips(Selected, Mode, PerkPoints);
    public IReadOnlyList<MenuHint> Hints => PerkChartProjection.BuildHints(Selected, Mode, _confirming, _availableOnly);

    public static string Badge(PerkChartEntry e) => PerkChartProjection.Badge(e);
    public static string? RankText(PerkChartEntry e) => PerkChartProjection.RankText(e);
    public bool IsNew(string id) => _newIds.Contains(id);
    public bool Select(string id) => SelectUser(id);
    public void ShowError(string text) => SetError(text);

    public void MarkNew(IEnumerable<string> ids)
    {
        foreach (var id in ids) _newIds.Add(id);
        Raise();
    }

    public void SetMode(PerkChartMode mode)
    {
        if (Mode == mode) return;
        Mode = mode;
        if (mode == PerkChartMode.Browse) _confirming = false;
        Raise();
    }

    public bool SetSnapshot(PerkChartSnapshot snapshot)
    {
        if (_snapshot is not null && snapshot.Revision < _snapshot.Revision) return false;
        var newer = _snapshot is null || snapshot.Revision > _snapshot.Revision;
        var before = Selected;
        var column = before is null ? -1 : PerkChartProjection.ColumnKey(before);
        var row = before is null ? 0 : RowOf(before.Id);
        _snapshot = snapshot;
        _valid = PerkChartProjection.ValidateEntries(snapshot.Entries, _reported, id => EntryRejected?.Invoke(id));
        if (_awaiting && (newer || _valid.Any(e => e.Id == _awaitId && e.CurrentRank >= _awaitRank)))
            (_awaiting, _awaitLeft) = (false, 0);
        RebuildAndReselect(before, column, row);
        if (_confirming && !PerkChartProjection.StillConfirmable(Selected, _viewed, PerkPoints))
        {
            _confirming = false;
            SetError("That choice is no longer available");
        }
        Raise();
        return true;
    }

    public bool Handle(MenuInputAction action)
    {
        if (_confirming)
        {
            if (action == MenuInputAction.Accept) Confirm();
            else if (action == MenuInputAction.Back) CancelConfirm();
            return true;
        }
        if (!InputCommands.TryGetValue(action, out var command)) return false;
        command(this);
        return true;
    }

    public void Accept()
    {
        if (Mode != PerkChartMode.Spend || _awaiting || _confirming || Selected is not { } e || e.CurrentRank >= e.MaxRank) return;
        var (error, sound) = PerkChartProjection.AcceptBlocker(e, PerkPoints);
        if (error is not null)
        {
            SetError(error);
            if (sound is not null) Sound(sound);
            return;
        }
        if (_viewed != e.CurrentRank + 1) return;
        _confirming = true;
        Sound("ok");
        Raise();
    }

    public void Confirm()
    {
        if (!_confirming || Selected is not { } e) return;
        (_confirming, _awaiting, _awaitLeft, _awaitId, _awaitRank) = (false, true, ChoiceTimeoutSeconds, e.Id, _viewed);
        Sound("ok");
        if (e.Kind == PerkChartKind.Perk) Sound(_viewed == 1 ? "perk.first" : "perk.rank");
        ChoiceRequested?.Invoke(e.Id, _viewed);
        Raise();
    }

    public void CancelConfirm()
    {
        if (!_confirming) return;
        _confirming = false;
        Sound("cancel");
        Raise();
    }

    public void Dismiss()
    {
        if (!_confirming) return;
        _confirming = false;
        Raise();
    }

    public void Unlock()
    {
        if (!_awaiting) return;
        (_awaiting, _awaitLeft) = (false, 0);
        Raise();
    }

    public void ToggleAvailableOnly()
    {
        if (_confirming) return;
        var before = Selected;
        var column = before is null ? -1 : PerkChartProjection.ColumnKey(before);
        var row = before is null ? 0 : RowOf(before.Id);
        _availableOnly = !_availableOnly;
        RebuildAndReselect(before, column, row);
        Raise();
    }

    public bool ToggleZoom() => SetZoomedOut(!_zoomedOut);

    public bool SetZoomedOut(bool zoomedOut)
    {
        if (_confirming || _zoomedOut == zoomedOut) return false;
        _zoomedOut = zoomedOut;
        Sound("levelup.zoom");
        Raise();
        return true;
    }

    public void ViewRank(int delta)
    {
        if (_confirming || Selected is not { } e) return;
        var next = Math.Clamp(_viewed + delta, 1, Math.Max(1, e.MaxRank));
        if (next == _viewed) return;
        _viewed = next;
        Sound("rank.view");
        Raise();
    }

    public void Tick(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return;
        var dirty = false;
        if (_errorLeft > 0 && (_errorLeft -= seconds) <= 0)
        {
            ErrorLine = string.Empty;
            dirty = true;
        }
        if (_awaiting && (_awaitLeft -= seconds) <= 0)
        {
            _awaiting = false;
            SetError("Could not apply that choice");
            dirty = false;
        }
        if (dirty) Raise();
    }

    private void RebuildAndReselect(PerkChartEntry? before, int column, int row)
    {
        _columns = PerkChartProjection.BuildColumns(_valid, _snapshot?.Attributes ?? Array.Empty<int>(), _availableOnly);
        var previous = _selectedId;
        _selectedId = PerkChartProjection.ResolveSelection(_columns, before, column, row);
        var now = Selected;
        if (_selectedId != previous || now is null || now.CurrentRank != before?.CurrentRank) _viewed = PerkChartProjection.DefaultViewedRank(now);
        else _viewed = Math.Clamp(_viewed, 1, now.MaxRank);
        if (_selectedId != previous && _selectedId is not null)
        {
            SelectionChanged?.Invoke(_selectedId);
            PerkSoundChanged?.Invoke(SelectedPerkSoundId);
        }
    }

    private int RowOf(string id) => PerkChartProjection.FindPosition(_columns, id)?.Row ?? 0;

    private void Move(int dx, int dy)
    {
        if (PerkChartProjection.MoveTarget(_columns, _selectedId, dx, dy) is { } target) SelectUser(target);
    }

    private bool SelectUser(string id)
    {
        if (_confirming || PerkChartProjection.FindPosition(_columns, id) is null) return false;
        if (id == _selectedId) return true;
        _selectedId = id;
        _viewed = PerkChartProjection.DefaultViewedRank(Selected);
        Sound("focus.move");
        if (Selected is { Kind: PerkChartKind.Perk, CurrentRank: > 0 }) Sound("perk.preview");
        SelectionChanged?.Invoke(id);
        PerkSoundChanged?.Invoke(SelectedPerkSoundId);
        Raise();
        return true;
    }

    private void SetError(string text)
    {
        ErrorLine = text;
        _errorLeft = ErrorSeconds;
        Raise();
    }

    private void Sound(string name) => SoundRequested?.Invoke(name);
    private void Raise() => Changed?.Invoke();
}
}
