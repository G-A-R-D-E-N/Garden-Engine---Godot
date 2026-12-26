namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Menus;

internal static class DataTabs
{
    public const string NotesName = "Notes";
    public const string WorkshopsName = "Workshops";
    public const string StatisticsName = "Statistics";

    private static readonly string[] Filters = ["Active", "Completed", "All"];

    public static IReadOnlyList<string> Of(QuestLogModel log)
    {
        var names = new List<string>(Filters);
        if (log.NotesOffered) names.Add(NotesName);
        if (log.Workshops is not null) names.Add(WorkshopsName);
        if (log.Statistics is not null) names.Add(StatisticsName);
        return names;
    }

    public static int IndexOf(QuestLogModel log)
    {
        var name = log.Page switch { DataPage.Notes => NotesName, DataPage.Workshops => WorkshopsName, DataPage.Statistics => StatisticsName, _ => null };
        var at = name is null ? -1 : Of(log).ToList().IndexOf(name);
        return at < 0 ? (int)log.StatusFilter : at;
    }

    public static void Apply(QuestLogModel log, int index)
    {
        var names = Of(log);
        if (index < 0 || index >= names.Count) return;
        switch (names[index])
        {
            case NotesName: log.SetPage(DataPage.Notes); break;
            case WorkshopsName: log.SetPage(DataPage.Workshops); break;
            case StatisticsName: log.SetPage(DataPage.Statistics); break;
            default:
                log.SetStatusFilter((QuestStatusFilter)index);
                log.SetPage(DataPage.Quests);
                break;
        }
    }
}

public sealed class QuestListView : PipBoyListView<Quest>, IFavouriteListView
{
    private static readonly string[] Sorts = ["Recent", "Name", "Group"];

    private readonly QuestLogModel _log;

    public QuestListView(QuestLogModel log)
        : base(log.Quests)
    {
        _log = log;
        ConfigureHooks(new PipBoyListHooks<Quest>
        {
            Tabs = () => DataTabs.Of(_log),
            TabIndex = () => DataTabs.IndexOf(_log),
            SortNames = () => Sorts,
            SortIndex = () => (int)_log.Sort,
            SortDescending = () => _log.SortDescending,
            Summary = () => FormattableString.Invariant($"{RowCount} quests") + (_log.TrackedIds.Count > 1 ? FormattableString.Invariant($", tracking {_log.TrackedIds.Count} quests") : _log.TrackedQuest is { } tracked ? ", tracking " + tracked.Name : string.Empty),
            AcceptLabel = () => Selected is not { } quest ? "Select" : quest.Completed ? "View" : _log.TrackLabel(quest),
            FavouriteLabel = () => Selected is { Completed: false } open ? _log.TrackLabel(open) : null,
            ExtraHints = () => _log.CurrentMapTarget is null ? Array.Empty<MenuHint>() : new[] { new MenuHint(MenuInputAction.Compare, "Show on map") },
            Handle = (action, baseHandle) => action == MenuInputAction.Compare ? ShowOnMap() : baseHandle(action),
            TextOf = item => item.Name,
            DetailOf = item => string.Equals(item.Group, RecordQuestLog.Group, StringComparison.OrdinalIgnoreCase) ? string.Empty : item.Group,
            IsFavourite = item => _log.TrackedIds.Contains(item.Id),
            ToggleFavourite = ToggleTrack,
            OnAccept = item => ToggleTrack() || item.Completed,
            ApplyTab = index =>
            {
                DataTabs.Apply(_log, index);
                PageChanged?.Invoke();
            },
            ApplySort = (index, descending) => _log.SetSort((QuestSort)index, descending),
        });
    }

    public event Action<QuestEvent>? Command;
    public event Action? PageChanged;
    public event Action<ShowOnMapResult>? MapRequested;
    public Func<string, bool>? MapJump { get; set; }

    public bool ShowOnMap()
    {
        if (_log.CurrentMapTarget is not { } target || MapJump is { } jump && !jump(target)) return false;
        var result = _log.ShowOnMap();
        if (result is null) return false;
        if (result.Tracked is { } tracked) Command?.Invoke(tracked);
        MapRequested?.Invoke(result);
        Refresh();
        return true;
    }

    private bool ToggleTrack()
    {
        var result = _log.TrackCurrent();
        if (result is not null) Command?.Invoke(result);
        return result is not null;
    }
}

public sealed class NoteListView : PipBoyListView<Note>
{
    private readonly QuestLogModel _log;

    public NoteListView(QuestLogModel log)
        : base(log.Notes)
    {
        _log = log;
        ConfigureHooks(new PipBoyListHooks<Note>
        {
            Tabs = () => DataTabs.Of(_log),
            TabIndex = () => DataTabs.IndexOf(_log),
            Summary = () => SummaryText(),
            AcceptLabel = () => AcceptText(),
            TextOf = item => RowTextOf(item),
            DetailOf = item => DetailTextOf(item),
            OnAccept = _ => PlayOrInspect(),
            ApplyTab = index =>
            {
                DataTabs.Apply(_log, index);
                PageChanged?.Invoke();
            },
        });
    }

    public event Action? PageChanged;

    public event Action<PipBoyHolotapeEvent>? HolotapeCommand;

    public QuestLogModel Log => _log;

