using Godot;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using System;

namespace OpenCommonwealth.UI.PipBoy;

public partial class QuestsTab : ListTabView
{
    private readonly QuestLogModel _log;
    private readonly QuestListView _quests;
    private readonly NoteListView _notes;
    private readonly WorkshopListView? _workshops;
    private readonly StatisticsListView? _statistics;
    private readonly LineEdit _noteEdit;
    private readonly Button _tapePlay;
    private readonly Button _tapeStop;
    private readonly Action<QuestEvent> _onQuestCommand;
    private readonly Action<PipBoyHolotapeEvent> _onHolotape;
    private readonly QuestTabNoticeState _notice = new();

    public QuestsTab(QuestLogModel log)
    {
        _log = log;
        _quests = new QuestListView(log);
        _notes = new NoteListView(log);
        _onQuestCommand = command => Command?.Invoke(command);
        _onHolotape = raised => HolotapeCommand?.Invoke(raised);
        _quests.PageChanged += SyncPage;
        _notes.PageChanged += SyncPage;
        _notes.HolotapeCommand += _onHolotape;
        _quests.Command += _onQuestCommand;
        _quests.MapRequested += OnMapRequested;
        _quests.MapJump = JumpToMap;
        if (log.Workshops is not null)
        {
            _workshops = new WorkshopListView(log);
            _workshops.PageChanged += SyncPage;
            _workshops.MapRequested += OnMapRequested;
            _workshops.MapJump = JumpToMap;
        }
        if (log.Statistics is not null)
        {
            _statistics = new StatisticsListView(log);
            _statistics.PageChanged += SyncPage;
        }
        _noteEdit = new LineEdit
        {
            Name = "NewNote",
            PlaceholderText = "New note (Enter to add)",
            ClearButtonEnabled = true,
            FocusMode = FocusModeEnum.Click,
            Visible = false,
        };
        _noteEdit.TextSubmitted += OnNoteSubmitted;
        _noteEdit.GuiInput += OnNoteGuiInput;
        DetailExtras.AddChild(_noteEdit);
        var transport = new HBoxContainer { Name = "TapeTransport", MouseFilter = MouseFilterEnum.Ignore };
        _tapePlay = TapeButton("Play tape", () => _notes.ToggleCurrent());
        _tapeStop = TapeButton("Stop tape", () => _notes.StopHolotape());
        transport.AddChild(_tapePlay);
        transport.AddChild(_tapeStop);
        DetailExtras.AddChild(transport);
        SyncPage();
    }

    public QuestsTab()
        : this(new QuestLogModel(Array.Empty<Quest>()))
    {
    }

    public event Action<QuestEvent>? Command;

    public event Action<Note>? NoteAdded;

    public event Action<PipBoyHolotapeEvent>? HolotapeCommand;

    public event Action<string>? ShowOnMapRequested;

    public PipBoyHolotapeService? Holotapes => _log.Holotapes;

    public override PipBoyTab Tab => PipBoyTab.Data;

    public override IPipBoyTabSource Source => _log;

    protected override bool KeepDetail => _log.Page == DataPage.Notes || _notice.HasNotice;

