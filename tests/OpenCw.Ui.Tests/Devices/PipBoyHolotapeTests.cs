using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class PipBoyHolotapeTests
{
    const string SoundTape = "000010:a.esm";
    const string SceneTape = "000011:a.esm";
    const string ProgramTape = "000012:a.esm";
    const string TerminalTape = "000013:a.esm";
    const string TextTape = "000014:a.esm";
    const string SoundTarget = "000021:a.esm";
    const string SceneTarget = "000022:a.esm";
    const string MenuTarget = "000023:a.esm";
    const string Junk = "000030:a.esm";

    static FakeRecordReader Reader()
    {
        var reader = new FakeRecordReader();
        void Tape(string id, string name, string type, string? text = null, string? link = null, string? program = null)
        {
            var record = reader.Add(id, "NOTE", "ed_" + name, name);
            record.Scalars["NOTE\\Type"] = type;
            if (text is not null) record.Scalars["DESC"] = text;
            if (link is not null) record.Links["SNAM"] = new[] { link };
            if (program is not null) record.Scalars["NOTE\\ProgramFile"] = program;
        }
        Tape(SoundTape, "Audio Tape", "0", "Audio words", SoundTarget);
        Tape(SceneTape, "Voice Tape", "1", "Voice words", SceneTarget);
        Tape(ProgramTape, "Game Tape", "2", null, SoundTarget, "TapeGame.swf");
        Tape(TerminalTape, "Data Tape", "3", "Data words", MenuTarget);
        Tape(TextTape, "Paper Note", "", "Paper words");
        reader.Add(Junk, "MISC", "junk", "Junk");
        return reader;
    }

    static PipBoyHolotapeService Service(FakeRecordReader reader, params string[] carried) =>
        new(reader, _ => carried);

    [Fact]
    public void Read_decodes_each_note_type_from_records()
    {
        var reader = Reader();

        var sound = PipBoyHolotape.Read(reader, SoundTape)!;
        Assert.Equal((PipBoyHolotapeKind.Sound, "Audio Tape", "Audio words", SoundTarget), (sound.Kind, sound.Title, sound.Text, sound.Target));
        Assert.True(sound.IsPlayableAudio);
        Assert.Equal(HolotapeKind.Sound, sound.ToTerminalTape().Kind);

        var scene = PipBoyHolotape.Read(reader, SceneTape)!;
        Assert.Equal(PipBoyHolotapeKind.Scene, scene.Kind);
        Assert.True(scene.IsPlayableAudio);

        var program = PipBoyHolotape.Read(reader, ProgramTape)!;
        Assert.Equal((PipBoyHolotapeKind.Program, "TapeGame.swf"), (program.Kind, program.Program));
        Assert.True(program.IsGameProgram);
        Assert.False(program.IsPlayableAudio);
        Assert.Null(program.Target);
        Assert.Equal("TapeGame.swf", program.DisplayText);

        var terminal = PipBoyHolotape.Read(reader, TerminalTape)!;
        Assert.Equal((PipBoyHolotapeKind.Terminal, MenuTarget), (terminal.Kind, terminal.Target));
        Assert.False(terminal.IsPlayableAudio);

        var text = PipBoyHolotape.Read(reader, TextTape)!;
        Assert.Equal(PipBoyHolotapeKind.Text, text.Kind);
        Assert.Equal("Paper words", text.ToNote().Text);
    }

    [Fact]
    public void Read_rejects_missing_and_non_note_records()
    {
        var reader = Reader();

        Assert.Null(PipBoyHolotape.Read(reader, Junk));
        Assert.Null(PipBoyHolotape.Read(reader, "0000FF:a.esm"));
        Assert.Null(PipBoyHolotape.Read(reader, ""));
        Assert.Null(PipBoyHolotape.Read(reader, "  "));
    }

    [Fact]
    public void Carried_keeps_only_carried_notes_sorted_by_title()
    {
        var service = Service(Reader(), SceneTape, Junk, SoundTape, SoundTape);

        Assert.Equal(new[] { SoundTape, SceneTape }, service.Carried().Select(tape => tape.Id));
        Assert.Equal(new[] { "Audio Tape", "Voice Tape" }, service.Notes().Select(note => note.Title));
        Assert.All(service.Notes(), note => Assert.True(note.IsHolotape));
    }

    [Fact]
    public void Play_stop_and_toggle_drive_state_and_events()
    {
        var service = Service(Reader(), SoundTape, SceneTape);
        var raised = new List<PipBoyHolotapeEvent>();
        service.Changed += raised.Add;

        var play = service.Play(SoundTape);

        Assert.Equal(PipBoyHolotapeEventKind.Play, play!.Kind);
        Assert.True(service.HasActivePlayback);
        Assert.True(service.IsPlaying(SoundTape));
        Assert.Equal(SoundTape, service.Playing!.Id);
        Assert.Equal(SoundTape, service.ToRadioTape()!.Id);
        Assert.Equal(PipBoyHolotapeEventKind.Stop, service.Toggle(SoundTape)!.Kind);
        Assert.False(service.HasActivePlayback);
        Assert.Null(service.Stop());
        Assert.Equal(new[] { PipBoyHolotapeEventKind.Play, PipBoyHolotapeEventKind.Stop }, raised.Select(item => item.Kind));
    }

    [Fact]
    public void Terminal_and_text_tapes_inspect_but_do_not_play()
    {
        var service = Service(Reader(), ProgramTape, TerminalTape, TextTape);

        Assert.Null(service.Play(TerminalTape));
        Assert.Null(service.Play(TextTape));
        Assert.False(service.HasActivePlayback);

        Assert.Equal(PipBoyHolotapeEventKind.Inspect, service.Inspect(ProgramTape)!.Kind);
        Assert.Equal(ProgramTape, service.Inspected!.Id);
        Assert.Null(service.Error);
    }

    [Fact]
    public void Missing_or_unreadable_records_refuse_play_without_state()
    {
        var reader = Reader();
        reader.Failing.Add(SoundTape);
        var service = new PipBoyHolotapeService(() => reader, _ => new[] { SoundTape, SceneTape });

        Assert.Null(service.Resolve(SoundTape));
        Assert.Null(service.Play(SoundTape));
        Assert.False(service.HasActivePlayback);
        Assert.False(string.IsNullOrEmpty(service.Error));
        Assert.Equal(new[] { SceneTape }, service.Carried().Select(tape => tape.Id));
        Assert.Null(new PipBoyHolotapeService((IRecordReader?)null, _ => new[] { SoundTape }).Play(SoundTape));
    }

    [Fact]
    public void Data_log_merges_carried_tapes_and_transports_the_selection()
    {
        var carried = new List<string> { SoundTape, ProgramTape };
        var service = new PipBoyHolotapeService(Reader(), _ => carried.ToArray());
        var log = new QuestLogModel(Array.Empty<Quest>(), null, null, null, true, service);
        var view = new NoteListView(log);
        var raised = new List<PipBoyHolotapeEvent>();
        view.HolotapeCommand += raised.Add;

        Assert.True(log.NotesOffered);
        Assert.Equal(new[] { SoundTape, ProgramTape }, log.Notes.Visible.Select(note => note.Id));
        log.SetPage(DataPage.Notes);
        Assert.True(log.Notes.SelectVisible(log.Notes.Visible.ToList().FindIndex(note => note.Id == SoundTape)));
        Assert.Contains("Play tape", view.Hints.Select(hint => hint.Label));
        Assert.True(view.ToggleCurrent());
        Assert.True(service.IsPlaying(SoundTape));
        Assert.Contains("Stop tape", view.Hints.Select(hint => hint.Label));
        Assert.True(view.ToggleCurrent());
        Assert.False(service.HasActivePlayback);

        carried.Remove(SoundTape);
        log.RefreshNotes();
        Assert.Equal(new[] { ProgramTape }, log.Notes.Visible.Select(note => note.Id));
        Assert.Equal(new[] { PipBoyHolotapeEventKind.Play, PipBoyHolotapeEventKind.Stop }, raised.Select(item => item.Kind));
    }

    [Fact]
    public void Inventory_note_actions_play_and_stop_through_the_binding()
    {
        var reader = Reader();
        var service = new PipBoyHolotapeService(reader, _ => new[] { SoundTape, Junk });
        var items = new PlayerItems();
        items.Add(SoundTape, 1);
        items.Add(Junk, 1);
        var weapons = new WeaponController(items);
        var host = new WeaponInventoryHost(weapons, items, _ => null);
        var binding = new InventoryEquipBinding(
            new InventoryEquipDependencies(items, new PlayerEquipment(), weapons, host, Holotapes: service),
            new InventoryEquipRecords(new RecordItems(reader), reader));
        var inventory = binding.NewModel();
        inventory.SetCategory("Misc");
        inventory.View.SelectVisible(inventory.View.Visible.ToList().FindIndex(item => item.Id == SoundTape));
        var view = new InventoryListView(inventory, service);
        var actions = view.CurrentActions();

        Assert.Contains(actions, action => action.Label == "Play tape");
        Assert.Contains(actions, action => action.Label == "View note");
        var play = actions.Single(action => action.Label == "Play tape");
        var command = play.Execute(inventory);
        Assert.Equal(InventoryEventKind.PlayHolotape, command!.Kind);
        var playResult = binding.Handle(command);
        Assert.True(playResult!.Done);
        Assert.True(service.IsPlaying(SoundTape));
        Assert.Contains(view.CurrentActions(), action => action.Label == "Stop tape");
        var stop = view.CurrentActions().Single(action => action.Label == "Stop tape");
        var stopCommand = stop.Execute(inventory);
        Assert.Equal(InventoryEventKind.StopHolotape, stopCommand!.Kind);
        var stopResult = binding.Handle(stopCommand);
        Assert.True(stopResult!.Done);
        Assert.False(service.HasActivePlayback);
    }

    [Fact]
    public void Program_tapes_run_without_becoming_the_playing_tape()
    {
        var service = Service(Reader(), ProgramTape);

        Assert.Equal(PipBoyHolotapeEventKind.Run, service.Toggle(ProgramTape)!.Kind);
        Assert.Equal(PipBoyHolotapeEventKind.Run, service.Toggle(ProgramTape)!.Kind);
        Assert.False(service.HasActivePlayback);
        Assert.Null(service.Error);

        var refusing = new PipBoyHolotapeService(new PipBoyHolotapeSources(Reader(), _ => new[] { ProgramTape }), new StubPlayback(false));
        Assert.Null(refusing.Play(ProgramTape));
        Assert.False(string.IsNullOrEmpty(refusing.Error));
    }

    [Fact]
    public void Accepting_a_program_tape_in_the_data_log_runs_it()
    {
        var service = new PipBoyHolotapeService(Reader(), _ => new[] { ProgramTape });
        var log = new QuestLogModel(Array.Empty<Quest>(), null, null, null, true, service);
        var view = new NoteListView(log);
        var raised = new List<PipBoyHolotapeEvent>();
        view.HolotapeCommand += raised.Add;
        log.SetPage(DataPage.Notes);
        Assert.True(log.Notes.SelectVisible(0));

        Assert.Contains("Play game", view.Hints.Select(hint => hint.Label));
        Assert.True(view.Handle(MenuInputAction.Accept));
        Assert.Equal(PipBoyHolotapeEventKind.Run, Assert.Single(raised).Kind);
    }

    sealed class StubPlayback(bool succeeds) : IPipBoyHolotapePlayback
    {
        public bool TryPlay(PipBoyHolotape tape) => succeeds;
    }

    [Fact]
    public void Play_sets_playing_state_only_after_playback_succeeds()
    {
        var refusing = new PipBoyHolotapeService(new PipBoyHolotapeSources(Reader(), _ => new[] { SoundTape }), new StubPlayback(false));
        var raised = new List<PipBoyHolotapeEvent>();
        refusing.Changed += raised.Add;

        Assert.Null(refusing.Play(SoundTape));
        Assert.False(refusing.HasActivePlayback);
        Assert.Null(refusing.Playing);
        Assert.Empty(raised);
        Assert.False(string.IsNullOrEmpty(refusing.Error));

        var accepting = new PipBoyHolotapeService(new PipBoyHolotapeSources(Reader(), _ => new[] { SoundTape }), new StubPlayback(true));
        Assert.Equal(PipBoyHolotapeEventKind.Play, accepting.Play(SoundTape)!.Kind);
        Assert.True(accepting.IsPlaying(SoundTape));
    }

    [Fact]
    public void Carried_warns_instead_of_silently_dropping_tapes_when_reads_fail()
    {
        var warnings = new List<string>();
        var carriedCalls = 0;
        var sources = new PipBoyHolotapeSources(
            Reader(),
            _ =>
            {
                carriedCalls++;
                if (carriedCalls == 1)
                    throw new InvalidOperationException("carried source broke");
                return new[] { SoundTape };
            },
            warnings.Add);
        var service = new PipBoyHolotapeService(sources);

        Assert.Empty(service.Carried());
        Assert.Contains(warnings, warning => warning.Contains("carried holotapes could not be read", StringComparison.Ordinal));
        Assert.Equal(new[] { SoundTape }, service.Carried().Select(tape => tape.Id));
    }
}
}