    public bool PlayCurrent() => Emit(_log.PlayCurrentHolotape());

    public bool StopHolotape() => Emit(_log.StopHolotape());

    public bool InspectCurrent() => Emit(_log.InspectCurrentNote());

    public bool ToggleCurrent() => Emit(_log.ToggleCurrentHolotape());

    private string SummaryText()
    {
        var text = string.Create(CultureInfo.InvariantCulture, $"{RowCount} notes");
        if (_log.PlayingHolotape is { } tape)
            text += ", playing " + tape.Title;
        else if (_log.HolotapeError is { Length: > 0 } error)
            text += ", " + error;
        return text;
    }

    private string AcceptText() => Selected switch
    {
        { Holotape: { IsPlayableAudio: true } tape } when _log.Holotapes?.IsPlaying(tape.Id) == true => "Stop tape",
        { Holotape: { IsPlayableAudio: true } } => "Play tape",
        { Holotape: { IsGameProgram: true } } => "Play game",
        { Holotape: { } } => "View tape",
        { } => "View",
        _ => "Select",
    };

    private string RowTextOf(Note item) =>
        item.Holotape is { } tape && _log.Holotapes?.IsPlaying(tape.Id) == true ? item.Title + " (playing)" : item.Title;

    private string DetailTextOf(Note item) => item.Holotape?.Kind switch
    {
        PipBoyHolotapeKind.Sound => "Sound holotape",
        PipBoyHolotapeKind.Scene => "Voice holotape",
        PipBoyHolotapeKind.Program => "Game program",
        PipBoyHolotapeKind.Terminal => "Terminal holotape",
        PipBoyHolotapeKind.Text => "Note",
        PipBoyHolotapeKind.Unknown => "Holotape",
        _ => "Note",
    };

    private bool PlayOrInspect()
    {
        if (Selected is not { Holotape: { } tape })
            return false;
        return Emit(tape.IsPlayableAudio || tape.IsGameProgram ? _log.ToggleCurrentHolotape() : _log.InspectCurrentNote());
    }

    private bool Emit(PipBoyHolotapeEvent? raised)
    {
        if (raised is not null)
            HolotapeCommand?.Invoke(raised);
        Refresh();
        return raised is not null;
    }
}

public sealed class WorkshopListView : PipBoyListView<Workshop>
{
    private readonly QuestLogModel _log;
    private readonly WorkshopLog _workshops;

    public WorkshopListView(QuestLogModel log)
        : base((log.Workshops ?? throw new ArgumentException("The log has no workshop page.", nameof(log))).View)
    {
        _log = log;
        _workshops = log.Workshops!;
        ConfigureHooks(new PipBoyListHooks<Workshop>
        {
            Tabs = () => DataTabs.Of(_log),
            TabIndex = () => DataTabs.IndexOf(_log),
            Summary = () => _workshops.EmptyMessage.Length > 0
                ? _workshops.EmptyMessage
                : string.Create(CultureInfo.InvariantCulture, $"{RowCount} workshops"),
            ExtraHints = () => _log.CurrentMapTarget is null ? Array.Empty<MenuHint>() : new[] { new MenuHint(MenuInputAction.Compare, "Show on map") },
            Handle = (action, baseHandle) => action == MenuInputAction.Compare ? ShowOnMap() : baseHandle(action),
            Hints = baseHints => _log.CurrentMapTarget is null ? baseHints.Where(hint => hint.Action != MenuInputAction.Accept).ToArray() : baseHints,
            AcceptLabel = () => "Show on map",
            OnAccept = _ => ShowOnMap(),
            TextOf = WorkshopLog.RowText,
            ApplyTab = index =>
            {
                DataTabs.Apply(_log, index);
                PageChanged?.Invoke();
            },
        });
    }

    public event Action? PageChanged;
    public event Action<ShowOnMapResult>? MapRequested;
    public Func<string, bool>? MapJump { get; set; }

    public bool ShowOnMap()
    {
        if (_log.CurrentMapTarget is not { } target || MapJump is { } jump && !jump(target)) return false;
        var result = _log.ShowOnMap();
        if (result is null) return false;
        MapRequested?.Invoke(result);
        return true;
    }
}

public sealed class StatisticsListView : PipBoyListView<StatCategory>
{
    private readonly QuestLogModel _log;
    private readonly StatisticsLog _statistics;

    public StatisticsListView(QuestLogModel log)
        : base((log.Statistics ?? throw new ArgumentException("The log has no statistics page.", nameof(log))).View)
    {
        _log = log;
        _statistics = log.Statistics!;
        ConfigureHooks(new PipBoyListHooks<StatCategory>
        {
            Tabs = () => DataTabs.Of(_log),
            TabIndex = () => DataTabs.IndexOf(_log),
            Summary = () => _statistics.EmptyMessage.Length > 0
                ? _statistics.EmptyMessage
                : string.Create(CultureInfo.InvariantCulture, $"{RowCount} categories"),
            TextOf = item => item.Name,
            DetailOf = item => item.Entries.Count.ToString(CultureInfo.InvariantCulture),
            ApplyTab = index =>
            {
                DataTabs.Apply(_log, index);
                PageChanged?.Invoke();
            },
        });
    }

    public event Action? PageChanged;
}
}