    public override void _Ready()
    {
        base._Ready();
        SetProcess(_notice.IsTicking);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            SetProcess(false);
            _quests.PageChanged -= SyncPage;
            _notes.PageChanged -= SyncPage;
            _notes.HolotapeCommand -= _onHolotape;
            _quests.Command -= _onQuestCommand;
            _quests.MapRequested -= OnMapRequested;
            if (_workshops is not null)
            {
                _workshops.PageChanged -= SyncPage;
                _workshops.MapRequested -= OnMapRequested;
            }
            if (_statistics is not null)
                _statistics.PageChanged -= SyncPage;
            if (IsInstanceValid(_noteEdit))
            {
                _noteEdit.TextSubmitted -= OnNoteSubmitted;
                _noteEdit.GuiInput -= OnNoteGuiInput;
            }
            Command = null;
            NoteAdded = null;
            HolotapeCommand = null;
            ShowOnMapRequested = null;
        }
        base._Notification(what);
    }

    public override void _Process(double delta)
    {
        if (!_notice.IsTicking)
        {
            SetProcess(false);
            return;
        }
        if (!_notice.Tick(delta))
            return;
        SetProcess(false);
        Sync();
    }

    protected override void RefreshModel()
    {
        _quests.Refresh();
        _notes.Refresh();
        _workshops?.Refresh();
        _statistics?.Refresh();
        SyncPage();
    }

    protected override void FillDetail(VBoxContainer box)
    {
        if (_notice.ClearIfSelectionChanged(View?.SelectedIndex))
            SetProcess(false);
        if (_notice.Text is { } notice)
            box.AddChild(PipBoyStyle.Line(notice, PipBoyStyle.Bad, 15, true));
        if (ArtDetail)
            return;
        if (_log.Page == DataPage.Workshops && _workshops is not null)
        {
            FillWorkshop(box, _workshops);
            return;
        }
        if (_log.Page == DataPage.Statistics && _statistics is not null)
        {
            FillStatistics(box, _statistics);
            return;
        }
        if (_log.Page == DataPage.Notes)
        {
            if (_notes.Selected is not { } note)
            {
                box.AddChild(PipBoyStyle.Line("No notes", PipBoyStyle.Muted));
                return;
            }
            box.AddChild(PipBoyStyle.Line(note.Title, PipBoyStyle.Accent, 22, true));
            if (note.Holotape is { } tape)
            {
                var tapeState = _log.Holotapes?.IsPlaying(tape.Id) == true ? " (playing)" : string.Empty;
                box.AddChild(PipBoyStyle.Line(tape.Kind + tapeState, PipBoyStyle.Muted));
                if (tape.IsGameProgram)
                    box.AddChild(PipBoyStyle.Line(tape.Program ?? string.Empty, PipBoyStyle.Muted, 15, true));
            }
            box.AddChild(PipBoyStyle.Line(note.Text, PipBoyStyle.TextColor, 15, true));
            if (_log.HolotapeError is { Length: > 0 } tapeError)
                box.AddChild(PipBoyStyle.Line(tapeError, PipBoyStyle.Bad, 15, true));
            return;
        }
        if (_quests.Selected is not { } quest)
        {
            box.AddChild(PipBoyStyle.Line("No quests", PipBoyStyle.Muted));
            return;
        }
        box.AddChild(PipBoyStyle.Line(quest.Name, PipBoyStyle.Accent, 22, true));
        box.AddChild(PipBoyStyle.Line(QuestTabNoticeState.FormatQuestGroupLine(quest.Group, quest.Completed, quest.Id == _log.TrackedId), PipBoyStyle.Muted));
        box.AddChild(PipBoyStyle.Line(quest.Description, PipBoyStyle.TextColor, 15, true));
        foreach (var objective in quest.Objectives)
        {
            var text = QuestTabNoticeState.FormatObjectiveLine(objective.Text, objective.Completed, objective.Optional);
            box.AddChild(PipBoyStyle.Line(text, objective.Completed ? PipBoyStyle.Muted : PipBoyStyle.TextColor, 15, true));
        }
    }

    private static void FillWorkshop(VBoxContainer box, WorkshopListView view)
    {
        if (view.Selected is not { } workshop)
        {
            box.AddChild(PipBoyStyle.Line(WorkshopLog.Empty, PipBoyStyle.Muted));
            return;
        }
        box.AddChild(PipBoyStyle.Line(workshop.Name, PipBoyStyle.Accent, 22, true));
        if (workshop.Rating < 0 || workshop.Raiders)
            box.AddChild(PipBoyStyle.Line(workshop.Rating < 0 ? WorkshopLog.AttentionWord : WorkshopLog.RaiderWord,
                                          workshop.Rating < 0 ? PipBoyStyle.Bad : PipBoyStyle.Muted));
        foreach (var line in WorkshopLog.MetricLines(workshop))
            box.AddChild(PipBoyStyle.Line(line, PipBoyStyle.TextColor));
    }

    private static void FillStatistics(VBoxContainer box, StatisticsListView view)
    {
        if (view.Selected is not { } category)
        {
            box.AddChild(PipBoyStyle.Line(StatisticsLog.Empty, PipBoyStyle.Muted));
            return;
        }
        box.AddChild(PipBoyStyle.Line(category.Name, PipBoyStyle.Accent, 22, true));
        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            CustomMinimumSize = new Vector2(0, 240),
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        scroll.AddChild(rows);
        foreach (var entry in category.Entries)
        {
            var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            var name = PipBoyStyle.Line(entry.Label, PipBoyStyle.TextColor);
            name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(name);
            row.AddChild(PipBoyStyle.Line(entry.Value, PipBoyStyle.Accent));
            rows.AddChild(row);
        }
        box.AddChild(scroll);
    }

    protected override void OnSynced()
    {
        var tape = _notes.Selected?.Holotape;
        var playing = tape is not null && _log.Holotapes?.IsPlaying(tape.Id) == true;
        _tapePlay.Visible = _log.Page == DataPage.Notes && tape is { IsPlayableAudio: true };
        _tapePlay.Text = playing ? "Stop tape" : "Play tape";
        _tapeStop.Visible = _log.Holotapes?.HasActivePlayback == true || playing;
        _tapeStop.Disabled = !playing && _log.PlayingHolotape is null;
    }

    private static Button TapeButton(string text, Action press)
    {
        var button = new Button { Text = text, FocusMode = FocusModeEnum.None, MouseFilter = MouseFilterEnum.Stop };
        button.Pressed += () => press();
        return button;
    }

    private void OnMapRequested(ShowOnMapResult request) => ShowOnMapRequested?.Invoke(request.TargetId);

    private bool JumpToMap(string target)
    {
        var found = RequestJump(PipBoyTab.Map, target);
        _notice.Show(found ? null : MapTravelFlow.NotFoundText, found ? 0 : MapTravelFlow.NoticeSeconds, View?.SelectedIndex ?? -1);
        SetProcess(_notice.IsTicking);
        Sync();
        return found;
    }

    private void SyncPage()
    {
        _notice.Clear();
        SetProcess(false);
        IListMenuView target = _log.Page switch
        {
            DataPage.Notes => _notes,
            DataPage.Workshops when _workshops is not null => _workshops,
            DataPage.Statistics when _statistics is not null => _statistics,
            _ => _quests,
        };
        _noteEdit.Visible = _log.Page == DataPage.Notes;
        if (!ReferenceEquals(View, target))
            Bind(target);
    }

    private void OnNoteSubmitted(string text)
    {
        if (!QuestTabNoticeState.TryBuildNote(text, out var title, out var body))
            return;
        var note = _log.AddNote(title, body);
        _notes.Refresh();
        _noteEdit.Text = string.Empty;
        _noteEdit.ReleaseFocus();
        NoteAdded?.Invoke(note);
    }

    private void OnNoteGuiInput(InputEvent input)
    {
        if (input is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            _noteEdit.ReleaseFocus();
            _noteEdit.AcceptEvent();
        }
    }
}
