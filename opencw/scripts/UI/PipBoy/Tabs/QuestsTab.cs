using Godot;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using System;

namespace OpenCommonwealth.UI.PipBoy;

public partial class QuestsTab : ListTabView
{
    private const int TitleLength = 32;

    private readonly QuestLogModel _log;
    private readonly QuestListView _quests;
    private readonly NoteListView _notes;
    private readonly WorkshopListView? _workshops;
    private readonly StatisticsListView? _statistics;
    private readonly LineEdit _noteEdit;
    private string? _notice;
    private double _noticeLeft;
    private int _noticeIndex;

    public QuestsTab(QuestLogModel log)
    {
        _log = log;
        _quests = new QuestListView(log);
        _notes = new NoteListView(log);
        _quests.PageChanged += SyncPage;
        _notes.PageChanged += SyncPage;
        _quests.Command += command => Command?.Invoke(command);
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
        SyncPage();
    }

    public QuestsTab()
        : this(new QuestLogModel(Array.Empty<Quest>()))
    {
    }

    public event Action<QuestEvent>? Command;

    public event Action<Note>? NoteAdded;

    public event Action<string>? ShowOnMapRequested;

    public override PipBoyTab Tab => PipBoyTab.Data;

    public override IPipBoyTabSource Source => _log;

    public override void _Process(double delta)
    {
        if (_noticeLeft <= 0)
            return;
        _noticeLeft -= delta;
        if (_noticeLeft > 0)
            return;
        _notice = null;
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
        if (_notice is not null && View?.SelectedIndex != _noticeIndex)
        {
            _notice = null;
            _noticeLeft = 0;
        }
        if (_notice is { } notice)
            box.AddChild(PipBoyStyle.Line(notice, PipBoyStyle.Bad, 15, true));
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
            box.AddChild(PipBoyStyle.Line(note.Text, PipBoyStyle.Text, 15, true));
            return;
        }
        if (_quests.Selected is not { } quest)
        {
            box.AddChild(PipBoyStyle.Line("No quests", PipBoyStyle.Muted));
            return;
        }
        var state = quest.Completed ? ", completed" : quest.Id == _log.TrackedId ? ", tracked" : string.Empty;
        box.AddChild(PipBoyStyle.Line(quest.Name, PipBoyStyle.Accent, 22, true));
        box.AddChild(PipBoyStyle.Line(quest.Group + state, PipBoyStyle.Muted));
        box.AddChild(PipBoyStyle.Line(quest.Description, PipBoyStyle.Text, 15, true));
        foreach (var objective in quest.Objectives)
        {
            var mark = objective.Completed ? "[x] " : "[ ] ";
            var text = mark + objective.Text + (objective.Optional ? " (optional)" : string.Empty);
            box.AddChild(PipBoyStyle.Line(text, objective.Completed ? PipBoyStyle.Muted : PipBoyStyle.Text, 15, true));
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
            box.AddChild(PipBoyStyle.Line(line, PipBoyStyle.Text));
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
            var name = PipBoyStyle.Line(entry.Label, PipBoyStyle.Text);
            name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(name);
            row.AddChild(PipBoyStyle.Line(entry.Value, PipBoyStyle.Accent));
            rows.AddChild(row);
        }
        box.AddChild(scroll);
    }

    private void OnMapRequested(ShowOnMapResult request) => ShowOnMapRequested?.Invoke(request.TargetId);

    private bool JumpToMap(string target)
    {
        var found = RequestJump(PipBoyTab.Map, target);
        _notice = found ? null : MapTravelFlow.NotFoundText;
        _noticeLeft = found ? 0 : MapTravelFlow.NoticeSeconds;
        _noticeIndex = View?.SelectedIndex ?? -1;
        Sync();
        return found;
    }

    private void SyncPage()
    {
        _notice = null;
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
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
            return;
        var note = _log.AddNote(trimmed.Length > TitleLength ? trimmed[..TitleLength] : trimmed, trimmed);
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
