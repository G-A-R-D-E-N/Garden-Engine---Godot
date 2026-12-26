using System.Text;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.RemoteAccess;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.TextTags;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Radicle.Interop;
using Xunit;
using ItemType = Radicle.Interop.Native.TerminalItemType;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;
using CtdaVerdict = global::OpenCommonwealth.Services.Conditions.CtdaVerdict;

namespace OpenCw.Ui.Tests
{

public class HackingMenuTests
{
    static HackingMenuModel Playing(FakeHackingSession session, List<HackingOutcome>? finished = null)
    {
        var model = new HackingMenuModel(session);
        finished ??= new List<HackingOutcome>();
        model.Finished += finished.Add;
        model.Handle(MenuInputAction.Accept);
        Assert.Equal(HackingPhase.Playing, model.Phase);
        return model;
    }

    [Fact]
    public void Board_types_out_at_the_configured_rate_and_accept_reveals_all_of_it()
    {
        var model = new HackingMenuModel(new FakeHackingSession());

        model.Tick(1);
        Assert.Equal(60, model.BoardTyped);
        Assert.Equal(HackingPhase.Typing, model.Phase);
        Assert.Null(model.Highlight);

        model.Handle(MenuInputAction.Accept);

        Assert.Equal(HackingGeometry.Standard.DisplayChars, model.BoardTyped);
        Assert.Equal(HackingPhase.Playing, model.Phase);
        Assert.Equal(0, model.Cursor);
    }

    [Fact]
    public void Cursor_crosses_the_column_seam_on_the_same_row_and_stops_at_the_edges()
    {
        var model = Playing(new FakeHackingSession());

        model.Hover(11);
        model.Handle(MenuInputAction.Right);
        Assert.Equal(192, model.Cursor);

        model.Handle(MenuInputAction.Left);
        Assert.Equal(11, model.Cursor);

        model.Hover(12 * 3 + 11);
        model.Handle(MenuInputAction.Right);
        Assert.Equal(192 + 36, model.Cursor);

        model.Hover(192 + 11);
        model.Handle(MenuInputAction.Right);
        Assert.Equal(192 + 11, model.Cursor);

        model.Hover(0);
        model.Handle(MenuInputAction.Left);
        model.Handle(MenuInputAction.Up);
        Assert.Equal(0, model.Cursor);

        model.Handle(MenuInputAction.Down);
        Assert.Equal(12, model.Cursor);

        model.Hover(15 * 12 + 5);
        model.Handle(MenuInputAction.Down);
        Assert.Equal(15 * 12 + 5, model.Cursor);
    }

    [Fact]
    public void Hover_rejects_cells_outside_the_board()
    {
        var model = Playing(new FakeHackingSession());

        Assert.False(model.Hover(-1));
        Assert.False(model.Hover(384));
        Assert.True(model.Hover(383));
        Assert.Equal(383, model.Cursor);
    }

    [Fact]
    public void Highlight_covers_the_whole_word_under_the_cursor()
    {
        var model = Playing(new FakeHackingSession());

        Assert.Equal("COLD", model.Prompt);

        model.Hover(14);

        Assert.Equal(new HackingHit(12, 4, HackingHitKind.Word), model.Highlight);
        Assert.Equal("CORD", model.Prompt);

        model.Hover(8);
        Assert.Null(model.Highlight);
        Assert.Equal(string.Empty, model.Prompt);
    }

    [Fact]
    public void A_wrong_guess_logs_the_word_the_denial_and_the_likeness_the_session_reported()
    {
        var session = new FakeHackingSession(4);
        var model = Playing(session);

        model.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { new HackingHit(0, 4, HackingHitKind.Word) }, session.Selected);
        Assert.Equal(new[] { "COLD", "Entry denied.", "Likeness=3" }, model.Log);
        Assert.Equal("3 ATTEMPTS LEFT", model.AttemptsText);
        Assert.Equal(HackingPhase.Playing, model.Phase);
    }

    [Fact]
    public void Accepting_with_the_cursor_on_filler_never_asks_the_session()
    {
        var session = new FakeHackingSession();
        var model = Playing(session);
        model.Hover(8);

        model.Handle(MenuInputAction.Accept);

        Assert.Empty(session.Selected);
        Assert.Equal(new[] { model.Options.Strings.Error }, model.Log);
    }

    [Fact]
    public void The_correct_word_holds_for_five_seconds_then_reports_accepted_once()
    {
        var finished = new List<HackingOutcome>();
        var model = Playing(new FakeHackingSession(), finished);
        model.Hover(12);

        model.Handle(MenuInputAction.Accept);

        Assert.Equal(HackingPhase.Accepted, model.Phase);
        Assert.Equal("Access granted.", model.Log[^1]);
        model.Handle(MenuInputAction.Back);
        model.Tick(4.9);
        Assert.Empty(finished);

        model.Tick(0.2);
        model.Tick(1);

        Assert.Equal(new[] { HackingOutcome.Accepted }, finished);
        Assert.Equal(HackingPhase.Closed, model.Phase);
    }

    [Fact]
    public void Running_out_of_attempts_holds_for_three_seconds_then_reports_locked_out()
    {
        var finished = new List<HackingOutcome>();
        var model = Playing(new FakeHackingSession(1), finished);

        model.Handle(MenuInputAction.Accept);

        Assert.Equal(HackingPhase.LockedOut, model.Phase);
        Assert.Equal("Terminal locked.", model.Log[^1]);
        model.Tick(2.9);
        Assert.Empty(finished);

        model.Tick(0.2);

        Assert.Equal(new[] { HackingOutcome.LockedOut }, finished);
    }

    [Fact]
    public void Help_results_from_the_session_are_logged_and_announced_without_costing_the_turn()
    {
        var session = new FakeHackingSession();
        var model = Playing(session);
        var helps = new List<HackingGuessKind>();
        model.HelpUsed += helps.Add;
        session.Scripted.Enqueue(new HackingGuess(HackingGuessKind.DudRemoved));
        session.Scripted.Enqueue(new HackingGuess(HackingGuessKind.AttemptsRestored));
        model.Hover(30);

        model.Handle(MenuInputAction.Accept);
        model.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { HackingGuessKind.DudRemoved, HackingGuessKind.AttemptsRestored }, helps);
        Assert.Equal(new[] { "Dud removed.", "Attempts restored." }, model.Log);
        Assert.Equal(HackingPhase.Playing, model.Phase);
    }

    [Fact]
    public void An_ignored_guess_leaves_the_log_alone()
    {
        var session = new FakeHackingSession();
        var model = Playing(session);
        session.Scripted.Enqueue(new HackingGuess(HackingGuessKind.Ignored));

        model.Handle(MenuInputAction.Accept);

        Assert.Single(session.Selected);
        Assert.Empty(model.Log);
    }

    [Fact]
    public void The_log_keeps_only_the_newest_fifteen_lines()
    {
        var model = Playing(new FakeHackingSession(100));

        for (int i = 0; i < 6; i++)
            model.Handle(MenuInputAction.Accept);

        Assert.Equal(15, model.Log.Count);
        Assert.Equal("Likeness=3", model.Log[^1]);
        Assert.Equal("Entry denied.", model.Log[^2]);
    }

    [Fact]
    public void Back_cancels_while_typing_or_playing_and_only_once()
    {
        var typing = new List<HackingOutcome>();
        var typed = new HackingMenuModel(new FakeHackingSession());
        typed.Finished += typing.Add;
        typed.Handle(MenuInputAction.Back);
        typed.Handle(MenuInputAction.Back);
        Assert.Equal(new[] { HackingOutcome.Cancelled }, typing);

        var finished = new List<HackingOutcome>();
        var playing = Playing(new FakeHackingSession(), finished);
        playing.Handle(MenuInputAction.Back);
        playing.Tick(10);
        Assert.Equal(new[] { HackingOutcome.Cancelled }, finished);
    }

    [Fact]
    public void A_session_that_stops_being_valid_cancels_on_the_next_tick()
    {
        var session = new FakeHackingSession();
        var finished = new List<HackingOutcome>();
        var model = Playing(session, finished);

        session.Valid = false;
        model.Tick(0.1);

        Assert.Equal(new[] { HackingOutcome.Cancelled }, finished);
        Assert.Equal(HackingPhase.Closed, model.Phase);
    }

    [Fact]
    public void Sounds_are_requested_for_hover_on_a_word_and_for_the_result()
    {
        var model = Playing(new FakeHackingSession());
        var sounds = new List<string>();
        model.SoundRequested += sounds.Add;

        model.Hover(13);
        model.Hover(8);
        model.Hover(12);
        model.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "hover_word", "hover_word", "password_good", "terminal.accept" }, sounds);
        Assert.Equal(2, sounds.Count(s => s == "hover_word"));
    }

    [Fact]
    public void Every_validated_word_and_bracket_plays_the_enter_sound_after_its_result_sound_and_an_ignored_guess_plays_none()
    {
        var session = new FakeHackingSession();
        var model = Playing(session);
        var sounds = new List<string>();
        model.SoundRequested += sounds.Add;
        session.Scripted.Enqueue(new HackingGuess(HackingGuessKind.Wrong, 1));
        session.Scripted.Enqueue(new HackingGuess(HackingGuessKind.DudRemoved));
        session.Scripted.Enqueue(new HackingGuess(HackingGuessKind.AttemptsRestored));
        session.Scripted.Enqueue(new HackingGuess(HackingGuessKind.Ignored));
        session.Scripted.Enqueue(new HackingGuess(HackingGuessKind.LockedOut));

        model.Hover(30);
        sounds.Clear();
        for (int i = 0; i < 5; i++)
            model.Handle(MenuInputAction.Accept);

        Assert.Equal(new[]
        {
            "terminal.accept",
            "help_dud", "terminal.accept",
            "help_attempts", "terminal.accept",
            "password_bad", "terminal.accept",
        }, sounds);
    }

    [Fact]
    public void Skipping_the_typing_plays_the_unmapped_skip_cue_and_not_the_enter_sound()
    {
        var model = new HackingMenuModel(new FakeHackingSession());
        var sounds = new List<string>();
        model.SoundRequested += sounds.Add;

        model.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "type_skip" }, sounds);
    }
}

public class RemoteAccessTests
{
    static (RemoteAccessController Ctrl, List<string> Events) Make(string title = "Vault door", string status = "Ready")
    {
        var events = new List<string>();
        var ctrl = RemoteAccessController.TryCreate(title, status, () => events.Add("done"));
        Assert.NotNull(ctrl);
        ctrl!.Finished += _ => events.Add("finished");
        return (ctrl, events);
    }

    [Fact]
    public void It_shows_the_title_and_status_exactly_as_supplied_with_one_close_row()
    {
        var (ctrl, _) = Make("Tür é Access", "Status: Ready");

        Assert.Equal("Tür é Access", ctrl.Title);
        Assert.Equal("Status: Ready", ctrl.Status);
        Assert.Equal(new[] { new MenuTextLine("Status: Ready") }, ctrl.DetailLines);
        Assert.Equal(1, ctrl.Rows.RowCount);
        Assert.Equal(RemoteAccessController.CloseText, ctrl.Rows.RowText(0));
    }

    [Theory]
    [InlineData(null, "status")]
    [InlineData("", "status")]
    [InlineData("   ", "status")]
    [InlineData("title", null)]
    [InlineData("title", "")]
    [InlineData("title", "  ")]
    public void A_missing_or_blank_title_or_status_is_refused(string? title, string? status)
    {
        Assert.Null(RemoteAccessController.TryCreate(title, status, () => { }));
    }

    [Fact]
    public void A_missing_callback_is_refused()
    {
        Assert.Null(RemoteAccessController.TryCreate("title", "status", null));
    }

    [Fact]
    public void SetStatus_replaces_only_the_status_and_ignores_blank_updates()
    {
        var (ctrl, _) = Make();
        var changes = 0;
        ctrl.Changed += () => changes++;

        Assert.True(ctrl.SetStatus("Connected"));

        Assert.Equal("Vault door", ctrl.Title);
        Assert.Equal("Connected", ctrl.Status);
        Assert.Equal(new[] { new MenuTextLine("Connected") }, ctrl.DetailLines);
        Assert.Equal(1, changes);
        Assert.False(ctrl.SetStatus(null));
        Assert.False(ctrl.SetStatus("   "));
        Assert.Equal("Connected", ctrl.Status);
    }

    [Theory]
    [InlineData(MenuInputAction.Accept)]
    [InlineData(MenuInputAction.Back)]
    public void Accept_and_back_close_once_and_report_through_the_callback(MenuInputAction action)
    {
        var (ctrl, events) = Make();

        Assert.True(ctrl.Handle(action));
        Assert.False(ctrl.Handle(action));
        ctrl.Close();

        Assert.Equal(new[] { "finished", "done" }, events);
        Assert.True(ctrl.IsFinished);
    }

    [Fact]
    public void Updates_after_close_are_ignored_and_other_inputs_are_not_handled()
    {
        var (ctrl, events) = Make();

        Assert.False(ctrl.Handle(MenuInputAction.Down));
        Assert.Empty(events);

        ctrl.Close();

        Assert.False(ctrl.SetStatus("Late"));
        Assert.Equal("Ready", ctrl.Status);
    }

    [Fact]
    public void Close_is_the_only_hint()
    {
        var (ctrl, _) = Make();

        Assert.Equal(new[] { new MenuHint(MenuInputAction.Accept, "Close") }, ctrl.Hints);
    }
}

public class TerminalFlowTests
{
    const string Id = "term1";

    static FakeTerminalSource Source()
    {
        var source = new FakeTerminalSource();
        source.Nodes["root"] = FakeTerminalSource.Node("root", "ROBCO", "WELCOME", "Body",
            FakeTerminalSource.Entry("a", "A", TerminalEntryKind.Redraw));
        return source;
    }

    static FakeTerminalSource Locked(FakeHackingSession session)
    {
        var source = Source();
        source.Opening = new TerminalOpening(TerminalOpenStatus.Locked, string.Empty, string.Empty, session);
        return source;
    }

    [Fact]
    public void AFragmentClosingTheMenuDoesNotReopenIt()
    {
        var source = Source();
        var flow = TerminalFlowModel.TryOpen(source, Id, out _)!;
        source.OnRun = flow.Close;
        flow.Handle(MenuInputAction.Accept);
        flow.Handle(MenuInputAction.Accept);
        Assert.Equal(TerminalFlowPhase.Closed, flow.Phase);
        Assert.Equal(TerminalPhase.Closed, flow.Menu!.Phase);
        Assert.Single(source.Runs);
    }

    [Fact]
    public void An_open_terminal_goes_straight_to_the_menu()
    {
        var flow = TerminalFlowModel.TryOpen(Source(), Id, out string reason);

        Assert.NotNull(flow);
        Assert.Equal(string.Empty, reason);
        Assert.Equal(TerminalFlowPhase.Menu, flow!.Phase);
        Assert.NotNull(flow.Menu);
        Assert.Null(flow.Hack);
    }

    [Theory]
    [InlineData(TerminalOpenStatus.Unavailable, "No power.", "No power.")]
    [InlineData(TerminalOpenStatus.LockedOut, "Locked out.", "Locked out.")]
    [InlineData(TerminalOpenStatus.Unavailable, "", TerminalFlowModel.DefaultFailure)]
    [InlineData(TerminalOpenStatus.Locked, "", TerminalFlowModel.DefaultFailure)]
    public void Refused_terminals_return_no_flow_and_the_sources_reason(TerminalOpenStatus status, string given, string expected)
    {
        var source = Source();
        source.Opening = new TerminalOpening(status, "root", given);

        var flow = TerminalFlowModel.TryOpen(source, Id, out string reason);

        Assert.Null(flow);
        Assert.Equal(expected, reason);
    }

    [Fact]
    public void An_open_terminal_whose_root_node_is_missing_is_refused()
    {
        var source = Source();
        source.Opening = new TerminalOpening(TerminalOpenStatus.Open, "gone");

        var flow = TerminalFlowModel.TryOpen(source, Id, out string reason);

        Assert.Null(flow);
        Assert.Equal(TerminalFlowModel.DefaultFailure, reason);
    }

    [Fact]
    public void A_locked_terminal_types_its_login_line_then_hands_over_to_hacking()
    {
        var flow = TerminalFlowModel.TryOpen(Locked(new FakeHackingSession()), Id, out _)!;

        Assert.Equal(TerminalFlowPhase.Login, flow.Phase);
        flow.Tick(0.1);
        Assert.Equal("PASSWO", flow.LoginText);
        Assert.Equal(TerminalFlowPhase.Login, flow.Phase);

        flow.Tick(1);

        Assert.Equal(TerminalFlowPhase.Hacking, flow.Phase);
        Assert.Equal("PASSWORD REQUIRED", flow.LoginText);
    }

    [Fact]
    public void Accept_skips_the_login_typing()
    {
        var flow = TerminalFlowModel.TryOpen(Locked(new FakeHackingSession()), Id, out _)!;

        flow.Handle(MenuInputAction.Accept);

        Assert.Equal(TerminalFlowPhase.Hacking, flow.Phase);
    }

    [Fact]
    public void Cracking_the_password_reopens_the_source_and_enters_the_menu()
    {
        var source = Locked(new FakeHackingSession());
        var flow = TerminalFlowModel.TryOpen(source, Id, out _)!;
        flow.Handle(MenuInputAction.Accept);
        flow.Handle(MenuInputAction.Accept);
        flow.Hack!.Hover(12);

        flow.Handle(MenuInputAction.Accept);
        Assert.Equal(TerminalFlowPhase.Hacking, flow.Phase);
        flow.Tick(5.1);

        Assert.Equal(new[] { HackingOutcome.Accepted }, source.Hacks);
        Assert.Equal(HackingOutcome.Accepted, flow.LastHackOutcome);
        Assert.Equal(TerminalFlowPhase.Menu, flow.Phase);
        Assert.NotNull(flow.Menu);
        Assert.Equal("root", flow.Menu!.NodeId);
    }

    [Fact]
    public void Being_locked_out_reports_to_the_source_and_closes_the_flow()
    {
        var source = Locked(new FakeHackingSession(1));
        var flow = TerminalFlowModel.TryOpen(source, Id, out _)!;
        int closed = 0;
        flow.Closed += () => closed++;
        flow.Handle(MenuInputAction.Accept);
        flow.Handle(MenuInputAction.Accept);

        flow.Handle(MenuInputAction.Accept);
        flow.Tick(3.1);
        flow.Tick(3.1);

        Assert.Equal(new[] { HackingOutcome.LockedOut }, source.Hacks);
        Assert.Equal(TerminalFlowPhase.Closed, flow.Phase);
        Assert.Null(flow.Menu);
        Assert.Equal(1, closed);
    }

    [Fact]
    public void Backing_out_of_hacking_reports_cancelled_and_closes()
    {
        var source = Locked(new FakeHackingSession());
        var flow = TerminalFlowModel.TryOpen(source, Id, out _)!;
        flow.Handle(MenuInputAction.Accept);

        flow.Handle(MenuInputAction.Back);

        Assert.Equal(new[] { HackingOutcome.Cancelled }, source.Hacks);
        Assert.Equal(TerminalFlowPhase.Closed, flow.Phase);
    }

    [Fact]
    public void Backing_out_of_the_login_line_closes_without_telling_the_source_about_a_hack()
    {
        var source = Locked(new FakeHackingSession());
        var flow = TerminalFlowModel.TryOpen(source, Id, out _)!;

        flow.Handle(MenuInputAction.Back);

        Assert.Equal(TerminalFlowPhase.Closed, flow.Phase);
        Assert.Empty(source.Hacks);
    }

    [Fact]
    public void The_source_going_invalid_closes_the_flow_in_every_phase()
    {
        var login = Locked(new FakeHackingSession());
        var loginFlow = TerminalFlowModel.TryOpen(login, Id, out _)!;
        login.Valid = false;
        loginFlow.Tick(0.1);
        Assert.Equal(TerminalFlowPhase.Closed, loginFlow.Phase);

        var menuSource = Source();
        var menuFlow = TerminalFlowModel.TryOpen(menuSource, Id, out _)!;
        menuSource.Valid = false;
        menuFlow.Tick(0.1);
        Assert.Equal(TerminalFlowPhase.Closed, menuFlow.Phase);

        var hack = Locked(new FakeHackingSession());
        var hackFlow = TerminalFlowModel.TryOpen(hack, Id, out _)!;
        hackFlow.Handle(MenuInputAction.Accept);
        hack.Valid = false;
        hackFlow.Tick(0.1);
        Assert.Equal(TerminalFlowPhase.Closed, hackFlow.Phase);
    }

    [Fact]
    public void The_source_going_invalid_during_the_accepted_hold_still_closes_the_flow()
    {
        var source = Locked(new FakeHackingSession());
        var flow = TerminalFlowModel.TryOpen(source, Id, out _)!;
        int closed = 0;
        flow.Closed += () => closed++;
        flow.Handle(MenuInputAction.Accept);
        flow.Handle(MenuInputAction.Accept);
        flow.Hack!.Hover(12);
        flow.Handle(MenuInputAction.Accept);
        Assert.Equal(HackingPhase.Accepted, flow.Hack.Phase);

        source.Valid = false;
        for (int i = 0; i < 5; i++)
            flow.Tick(0.1);

        Assert.Equal(TerminalFlowPhase.Closed, flow.Phase);
        Assert.Equal(HackingPhase.Closed, flow.Hack.Phase);
        Assert.Equal(new[] { HackingOutcome.Cancelled }, source.Hacks);
        Assert.Equal(1, closed);
    }

    [Fact]
    public void Closing_the_flow_while_hacking_reports_cancelled_to_the_source()
    {
        var source = Locked(new FakeHackingSession());
        var flow = TerminalFlowModel.TryOpen(source, Id, out _)!;
        int closed = 0;
        flow.Closed += () => closed++;
        flow.Handle(MenuInputAction.Accept);

        flow.Close();

        Assert.Equal(new[] { HackingOutcome.Cancelled }, source.Hacks);
        Assert.Equal(HackingPhase.Closed, flow.Hack!.Phase);
        Assert.Equal(TerminalFlowPhase.Closed, flow.Phase);
        Assert.Equal(1, closed);
    }

    [Fact]
    public void Leaving_the_top_menu_closes_the_flow_exactly_once()
    {
        var flow = TerminalFlowModel.TryOpen(Source(), Id, out _)!;
        int closed = 0;
        flow.Closed += () => closed++;
        flow.Handle(MenuInputAction.Accept);

        flow.Handle(MenuInputAction.Back);
        flow.Handle(MenuInputAction.Back);
        flow.Close();

        Assert.Equal(TerminalFlowPhase.Closed, flow.Phase);
        Assert.Equal(1, closed);
    }

    [Fact]
    public void Sounds_and_changes_from_the_inner_models_surface_on_the_flow()
    {
        var flow = TerminalFlowModel.TryOpen(Source(), Id, out _)!;
        var sounds = new List<string>();
        int changes = 0;
        flow.SoundRequested += sounds.Add;
        flow.Changed += () => changes++;

        flow.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "type_skip", "type_loop_stop" }, sounds);
        Assert.Equal(1, changes);
    }
}

public class TerminalMenuTests
{
    const string Id = "term1";

    static FakeTerminalSource Source()
    {
        var source = new FakeTerminalSource();
        source.Nodes["root"] = FakeTerminalSource.Node("root", "ROBCO", "WELCOME USER", "Select an entry.",
            FakeTerminalSource.Entry("notes", "Notes", target: "notes"),
            FakeTerminalSource.Entry("log", "Read log", TerminalEntryKind.Text, page: "Log text", response: "Opening"),
            FakeTerminalSource.Entry("reset", "Reset", TerminalEntryKind.ReturnToTop),
            FakeTerminalSource.Entry("locked", "Locked", target: "notes", unavailable: "Needs access"),
            FakeTerminalSource.Entry("image", "Img", TerminalEntryKind.Image),
            FakeTerminalSource.Entry("weird", "Weird", TerminalEntryKind.Unsupported),
            FakeTerminalSource.Entry("slow", "Slow", TerminalEntryKind.Redraw, response: new string('x', 400)));
        source.Nodes["notes"] = FakeTerminalSource.Node("notes", "NOTES", "WELCOME USER", "Notes body",
            FakeTerminalSource.Entry("top", "Back to top", TerminalEntryKind.ReturnToTop),
            FakeTerminalSource.Entry("again", "Again", TerminalEntryKind.Redraw));
        return source;
    }

    static TerminalMenuModel Ready(FakeTerminalSource source, TerminalOptions? options = null)
    {
        var model = new TerminalMenuModel(source, Id, "root", options);
        model.Handle(MenuInputAction.Accept);
        Assert.Equal(TerminalPhase.Ready, model.Phase);
        return model;
    }

    static void Run(TerminalMenuModel model, int index)
    {
        Assert.True(model.Activate(index));
        Assert.True(model.IsBusy);
        model.Tick(1);
        Assert.False(model.IsBusy);
    }

    static void Skip(TerminalMenuModel model)
    {
        model.Handle(MenuInputAction.Accept);
        Assert.Equal(TerminalPhase.Ready, model.Phase);
    }

    static int Revealed(TerminalMenuModel model) =>
        model.Header.Length + model.Welcome.Length + model.Body.Length
        + Enumerable.Range(0, model.Entries.Count).Sum(i => model.EntryText(i).Length);

    [Theory]
    [InlineData(30)]
    [InlineData(144)]
    public void Typing_reveals_whole_characters_at_the_configured_rate_for_any_frame_rate(int fps)
    {
        var model = new TerminalMenuModel(Source(), Id, "root");

        for (int i = 0; i < fps; i++)
            model.Tick(1.0 / fps);

        Assert.Equal(TerminalPhase.Typing, model.Phase);
        Assert.Equal(60, Revealed(model));
    }

    [Fact]
    public void Accept_while_typing_shows_everything_and_does_not_run_an_entry()
    {
        var source = Source();
        var model = new TerminalMenuModel(source, Id, "root");

        model.Handle(MenuInputAction.Accept);

        Assert.Equal(TerminalPhase.Ready, model.Phase);
        Assert.Equal("ROBCO", model.Header);
        Assert.Equal("Notes", model.EntryText(0));
        Assert.Empty(source.Runs);
    }

    [Fact]
    public void Submenu_entry_runs_through_the_source_then_pushes_and_back_pops()
    {
        var source = Source();
        var model = Ready(source);

        Run(model, 0);

        Assert.Equal(new[] { "root/notes" }, source.Runs);
        Assert.Equal("notes", model.NodeId);
        Assert.Equal(1, model.Depth);
        Skip(model);
        Assert.Equal("NOTES", model.Header);

        model.Handle(MenuInputAction.Back);

        Assert.Equal("root", model.NodeId);
        Assert.Equal(0, model.Depth);
    }

    [Fact]
    public void Selection_is_remembered_per_node_across_visits()
    {
        var model = Ready(Source());
        Run(model, 0);
        Skip(model);
        model.Handle(MenuInputAction.Down);
        Assert.Equal(1, model.SelectedIndex);

        model.Handle(MenuInputAction.Back);
        Skip(model);
        Assert.Equal(0, model.SelectedIndex);
        Run(model, 0);
        Skip(model);

        Assert.Equal(1, model.SelectedIndex);
    }

    [Fact]
    public void Return_to_top_clears_the_whole_stack()
    {
        var model = Ready(Source());
        Run(model, 0);
        Skip(model);
        Assert.Equal(1, model.Depth);

        Run(model, 0);

        Assert.Equal("root", model.NodeId);
        Assert.Equal(0, model.Depth);
    }

    [Fact]
    public void Cursor_wraps_in_both_directions()
    {
        var model = Ready(Source());

        model.Handle(MenuInputAction.Up);
        Assert.Equal(6, model.SelectedIndex);

        model.Handle(MenuInputAction.Down);
        Assert.Equal(0, model.SelectedIndex);
    }

    [Fact]
    public void Text_entry_shows_its_page_and_accept_or_back_returns_to_the_node()
    {
        var model = Ready(Source());
        model.Select(1);

        Run(model, 1);
        Skip(model);

        Assert.True(model.IsShowingText);
        Assert.Equal("Log text", model.Body);
        Assert.Empty(model.Entries);
        Assert.Equal(-1, model.SelectedIndex);

        model.Handle(MenuInputAction.Accept);

        Assert.False(model.IsShowingText);
        Assert.Equal("root", model.NodeId);

        Skip(model);
        Run(model, 1);
        Skip(model);
        model.Handle(MenuInputAction.Back);
        Assert.False(model.IsShowingText);
        Assert.Equal(7, model.Entries.Count);
    }

    [Fact]
    public void Busy_hold_waits_for_the_minimum_even_when_the_response_is_typed()
    {
        var model = Ready(Source());
        model.Select(2);

        Assert.True(model.Activate(2));
        model.Tick(0.49);
        Assert.True(model.IsBusy);

        model.Tick(0.02);
        Assert.False(model.IsBusy);
    }

    [Fact]
    public void Busy_hold_ends_at_the_maximum_when_the_response_is_still_typing()
    {
        var source = Source();
        var model = Ready(source);
        model.Select(6);

        Assert.True(model.Activate(6));
        model.Tick(1);
        Assert.Equal(new string('x', 60), model.Prompt);
        model.Tick(3.9);
        Assert.True(model.IsBusy);
        model.Tick(0.2);

        Assert.False(model.IsBusy);
        Assert.Equal(TerminalPhase.Typing, model.Phase);
    }

    [Fact]
    public void Input_is_ignored_while_busy_so_an_entry_runs_once()
    {
        var source = Source();
        var model = Ready(source);
        model.Select(6);
        model.Activate(6);

        model.Handle(MenuInputAction.Accept);
        model.Handle(MenuInputAction.Down);
        model.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "root/slow" }, source.Runs);
        Assert.Equal(6, model.SelectedIndex);
    }

    [Fact]
    public void Unavailable_entry_shows_its_reason_and_never_reaches_the_source()
    {
        var source = Source();
        var model = Ready(source);

        model.Select(3);

        Assert.Equal("Needs access", model.Prompt);
        Assert.False(model.IsEntryAvailable(3));
        Assert.False(model.Activate(3));
        model.Handle(MenuInputAction.Accept);
        Assert.Equal(TerminalPhase.Ready, model.Phase);
        Assert.Empty(source.Runs);

        model.Select(5);
        Assert.Equal("Unsupported action", model.Prompt);
        Assert.False(model.Activate(5));
        Assert.True(model.IsEntryAvailable(0));
    }

    [Fact]
    public void Image_entry_shows_the_fallback_text()
    {
        var model = Ready(Source());
        model.Select(4);

        Run(model, 4);
        Skip(model);

        Assert.True(model.IsShowingText);
        Assert.Equal(new TerminalOptions().ImageText, model.Body.Replace("\n", " "));
    }

    [Fact]
    public void Long_body_is_paged_and_entries_appear_only_on_the_last_page()
    {
        var source = new FakeTerminalSource();
        string body = string.Join('\n', Enumerable.Range(1, 30).Select(n => "line " + n));
        source.Nodes["root"] = FakeTerminalSource.Node("root", "H", "W", body,
            FakeTerminalSource.Entry("a", "A", TerminalEntryKind.Redraw));
        var model = Ready(source);

        Assert.Equal(3, model.PageCount);
        Assert.Equal(0, model.Page);
        Assert.Empty(model.Entries);

        model.Handle(MenuInputAction.Accept);
        Skip(model);
        Assert.Equal(1, model.Page);
        Assert.Empty(model.Entries);

        model.Handle(MenuInputAction.PageDown);
        Skip(model);
        Assert.Equal(2, model.Page);
        Assert.Single(model.Entries);

        model.Handle(MenuInputAction.PageUp);
        Assert.Equal(1, model.Page);
    }

    [Fact]
    public void Back_at_depth_zero_closes_exactly_once()
    {
        var model = Ready(Source());
        int closed = 0;
        model.Closed += () => closed++;

        model.Handle(MenuInputAction.Back);
        model.Handle(MenuInputAction.Back);

        Assert.Equal(TerminalPhase.Closed, model.Phase);
        Assert.Equal(1, closed);
    }

    [Fact]
    public void A_closed_terminal_shows_no_entries()
    {
        var model = Ready(Source());
        Assert.True(model.EntriesVisible);

        model.Handle(MenuInputAction.Back);

        Assert.Equal(TerminalPhase.Closed, model.Phase);
        Assert.False(model.EntriesVisible);
        Assert.Empty(model.Entries);
        Assert.Equal(-1, model.SelectedIndex);
    }

    [Fact]
    public void Missing_node_closes_the_terminal()
    {
        var source = Source();
        source.Nodes.Remove("notes");
        var model = Ready(source);
        model.Select(0);
        model.Activate(0);

        model.Tick(1);

        Assert.Equal(TerminalPhase.Closed, model.Phase);
    }

    [Fact]
    public void Terminal_closes_on_the_next_tick_once_the_source_is_no_longer_valid()
    {
        var source = Source();
        var model = Ready(source);

        source.Valid = false;
        model.Tick(0.1);

        Assert.Equal(TerminalPhase.Closed, model.Phase);
    }

    [Fact]
    public void Hints_reflect_depth_and_paging()
    {
        var model = Ready(Source());
        Assert.Equal("Exit", model.Hints.Single(h => h.Action == MenuInputAction.Back).Label);

        Run(model, 0);
        Skip(model);

        Assert.Equal("Back", model.Hints.Single(h => h.Action == MenuInputAction.Back).Label);
    }
}

public class TerminalGap9Tests
{
    const string Id = "term1";

    static FakeTerminalSource Single(string body, params TerminalEntry[] entries)
    {
        var source = new FakeTerminalSource();
        source.Nodes["root"] = FakeTerminalSource.Node("root", "H", "W", body, entries);
        return source;
    }

    static TerminalEntry Plain(int i, string? response = null) =>
        FakeTerminalSource.Entry($"e{i}", $"Entry {i}", TerminalEntryKind.Redraw, response: response);

    static TerminalMenuModel Ready(FakeTerminalSource source, TerminalOptions? options = null)
    {
        var model = new TerminalMenuModel(source, Id, "root", options);
        model.Handle(MenuInputAction.Accept);
        Assert.Equal(TerminalPhase.Ready, model.Phase);
        return model;
    }

    [Fact]
    public void The_default_busy_window_is_half_a_second_to_five_seconds()
    {
        var options = new TerminalOptions();

        Assert.Equal(0.5, options.BusyMinimum);
        Assert.Equal(5.0, options.BusyMaximum);
    }

    [Fact]
    public void An_entry_with_nothing_to_type_still_stays_busy_for_the_minimum_time()
    {
        var model = Ready(Single("", Plain(0)), new TerminalOptions { BusyMinimum = 2, BusyMaximum = 4 });
        Assert.True(model.Activate(0));
        Assert.True(model.IsBusy);

        model.Tick(1.5);
        model.Tick(0.25);
        Assert.True(model.IsBusy);
        Assert.Equal(TerminalPhase.Busy, model.Phase);

        model.Tick(0.25);
        Assert.False(model.IsBusy);
        Assert.Equal(TerminalPhase.Typing, model.Phase);
    }

    [Fact]
    public void A_typed_response_waits_for_the_default_minimum_before_the_entry_applies()
    {
        var model = Ready(Single("", Plain(0, "Hi")));
        model.Activate(0);

        model.Tick(0.25);
        Assert.True(model.IsBusy);
        Assert.Equal("Hi", model.Prompt);

        model.Tick(0.25);
        Assert.False(model.IsBusy);
        Assert.Equal(string.Empty, model.Prompt);
    }

    [Fact]
    public void A_response_that_never_finishes_typing_is_cut_off_at_the_maximum()
    {
        var model = Ready(Single("", Plain(0, new string('x', 600))), new TerminalOptions { BusyMaximum = 1.5 });
        model.Activate(0);

        model.Tick(1.25);
        Assert.True(model.IsBusy);
        Assert.Equal(new string('x', 75), model.Prompt);

        model.Tick(0.25);
        Assert.False(model.IsBusy);
        Assert.Equal(TerminalPhase.Typing, model.Phase);
    }

    [Fact]
    public void A_response_shows_the_text_a_fragment_set_while_it_ran()
    {
        var source = Single("", Plain(0, "Old"));
        var model = Ready(source);
        source.OnRun = () => source.Nodes["root"] = FakeTerminalSource.Node("root", "H", "W", "",
            FakeTerminalSource.Entry("e0", "Entry 0", TerminalEntryKind.Redraw, response: "New"));

        model.Activate(0);
        model.Tick(0.25);
        Assert.Equal("New", model.Prompt);
    }

    [Fact]
    public void With_the_default_maximum_a_long_response_applies_at_five_seconds()
    {
        var model = Ready(Single("", Plain(0, new string('x', 400))));
        model.Activate(0);

        model.Tick(4.75);
        Assert.True(model.IsBusy);
        Assert.Equal(new string('x', 285), model.Prompt);

        model.Tick(0.25);
        Assert.False(model.IsBusy);
    }

    [Fact]
    public void Entries_appear_only_on_the_last_page_of_a_node_body()
    {
        var source = Single("a\nb\nc\nd\ne", Plain(0), Plain(1));
        var model = new TerminalMenuModel(source, Id, "root", new TerminalOptions { PageLines = 2 });
        Assert.Equal(3, model.PageCount);
        Assert.True(model.IsTyping);
        Assert.False(model.EntriesVisible);

        model.Handle(MenuInputAction.Accept);
        Assert.False(model.IsTyping);
        Assert.Equal(0, model.Page);
        Assert.False(model.EntriesVisible);
        Assert.Empty(model.Entries);
        Assert.Equal(-1, model.SelectedIndex);
        Assert.Equal(string.Empty, model.EntryText(0));
        Assert.False(model.IsEntryAvailable(0));
        Assert.False(model.Select(0));
        Assert.False(model.Activate(0));
        Assert.Equal("a\nb", model.Body);

        model.Handle(MenuInputAction.PageDown);
        Assert.True(model.IsTyping);
        model.Handle(MenuInputAction.Accept);
        Assert.Equal(1, model.Page);
        Assert.False(model.EntriesVisible);
        Assert.Equal("c\nd", model.Body);

        model.Handle(MenuInputAction.Right);
        Assert.True(model.IsTyping);
        model.Handle(MenuInputAction.Accept);
        Assert.Equal(2, model.Page);
        Assert.True(model.EntriesVisible);
        Assert.Equal(new[] { "e0", "e1" }, model.Entries.Select(e => e.Id).ToArray());
        Assert.Equal(0, model.SelectedIndex);
        Assert.Equal("Entry 1", model.EntryText(1));
        Assert.True(model.IsEntryAvailable(1));
        Assert.Equal("e", model.Body);

        model.Handle(MenuInputAction.PageUp);
        model.Handle(MenuInputAction.Accept);
        Assert.Equal(1, model.Page);
        Assert.False(model.EntriesVisible);
        Assert.Equal(-1, model.SelectedIndex);
    }

    [Fact]
    public void A_terminal_whose_root_node_is_missing_closes_at_once_with_no_entries()
    {
        var model = new TerminalMenuModel(new FakeTerminalSource(), Id, "root");

        Assert.Equal(TerminalPhase.Closed, model.Phase);
        Assert.False(model.IsTyping);
        Assert.False(model.EntriesVisible);
        Assert.Empty(model.Entries);
        Assert.Equal(-1, model.SelectedIndex);
        Assert.Equal(string.Empty, model.EntryText(0));
        Assert.False(model.IsEntryAvailable(0));
    }

    [Fact]
    public void Accept_on_an_earlier_page_turns_the_page_instead_of_running_an_entry()
    {
        var source = Single("a\nb\nc", Plain(0));
        var model = Ready(source, new TerminalOptions { PageLines = 2 });

        model.Handle(MenuInputAction.Accept);

        Assert.Equal(1, model.Page);
        Assert.True(model.IsTyping);
        Assert.Empty(source.Runs);
        Assert.Equal(
            new[] { MenuInputAction.Accept, MenuInputAction.PageUp, MenuInputAction.PageDown, MenuInputAction.Back },
            model.Hints.Select(h => h.Action).ToArray());
    }

    [Fact]
    public void A_text_page_hides_the_entries_until_back_returns_to_the_node()
    {
        var source = new FakeTerminalSource();
        source.Nodes["root"] = FakeTerminalSource.Node("root", "H", "W", "Body",
            FakeTerminalSource.Entry("log", "Read log", TerminalEntryKind.Text, page: "Log text"));
        var model = Ready(source);
        Assert.True(model.EntriesVisible);

        model.Activate(0);
        model.Tick(1);
        Assert.True(model.IsShowingText);
        Assert.True(model.IsTyping);
        Assert.False(model.EntriesVisible);
        Assert.Empty(model.Entries);
        Assert.Equal(-1, model.SelectedIndex);
        Assert.Equal(string.Empty, model.Body);

        model.Handle(MenuInputAction.Accept);
        Assert.False(model.IsTyping);
        Assert.Equal("Log text", model.Body);
        Assert.Equal("Back", model.Hints.Last().Label);

        model.Handle(MenuInputAction.Back);
        model.Handle(MenuInputAction.Accept);
        Assert.False(model.IsShowingText);
        Assert.True(model.EntriesVisible);
        Assert.Equal(0, model.SelectedIndex);
        Assert.Equal("Exit", model.Hints.Last().Label);
    }

    [Fact]
    public void Typing_ends_when_everything_has_been_revealed_and_a_closed_terminal_is_not_typing()
    {
        var model = new TerminalMenuModel(Single("", Plain(0)), Id, "root");
        Assert.True(model.IsTyping);
        Assert.Equal(TerminalPhase.Typing, model.Phase);

        model.Tick(1);
        Assert.False(model.IsTyping);
        Assert.Equal(TerminalPhase.Ready, model.Phase);
        Assert.Equal("H", model.Header);
        Assert.Equal("W", model.Welcome);
        Assert.Equal("Entry 0", model.EntryText(0));

        var closing = new TerminalMenuModel(Single("", Plain(0)), Id, "root");
        closing.Close();
        Assert.False(closing.IsTyping);
        Assert.Equal(TerminalPhase.Closed, closing.Phase);
    }

    sealed class GridSession : IHackingSession
    {
        public HackingGeometry Geometry { get; } = new(3, 4, 5);
        public int MaxAttempts => 4;
        public int AttemptsRemaining => 4;
        public bool StillValid => true;
        public char CellAt(int index) => '.';
        public HackingHit? HitAt(int index) => null;
        public HackingGuess Select(HackingHit hit) => new(HackingGuessKind.Ignored);
    }

    static HackingMenuModel Playing(IHackingSession session, HackingOptions? options = null, List<HackingOutcome>? finished = null)
    {
        var model = new HackingMenuModel(session, options);
        model.Finished += (finished ??= new List<HackingOutcome>()).Add;
        model.Handle(MenuInputAction.Accept);
        Assert.Equal(HackingPhase.Playing, model.Phase);
        return model;
    }

    [Fact]
    public void The_standard_board_is_two_columns_of_sixteen_rows_of_twelve_cells()
    {
        var geometry = HackingGeometry.Standard;

        Assert.Equal(new HackingGeometry(2, 16, 12), geometry);
        Assert.Equal(192, geometry.CellsPerColumn);
        Assert.Equal(384, geometry.Cells);
    }

    [Fact]
    public void A_board_with_another_shape_types_out_and_moves_the_cursor_by_its_own_column_size()
    {
        var geometry = new GridSession().Geometry;
        Assert.Equal(20, geometry.CellsPerColumn);
        Assert.Equal(60, geometry.Cells);

        var model = new HackingMenuModel(new GridSession());
        model.Tick(0.5);
        Assert.Equal(30, model.BoardTyped);
        model.Tick((geometry.DisplayChars - 30 + 0.5) / 60.0);
        Assert.Equal(geometry.DisplayChars, model.BoardTyped);
        Assert.Equal(HackingPhase.Playing, model.Phase);
        Assert.Equal(0, model.Cursor);

        model.Hover(4);
        model.Handle(MenuInputAction.Right);
        Assert.Equal(20, model.Cursor);

        model.Hover(24);
        model.Handle(MenuInputAction.Right);
        Assert.Equal(40, model.Cursor);

        model.Handle(MenuInputAction.Left);
        Assert.Equal(24, model.Cursor);

        model.Hover(44);
        model.Handle(MenuInputAction.Right);
        Assert.Equal(44, model.Cursor);

        model.Hover(35);
        model.Handle(MenuInputAction.Down);
        Assert.Equal(35, model.Cursor);

        model.Hover(30);
        model.Handle(MenuInputAction.Left);
        Assert.Equal(14, model.Cursor);

        Assert.True(model.Hover(59));
        Assert.False(model.Hover(60));
    }

    [Fact]
    public void The_default_options_and_strings_are_pinned()
    {
        var options = new HackingOptions();

        Assert.Equal(60.0, options.CharsPerSecond);
        Assert.Equal(5.0, options.AcceptedHold);
        Assert.Equal(3.0, options.LockedOutHold);
        Assert.Equal(15, options.LogLines);
        Assert.Equal(34, options.LogColumns);
        Assert.Equal("PASSWORD REQUIRED", options.Strings.Login);
        Assert.Equal("ATTEMPTS LEFT", options.Strings.Attempts);
        Assert.Equal("Entry denied.", options.Strings.Denied);
        Assert.Equal("Likeness={0}", options.Strings.Likeness);
        Assert.Equal("Access granted.", options.Strings.Granted);
        Assert.Equal("Terminal locked.", options.Strings.LockedOut);
        Assert.Equal("Dud removed.", options.Strings.DudRemoved);
        Assert.Equal("Attempts restored.", options.Strings.Restored);
    }

    [Fact]
    public void A_shorter_accepted_hold_and_a_custom_granted_text_apply()
    {
        var finished = new List<HackingOutcome>();
        var options = new HackingOptions { AcceptedHold = 1, Strings = new HackingStrings { Granted = "OK" } };
        var model = Playing(new FakeHackingSession(), options, finished);
        model.Hover(12);

        model.Handle(MenuInputAction.Accept);
        model.Tick(0.75);

        Assert.Equal(new[] { "CORD", "OK" }, model.Log);
        Assert.Empty(finished);
        model.Tick(0.25);
        Assert.Equal(new[] { HackingOutcome.Accepted }, finished);
    }

    [Fact]
    public void A_shorter_locked_out_hold_and_custom_locked_out_text_apply()
    {
        var finished = new List<HackingOutcome>();
        var options = new HackingOptions { LockedOutHold = 0.5, Strings = new HackingStrings { LockedOut = "LOCKED", Denied = "NO" } };
        var model = Playing(new FakeHackingSession(1), options, finished);

        model.Handle(MenuInputAction.Accept);
        model.Tick(0.25);

        Assert.Equal(new[] { "COLD", "NO", "LOCKED" }, model.Log);
        Assert.Empty(finished);
        model.Tick(0.25);
        Assert.Equal(new[] { HackingOutcome.LockedOut }, finished);
    }

    [Fact]
    public void The_log_keeps_the_configured_number_of_lines_and_the_likeness_text_is_formatted()
    {
        var options = new HackingOptions { LogLines = 4, Strings = new HackingStrings { Likeness = "L{0}", Denied = "NO" } };
        var model = Playing(new FakeHackingSession(100), options);

        model.Handle(MenuInputAction.Accept);
        model.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "L3", "COLD", "NO", "L3" }, model.Log);
    }

    [Fact]
    public void A_likeness_text_with_stray_braces_is_shown_as_written()
    {
        var options = new HackingOptions { LogLines = 4, Strings = new HackingStrings { Likeness = "{ L{0} }", Denied = "NO" } };
        var model = Playing(new FakeHackingSession(100), options);

        model.Handle(MenuInputAction.Accept);
        model.Handle(MenuInputAction.Accept);

        Assert.Contains("{ L3 }", model.Log);
    }

    [Fact]
    public void Log_messages_wrap_at_the_configured_column_count()
    {
        var model = Playing(new FakeHackingSession(100), new HackingOptions { LogColumns = 10 });

        model.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "COLD", "Entry", "denied.", "Likeness=3" }, model.Log);
    }

    [Fact]
    public void Help_results_use_the_configured_texts_and_the_attempts_label_is_configurable()
    {
        var session = new FakeHackingSession();
        var strings = new HackingStrings { DudRemoved = "Dud gone", Restored = "Tries back", Attempts = "TRIES" };
        var model = Playing(session, new HackingOptions { Strings = strings });
        session.Scripted.Enqueue(new HackingGuess(HackingGuessKind.DudRemoved));
        session.Scripted.Enqueue(new HackingGuess(HackingGuessKind.AttemptsRestored));
        model.Hover(30);

        model.Handle(MenuInputAction.Accept);
        model.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "Dud gone", "Tries back" }, model.Log);
        Assert.Equal("4 TRIES", model.AttemptsText);
    }
}

public sealed class TerminalSceneTests
{
    const string Ref = "000800:A.esp";
    const string Base = "000900:A.esp";

    static readonly IReadOnlySet<string> Terminals = new HashSet<string> { "terminals" };

    sealed class Records : ITerminalRecords
    {
        public bool HasKey { get; set; }

        public TerminalRecord? Terminal(string baseKey) =>
            new(default, default, default, default, [], [], []);

        public TerminalPlacement? Placement(string refKey) => new(Base, TerminalLockState.Password, 0, "Nope.", HasKey);
    }

    sealed class Words : IHackingWords
    {
        public IReadOnlyList<string> OfLength(int length) =>
            length == 4 ? ["CORD", "BARK", "DARK", "LARK", "PARK", "MARK", "HARK", "WORD", "FORD", "LORD", "BORD", "TORD", "NARK", "SARK", "YARK", "WARK"] : [];
    }

    sealed class Spy(ITerminalSource inner) : ITerminalSource
    {
        public IHackingSession? Last { get; private set; }

        public TerminalOpening Open(string terminalId)
        {
            var opening = inner.Open(terminalId);
            if (opening.Hack is not null) Last = opening.Hack;
            return opening;
        }

        public TerminalNode? Node(string terminalId, string nodeId) => inner.Node(terminalId, nodeId);

        public bool IsValid(string terminalId) => inner.IsValid(terminalId);

        public void EntryRun(string terminalId, string nodeId, string entryId) => inner.EntryRun(terminalId, nodeId, entryId);

        public void HackFinished(string terminalId, HackingOutcome outcome) => inner.HackFinished(terminalId, outcome);
    }

    sealed class Scene
    {
        public readonly Records Records = new();
        public readonly List<string> Refused = [];
        public readonly List<TerminalFlowModel> Shown = [];
        public double Now;
        readonly HashSet<int> _tried = [];
        public ContainerLedger Ledger = new();
        public Spy Source = null!;
        public ActivationDispatcher Dispatcher = null!;

        public Scene(ContainerLedger? ledger = null, double now = 0)
        {
            Now = now;
            Ledger = ledger ?? Ledger;
            Source = new Spy(new RecordTerminalSource(Records, new Words(), () => Now, seed: () => 7, ledger: Ledger));
            Dispatcher = new ActivationDispatcher();
            Dispatcher.Register(TestTerminalActivation.Create(Source, flow => { Shown.Add(flow); return true; }, Refused.Add));
        }

        public ActivationResult Activate() => Dispatcher.Dispatch(new ActivationTarget(Ref, Base, "Terminal", Terminals));

        public HackingBoard Board => (HackingBoard)((RecordTerminalSource.Recording)Source.Last!).Inner;

        public TerminalFlowModel EnterHack(TerminalFlowModel flow)
        {
            Assert.Equal(TerminalFlowPhase.Login, flow.Phase);
            flow.Handle(MenuInputAction.Accept);
            Assert.Equal(TerminalFlowPhase.Hacking, flow.Phase);
            flow.Hack!.Handle(MenuInputAction.Accept);
            Assert.Equal(HackingPhase.Playing, flow.Hack.Phase);
            return flow;
        }

        public HackingGuessKind Guess(TerminalFlowModel flow, bool correct)
        {
            var board = Board;
            var password = board.Password;
            for (var i = 0; i < board.Geometry.Cells; i++)
            {
                if (board.HitAt(i) is not { Kind: HackingHitKind.Word } hit || hit.Start != i) continue;
                var text = new string(Enumerable.Range(hit.Start, hit.Length).Select(board.CellAt).ToArray());
                if ((text == password) != correct || !_tried.Add(i)) continue;
                var before = board.AttemptsRemaining;
                Assert.True(flow.Hack!.Hover(i));
                flow.Hack.Handle(MenuInputAction.Accept);
                return correct ? HackingGuessKind.Correct : before == 1 ? HackingGuessKind.LockedOut : HackingGuessKind.Wrong;
            }
            throw new Xunit.Sdk.XunitException("no word to guess");
        }
    }

    [Fact]
    public void Leaving_a_terminal_and_reopening_it_restores_all_attempts()
    {
        var scene = new Scene();
        Assert.Equal(ActivationStatus.Handled, scene.Activate().Status);
        var flow = scene.EnterHack(scene.Shown.Single());
        scene.Guess(flow, correct: false);
        Assert.Equal(3, scene.Board.AttemptsRemaining);
        flow.Close();
        Assert.Equal(ActivationStatus.Handled, scene.Activate().Status);
        scene.EnterHack(scene.Shown.Last());
        Assert.Equal(4, scene.Board.AttemptsRemaining);
    }

    [Fact]
    public void Failed_hack_locks_the_terminal_out_for_ten_seconds_and_the_lockout_survives_a_save()
    {
        var scene = new Scene();
        Assert.Equal(ActivationStatus.Handled, scene.Activate().Status);
        var flow = scene.EnterHack(scene.Shown.Single());
        Assert.Equal(4, scene.Board.MaxAttempts);
        for (var attempt = 3; attempt >= 1; attempt--)
        {
            scene.Guess(flow, correct: false);
            Assert.Equal(attempt, scene.Board.AttemptsRemaining);
            Assert.Null(scene.Ledger.LockedOutUntil(Ref));
        }
        scene.Guess(flow, correct: false);
        Assert.Equal(0, scene.Board.AttemptsRemaining);
        Assert.Equal(10, scene.Ledger.LockedOutUntil(Ref));
        Assert.Equal(HackingPhase.LockedOut, flow.Hack!.Phase);
        Assert.False(scene.Ledger.IsUnlocked(Ref));

        flow.Tick(3);
        Assert.Equal(HackingOutcome.LockedOut, flow.LastHackOutcome);
        Assert.Equal(TerminalFlowPhase.Closed, flow.Phase);
        Assert.Equal(10, scene.Ledger.LockedOutUntil(Ref));

        scene.Now = 4;
        var blocked = scene.Activate();
        Assert.Equal((ActivationStatus.Blocked, RecordTerminalOptions.LockedOutText), (blocked.Status, blocked.Detail));
        Assert.Equal([RecordTerminalOptions.LockedOutText], scene.Refused);
        Assert.Single(scene.Shown);

        var sections = ContainerStateSave.Sections(scene.Ledger, new PlayerItems(), now: scene.Now);
        var loaded = new Scene(now: 100);
        ContainerStateSave.Apply(sections, loaded.Ledger, new PlayerItems(), now: 100);
        Assert.Equal(106, loaded.Ledger.LockedOutUntil(Ref));
        loaded.Now = 105.5;
        Assert.Equal(ActivationStatus.Blocked, loaded.Activate().Status);
        Assert.Empty(loaded.Shown);
        loaded.Now = 106;
        Assert.Equal(ActivationStatus.Handled, loaded.Activate().Status);
        Assert.Equal(TerminalFlowPhase.Login, loaded.Shown.Single().Phase);

        scene.Now = 10;
        Assert.Equal(ActivationStatus.Handled, scene.Activate().Status);
        Assert.Equal(2, scene.Shown.Count);
    }

    [Fact]
    public void A_held_key_beats_the_lockout_and_a_solved_hack_stays_unlocked_through_a_save()
    {
        var scene = new Scene();
        scene.Ledger.LockOut(Ref, 50);
        Assert.Equal(ActivationStatus.Blocked, scene.Activate().Status);
        scene.Records.HasKey = true;
        Assert.Equal(ActivationStatus.Handled, scene.Activate().Status);
        Assert.Equal(TerminalFlowPhase.Menu, scene.Shown.Single().Phase);
        Assert.True(scene.Ledger.IsUnlocked(Ref));

        var solving = new Scene();
        Assert.Equal(ActivationStatus.Handled, solving.Activate().Status);
        var flow = solving.EnterHack(solving.Shown.Single());
        Assert.Equal(HackingGuessKind.Correct, solving.Guess(flow, correct: true));
        Assert.True(solving.Ledger.IsUnlocked(Ref));
        Assert.Null(solving.Ledger.LockedOutUntil(Ref));
        flow.Tick(5);
        Assert.Equal(TerminalFlowPhase.Menu, flow.Phase);

        var sections = ContainerStateSave.Sections(solving.Ledger, new PlayerItems());
        var loaded = new Scene();
        ContainerStateSave.Apply(sections, loaded.Ledger, new PlayerItems());
        Assert.True(loaded.Ledger.IsUnlocked(Ref));
        Assert.Equal(ActivationStatus.Handled, loaded.Activate().Status);
        Assert.Equal(TerminalFlowPhase.Menu, loaded.Shown.Single().Phase);
        Assert.Null(loaded.Source.Last);
    }
}

public class HackingBoardTests
{
    [Fact]
    public void ADictionaryReadFromAnArchiveDropsItsLeadingByteOrderMark()
    {
        byte[] bytes = [0xEF, 0xBB, 0xBF, .. "ALPHA BRAVO"u8.ToArray()];
        var words = HackingDictionary.Parse(bytes).OfLength(5);
        Assert.Equal(new[] { "ALPHA", "BRAVO" }, words);
    }

    static readonly string[] Pool = { "COLD", "CORD", "HOLD", "COOL", "FORD", "WORD", "BOLD", "GOLD", "FOLD", "MOLD" };

    static HackingBoard Board(int seed = 1, int words = 6, int guesses = 4, string[]? pool = null) => new(pool ?? Pool, words, guesses, seed);

    static List<HackingHit> Hits(HackingBoard board, HackingHitKind kind) =>
        Enumerable.Range(0, board.Geometry.Cells).Select(board.HitAt).Where(h => h?.Kind == kind).Select(h => h!.Value).Distinct().ToList();

    static HackingHit PasswordHit(HackingBoard board) =>
        Hits(board, HackingHitKind.Word).Single(h => Text(board, h) == board.Password);

    static string Text(HackingBoard board, HackingHit hit) => new(Enumerable.Range(hit.Start, hit.Length).Select(board.CellAt).ToArray());

    [Theory]
    [InlineData(0, 0, 4)]
    [InlineData(0, 1, 5)]
    [InlineData(1, 0, 6)]
    [InlineData(3, 1, 11)]
    [InlineData(4, 1, 12)]
    public void Word_length_follows_level_and_the_reference_id_bit_capped_at_twelve(int level, int bit, int expected) =>
        Assert.Equal(expected, HackingRules.WordLength(level, bit));

    [Theory]
    [InlineData(1f, 20)]
    [InlineData(5f, 14)]
    [InlineData(10f, 6)]
    [InlineData(0f, 20)]
    [InlineData(99f, 6)]
    public void Word_count_falls_as_the_stat_rises_between_the_gamesetting_bounds(float stat, int expected) =>
        Assert.Equal(expected, HackingRules.WordCount(stat));

    [Fact]
    public void Word_count_respects_a_lower_configured_maximum_and_clamps_the_minimum()
    {
        Assert.Equal(10, HackingRules.WordCount(1f, 6, 10));
        Assert.Equal(8, HackingRules.WordCount(1f, 12, 8));
    }

    [Theory]
    [InlineData(4f, 4)]
    [InlineData(0f, 1)]
    [InlineData(6f, 5)]
    [InlineData(1e20f, 5)]
    [InlineData(2.9f, 2)]
    public void Guesses_truncate_and_stay_between_one_and_five(float adjusted, int expected) =>
        Assert.Equal(expected, HackingRules.Guesses(adjusted));

    [Fact]
    public void The_board_has_the_standard_geometry_with_only_words_and_junk()
    {
        var board = Board();
        Assert.Equal(HackingGeometry.Standard, board.Geometry);
        var words = Hits(board, HackingHitKind.Word);
        Assert.Equal(6, words.Count);
        Assert.All(words, w => Assert.Equal(4, w.Length));
        Assert.Contains(board.Password, words.Select(w => Text(board, w)));
        var wordCells = words.SelectMany(w => Enumerable.Range(w.Start, w.Length)).ToHashSet();
        for (int i = 0; i < board.Geometry.Cells; i++)
            Assert.True(wordCells.Contains(i) ? char.IsAsciiLetterUpper(board.CellAt(i)) : HackingBoard.Junk.Contains(board.CellAt(i)), $"cell {i}");
        Assert.Equal(30, HackingBoard.Junk.Length);
    }

    [Fact]
    public void No_word_crosses_the_column_boundary_or_overlaps_another()
    {
        for (int seed = 0; seed < 100; seed++)
        {
            var words = Hits(Board(seed, 20, pool: Enumerable.Range(0, 30).Select(i => $"W{(char)('A' + i % 26)}{(char)('A' + i / 26)}{(char)('A' + (i * 7) % 26)}").ToArray()), HackingHitKind.Word)
                .OrderBy(h => h.Start).ToList();
            Assert.Equal(20, words.Count);
            Assert.All(words, w => Assert.Equal(w.Start / 192, (w.Start + w.Length - 1) / 192));
            for (int i = 1; i < words.Count; i++)
                Assert.True(words[i - 1].Start + words[i - 1].Length <= words[i].Start, $"seed {seed}");
        }
    }

    [Fact]
    public void The_same_seed_builds_the_same_board_and_another_seed_differs()
    {
        string Dump(HackingBoard b) => new(Enumerable.Range(0, b.Geometry.Cells).Select(b.CellAt).ToArray());
        Assert.Equal(Dump(Board(7)), Dump(Board(7)));
        Assert.NotEqual(Dump(Board(7)), Dump(Board(8)));
    }

    [Fact]
    public void A_wrong_word_costs_a_guess_and_reports_same_position_likeness()
    {
        var board = Board();
        var wrong = Hits(board, HackingHitKind.Word).First(h => Text(board, h) != board.Password);
        string guess = Text(board, wrong);
        int expected = guess.Zip(board.Password, (a, b) => a == b ? 1 : 0).Sum();
        var result = board.Select(wrong);
        Assert.Equal(HackingGuessKind.Wrong, result.Kind);
        Assert.Equal(expected, result.Likeness);
        Assert.Equal(3, board.AttemptsRemaining);
    }

    [Fact]
    public void Guessing_the_same_wrong_word_again_is_ignored_and_free()
    {
        var board = Board();
        var wrong = Hits(board, HackingHitKind.Word).First(h => Text(board, h) != board.Password);
        board.Select(wrong);
        Assert.Equal(HackingGuessKind.Ignored, board.Select(wrong).Kind);
        Assert.Equal(3, board.AttemptsRemaining);
    }

    [Fact]
    public void The_password_is_correct_and_ends_the_board()
    {
        var board = Board();
        Assert.Equal(HackingGuessKind.Correct, board.Select(PasswordHit(board)).Kind);
        Assert.Equal(4, board.AttemptsRemaining);
        var wrong = Hits(board, HackingHitKind.Word).First(h => Text(board, h) != board.Password);
        Assert.Equal(HackingGuessKind.Ignored, board.Select(wrong).Kind);
    }

    [Fact]
    public void The_last_wrong_guess_locks_out_and_the_board_then_ignores_input()
    {
        var board = Board(guesses: 2);
        var wrongs = Hits(board, HackingHitKind.Word).Where(h => Text(board, h) != board.Password).Take(3).ToList();
        Assert.Equal(HackingGuessKind.Wrong, board.Select(wrongs[0]).Kind);
        Assert.Equal(HackingGuessKind.LockedOut, board.Select(wrongs[1]).Kind);
        Assert.Equal(0, board.AttemptsRemaining);
        Assert.Equal(HackingGuessKind.Ignored, board.Select(PasswordHit(board)).Kind);
    }

    [Fact]
    public void Brackets_stay_usable_when_only_guessed_duds_remain_and_bare_junk_logs_error()
    {
        for (int seed = 0; seed < 80; seed++)
        {
            var board = Board(seed, 2, guesses: 4);
            var brackets = Hits(board, HackingHitKind.Bracket);
            if (brackets.Count == 0) continue;
            var wrong = Hits(board, HackingHitKind.Word).First(h => Text(board, h) != board.Password);
            Assert.Equal(HackingGuessKind.Wrong, board.Select(wrong).Kind);
            var liveBracket = board.HitAt(brackets[0].Start);
            Assert.NotNull(liveBracket);
            Assert.Equal(HackingHitKind.Bracket, liveBracket!.Value.Kind);
            var result = board.Select(liveBracket.Value);
            Assert.True(result.Kind is HackingGuessKind.DudRemoved or HackingGuessKind.AttemptsRestored);

            var strings = new HackingStrings { Error = "Error" };
            var model = new HackingMenuModel(board, new HackingOptions { Strings = strings });
            model.Handle(MenuInputAction.Accept);
            int junk = Enumerable.Range(0, board.Geometry.Cells).First(i => board.HitAt(i) is null);
            model.Hover(junk);
            model.Handle(MenuInputAction.Accept);
            Assert.Contains("Error", model.Log);
            return;
        }
        Assert.Fail("no board with a bracket was generated");
    }

    [Fact]
    public void A_stale_or_invented_hit_is_ignored()
    {
        var board = Board();
        Assert.Equal(HackingGuessKind.Ignored, board.Select(new HackingHit(1, 4, HackingHitKind.Word)).Kind);
        Assert.Equal(HackingGuessKind.Ignored, board.Select(new HackingHit(383, 2, HackingHitKind.Bracket)).Kind);
        Assert.Null(board.HitAt(-1));
        Assert.Null(board.HitAt(board.Geometry.Cells));
        Assert.Equal(4, board.AttemptsRemaining);
    }

    [Fact]
    public void Brackets_stay_inside_one_row_and_hold_only_junk_between_the_pair()
    {
        int seen = 0;
        for (int seed = 0; seed < 40; seed++)
        {
            var board = Board(seed);
            foreach (var hit in Hits(board, HackingHitKind.Bracket))
            {
                seen++;
                Assert.Equal(hit.Start / 12, (hit.Start + hit.Length - 1) / 12);
                Assert.Contains(board.CellAt(hit.Start), "([{<");
                Assert.Equal(")]}>"["([{<".IndexOf(board.CellAt(hit.Start))], board.CellAt(hit.Start + hit.Length - 1));
                for (int i = hit.Start + 1; i < hit.Start + hit.Length - 1; i++)
                    Assert.Contains(board.CellAt(i), HackingBoard.Junk);
            }
        }
        Assert.True(seen > 20, "random boards should produce brackets");
    }

    [Fact]
    public void A_bracket_removes_a_dud_or_restores_attempts_once_and_is_then_used_up()
    {
        int duds = 0, restores = 0;
        for (int seed = 0; seed < 200; seed++)
        {
            var board = Board(seed);
            var wrong = Hits(board, HackingHitKind.Word).First(h => Text(board, h) != board.Password);
            board.Select(wrong);
            int boardRestores = 0;
            foreach (var bracket in Hits(board, HackingHitKind.Bracket))
            {
                if (board.HitAt(bracket.Start) is not { Kind: HackingHitKind.Bracket }) continue;
                var result = board.Select(bracket);
                Assert.Null(board.HitAt(bracket.Start)?.Kind == HackingHitKind.Bracket ? board.HitAt(bracket.Start) : null);
                Assert.Equal(HackingGuessKind.Ignored, board.Select(bracket).Kind);
                if (result.Kind == HackingGuessKind.AttemptsRestored)
                {
                    boardRestores++;
                    restores++;
                    Assert.Equal(board.MaxAttempts, board.AttemptsRemaining);
                }
                else
                {
                    Assert.Equal(HackingGuessKind.DudRemoved, result.Kind);
                    duds++;
                }
            }
            Assert.True(boardRestores <= 1, $"seed {seed}");
        }
        Assert.True(duds > 0 && restores > 0);
    }

    [Fact]
    public void Dud_removal_blanks_a_non_password_word_that_can_no_longer_be_picked()
    {
        for (int seed = 0; seed < 200; seed++)
        {
            var board = Board(seed);
            if (Hits(board, HackingHitKind.Bracket).Count == 0) continue;
            var before = Hits(board, HackingHitKind.Word);
            HackingGuess result = default;
            foreach (var bracket in Hits(board, HackingHitKind.Bracket))
            {
                result = board.Select(bracket);
                if (result.Kind == HackingGuessKind.DudRemoved) break;
            }
            if (result.Kind != HackingGuessKind.DudRemoved) continue;
            var after = Hits(board, HackingHitKind.Word);
            var gone = before.Except(after).Single();
            Assert.All(Enumerable.Range(gone.Start, gone.Length), i => Assert.Equal(HackingBoard.Removed, board.CellAt(i)));
            Assert.Null(board.HitAt(gone.Start));
            Assert.Contains(board.Password, after.Select(h => Text(board, h)));
            return;
        }
        Assert.Fail("no seed produced a dud removal");
    }

    [Fact]
    public void Brackets_go_inert_once_only_the_password_is_left()
    {
        var pool = new[] { "COLD", "CORD" };
        for (int seed = 0; seed < 2000; seed++)
        {
            var board = Board(seed, 2, pool: pool);
            var brackets = Hits(board, HackingHitKind.Bracket);
            if (brackets.Count < 2) continue;
            HackingGuess first = default;
            foreach (var bracket in brackets)
            {
                first = board.Select(bracket);
                if (first.Kind == HackingGuessKind.DudRemoved) break;
            }
            if (first.Kind != HackingGuessKind.DudRemoved) continue;
            Assert.Empty(Hits(board, HackingHitKind.Bracket));
            return;
        }
        Assert.Fail("no seed produced two brackets and a dud removal");
    }

    [Fact]
    public void A_bad_pool_or_word_count_is_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => new HackingBoard(null!, 6, 4, 0));
        Assert.Throws<ArgumentException>(() => new HackingBoard(Array.Empty<string>(), 6, 4, 0));
        Assert.Throws<ArgumentException>(() => new HackingBoard(new[] { "COLD", "COLDER" }, 6, 4, 0));
        Assert.Throws<ArgumentException>(() => new HackingBoard(new[] { "COLD" }, 6, 4, 0));
        Assert.Throws<ArgumentException>(() => new HackingBoard(new[] { "ABCDEFGHIJKLM", "ABCDEFGHIJKLN" }, 6, 4, 0));
        Assert.Throws<ArgumentException>(() => new HackingBoard(Pool, 1, 4, 0));
    }

    [Fact]
    public void Duplicate_pool_words_collapse_and_a_short_pool_lowers_the_word_count()
    {
        var board = new HackingBoard(new[] { "COLD", "COLD", "CORD", "HOLD" }, 10, 4, 3);
        Assert.Equal(3, Hits(board, HackingHitKind.Word).Count);
    }
}

public class HackingDictionaryTests
{
    [Fact]
    public void Parse_upper_cases_dedupes_and_buckets_by_length_on_space_and_line_breaks()
    {
        var dictionary = HackingDictionary.Parse(System.Text.Encoding.UTF8.GetBytes("cold CORD\r\nhold\ncold  Fort\n"));
        Assert.Equal(new[] { "COLD", "CORD", "HOLD", "FORT" }, dictionary.OfLength(4));
        Assert.Empty(dictionary.OfLength(5));
    }

    [Fact]
    public void Parse_drops_tokens_with_non_letters_and_an_empty_file_gives_no_words()
    {
        var dictionary = HackingDictionary.Parse(System.Text.Encoding.UTF8.GetBytes("cold c0rd it's ok"));
        Assert.Equal(new[] { "COLD" }, dictionary.OfLength(4));
        Assert.Equal(new[] { "OK" }, dictionary.OfLength(2));
        Assert.Empty(HackingDictionary.Parse([]).OfLength(4));
        Assert.Empty(HackingDictionary.Parse(null).OfLength(4));
    }
}

public class TerminalFlowEdgeTests
{
    const string Id = "term1";

    static FakeTerminalSource Source()
    {
        var source = new FakeTerminalSource();
        source.Nodes["root"] = FakeTerminalSource.Node("root", "ROBCO", "WELCOME", "Body",
            FakeTerminalSource.Entry("a", "A", TerminalEntryKind.Redraw));
        return source;
    }

    static FakeTerminalSource Locked(FakeHackingSession? session = null)
    {
        var source = Source();
        source.Opening = new TerminalOpening(TerminalOpenStatus.Locked, string.Empty, string.Empty, session ?? new FakeHackingSession());
        return source;
    }

    [Fact]
    public void Opening_needs_a_source_and_a_locked_terminal_without_a_hack_or_an_open_one_without_a_root_is_refused()
    {
        Assert.Throws<ArgumentNullException>(() => TerminalFlowModel.TryOpen(null!, Id, out _));

        var lockedNoHack = Source();
        lockedNoHack.Opening = new TerminalOpening(TerminalOpenStatus.Locked);
        Assert.Null(TerminalFlowModel.TryOpen(lockedNoHack, Id, out var reason));
        Assert.Equal(TerminalFlowModel.DefaultFailure, reason);

        var noRoot = Source();
        noRoot.Opening = new TerminalOpening(TerminalOpenStatus.Open, "", "No root");
        Assert.Null(TerminalFlowModel.TryOpen(noRoot, Id, out reason));
        Assert.Equal("No root", reason);

        var ok = TerminalFlowModel.TryOpen(Source(), Id, out reason);
        Assert.Equal(string.Empty, reason);
        Assert.Equal(Id, ok!.TerminalId);
    }

    [Fact]
    public void The_hints_follow_the_phase_and_are_empty_once_closed()
    {
        var flow = TerminalFlowModel.TryOpen(Locked(), Id, out _)!;

        Assert.Equal(TerminalFlowPhase.Login, flow.Phase);
        Assert.Equal(new[] { (MenuInputAction.Back, "Exit") }, flow.Hints.Select(h => (h.Action, h.Label)));
        flow.Handle(MenuInputAction.Accept);
        Assert.Equal(TerminalFlowPhase.Hacking, flow.Phase);
        Assert.Equal(new[] { (MenuInputAction.Accept, "Select"), (MenuInputAction.Back, "Exit") }, flow.Hints.Select(h => (h.Action, h.Label)));

        var menu = TerminalFlowModel.TryOpen(Source(), Id, out _)!;
        Assert.Equal(new[] { (MenuInputAction.Accept, "Accept"), (MenuInputAction.Back, "Exit") }, menu.Hints.Select(h => (h.Action, h.Label)));
        menu.Close();
        Assert.Empty(menu.Hints);
        Assert.Equal(TerminalPhase.Closed, menu.Menu!.Phase);
    }

    [Fact]
    public void The_login_line_types_at_the_hacking_rate_and_hands_over_when_it_is_complete()
    {
        var flow = TerminalFlowModel.TryOpen(Locked(), Id, out _)!;
        var changes = 0;
        flow.Changed += () => changes++;

        Assert.Equal(string.Empty, flow.LoginText);
        flow.Tick(0.1);
        Assert.Equal("PASSWO", flow.LoginText);
        Assert.Equal(TerminalFlowPhase.Login, flow.Phase);
        Assert.Equal(1, changes);
        Assert.True(flow.Handle(MenuInputAction.Search));
        Assert.Equal(TerminalFlowPhase.Login, flow.Phase);

        flow.Tick(10);
        Assert.Equal("PASSWORD REQUIRED", flow.LoginText);
        Assert.Equal(TerminalFlowPhase.Hacking, flow.Phase);
    }

    [Fact]
    public void A_terminal_with_an_empty_login_line_starts_in_hacking()
    {
        var options = new HackingOptions { Strings = new HackingStrings { Login = "" } };

        var flow = TerminalFlowModel.TryOpen(Locked(), Id, out _, hackingOptions: options)!;

        Assert.Equal(TerminalFlowPhase.Hacking, flow.Phase);
        Assert.Equal(string.Empty, flow.LoginText);
    }

    [Fact]
    public void Cracking_a_terminal_whose_menu_cannot_be_built_closes_the_flow_after_telling_the_source()
    {
        var source = Locked();
        var flow = TerminalFlowModel.TryOpen(source, Id, out _)!;
        var closes = 0;
        flow.Closed += () => closes++;
        source.Nodes.Clear();
        flow.Handle(MenuInputAction.Accept);
        flow.Handle(MenuInputAction.Accept);
        flow.Hack!.Hover(12);

        flow.Handle(MenuInputAction.Accept);
        flow.Tick(5.1);

        Assert.Equal(new[] { HackingOutcome.Accepted }, source.Hacks);
        Assert.Equal(HackingOutcome.Accepted, flow.LastHackOutcome);
        Assert.Equal(TerminalFlowPhase.Closed, flow.Phase);
        Assert.Null(flow.Menu);
        Assert.Equal(1, closes);
    }

    [Fact]
    public void A_closed_flow_refuses_input_ignores_time_and_closes_only_once()
    {
        var flow = TerminalFlowModel.TryOpen(Source(), Id, out _)!;
        var closes = 0;
        flow.Closed += () => closes++;

        flow.Close();
        flow.Close();

        Assert.Equal(1, closes);
        Assert.False(flow.Handle(MenuInputAction.Accept));
        flow.Tick(10);
        Assert.Equal(TerminalFlowPhase.Closed, flow.Phase);
    }
}

public class HackingPersistTests
{
    const string Ref = "000800:A.esp";

    [Fact]
    public void Lockouts_survive_a_save_as_remaining_seconds_on_the_new_clock()
    {
        var ledger = new ContainerLedger();
        ledger.LockOut(Ref, 110);
        ledger.LockOut("000801:A.esp", 95);

        var sections = ContainerStateSave.Sections(ledger, new PlayerItems(), now: 100);
        var loaded = new ContainerLedger();
        ContainerStateSave.Apply(sections, loaded, new PlayerItems(), now: 5);

        Assert.Equal(15, loaded.LockedOutUntil(Ref));
        Assert.Null(loaded.LockedOutUntil("000801:A.esp"));
    }

    [Fact]
    public void A_ledger_with_only_a_lockout_still_saves_and_an_older_save_clears_lockouts()
    {
        var ledger = new ContainerLedger();
        ledger.LockOut(Ref, 10);
        var sections = ContainerStateSave.Sections(ledger, new PlayerItems(), now: 0);
        Assert.True(sections.ContainsKey(ContainerStateSave.SectionName));

        var loaded = new ContainerLedger();
        loaded.LockOut("STALE", 99);
        var older = new Dictionary<string, byte[]> { [ContainerStateSave.SectionName] = Encoding.UTF8.GetBytes("{\"version\":1,\"player\":[],\"containers\":[]}") };
        ContainerStateSave.Apply(older, loaded, new PlayerItems());
        Assert.Empty(loaded.Lockouts);
    }

    [Theory]
    [InlineData("[{\"ref\":\"\",\"seconds\":3}]")]
    [InlineData("[{\"ref\":\"x\",\"seconds\":0}]")]
    [InlineData("[{\"ref\":\"x\"}]")]
    [InlineData("\"x\"")]
    public void A_malformed_lockout_list_fails_the_load_and_changes_nothing(string lockouts)
    {
        var ledger = new ContainerLedger();
        ledger.LockOut(Ref, 50);
        var bad = new Dictionary<string, byte[]> { [ContainerStateSave.SectionName] = Encoding.UTF8.GetBytes("{\"version\":1,\"player\":[],\"containers\":[],\"lockouts\":" + lockouts + "}") };

        Assert.Throws<FormatException>(() => ContainerStateSave.Apply(bad, ledger, new PlayerItems()));
        Assert.Equal(50, ledger.LockedOutUntil(Ref));
    }

    [Fact]
    public void A_held_key_opens_a_locked_terminal_and_marks_it_unlocked_in_the_ledger()
    {
        var records = new FakeTerminalRecords { Lock = TerminalLockState.Password, HasKey = true };
        var ledger = new ContainerLedger();
        var source = new RecordTerminalSource(records, new NoWords(), () => 0, ledger: ledger);

        Assert.Equal(TerminalOpenStatus.Open, source.Open(Ref).Status);
        Assert.True(ledger.IsUnlocked(Ref));
    }

    [Fact]
    public void A_key_overrides_a_lockout_and_a_hack_unlock_and_lockout_land_in_the_shared_ledger()
    {
        var records = new FakeTerminalRecords { Lock = TerminalLockState.Password };
        var ledger = new ContainerLedger();
        double now = 0;
        var source = new RecordTerminalSource(records, new NoWords(), () => now, ledger: ledger);

        source.HackFinished(Ref, HackingOutcome.LockedOut);
        Assert.Equal(10, ledger.LockedOutUntil(Ref));
        Assert.Equal(TerminalOpenStatus.LockedOut, source.Open(Ref).Status);

        records.HasKey = true;
        Assert.Equal(TerminalOpenStatus.Open, source.Open(Ref).Status);

        var other = new ContainerLedger();
        var again = new RecordTerminalSource(new FakeTerminalRecords { Lock = TerminalLockState.Password }, new NoWords(), () => now, ledger: other);
        again.HackFinished(Ref, HackingOutcome.Accepted);
        Assert.True(other.IsUnlocked(Ref));
    }

    [Fact]
    public void A_key_also_opens_a_refused_lock_kind()
    {
        var ledger = new ContainerLedger();
        var source = new RecordTerminalSource(new FakeTerminalRecords { Lock = TerminalLockState.Refused, HasKey = true }, new NoWords(), () => 0, ledger: ledger);
        Assert.Equal(TerminalOpenStatus.Open, source.Open(Ref).Status);
    }

    sealed class NoWords : IHackingWords
    {
        public IReadOnlyList<string> OfLength(int length) => Array.Empty<string>();
    }

    [Fact]
    public void HackingTuningIsNullWithoutGameSettingsAndKeepsTheExistingDefaults()
    {
        // Requires: Fallout 4 ships no iHacking* GMSTs, so an absent row must not change the board.
        var tuning = HackingTuning.Read(new FakeRecordReader());
        Assert.Null(tuning.MinWords);
        Assert.Null(tuning.MaxWords);
        Assert.Null(tuning.MaxAttempts);
        Assert.Equal(HackingRules.MinWords, tuning.MinWordsOrDefault);
        Assert.Equal(HackingRules.MaxWords, tuning.MaxWordsOrDefault);
        Assert.Equal(HackingRules.BaseGuesses, tuning.MaxAttemptsOrDefault);
        Assert.Equal(10, tuning.LockoutSecondsOrDefault(10));
    }

    [Fact]
    public void HackingTuningReadsModdedGameSettingsThroughTheRecordReader()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:A.esp", "GMST", "iHackingMinWords").Scalars[GmstSettings.IntegerPath] = "8";
        reader.Add("000002:A.esp", "GMST", "iHackingMaxWords").Scalars[GmstSettings.IntegerPath] = "12";
        reader.Add("000003:A.esp", "GMST", "iHackingMaxAttempts").Scalars[GmstSettings.IntegerPath] = "3";
        reader.Add("000004:A.esp", "GMST", "fHackingLockoutSeconds").Scalars[GmstSettings.FloatPath] = "30";
        var tuning = HackingTuning.Read(reader);
        Assert.Equal(8, tuning.MinWords);
        Assert.Equal(12, tuning.MaxWords);
        Assert.Equal(3, tuning.MaxAttempts);
        Assert.Equal(30, tuning.LockoutSecondsOrDefault(10));
        Assert.Equal(14, HackingRules.WordCount(5f, tuning.MinWordsOrDefault, tuning.MaxWordsOrDefault) is var c && c >= 8 && c <= 12 ? 14 : c);
    }

    sealed class TunedWords(params string[] words) : IHackingWords
    {
        public IReadOnlyList<string> OfLength(int length) => words.Where(w => w.Length == length).ToList();
    }

    [Fact]
    public void AGmstTunedTerminalUsesTheRowAsTheBoardAttemptsBase()
    {
        var source = new RecordTerminalSource(
            new FakeTerminalRecords { Lock = TerminalLockState.Password },
            new TunedWords("CORD", "BARK", "DARK", "LARK", "PARK", "MARK", "HARK", "WORD"),
            () => 0, seed: () => 3, ledger: new ContainerLedger(),
            options: new RecordTerminalOptions { Tuning = new HackingTuning(MaxAttempts: 2) });
        var opening = source.Open(Ref);
        Assert.Equal(2, opening.Hack!.MaxAttempts);
    }

    [Fact]
    public void AModdedMaxAttemptsRowRaisesTheBoardAttempts()
    {
        // Invariant: a modded iHackingMaxAttempts=5 wins over the default base of 4 instead of only capping it.
        var source = new RecordTerminalSource(
            new FakeTerminalRecords { Lock = TerminalLockState.Password },
            new TunedWords("CORD", "BARK", "DARK", "LARK", "PARK", "MARK", "HARK", "WORD"),
            () => 0, seed: () => 3, ledger: new ContainerLedger(),
            options: new RecordTerminalOptions { Tuning = new HackingTuning(MaxAttempts: 5) });
        Assert.Equal(5, source.Open(Ref).Hack!.MaxAttempts);
    }

    sealed class FakeTerminalRecords : OpenCommonwealth.Services.Ui.Terminals.ITerminalRecords
    {
        public TerminalLockState Lock { get; set; }
        public bool HasKey { get; set; }

        public Radicle.Interop.TerminalRecord? Terminal(string baseKey) =>
            new(default, default, default, default, Array.Empty<Radicle.Interop.TerminalBodyEntry>(), Array.Empty<Radicle.Interop.TerminalMenuEntry>(), Array.Empty<Radicle.Interop.TerminalHolotapeEntry>());

        public TerminalPlacement? Placement(string refKey) => new("000900:A.esp", Lock, 0, "Nope.", HasKey);
    }
}

public class RecordTerminalSourceTests
{
    const string Base = "000900:A.esp";
    const string Sub = "000901:A.esp";
    static readonly string Ref = RecordKey.Format("A.esp", 0x800);

    sealed class FakeRecords : ITerminalRecords
    {
        public Dictionary<string, TerminalRecord> Terms { get; } = new();
        public Dictionary<string, TerminalPlacement> Placements { get; } = new();

        public TerminalRecord? Terminal(string baseKey) => Terms.GetValueOrDefault(baseKey);

        public TerminalPlacement? Placement(string refKey) => Placements.GetValueOrDefault(refKey);
    }

    sealed class Words(params string[] words) : IHackingWords
    {
        public IReadOnlyList<string> OfLength(int length) => words.Where(w => w.Length == length).ToList();
    }

    sealed class Host : IRecordTerminalHost
    {
        public readonly List<TerminalEntryRun> Runs = new();
        public double Seconds() => 0;
        public int NextRecordSeed() => 5;
        public bool IsValid(string id) => id != Ref;
        public ITagResolver? Tags(string id) => null;
        public double Guesses(string id, double value) => value - 2;
        public void RunEntry(TerminalEntryRun entry) => Runs.Add(entry);
        public OpenCommonwealth.Services.Ui.Lockpick.IPerkTierGate PerkTiers(string id) => OpenCommonwealth.Services.Ui.Lockpick.UnrestrictedPerkTiers.Instance;
    }

    [Fact]
    public void Host_supplies_terminal_operations_and_receives_entry_runs()
    {
        var (_, records, _) = Make(TerminalLockState.Password);
        var host = new Host();
        var source = new RecordTerminalSource(records, new Words("COLD", "CORD"), host);
        Assert.False(source.IsValid(Ref));
        Assert.Equal(2, source.Open(Ref).Hack!.MaxAttempts);
        source.EntryRun(Ref, Base, "3");
        Assert.Equal(new TerminalEntryRun(Ref, Base, 4), Assert.Single(host.Runs));
    }

    static UiText T(string? s) => new(default, s, 0);

    static TerminalMenuEntry Item(string text, ItemType? type, ushort? id = null, FormKey? sub = null, int conditions = 0, string response = "", string page = "") =>
        new(T(text), T(response), T(page), type, null, id, null, sub, conditions);

    static TerminalRecord Term(string key, params TerminalMenuEntry[] items) =>
        new(RecordKey.TryParse(key, out var p, out var l) ? new FormKey(p, l) : default, T("Name"), T("Header"), T("Welcome\r\nLine"),
            new[] { new TerminalBodyEntry(T("hidden"), 1), new TerminalBodyEntry(T("Body\r\ntext"), 0) }, items, Array.Empty<TerminalHolotapeEntry>());

    static (RecordTerminalSource Source, FakeRecords Records, double[] Clock) Make(TerminalLockState lockState = TerminalLockState.Unlocked, int level = 0, Words? words = null)
    {
        var records = new FakeRecords();
        records.Terms[Base] = Term(Base,
            Item("Open sub", ItemType.Submenu, 1, new FormKey("A.esp", 0x901)),
            Item("Back", ItemType.ReturnToTop, 2),
            Item("Redraw", ItemType.ForceRedraw, 3),
            Item("Read", ItemType.DisplayText, 4, page: "Page\r\n1"),
            Item("Picture", ItemType.DisplayImage, 5),
            Item("Mystery", null, 6),
            Item("Gated", ItemType.DisplayText, 7, conditions: 2));
        records.Terms[Sub] = Term(Sub);
        records.Placements[Ref] = new TerminalPlacement(Base, lockState, level, "Nope.");
        var clock = new[] { 0.0 };
        return (new RecordTerminalSource(records, words ?? new Words("COLD", "CORD", "HOLD", "FORD", "WORD", "BOLD"), () => clock[0], seed: () => 5), records, clock);
    }

    [Fact]
    public void Unknown_references_and_terminals_are_unavailable()
    {
        var (source, records, _) = Make();
        Assert.Equal(TerminalOpenStatus.Unavailable, source.Open("000999:A.esp").Status);
        records.Placements["000999:A.esp"] = new TerminalPlacement("000998:A.esp", TerminalLockState.Unlocked);
        var opening = source.Open("000999:A.esp");
        Assert.Equal(TerminalOpenStatus.Unavailable, opening.Status);
        Assert.Equal(TerminalFlowModel.DefaultFailure, opening.Reason);
    }

    [Fact]
    public void An_unlocked_terminal_opens_at_its_own_base_record()
    {
        var (source, _, _) = Make();
        var opening = source.Open(Ref);
        Assert.Equal(TerminalOpenStatus.Open, opening.Status);
        Assert.Equal(Base, opening.RootNode);
    }

    [Fact]
    public void Node_maps_entry_types_strips_carriage_returns_and_picks_the_unconditional_body()
    {
        var (source, _, _) = Make();
        var node = source.Node(Ref, Base)!;
        Assert.Equal("Header", node.Header);
        Assert.Equal("Welcome\nLine", node.Welcome);
        Assert.Equal("Body\ntext", node.Body);
        Assert.Equal(
            new[] { TerminalEntryKind.Submenu, TerminalEntryKind.ReturnToTop, TerminalEntryKind.Redraw, TerminalEntryKind.Text, TerminalEntryKind.Image, TerminalEntryKind.Unsupported, TerminalEntryKind.Text },
            node.Entries.Select(e => e.Kind));
        Assert.Equal(RecordKey.Format("A.esp", 0x901), node.Entries[0].TargetNode);
        Assert.Equal("Page\n1", node.Entries[3].PageText);
        Assert.Equal(new[] { "0", "1", "2", "3", "4", "5", "6" }, node.Entries.Select(e => e.Id));
    }

    [Fact]
    public void Entries_with_conditions_are_unavailable_and_others_are_not()
    {
        var (source, _, _) = Make();
        var node = source.Node(Ref, Base)!;
        Assert.Equal(string.Empty, node.Entries[6].Unavailable);
        Assert.All(node.Entries.Take(6), e => Assert.Null(e.Unavailable));
    }

    [Fact]
    public void An_unknown_node_is_null_and_a_missing_header_falls_back_to_the_name()
    {
        var (source, records, _) = Make();
        Assert.Null(source.Node(Ref, "000777:A.esp"));
        records.Terms[Base] = records.Terms[Base] with { HeaderText = T(null) };
        Assert.Equal("Name", source.Node(Ref, Base)!.Header);
    }

    [Fact]
    public void Running_an_entry_raises_the_event_with_its_item_id_and_unknown_entries_carry_none()
    {
        var (source, _, _) = Make();
        var runs = new List<TerminalEntryRun>();
        source.EntryRunRequested += runs.Add;
        source.EntryRun(Ref, Base, "3");
        source.EntryRun(Ref, Base, "99");
        source.EntryRun(Ref, Base, "x");
        Assert.Equal(new[] { new TerminalEntryRun(Ref, Base, 4), new TerminalEntryRun(Ref, Base, null), new TerminalEntryRun(Ref, Base, null) }, runs);
    }

    [Fact]
    public void Entry_run_without_a_listener_is_harmless_and_is_valid_defaults_true()
    {
        var (source, _, _) = Make();
        source.EntryRun(Ref, Base, "0");
        Assert.True(source.IsValid(Ref));
    }

    [Fact]
    public void The_is_valid_delegate_is_consulted()
    {
        var (_, records, clock) = Make();
        var source = new RecordTerminalSource(records, new Words(), () => clock[0], isValid: id => id != Ref);
        Assert.False(source.IsValid(Ref));
        Assert.True(source.IsValid("other"));
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(1, 6)]
    [InlineData(2, 8)]
    public void A_password_lock_opens_a_hacking_board_with_words_sized_by_level(int level, int length)
    {
        string[] pool = Enumerable.Range(0, 12).Select(i => new string((char)('A' + i), 1) + new string('Z', length - 1)).ToArray();
        var (source, _, _) = Make(TerminalLockState.Password, level, new Words(pool));
        var opening = source.Open(Ref);
        Assert.Equal(TerminalOpenStatus.Locked, opening.Status);
        var board = Assert.IsType<HackingBoard>(Assert.IsType<RecordTerminalSource.Recording>(opening.Hack).Inner);
        Assert.Contains(board.Password, pool);
        Assert.Equal(length, board.Password.Length);
    }

    [Fact]
    public void Hacking_guesses_use_the_perk_adjustment_for_each_open()
    {
        var (_, records, _) = Make(TerminalLockState.Password);
        var adjustment = 1.0;
        var source = new RecordTerminalSource(records, new Words("COLD", "CORD"), () => 0,
            guesses: (id, value) => { Assert.Equal(Ref, id); return value + adjustment; });
        Assert.Equal(5, source.Open(Ref).Hack!.MaxAttempts);
        adjustment = -2;
        Assert.Equal(2, source.Open(Ref).Hack!.MaxAttempts);
    }

    [Fact]
    public void An_odd_reference_id_adds_one_letter()
    {
        string[] pool = { "ABCDE", "ABCDF", "ABCDG" };
        string oddRef = RecordKey.Format("A.esp", 0x803);
        var (source, records, _) = Make(TerminalLockState.Password, 0, new Words(pool));
        records.Placements[oddRef] = records.Placements[Ref];
        Assert.Equal(5, ((HackingBoard)((RecordTerminalSource.Recording)source.Open(oddRef).Hack!).Inner).Password.Length);
    }

    [Fact]
    public void Too_few_words_for_the_length_makes_the_terminal_unavailable_with_a_reason()
    {
        var (source, _, _) = Make(TerminalLockState.Password, 3);
        var opening = source.Open(Ref);
        Assert.Equal(TerminalOpenStatus.Unavailable, opening.Status);
        Assert.Equal(RecordTerminalOptions.NoWordsText, opening.Reason);
    }

    [Fact]
    public void A_missing_dictionary_gives_its_own_player_facing_reason()
    {
        var (_, records, _) = Make(TerminalLockState.Password, 3);
        var options = new RecordTerminalOptions { NoWords = RecordTerminalOptions.MissingDictionaryText };
        var source = new RecordTerminalSource(records, new Words(), () => 0, seed: () => 5, options: options);
        var opening = source.Open(Ref);
        Assert.Equal(TerminalOpenStatus.Unavailable, opening.Status);
        Assert.Equal(RecordTerminalOptions.MissingDictionaryText, opening.Reason);
        Assert.Contains("FalloutDict.txt", opening.Reason);
    }

    [Fact]
    public void A_refused_lock_is_unavailable_with_the_placement_reason()
    {
        var (source, _, _) = Make(TerminalLockState.Refused);
        var opening = source.Open(Ref);
        Assert.Equal(TerminalOpenStatus.Unavailable, opening.Status);
        Assert.Equal("Nope.", opening.Reason);
    }

    [Fact]
    public void A_hacked_terminal_opens_afterwards_and_a_cancelled_hack_stays_locked()
    {
        var (source, _, _) = Make(TerminalLockState.Password, 0);
        source.HackFinished(Ref, HackingOutcome.Cancelled);
        Assert.Equal(TerminalOpenStatus.Locked, source.Open(Ref).Status);
        source.HackFinished(Ref, HackingOutcome.Accepted);
        Assert.Equal(TerminalOpenStatus.Open, source.Open(Ref).Status);
    }

    [Fact]
    public void A_lockout_blocks_reopening_for_ten_seconds_then_a_fresh_board_appears()
    {
        var (source, _, clock) = Make(TerminalLockState.Password, 0);
        clock[0] = 100;
        source.HackFinished(Ref, HackingOutcome.LockedOut);
        clock[0] = 109.9;
        var blocked = source.Open(Ref);
        Assert.Equal(TerminalOpenStatus.LockedOut, blocked.Status);
        Assert.Equal(RecordTerminalOptions.LockedOutText, blocked.Reason);
        clock[0] = 110;
        Assert.Equal(TerminalOpenStatus.Locked, source.Open(Ref).Status);
    }

    static bool IsPassword(HackingBoard board, HackingHit hit) =>
        new string(Enumerable.Range(hit.Start, hit.Length).Select(board.CellAt).ToArray()) == board.Password;

    static HackingHit Hit(HackingBoard board, bool password)
    {
        for (int i = 0; i < board.Geometry.Cells; i++)
            if (board.HitAt(i) is { Kind: HackingHitKind.Word } hit
                && (new string(Enumerable.Range(hit.Start, hit.Length).Select(board.CellAt).ToArray()) == board.Password) == password)
                return hit;
        throw new InvalidOperationException();
    }

    [Fact]
    public void A_lockout_is_recorded_when_the_last_guess_fails_even_if_the_menu_closes_before_it_finishes()
    {
        var (source, _, clock) = Make(TerminalLockState.Password, 0);
        var hack = (RecordTerminalSource.Recording)source.Open(Ref).Hack!;
        var board = (HackingBoard)hack.Inner;
        for (int i = 0; i < 20 && board.AttemptsRemaining > 0; i++)
            for (int c = 0; c < board.Geometry.Cells && board.AttemptsRemaining > 0; c++)
                if (board.HitAt(c) is { Kind: HackingHitKind.Word } h && !IsPassword(board, h)) hack.Select(h);
        Assert.Equal(0, board.AttemptsRemaining);
        Assert.Equal(TerminalOpenStatus.LockedOut, source.Open(Ref).Status);
        clock[0] = 10;
        Assert.Equal(TerminalOpenStatus.Locked, source.Open(Ref).Status);
    }

    [Fact]
    public void A_late_finished_report_does_not_renew_a_lockout_already_recorded_at_the_guess()
    {
        var (source, _, clock) = Make(TerminalLockState.Password, 0);
        var hack = (RecordTerminalSource.Recording)source.Open(Ref).Hack!;
        var board = (HackingBoard)hack.Inner;
        for (int c = 0; c < board.Geometry.Cells && board.AttemptsRemaining > 0; c++)
            if (board.HitAt(c) is { Kind: HackingHitKind.Word } h && !IsPassword(board, h)) hack.Select(h);
        clock[0] = 12;
        source.HackFinished(Ref, HackingOutcome.LockedOut);
        clock[0] = 13;
        Assert.Equal(TerminalOpenStatus.Locked, source.Open(Ref).Status);
    }

    [Fact]
    public void A_correct_guess_unlocks_the_terminal_without_waiting_for_the_menu_to_finish()
    {
        var (source, _, _) = Make(TerminalLockState.Password, 0);
        var hack = (RecordTerminalSource.Recording)source.Open(Ref).Hack!;
        Assert.Equal(HackingGuessKind.Correct, hack.Select(Hit((HackingBoard)hack.Inner, true)).Kind);
        Assert.Equal(TerminalOpenStatus.Open, source.Open(Ref).Status);
    }

    sealed class Verdicts : ITerminalConditions
    {
        readonly Dictionary<ushort, CtdaVerdict> _byFunction;

        public Verdicts(Dictionary<ushort, CtdaVerdict> byFunction) => _byFunction = byFunction;

        public List<IReadOnlyList<RecordCondition>> Asked { get; } = new();

        public CtdaVerdict Evaluate(IReadOnlyList<RecordCondition> conditions)
        {
            Asked.Add(conditions);
            return _byFunction[conditions[0].Row.Function];
        }
    }

    static IReadOnlyList<RecipeCondition> Rows(ushort marker) =>
        new[] { new RecipeCondition(new RadicleCondition(0, 0, marker, 0, 0, 0, 1, 0, 0, null, null), null, null, null, null) };

    static (RecordTerminalSource Source, Verdicts Verdicts) Conditional(Dictionary<ushort, CtdaVerdict> byFunction, bool withEvaluator = true, bool withRows = true)
    {
        var records = new FakeRecords();
        var verdicts = new Verdicts(byFunction);
        records.Terms[Base] = new TerminalRecord(new FormKey("A.esp", 0x900), T("Name"), T("Header"), T("Welcome"),
            new[]
            {
                new TerminalBodyEntry(T("first"), 1, withRows ? Rows(10) : null),
                new TerminalBodyEntry(T("second"), 1, withRows ? Rows(11) : null),
                new TerminalBodyEntry(T("fallback"), 0),
            },
            new[]
            {
                Item("Shown", ItemType.DisplayText, 1, conditions: 1) with { Conditions = withRows ? Rows(20) : null },
                Item("Hidden", ItemType.DisplayText, 2, conditions: 1, response: "Done", page: "Read") with { Conditions = withRows ? Rows(21) : null },
                Item("Grey", ItemType.DisplayText, 3, conditions: 1) with { Conditions = withRows ? Rows(22) : null },
                Item("Plain", ItemType.DisplayText, 4),
            }, Array.Empty<TerminalHolotapeEntry>());
        records.Placements[Ref] = new TerminalPlacement(Base, TerminalLockState.Unlocked);
        var source = new RecordTerminalSource(records, new Words(), () => 0, conditions: withEvaluator ? verdicts : null);
        return (source, verdicts);
    }

    static readonly Dictionary<ushort, CtdaVerdict> Mixed = new()
    {
        [10] = CtdaVerdict.False, [11] = CtdaVerdict.True,
        [20] = CtdaVerdict.True, [21] = CtdaVerdict.False, [22] = CtdaVerdict.Unevaluable,
    };

    [Fact]
    public void The_body_is_the_first_whose_conditions_pass()
    {
        var (source, verdicts) = Conditional(Mixed);
        Assert.Equal("second", source.Node(Ref, Base)!.Body);
        Assert.Equal(new ushort[] { 10, 11, 20, 21, 22 }, verdicts.Asked.Select(a => a[0].Row.Function));
    }

    [Fact]
    public void An_unevaluable_body_is_skipped_and_the_unconditional_one_wins()
    {
        var (source, _) = Conditional(new() { [10] = CtdaVerdict.Unevaluable, [11] = CtdaVerdict.False, [20] = CtdaVerdict.True, [21] = CtdaVerdict.True, [22] = CtdaVerdict.True });
        Assert.Equal("fallback", source.Node(Ref, Base)!.Body);
    }

    [Fact]
    public void A_failing_entry_is_hidden_an_unevaluable_one_is_greyed_and_the_ids_keep_the_record_index()
    {
        var (source, _) = Conditional(Mixed);
        var node = source.Node(Ref, Base)!;
        Assert.Equal(new[] { "0", "2", "3" }, node.Entries.Select(e => e.Id));
        Assert.Equal(new[] { "Shown", "Grey", "Plain" }, node.Entries.Select(e => e.Text));
        Assert.Equal(new string?[] { null, string.Empty, null }, node.Entries.Select(e => e.Unavailable));
    }

    [Fact]
    public void Running_a_shown_entry_after_a_hidden_one_still_reports_its_own_item_id()
    {
        var (source, _) = Conditional(Mixed);
        var runs = new List<TerminalEntryRun>();
        source.EntryRunRequested += runs.Add;
        source.EntryRun(Ref, Base, "3");
        Assert.Equal(new[] { new TerminalEntryRun(Ref, Base, 4) }, runs);
    }

    [Fact]
    public void An_entry_that_just_ran_keeps_its_text_when_its_conditions_now_fail()
    {
        var (source, _) = Conditional(Mixed);
        Assert.Equal("Hidden", source.RanEntry(Ref, Base, "1")!.Text);
        ITerminalSource wrapped = new HolotapeTerminalSource(source, new FakeRecordReader(), () => Array.Empty<string>());
        TerminalEntry? ran = wrapped.RanEntry(Ref, Base, "1");
        Assert.Equal(("Hidden", "Done", "Read"), (ran?.Text, ran?.Response, ran?.PageText));
    }

    [Fact]
    public void Conditions_the_record_did_not_carry_stay_unevaluable_even_with_an_evaluator()
    {
        var (source, verdicts) = Conditional(Mixed, withRows: false);
        var node = source.Node(Ref, Base)!;
        Assert.Equal("fallback", node.Body);
        Assert.Equal(new[] { "0", "1", "2", "3" }, node.Entries.Select(e => e.Id));
        Assert.Equal(new string?[] { string.Empty, string.Empty, string.Empty, null }, node.Entries.Select(e => e.Unavailable));
        Assert.Empty(verdicts.Asked);
    }

    [Fact]
    public void Without_an_evaluator_conditioned_entries_are_greyed_and_never_hidden()
    {
        var (source, _) = Conditional(Mixed, withEvaluator: false);
        var node = source.Node(Ref, Base)!;
        Assert.Equal("fallback", node.Body);
        Assert.Equal(new string?[] { string.Empty, string.Empty, string.Empty, null }, node.Entries.Select(e => e.Unavailable));
    }

    [Fact]
    public void The_flow_model_reaches_the_menu_through_the_source()
    {
        var (source, _, _) = Make();
        var flow = TerminalFlowModel.TryOpen(source, Ref, out _);
        Assert.NotNull(flow);
        Assert.NotNull(flow!.Menu);
    }

    [Fact]
    public void A_locked_flow_unlocks_the_terminal_when_the_password_is_picked()
    {
        var (source, _, _) = Make(TerminalLockState.Password, 0);
        var flow = TerminalFlowModel.TryOpen(source, Ref, out _);
        Assert.Equal(TerminalFlowPhase.Login, flow!.Phase);
        var hack = (RecordTerminalSource.Recording)source.Open(Ref).Hack!;
        Assert.Equal(TerminalOpenStatus.Locked, source.Open(Ref).Status);

        Assert.Equal(HackingGuessKind.Correct, hack.Select(Hit((HackingBoard)hack.Inner, true)).Kind);

        Assert.Equal(TerminalOpenStatus.Open, source.Open(Ref).Status);
        Assert.Equal(TerminalFlowPhase.Menu, TerminalFlowModel.TryOpen(source, Ref, out _)!.Phase);
    }
}

public class PlayerTerminalConditionsTests
{
    static RecordCondition Level(float value, uint runOn, uint reference = 0) =>
        new(new RadicleCondition(0x60, BitConverter.SingleToUInt32Bits(value), RadicleConditionFunctions.Id("GetLevel")!.Value, 0, 0, 0, runOn, reference, 0, null, null),
            null, null, null, null);

    static PlayerTerminalConditions At(int level) => new(new PlayerRecipeFacts(new PlayerItems(), () => level));

    [Theory]
    [InlineData(4, CtdaVerdict.False)]
    [InlineData(5, CtdaVerdict.True)]
    public void A_condition_on_the_target_is_evaluated_for_the_player(int level, CtdaVerdict expected) =>
        Assert.Equal(expected, At(level).Evaluate(new[] { Level(5f, RecipeConditionGate.RunOnTarget) }));

    [Fact]
    public void A_condition_on_the_terminal_itself_is_unevaluable_not_answered_with_the_player_level()
    {
        Assert.Equal(CtdaVerdict.Unevaluable, At(9).Evaluate(new[] { Level(5f, RecipeConditionGate.RunOnSubject) }));
    }

    [Fact]
    public void A_condition_naming_the_player_reference_is_evaluated_for_the_player()
    {
        Assert.Equal(CtdaVerdict.True, At(9).Evaluate(new[] { Level(5f, 2, 0x14) }));
    }
}

public class TerminalActivationTests
{
    static readonly IReadOnlySet<string> Terminals = new HashSet<string> { "terminals" };
    static readonly IReadOnlySet<string> NoGroups = new HashSet<string>();

    static ActivationTarget Target(IReadOnlySet<string>? groups = null, string key = "000800:A.esp") =>
        new(key, "000801:A.esp", "Terminal", groups ?? Terminals);

    static FakeTerminalSource Source()
    {
        var source = new FakeTerminalSource();
        source.Nodes["root"] = FakeTerminalSource.Node("root", "H", "W", "B");
        return source;
    }

    [Fact]
    public void Only_the_terminals_group_is_handled()
    {
        var handler = TestTerminalActivation.Create(Source(), _ => true, _ => { });
        Assert.True(handler.HandlesTarget(Target()));
        Assert.False(handler.HandlesTarget(Target(NoGroups)));
        Assert.False(handler.HandlesTarget(Target(key: string.Empty)));
    }

    [Fact]
    public void A_good_terminal_is_shown_and_handled()
    {
        TerminalFlowModel? shown = null;
        var handler = TestTerminalActivation.Create(Source(), f => { shown = f; return true; }, _ => { });
        Assert.Equal(ActivationStatus.Handled, handler.ActivateTarget(Target()).Status);
        Assert.NotNull(shown);
    }

    [Fact]
    public void An_unopenable_terminal_is_blocked_and_the_reason_is_shown()
    {
        var refused = new List<string>();
        var source = Source();
        source.Opening = new TerminalOpening(TerminalOpenStatus.Unavailable, Reason: "Locked up.");
        var result = TestTerminalActivation.Create(source, _ => true, refused.Add).ActivateTarget(Target());
        Assert.Equal(ActivationStatus.Blocked, result.Status);
        Assert.Equal(new[] { "Locked up." }, refused);
    }

    [Fact]
    public void A_refusal_the_terminal_already_reported_needs_no_generic_notice_but_a_silent_stack_refusal_does()
    {
        var source = Source();
        source.Opening = new TerminalOpening(TerminalOpenStatus.Unavailable, Reason: "Locked up.");
        Assert.False(TestTerminalActivation.Create(source, _ => true, _ => { }).ActivateTarget(Target()).NeedsNotice);
        Assert.True(TestTerminalActivation.Create(Source(), _ => false, _ => { }).ActivateTarget(Target()).NeedsNotice);
        Assert.False(new ActivationResult(ActivationStatus.Handled).NeedsNotice);
    }

    [Fact]
    public void A_terminal_already_open_is_refused_until_its_flow_closes()
    {
        var refused = new List<string>();
        TerminalFlowModel? first = null;
        var handler = TestTerminalActivation.Create(Source(), f => { first ??= f; return true; }, refused.Add);
        handler.ActivateTarget(Target());
        Assert.Equal(ActivationStatus.Blocked, handler.ActivateTarget(Target()).Status);
        Assert.Equal(new[] { TerminalActivation.InUse }, refused);
        Assert.Equal(ActivationStatus.Handled, handler.ActivateTarget(Target(key: "000802:A.esp")).Status);
        first!.Close();
        Assert.Equal(ActivationStatus.Handled, handler.ActivateTarget(Target()).Status);
    }

    [Fact]
    public void A_menu_stack_that_refuses_the_flow_closes_it_and_frees_the_terminal()
    {
        bool accept = false;
        var handler = TestTerminalActivation.Create(Source(), _ => accept, _ => { });
        Assert.Equal(ActivationStatus.Blocked, handler.ActivateTarget(Target()).Status);
        accept = true;
        Assert.Equal(ActivationStatus.Handled, handler.ActivateTarget(Target()).Status);
    }

    [Fact]
    public void A_menu_push_that_throws_frees_the_terminal_and_rethrows()
    {
        bool throwNow = true;
        var handler = TestTerminalActivation.Create(Source(), _ => throwNow ? throw new InvalidOperationException() : true, _ => { });
        Assert.Throws<InvalidOperationException>(() => handler.ActivateTarget(Target()));
        throwNow = false;
        Assert.Equal(ActivationStatus.Handled, handler.ActivateTarget(Target()).Status);
    }

    [Fact]
    public void The_dispatcher_routes_a_terminal_target_to_the_handler()
    {
        var dispatcher = new ActivationDispatcher();
        int shown = 0;
        dispatcher.Register(TestTerminalActivation.Create(Source(), _ => { shown++; return true; }, _ => { }));
        Assert.Equal(ActivationStatus.Handled, dispatcher.Dispatch(Target()).Status);
        Assert.Equal(1, shown);
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Terminals;
using System.Collections.Generic;
using System.Linq;
using Xunit;

public sealed class TerminalArtTests
{
    private sealed class FakeMetrics(double lineHeight, Func<string, double> width, Func<string, IReadOnlyList<double>> lines) : TerminalMetrics
    {
        public override double LineHeight => lineHeight;

        public override double TerminalTextWidth(string text) => width(text);

        public override IReadOnlyList<double> LineWidths(string text) => lines(text);
    }

    private static readonly TerminalMetrics Metrics = new FakeMetrics(30, text => text.Length * 10, Visual);

    private static IReadOnlyList<double> Visual(string text) =>
        text.Split('\n').SelectMany(line => Enumerable.Range(0, Math.Max(1, (line.Length + 70) / 71)).Select(i => Math.Min(71, line.Length - i * 71) * 10.0)).ToList();

    private static readonly SwfTranslations Words = SwfTranslations.Parse(Encoding.UTF8.GetBytes("$Exit\tLeave\n"));

    private static TerminalMenuModel Typing(string body, params TerminalEntry[] entries)
    {
        var source = new FakeTerminalSource();
        source.Nodes["root"] = FakeTerminalSource.Node("root", "ROBCO INDUSTRIES", "WELCOME", body, entries);
        return new TerminalMenuModel(source, "terminal", "root");
    }

    private static TerminalMenuModel Ready(string body, params TerminalEntry[] entries)
    {
        var menu = Typing(body, entries);
        menu.Handle(MenuInputAction.Accept);
        return menu;
    }

    private static TerminalMenuModel TypedTo(string body, int bodyChars, params TerminalEntry[] entries)
    {
        var menu = Typing(body, entries);
        menu.Tick((FakeHeaderAndWelcome + bodyChars + 0.5) / 60.0);
        Assert.True(menu.IsTyping);
        Assert.Equal(body[..bodyChars], menu.Body);
        return menu;
    }

    private const int FakeHeaderAndWelcome = 23;

    private static TerminalEntry[] Entries(int count) =>
        Enumerable.Range(0, count).Select(i => FakeTerminalSource.Entry("e" + i, "E" + i, TerminalEntryKind.Redraw)).ToArray();

    private static IEnumerable<SwfSprite> Labels(SwfBindings b) => b.Sprites.Where(s => s.Label is not null);

    [Fact]
    public void The_hidden_root_is_shown_and_every_hacking_clip_is_hidden()
    {
        var b = TerminalArt.Build(Ready("Body", Entries(1)), Metrics, true);

        Assert.Contains(TerminalArt.RootClip, b.Show);
        Assert.Contains(TerminalArt.HeaderField, b.Show);
        Assert.Contains(TerminalArt.WelcomeField, b.Show);
        Assert.Contains(TerminalArt.DisplayField, b.Show);
        Assert.Contains(TerminalArt.ResponseField, b.Show);
        Assert.Contains(TerminalArt.List, b.Show);
        Assert.Contains(TerminalArt.ResponsePrompt, b.Show);
        Assert.Contains(TerminalArt.Cursor, b.Show);
        foreach (var clip in TerminalArt.HackingClips)
            Assert.Contains(clip, b.Hide);
        Assert.Contains(TerminalArt.ListBorder, b.Hide);
    }

    [Fact]
    public void The_page_fields_carry_the_models_header_welcome_body_and_prompt()
    {
        var b = TerminalArt.Build(Ready("Body", Entries(1)), Metrics, true);

        Assert.Equal("ROBCO INDUSTRIES", b.Text[TerminalArt.HeaderField]);
        Assert.Equal("WELCOME", b.Text[TerminalArt.WelcomeField]);
        Assert.Equal("Body", b.Text[TerminalArt.DisplayField]);
        Assert.Equal(string.Empty, b.Text[TerminalArt.ResponseField]);
        Assert.DoesNotContain(TerminalArt.ResponsePrompt, b.Hide);
    }

    [Fact]
    public void The_response_prompt_stays_hidden_while_the_page_types()
    {
        var b = TerminalArt.Build(Typing("Body", Entries(1)), Metrics, true);

        Assert.Contains(TerminalArt.ResponsePrompt, b.Hide);
        Assert.DoesNotContain(b.Sprites, s => s.Bar is not null);
    }

    [Fact]
    public void The_list_drops_below_the_body_by_its_measured_height_and_the_down_arrow_stays_put()
    {
        var b = TerminalArt.Build(Ready("one\ntwo", Entries(2)), Metrics, true);

        Assert.Equal(67, b.Place[TerminalArt.List].Ty, 6);
        Assert.Equal(-67, b.Place[TerminalArt.ScrollDown].Ty, 6);
    }

    [Fact]
    public void An_empty_body_still_leaves_the_display_gap_above_the_list()
    {
        var b = TerminalArt.Build(Ready("", Entries(2)), Metrics, true);

        Assert.Equal(TerminalArt.DisplayY + TerminalArt.DisplayGap - TerminalArt.ListY, b.Place[TerminalArt.List].Ty, 6);
    }

    [Fact]
    public void A_long_line_counts_each_wrapped_row_and_a_blank_body_counts_none()
    {
        Assert.Equal(0, TerminalArt.Lines("", Metrics));
        Assert.Equal(1, TerminalArt.Lines(new string('x', 71), Metrics));
        Assert.Equal(2, TerminalArt.Lines(new string('x', 72), Metrics));
        Assert.Equal(3, TerminalArt.Lines("a\nb\nc", Metrics));
    }

    [Fact]
    public void The_selected_row_gets_a_bar_and_dark_ink_while_the_others_keep_light_ink()
    {
        var b = TerminalArt.Build(Ready("Body", Entries(2)), Metrics, true);

        var bar = Assert.Single(b.Sprites, s => s.Bar is not null);
        Assert.Equal(TerminalArt.List, bar.Parent);
        Assert.Equal(TerminalArt.BarX, bar.X);
        Assert.Equal(0.0, bar.Y);
        Assert.Equal(TerminalArt.BarSpan, bar.Bar!.Width);
        var labels = Labels(b).ToList();
        Assert.Equal(2, labels.Count);
        Assert.Equal(("E0", TerminalArt.SelectedInk), (labels[0].Label!.Text, labels[0].Label!.Rgb));
        Assert.Equal(("E1", TerminalArt.PlainInk), (labels[1].Label!.Text, labels[1].Label!.Rgb));
        Assert.Equal(TerminalArt.EntryTextY, labels[0].Y);
        Assert.Equal(TerminalArt.EntryPitch + TerminalArt.EntryTextY, labels[1].Y, 6);
        Assert.All(labels, s => Assert.Equal(TerminalArt.FontClass, s.Label!.FontClass));
    }

    [Fact]
    public void The_bar_is_clamped_to_the_stage_so_it_does_not_overrun_the_right_edge()
    {
        Assert.True(TerminalArt.ListX + TerminalArt.BarX + TerminalArt.BarSpan <= TerminalArt.StageWidth + 1e-9);
        Assert.True(TerminalArt.BarSpan < TerminalArt.BarWidth);
    }

    [Fact]
    public void The_arrows_follow_the_scroll_position()
    {
        var menu = Ready("Body", Entries(14));
        var top = TerminalArt.Build(menu, Metrics, true);

        Assert.Contains(TerminalArt.ScrollUp, top.Hide);
        Assert.DoesNotContain(TerminalArt.ScrollDown, top.Hide);

        menu.Select(13);
        var end = TerminalArt.Build(menu, Metrics, true);

        Assert.DoesNotContain(TerminalArt.ScrollUp, end.Hide);
        Assert.Contains(TerminalArt.ScrollDown, end.Hide);
    }

    [Fact]
    public void A_tall_body_shrinks_the_list_and_the_window_keeps_the_selection_in_view()
    {
        var body = string.Join("\n", Enumerable.Range(0, 10).Select(i => "l" + i));
        var menu = Ready(body, Entries(14));
        menu.Select(9);

        var b = TerminalArt.Build(menu, Metrics, true);

        var labels = Labels(b).ToList();
        Assert.Equal(5, labels.Count);
        Assert.Equal("E5", labels[0].Label!.Text);
        Assert.Equal(("E9", TerminalArt.SelectedInk), (labels[4].Label!.Text, labels[4].Label!.Rgb));
    }

    [Fact]
    public void Moving_the_selection_up_inside_the_window_moves_the_bar_and_does_not_scroll_the_list()
    {
        var body = string.Join("\n", Enumerable.Range(0, 10).Select(i => "l" + i));
        var menu = Ready(body, Entries(14));
        menu.Select(9);
        var first = TerminalArt.Layout(menu, Metrics).Window.First;

        menu.Select(8);
        var window = TerminalArt.Layout(menu, Metrics, first).Window;

        Assert.Equal(5, first);
        Assert.Equal(5, window.First);
        Assert.Equal(3, window.Rows.ToList().FindIndex(row => row.Selected));
    }

    [Fact]
    public void The_cursor_sits_at_the_end_of_the_prompt_text_once_typing_is_done()
    {
        var b = TerminalArt.Build(Ready("Body", Entries(1)), Metrics, true);

        var place = b.Place[TerminalArt.Cursor];
        Assert.Equal(TerminalArt.ResponseX - TerminalArt.CursorX, place.Tx, 6);
        Assert.Equal(TerminalArt.ResponseY - TerminalArt.CursorY, place.Ty, 6);
    }

    [Fact]
    public void Crt_overlay_defaults_and_clamping_stay_subtle_and_finite()
    {
        var defaults = TerminalArt.CrtOverlay;
        Assert.Equal(defaults, defaults.Clamped());
        Assert.InRange(defaults.ScanlineCount, TerminalCrtOverlayConfig.MinScanlineCount, TerminalCrtOverlayConfig.MaxScanlineCount);
        Assert.InRange(defaults.ScanlineStrength, 0.01, 0.25);
        Assert.InRange(defaults.VignetteStrength, 0.05, 0.5);
        Assert.InRange(defaults.PhosphorGlow, 0.0, 0.15);

        var clamped = new TerminalCrtOverlayConfig(double.NaN, -1.0, 5.0, double.PositiveInfinity, 2.0, -0.5).Clamped();
        Assert.Equal(TerminalCrtOverlayConfig.DefaultScanlineCount, clamped.ScanlineCount);
        Assert.Equal(0.0, clamped.ScanlineStrength);
        Assert.Equal(0.6, clamped.VignetteStrength);
        Assert.Equal(TerminalCrtOverlayConfig.DefaultVignetteRadius, clamped.VignetteRadius);
        Assert.Equal(0.25, clamped.PhosphorGlow);
        Assert.Equal(0.0, clamped.MaxOpacity);
    }

    [Fact]
    public void A_trailing_line_break_keeps_the_cursor_at_the_end_of_the_previous_line()
    {
        var b = TerminalArt.Build(TypedTo("abc\ndef", 4, Entries(1)), Metrics, true);

        var place = b.Place[TerminalArt.Cursor];
        Assert.Equal(TerminalArt.DisplayX + TerminalArt.TextGutter + 30 - TerminalArt.CursorX, place.Tx, 6);
        Assert.Equal(TerminalArt.DisplayY + TerminalArt.TextGutter - TerminalArt.CursorY, place.Ty, 6);
    }

    [Fact]
    public void A_wrapped_tail_puts_the_cursor_at_the_end_of_the_last_visual_line()
    {
        var body = new string('x', 72) + " yy";
        var b = TerminalArt.Build(TypedTo(body, 72, Entries(1)), Metrics, true);

        var place = b.Place[TerminalArt.Cursor];
        Assert.Equal(TerminalArt.DisplayX + TerminalArt.TextGutter + 10 - TerminalArt.CursorX, place.Tx, 6);
        Assert.Equal(TerminalArt.DisplayY + TerminalArt.TextGutter + 30 - TerminalArt.CursorY, place.Ty, 6);
    }

    [Fact]
    public void The_list_rows_shrink_to_fit_like_the_real_text_option()
    {
        var b = TerminalArt.Build(Ready("Body", Entries(2)), Metrics, true);

        Assert.All(Labels(b), s => Assert.True(s.Label!.Shrink));
    }

    [Fact]
    public void The_page_shape_follows_the_art_font_advance_and_line_height()
    {
        Assert.Equal((71, 16), TerminalArt.Fit(Metrics));
        var narrow = new FakeMetrics(28, text => text.Length * 14.2, Visual);
        Assert.Equal((50, 17), TerminalArt.Fit(narrow));
        var broken = new FakeMetrics(0, _ => 0, Visual);
        Assert.Equal((new TerminalOptions().Columns, new TerminalOptions().PageLines), TerminalArt.Fit(broken));
    }

    [Fact]
    public void Relaying_out_the_model_repaginates_the_body_to_the_new_shape()
    {
        var menu = Typing("aaaa bbbb cccc dddd eeee ffff", Entries(1));
        Assert.Equal(1, menu.PageCount);

        menu.Relayout(10, 2);

        Assert.Equal(2, menu.PageCount);
    }

    [Fact]
    public void The_cursor_trails_the_header_while_it_is_being_typed()
    {
        var menu = Typing("Body", Entries(1));
        menu.Tick(0.1);
        Assert.InRange(menu.Header.Length, 1, 15);

        var b = TerminalArt.Build(menu, Metrics, true);

        var place = b.Place[TerminalArt.Cursor];
        Assert.Equal(TerminalArt.HeaderX + TerminalArt.TextGutter + menu.Header.Length * 10 - TerminalArt.CursorX, place.Tx, 6);
        Assert.Equal(TerminalArt.HeaderY + TerminalArt.TextGutter - TerminalArt.CursorY, place.Ty, 6);
    }

    [Theory]
    [InlineData(0.0, true)]
    [InlineData(0.2, true)]
    [InlineData(0.21, false)]
    [InlineData(0.41, false)]
    [InlineData(0.42, true)]
    [InlineData(-1.0, true)]
    public void The_cursor_blinks_five_frames_on_and_five_off_at_24_frames_a_second(double seconds, bool on) =>
        Assert.Equal(on, TerminalArt.BlinkOn(seconds));

    [Fact]
    public void The_cursor_is_hidden_in_the_off_half_of_the_blink()
    {
        var menu = Ready("Body", Entries(1));

        Assert.DoesNotContain(TerminalArt.Cursor, TerminalArt.Build(menu, Metrics, true).Hide);
        Assert.Contains(TerminalArt.Cursor, TerminalArt.Build(menu, Metrics, false).Hide);
    }

    [Fact]
    public void Only_the_back_hint_reaches_the_bar_translated_by_its_key()
    {
        var hints = new MenuHint[]
        {
            new(MenuInputAction.Accept, "Accept"),
            new(MenuInputAction.PageDown, "Page down"),
            new(MenuInputAction.Back, "Exit"),
        };

        var shown = TerminalArt.Hints(hints, Words);

        var hint = Assert.Single(shown);
        Assert.Equal(new MenuHint(MenuInputAction.Back, "Leave"), hint);
        Assert.Equal("Back", Assert.Single(TerminalArt.Hints([new MenuHint(MenuInputAction.Back, "Back")], Words)).Label);
    }

    [Fact]
    public void The_bar_is_bound_when_there_is_a_back_hint_and_hidden_when_there_is_none()
    {
        var withBack = TerminalArt.BuildButtons([new MenuHint(MenuInputAction.Back, "Exit")], Words, false);
        var without = TerminalArt.BuildButtons([new MenuHint(MenuInputAction.Accept, "Accept")], Words, false);

        Assert.Single(withBack.HintBars);
        Assert.Equal(TerminalArt.HintBar, withBack.HintBars[0].Path);
        Assert.Equal("Tab", withBack.HintBars[0].Hints.Single().Key);
        Assert.Contains(TerminalArt.HintBar, withBack.Show);
        Assert.Contains(TerminalArt.HintBar, without.Hide);
        var driver = new MenuInputDriver { KeyOverrides = TerminalArt.KeyOverrides };
        Assert.Equal([MenuInputAction.Back], driver.Handle(MenuInputEvent.FromKey(MenuKey.Tab, true)));
        driver.Handle(MenuInputEvent.FromKey(MenuKey.Tab, false));
        Assert.Equal([MenuInputAction.Back], driver.Handle(MenuInputEvent.FromKey(MenuKey.Escape, true)));
    }

    [Fact]
    public void The_font_class_is_part_of_the_binding_signature()
    {
        var plain = new SwfBindings();
        plain.Sprites.Add(new SwfSprite("", "p", 0, 0, 1, new SwfSpriteText("x", 0, 0, 10, 10, 26, false)));
        var terminal = new SwfBindings();
        terminal.Sprites.Add(new SwfSprite("", "p", 0, 0, 1, new SwfSpriteText("x", 0, 0, 10, 10, 26, false, FontClass: TerminalArt.FontClass)));

        Assert.NotEqual(plain.Signature(), terminal.Signature());
    }
}

public sealed class HackingArtTests
{
    private sealed class GridMetrics(double advance, double lineHeight, bool monospace = true) : TerminalMetrics
    {
        public override double LineHeight => lineHeight;

        public override double TerminalTextWidth(string text) => text.Sum(c => monospace || c != 'i' ? advance : advance / 2);

        public override IReadOnlyList<double> LineWidths(string text) => [TerminalTextWidth(text)];
    }

    private sealed class WrapSession : IHackingSession
    {
        private readonly char[] _cells = new string('.', 384).ToCharArray();

        public WrapSession()
        {
            "ABCD".CopyTo(0, _cells, 10, 4);
        }

        public HackingGeometry Geometry => HackingGeometry.Standard;
        public int MaxAttempts => 4;
        public int AttemptsRemaining => 4;
        public bool StillValid => true;

        public char CellAt(int index) => _cells[index];

        public HackingHit? HitAt(int index) => index is >= 10 and < 14 ? new HackingHit(10, 4, HackingHitKind.Word) : null;

        public HackingGuess Select(HackingHit hit) => new(HackingGuessKind.Ignored);
    }

    private sealed class FakeStage(Dictionary<string, (double X, double Y)> origins, Dictionary<string, double> widths) : HackingStage
    {
        public override bool Origin(string path, out double x, out double y)
        {
            (x, y) = origins.GetValueOrDefault(path);
            return origins.ContainsKey(path);
        }

        public override bool HackingStageSize(string path, out double width, out double height)
        {
            height = 0;
            return widths.TryGetValue(path, out width);
        }
    }

    private static Dictionary<string, (double X, double Y)> StageOrigins(double textX = 2, double textY = 2)
    {
        var origins = new Dictionary<string, (double X, double Y)>
        {
            [HackingArt.Highlight(1)] = (49, 158.5),
            [HackingArt.Highlight(2)] = (49, 158.5),
            [TerminalArt.DisplayField] = (51, 119.45),
            [TerminalArt.Cursor] = (51.2, 36.25),
            [TerminalArt.ResponsePrompt] = (51, 634.45),
            [TerminalArt.ResponseField] = (83, 634.45),
            [HackingArt.Log] = (738.95, 587.45),
        };
        for (var i = 1; i <= 2; i++)
        {
            origins[HackingArt.Highlight(i) + HackingArt.HighlightText] = (textX, textY);
            origins[HackingArt.Highlight(i) + HackingArt.HighlightBorder] = (0, 0);
        }
        return origins;
    }

    private static HackingFrame FrameOf(Dictionary<string, (double X, double Y)>? origins = null) =>
        HackingArt.Read(new FakeStage(origins ?? StageOrigins(), new()
        {
            [HackingArt.Highlight(1) + HackingArt.HighlightBorder] = 213,
            [HackingArt.Highlight(2) + HackingArt.HighlightBorder] = 213,
        }))!;

    private static readonly TerminalMetrics Metrics = new GridMetrics(10, 30);

    private static readonly HackingFrame Frame = FrameOf();

    private static readonly SwfTranslations Words = SwfTranslations.Parse(Encoding.UTF8.GetBytes("$AttemptsRemaining:\tATTEMPTS\n"));

    private static HackingMenuModel Playing(IHackingSession? session = null)
    {
        var model = new HackingMenuModel(session ?? new FakeHackingSession());
        model.Adopt(HackingArt.Options(model.Options, Metrics));
        model.Handle(MenuInputAction.Accept);
        Assert.Equal(HackingPhase.Playing, model.Phase);
        return model;
    }

    private static string Clip(int number) => HackingArt.Highlight(number);

    [Fact]
    public void The_standard_board_is_thirty_nine_characters_wide_and_sixteen_lines_tall()
    {
        var g = HackingGeometry.Standard;

        Assert.Equal(39, g.LineChars);
        Assert.Equal(20, g.ColumnChars);
        Assert.Equal(639, g.DisplayChars);
        Assert.Equal(16, g.RowsPerColumn);
    }

    [Theory]
    [InlineData(0, 7)]
    [InlineData(11, 18)]
    [InlineData(12, 47)]
    [InlineData(192, 27)]
    [InlineData(383, 638)]
    public void A_cell_lands_after_its_address_on_the_line_shared_by_both_columns(int cell, int display)
    {
        Assert.Equal(display, HackingGeometry.Standard.DisplayIndex(cell));
    }

    [Fact]
    public void Every_cell_round_trips_through_its_display_position_and_the_gaps_hit_nothing()
    {
        var g = HackingGeometry.Standard;
        for (var cell = 0; cell < g.Cells; cell++)
        {
            var display = g.DisplayIndex(cell);
            Assert.Equal(cell, g.CellAtDisplay(display / (g.LineChars + 1), display % (g.LineChars + 1)));
        }
        Assert.Equal(-1, g.CellAtDisplay(0, 6));
        Assert.Equal(-1, g.CellAtDisplay(0, 19));
        Assert.Equal(-1, g.CellAtDisplay(0, 20));
        Assert.Equal(-1, g.CellAtDisplay(0, 26));
        Assert.Equal(-1, g.CellAtDisplay(0, 39));
        Assert.Equal(-1, g.CellAtDisplay(16, 7));
        Assert.Equal(-1, g.CellAtDisplay(-1, 7));
    }

    [Fact]
    public void Each_line_holds_both_columns_with_their_addresses_and_a_separating_space()
    {
        var lines = HackingArt.Lines(new HackingMenuModel(new FakeHackingSession()));

        Assert.Equal(16, lines.Count);
        Assert.Equal("0xF000 COLD........ 0xF0C0 HOLD........", lines[0]);
        Assert.Equal("0xF00C CORD........ 0xF0CC ............", lines[1]);
        Assert.All(lines, line => Assert.Equal(39, line.Length));
    }

    [Fact]
    public void The_board_types_out_character_by_character_through_the_display_text()
    {
        var model = new HackingMenuModel(new FakeHackingSession());

        Assert.Equal(string.Empty, HackingArt.BoardText(model, HackingArt.Lines(model)));
        model.Tick(11.5 / 60);
        Assert.Equal("0xF000 COLD", HackingArt.BoardText(model, HackingArt.Lines(model)));
        model.Tick(36.0 / 60);
        Assert.Equal(HackingArt.Lines(model)[0] + "\n0xF00C ", HackingArt.BoardText(model, HackingArt.Lines(model)));
        model.Handle(MenuInputAction.Accept);
        Assert.Equal(639, HackingArt.BoardText(model, HackingArt.Lines(model)).Length);
        Assert.Equal(15, HackingArt.BoardText(model, HackingArt.Lines(model)).Count(c => c == '\n'));
    }

    [Fact]
    public void The_header_and_welcome_type_before_the_board_when_the_art_supplies_them()
    {
        var model = new HackingMenuModel(new FakeHackingSession());
        model.Adopt(HackingArt.Options(model.Options, Metrics));

        model.Tick(10.5 / 60);
        Assert.Equal(HackingArt.Header[..10], model.Header);
        Assert.Equal(string.Empty, model.Welcome);
        model.Tick(HackingArt.Header.Length / 60.0);
        Assert.Equal(HackingArt.Header, model.Header);
        Assert.StartsWith(HackingArt.Welcome[..8], model.Welcome);
        Assert.Equal(0, model.BoardTyped);
        model.Tick(HackingArt.Welcome.Length / 60.0 + 5.0 / 60);
        Assert.True(model.BoardTyped > 0);
        Assert.Equal(HackingArt.Welcome, model.Welcome);
    }

    [Fact]
    public void The_art_options_use_the_game_strings_a_prefix_and_the_field_wrap_width()
    {
        var options = HackingArt.Options(new HackingOptions { AcceptedHold = 7 }, Metrics);

        Assert.Equal(14, options.LogColumns);
        Assert.Equal(">", options.LogPrefix);
        Assert.Equal(7, options.AcceptedHold);
        Assert.Equal("Entry denied", options.Strings.Denied);
        Assert.Equal("Likeness={0}", options.Strings.Likeness);
        Assert.Equal("Password Accepted.", options.Strings.Granted);
        Assert.Equal("Dud Removed", options.Strings.DudRemoved);
        Assert.Equal("Tries Reset", options.Strings.Restored);
        Assert.Equal("Init Lockout", options.Strings.LockedOut);
    }

    [Fact]
    public void Only_a_fixed_advance_font_can_draw_the_columns()
    {
        Assert.True(HackingArt.IsMonospace(Metrics));
        Assert.False(HackingArt.IsMonospace(new GridMetrics(10, 30, false)));
        Assert.False(HackingArt.IsMonospace(new GridMetrics(0, 30)));
    }

    [Fact]
    public void A_hovered_word_is_one_mark_at_its_address_offset()
    {
        var model = Playing();

        var marks = HackingArt.Marks(model);

        Assert.Equal(new[] { new HackingMark(0, 7, "COLD") }, marks);
    }

    [Fact]
    public void A_junk_cell_with_no_word_is_marked_alone()
    {
        var model = Playing();
        model.Hover(8);

        Assert.Equal(new[] { new HackingMark(0, 15, ".") }, HackingArt.Marks(model));
    }

    [Fact]
    public void A_bracket_pair_is_marked_across_its_cells()
    {
        var model = Playing();
        model.Hover(31);

        Assert.Equal(new[] { new HackingMark(2, 13, "(..)") }, HackingArt.Marks(model));
    }

    [Fact]
    public void A_word_that_wraps_a_row_is_split_into_two_marks()
    {
        var model = Playing(new WrapSession());
        model.Hover(11);

        Assert.Equal(new[] { new HackingMark(0, 17, "AB"), new HackingMark(1, 7, "CD") }, HackingArt.Marks(model));
    }

    [Fact]
    public void Nothing_is_marked_while_the_board_is_typing_or_after_it_closes()
    {
        var typing = new HackingMenuModel(new FakeHackingSession());
        Assert.Empty(HackingArt.Marks(typing));

        var model = Playing();
        model.Cancel();
        Assert.Empty(HackingArt.Marks(model));
    }

    [Fact]
    public void A_point_over_the_board_maps_back_to_its_cell()
    {
        var g = HackingGeometry.Standard;

        Assert.Equal(0, HackingArt.CellAt(g, 2 + 70, 2, Metrics));
        Assert.Equal(11, HackingArt.CellAt(g, 2 + 70 + 119, 2 + 29, Metrics));
        Assert.Equal(12, HackingArt.CellAt(g, 2 + 70 + 1, 2 + 30, Metrics));
        Assert.Equal(192, HackingArt.CellAt(g, 2 + 270, 2, Metrics));
        Assert.Equal(-1, HackingArt.CellAt(g, 2 + 69, 2, Metrics));
        Assert.Equal(-1, HackingArt.CellAt(g, 1, 2, Metrics));
        Assert.Equal(-1, HackingArt.CellAt(g, 2 + 70, 2 + 16 * 30, Metrics));
        Assert.Equal(-1, HackingArt.CellAt(g, 2 + 390, 2, Metrics));
    }

    [Fact]
    public void The_prompt_sits_right_of_the_board_on_its_last_line()
    {
        var (x, y) = HackingArt.PromptAt(HackingGeometry.Standard, Metrics, Frame);

        Assert.Equal(49 + 39 * 10 + 6 + 10, x);
        Assert.Equal(158.5 + 15 * 30, y);
    }

    [Fact]
    public void The_typing_board_shows_the_root_and_no_hacking_status_clips()
    {
        var model = new HackingMenuModel(new FakeHackingSession());
        model.Tick(11.5 / 60);

        var b = HackingArt.Build(model, Metrics, Frame, Words, true);

        Assert.Contains(TerminalArt.RootClip, b.Show);
        Assert.Contains(HackingArt.Attempts, b.Hide);
        Assert.Contains(HackingArt.Log, b.Hide);
        Assert.Contains(Clip(1), b.Hide);
        Assert.Contains(HackingArt.Guess(1), b.Hide);
        Assert.Contains(TerminalArt.ResponsePrompt, b.Hide);
        Assert.Contains(TerminalArt.List, b.Hide);
        Assert.Equal("0xF000 COLD", b.Text[TerminalArt.DisplayField]);
        Assert.Equal(new SwfPlace(1, 49 - 51, 158.5 - 119.45), b.Place[TerminalArt.DisplayField]);
    }

    [Fact]
    public void The_cursor_follows_the_last_typed_character_on_the_board()
    {
        var model = new HackingMenuModel(new FakeHackingSession());
        model.Tick(11.5 / 60);

        var (x, y) = HackingArt.CursorTarget(model, HackingArt.Lines(model), Metrics, Frame, string.Empty);

        Assert.Equal(49 + 2 + 110, x);
        Assert.Equal(158.5 + 2, y);
    }

    [Fact]
    public void The_playing_board_shows_the_attempts_line_and_one_block_per_attempt()
    {
        var b = HackingArt.Build(Playing(), Metrics, Frame, Words, true);

        Assert.Contains(HackingArt.Attempts, b.Show);
        Assert.DoesNotContain(HackingArt.Attempts, b.Hide);
        Assert.Equal("ATTEMPTS", b.Text[HackingArt.Attempts]);
        for (var i = 1; i <= 4; i++)
            Assert.Contains(HackingArt.Guess(i), b.Show);
        Assert.Contains(HackingArt.Guess(5), b.Hide);
        Assert.DoesNotContain(HackingArt.Guess(5), b.Show);
    }

    [Fact]
    public void The_highlight_clip_is_moved_under_the_hovered_word_and_its_border_fits_the_text()
    {
        var b = HackingArt.Build(Playing(), Metrics, Frame, Words, true);

        Assert.Contains(Clip(1), b.Show);
        Assert.Contains(Clip(2), b.Hide);
        Assert.Equal("COLD", b.Text[Clip(1) + HackingArt.HighlightText]);
        Assert.Equal(new SwfPlace(1, 68, -2), b.Place[Clip(1) + HackingArt.HighlightText]);
        Assert.Equal(new SwfPlace(1, 70, 0), b.Place[Clip(1) + HackingArt.HighlightBorder]);
        Assert.Equal(44.0 / 213, b.FillX[Clip(1) + HackingArt.HighlightBorder]);
        Assert.Equal("COLD", b.Text[TerminalArt.ResponseField]);
    }

    [Fact]
    public void A_wrapped_word_uses_both_highlight_clips()
    {
        var model = Playing(new WrapSession());
        model.Hover(11);

        var b = HackingArt.Build(model, Metrics, Frame, Words, true);

        Assert.Equal("AB", b.Text[Clip(1) + HackingArt.HighlightText]);
        Assert.Equal("CD", b.Text[Clip(2) + HackingArt.HighlightText]);
        Assert.Equal(new SwfPlace(1, 170, 0), b.Place[Clip(1) + HackingArt.HighlightBorder]);
        Assert.Equal(new SwfPlace(1, 70, 30), b.Place[Clip(2) + HackingArt.HighlightBorder]);
        Assert.Equal("ABCD", b.Text[TerminalArt.ResponseField]);
        Assert.Contains(TerminalArt.HeaderField, b.Show);
        Assert.Contains(TerminalArt.DisplayField, b.Show);
        Assert.Contains(Clip(1), b.Show);
        Assert.Contains(Clip(1) + HackingArt.HighlightText, b.Show);
        Assert.Contains(Clip(1) + HackingArt.HighlightBorder, b.Show);
    }

    [Fact]
    public void The_response_prompt_and_text_move_beside_the_board()
    {
        var b = HackingArt.Build(Playing(), Metrics, Frame, Words, true);

        Assert.Equal(new SwfPlace(1, 455 - 51, 608.5 - 634.45), b.Place[TerminalArt.ResponsePrompt]);
        Assert.Equal(new SwfPlace(1, 465 - 83, 608.5 - 634.45), b.Place[TerminalArt.ResponseField]);
        Assert.Equal(new SwfPlace(1, 465 + 2 + 40 - 51.2, 608.5 + 2 - 36.25), b.Place[TerminalArt.Cursor]);
        Assert.DoesNotContain(TerminalArt.ResponsePrompt, b.Hide);
    }

    [Fact]
    public void A_wrong_guess_fills_the_side_log_above_the_response()
    {
        var model = Playing();
        model.Handle(MenuInputAction.Accept);

        var b = HackingArt.Build(model, Metrics, Frame, Words, true);

        Assert.Equal(">COLD\n>Entry denied\n>Likeness=3", b.Text[HackingArt.Log]);
        Assert.Contains(HackingArt.Log, b.Show);
        var height = (30 + 0.5) * 3 + 1;
        Assert.Equal(new SwfPlace(1, 455 - 738.95, 608.5 - height - 587.45), b.Place[HackingArt.Log]);
        Assert.Contains(HackingArt.Guess(3), b.Show);
        Assert.Contains(HackingArt.Guess(4), b.Hide);
    }

    [Fact]
    public void An_empty_log_keeps_the_log_field_hidden()
    {
        var b = HackingArt.Build(Playing(), Metrics, Frame, Words, true);

        Assert.Contains(HackingArt.Log, b.Hide);
        Assert.DoesNotContain(HackingArt.Log, b.Show);
    }

    [Fact]
    public void The_blinking_cursor_hides_on_its_off_beat()
    {
        Assert.Contains(TerminalArt.Cursor, HackingArt.Build(Playing(), Metrics, Frame, Words, false).Hide);
        Assert.DoesNotContain(TerminalArt.Cursor, HackingArt.Build(Playing(), Metrics, Frame, Words, true).Hide);
    }

    [Fact]
    public void The_highlight_clip_placement_follows_where_the_stage_puts_its_text_and_border()
    {
        var origins = StageOrigins(5, 7);
        origins[Clip(1) + HackingArt.HighlightBorder] = (1, 3);
        var frame = FrameOf(origins);

        var b = HackingArt.Build(Playing(), Metrics, frame, Words, true);

        Assert.Equal(new SwfPlace(1, 70 - 5, 0 - 7), b.Place[Clip(1) + HackingArt.HighlightText]);
        Assert.Equal(new SwfPlace(1, 70 - 1, 0 - 3), b.Place[Clip(1) + HackingArt.HighlightBorder]);
    }

    [Fact]
    public void The_border_scale_uses_the_width_the_stage_reports_for_the_border_clip()
    {
        var stage = new FakeStage(StageOrigins(), new()
        {
            [Clip(1) + HackingArt.HighlightBorder] = 88,
            [Clip(2) + HackingArt.HighlightBorder] = 88,
        });

        var b = HackingArt.Build(Playing(), Metrics, HackingArt.Read(stage)!, Words, true);

        Assert.Equal(44.0 / 88, b.FillX[Clip(1) + HackingArt.HighlightBorder]);
    }

    [Fact]
    public void The_frame_is_unavailable_when_the_stage_lacks_an_origin_or_a_border_width()
    {
        var missing = StageOrigins();
        missing.Remove(HackingArt.Log);
        var noWidth = new FakeStage(StageOrigins(), new() { [Clip(1) + HackingArt.HighlightBorder] = 213 });

        Assert.Null(HackingArt.Read(new FakeStage(missing, new() { [Clip(1) + HackingArt.HighlightBorder] = 213, [Clip(2) + HackingArt.HighlightBorder] = 213 })));
        Assert.Null(HackingArt.Read(noWidth));
        var shifted = StageOrigins();
        shifted[Clip(2)] = (50, 158.5);
        Assert.Null(HackingArt.Read(new FakeStage(shifted, new() { [Clip(1) + HackingArt.HighlightBorder] = 213, [Clip(2) + HackingArt.HighlightBorder] = 213 })));
        Assert.Equal((49d, 158.5), Frame.Board);
    }

    [Fact]
    public void A_missing_attempts_translation_leaves_the_attempts_field_hidden()
    {
        var b = HackingArt.Build(Playing(), Metrics, Frame, SwfTranslations.Empty, true);

        Assert.Contains(HackingArt.Attempts, b.Hide);
        Assert.DoesNotContain(HackingArt.Attempts, b.Show);
        Assert.False(b.Text.ContainsKey(HackingArt.Attempts));
        Assert.Contains(HackingArt.Guess(1), b.Show);
    }

    [Fact]
    public void Adopting_art_options_after_typing_has_started_is_ignored()
    {
        var model = new HackingMenuModel(new FakeHackingSession());
        model.Tick(3.0 / 60);

        model.Adopt(HackingArt.Options(model.Options, Metrics));

        Assert.Equal(string.Empty, model.Options.Strings.Header);
        Assert.Equal(string.Empty, model.Header);
    }

    [Fact]
    public void The_required_clips_cover_the_status_line_the_blocks_the_log_and_both_highlights()
    {
        Assert.Contains(HackingArt.Attempts, HackingArt.Required);
        Assert.Contains(HackingArt.Log, HackingArt.Required);
        Assert.Contains(HackingArt.Guess(5), HackingArt.Required);
        Assert.Contains(Clip(2) + HackingArt.HighlightBorder, HackingArt.Required);
        Assert.Equal("TerminalBase_mc/HackingHighlight1_mc", Clip(1));
    }
}

public class HolotapeTerminalSourceTests
{
    private const string Terminal = "000001:Test.esm";
    private const string TapeTerminal = "000010:Test.esm";
    private const string TapeSound = "000011:Test.esm";
    private const string TapeGame = "000012:Test.esm";
    private const string TapeScene = "000013:Test.esm";
    private const string NotATape = "000014:Test.esm";
    private const string TapeMenu = "000020:Test.esm";
    private const string Sound = "000021:Test.esm";

    private static FakeRecordReader Reader()
    {
        var reader = new FakeRecordReader();
        void Tape(string id, string name, string type, string? link = null, string? program = null)
        {
            FakeRecord record = reader.Add(id, "NOTE", "ed_" + name, name);
            record.Scalars["NOTE\\Type"] = type;
            if (link is not null)
                record.Links["SNAM"] = new[] { link };
            if (program is not null)
                record.Scalars["NOTE\\ProgramFile"] = program;
        }
        Tape(TapeTerminal, "Data Tape", "3", TapeMenu);
        Tape(TapeSound, "Audio Tape", "0", Sound);
        Tape(TapeGame, "Game Tape", "2", program: "Atomic.swf");
        Tape(TapeScene, "Voice Tape", "1", "000022:Test.esm");
        reader.Add(NotATape, "MISC", "junk", "Junk");
        return reader;
    }

    private static FakeTerminalSource Inner()
    {
        var inner = new FakeTerminalSource();
        inner.Nodes["root"] = FakeTerminalSource.Node("root", "HEAD", "", "", FakeTerminalSource.Entry("0", "Logs", target: "logs"));
        inner.Nodes["logs"] = FakeTerminalSource.Node("logs", "LOGS", "", "");
        inner.Nodes[TapeMenu] = FakeTerminalSource.Node(TapeMenu, "TAPE MENU", "", "From the tape");
        return inner;
    }

    [Fact]
    public void Read_FollowsTheNoteTypeAndIgnoresOtherRecords()
    {
        FakeRecordReader reader = Reader();

        Assert.Equal(new Holotape(TapeTerminal, "Data Tape", HolotapeKind.Terminal, TapeMenu), Holotape.Read(reader, TapeTerminal));
        Assert.Equal(new Holotape(TapeSound, "Audio Tape", HolotapeKind.Sound, Sound), Holotape.Read(reader, TapeSound));
        Assert.Equal(new Holotape(TapeGame, "Game Tape", HolotapeKind.Program, null, "Atomic.swf"), Holotape.Read(reader, TapeGame));
        Assert.Equal(HolotapeKind.Scene, Holotape.Read(reader, TapeScene)!.Kind);
        Assert.Null(Holotape.Read(reader, NotATape));
        Assert.Null(Holotape.Read(reader, "0000FF:Test.esm"));
    }

    [Fact]
    public void Root_OffersTheDriveOnlyWhenATapeIsCarried()
    {
        var carried = new List<string> { NotATape };
        var source = new HolotapeTerminalSource(Inner(), Reader(), () => carried);
        source.Open(Terminal);

        Assert.Single(source.Node(Terminal, "root")!.Entries);

        carried.Add(TapeGame);
        var entries = source.Node(Terminal, "root")!.Entries;
        Assert.Equal(2, entries.Count);
        Assert.Equal(HolotapeTerminalSource.DriveNode, entries[1].TargetNode);
        Assert.Empty(source.Node(Terminal, "logs")!.Entries.Where(entry => entry.TargetNode == HolotapeTerminalSource.DriveNode));
    }

    [Fact]
    public void Drive_LoadsTerminalTapesPlaysSoundTapesAndExplainsTheRest()
    {
        FakeTerminalSource inner = Inner();
        var loaded = new List<Holotape>();
        var carried = new[] { TapeTerminal, TapeSound, TapeGame, TapeScene, TapeSound };
        var source = new HolotapeTerminalSource(inner, Reader(), () => carried, loaded.Add);
        var flow = TerminalFlowModel.TryOpen(source, Terminal, out _)!;
        TerminalMenuModel menu = flow.Menu!;
        void Finish()
        {
            for (int i = 0; i < 8 && menu.Phase != TerminalPhase.Ready; i++)
                flow.Tick(6);
        }
        void Choose(string text)
        {
            Finish();
            Assert.True(menu.Activate(menu.Entries.ToList().FindIndex(entry => entry.Text == text)));
            flow.Tick(6);
            Finish();
        }

        Choose(new HolotapeStrings().Load);
        Assert.Equal(HolotapeTerminalSource.DriveNode, menu.NodeId);
        Assert.Equal(new[] { "Audio Tape", "Data Tape", "Game Tape", "Voice Tape" }, menu.Entries.Select(entry => entry.Text));
        Assert.Empty(inner.Runs);

        Choose("Game Tape");
        Assert.True(menu.IsShowingText);
        Assert.Contains("Program loaded", menu.Body);
        Assert.Equal("Atomic.swf", loaded.Single(tape => tape.Kind == HolotapeKind.Program).Program);
        flow.Handle(MenuInputAction.Back);

        Choose("Voice Tape");
        Assert.Contains("cannot be played", menu.Body);
        Assert.DoesNotContain(loaded, tape => tape.Kind == HolotapeKind.Scene);
        flow.Handle(MenuInputAction.Back);

        Choose("Audio Tape");
        Assert.Contains("Audio Tape", menu.Body);
        Assert.Equal(Sound, loaded.Single(tape => tape.Kind == HolotapeKind.Sound).Target);
        flow.Handle(MenuInputAction.Back);

        Choose("Data Tape");
        Assert.Equal(TapeMenu, menu.NodeId);
        Assert.Equal("From the tape", menu.Body);
        Assert.Equal(3, loaded.Count);
        Assert.Empty(inner.Runs);

        flow.Handle(MenuInputAction.Back);
        Finish();
        Assert.Equal(HolotapeTerminalSource.DriveNode, menu.NodeId);
        flow.Handle(MenuInputAction.Back);
        Finish();
        Assert.Equal("root", menu.NodeId);
        Choose("Logs");
        Assert.Equal(new[] { "root/0" }, inner.Runs);
    }

    [Fact]
    public void Drive_PlaysAVoiceTapeWhenTheHostCanPlayIt()
    {
        var loaded = new List<Holotape>();
        var source = new HolotapeTerminalSource(Inner(), Reader(), () => new[] { TapeScene }, loaded.Add, playable: _ => true);
        source.Open(Terminal);

        TerminalEntry entry = Assert.Single(source.Node(Terminal, HolotapeTerminalSource.DriveNode)!.Entries);
        Assert.Equal(string.Format(new HolotapeStrings().Playing, "Voice Tape"), entry.PageText);
        source.EntryRun(Terminal, HolotapeTerminalSource.DriveNode, entry.Id);

        Assert.Equal(HolotapeKind.Scene, Assert.Single(loaded).Kind);
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Terminals;
using Xunit;


public class TerminalDispatchTests
{
    [Theory]
    [InlineData(MenuInputAction.Left)]
    [InlineData(MenuInputAction.PageUp)]
    public void PageUpCommandsNavigateToPreviousPage(MenuInputAction action)
    {
        var menu = MenuWithPages();
        Assert.True(menu.Handle(MenuInputAction.PageDown));
        FinishTyping(menu);

        Assert.True(menu.Handle(action));
        Assert.Equal(0, menu.Page);
    }

    [Theory]
    [InlineData(MenuInputAction.Right)]
    [InlineData(MenuInputAction.PageDown)]
    public void PageDownCommandsNavigateToNextPage(MenuInputAction action)
    {
        var menu = MenuWithPages();

        Assert.True(menu.Handle(action));
        Assert.Equal(1, menu.Page);
    }

    [Fact]
    public void SelectionCommandsWrapAndUnknownInputIsUnhandled()
    {
        var source = new FakeTerminalSource();
        source.Nodes["root"] = FakeTerminalSource.Node("root", "", "", "",
            FakeTerminalSource.Entry("a", "A", TerminalEntryKind.Redraw),
            FakeTerminalSource.Entry("b", "B", TerminalEntryKind.Redraw));
        var menu = new TerminalMenuModel(source, "terminal", "root");
        FinishTyping(menu);

        Assert.True(menu.Handle(MenuInputAction.Up));
        Assert.Equal(1, menu.SelectedIndex);
        Assert.True(menu.Handle(MenuInputAction.Down));
        Assert.Equal(0, menu.SelectedIndex);
        Assert.False(menu.Handle((MenuInputAction)int.MaxValue));
    }

    [Fact]
    public void EntryCommandsNavigateAndReturnToRoot()
    {
        var source = new FakeTerminalSource();
        source.Nodes["root"] = FakeTerminalSource.Node("root", "", "", "",
            FakeTerminalSource.Entry("sub", "Sub", target: "child"));
        source.Nodes["child"] = FakeTerminalSource.Node("child", "", "", "",
            FakeTerminalSource.Entry("top", "Top", TerminalEntryKind.ReturnToTop));
        var menu = new TerminalMenuModel(source, "terminal", "root");
        FinishTyping(menu);
        Activate(menu);
        Assert.Equal("child", menu.NodeId);
        Assert.Equal(1, menu.Depth);

        FinishTyping(menu);
        Activate(menu);
        Assert.Equal("root", menu.NodeId);
        Assert.Equal(0, menu.Depth);
        Assert.Equal(new[] { "root/sub", "child/top" }, source.Runs);
    }

    [Theory]
    [InlineData(TerminalEntryKind.Text, "Page content")]
    [InlineData(TerminalEntryKind.Image, "Image placeholder")]
    [InlineData(TerminalEntryKind.Redraw, "")]
    public void EntryCommandsShowContentOrRedraw(TerminalEntryKind kind, string expected)
    {
        var source = new FakeTerminalSource();
        source.Nodes["root"] = FakeTerminalSource.Node("root", "", "", "",
            FakeTerminalSource.Entry("item", "Item", kind, page: "Page content"));
        var menu = new TerminalMenuModel(source, "terminal", "root", new TerminalOptions { ImageText = "Image placeholder" });
        FinishTyping(menu);

        Activate(menu);
        FinishTyping(menu);
        Assert.Equal(kind != TerminalEntryKind.Redraw, menu.IsShowingText);
        Assert.Equal(expected, menu.Body);
    }

    private static TerminalMenuModel MenuWithPages()
    {
        var source = new FakeTerminalSource();
        source.Nodes["root"] = FakeTerminalSource.Node("root", "", "", "First\nSecond");
        var menu = new TerminalMenuModel(source, "terminal", "root", new TerminalOptions { PageLines = 1 });
        FinishTyping(menu);
        return menu;
    }

    private static void FinishTyping(TerminalMenuModel menu)
    {
        if (menu.IsTyping)
            menu.Handle(MenuInputAction.Accept);
    }

    private static void Activate(TerminalMenuModel menu)
    {
        Assert.True(menu.Handle(MenuInputAction.Accept));
        menu.Tick(5);
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Terminals;


sealed class FakeTerminalSource : ITerminalSource
{
    public Dictionary<string, TerminalNode> Nodes { get; } = new();
    public TerminalOpening Opening { get; set; } = new(TerminalOpenStatus.Open, "root");
    public bool Valid { get; set; } = true;
    public List<string> Runs { get; } = new();
    public List<HackingOutcome> Hacks { get; } = new();
    public int NodeCalls { get; private set; }
    public System.Action? OnRun { get; set; }

    public TerminalOpening Open(string terminalId) => Opening;

    public TerminalNode? Node(string terminalId, string nodeId)
    {
        NodeCalls++;
        return Nodes.GetValueOrDefault(nodeId);
    }

    public bool IsValid(string terminalId) => Valid;

    public void EntryRun(string terminalId, string nodeId, string entryId)
    {
        Runs.Add(nodeId + "/" + entryId);
        OnRun?.Invoke();
    }

    public void HackFinished(string terminalId, HackingOutcome outcome)
    {
        Hacks.Add(outcome);
        if (outcome == HackingOutcome.Accepted)
            Opening = new TerminalOpening(TerminalOpenStatus.Open, "root");
    }

    public static TerminalNode Node(string id, string header, string welcome, string body, params TerminalEntry[] entries) =>
        new(id, header, welcome, body, entries);

    public static TerminalEntry Entry(string id, string text, TerminalEntryKind kind = TerminalEntryKind.Submenu,
        string? target = null, string? response = null, string? page = null, string? unavailable = null) =>
        new(id, text, kind, response, target, page, unavailable);
}

sealed class FakeHackingSession : IHackingSession
{
    public const string Password = "CORD";

    private readonly char[] _cells = new string('.', 384).ToCharArray();
    private readonly List<(int Start, string Word)> _words = new();

    public FakeHackingSession(int attempts = 4)
    {
        Attempts = attempts;
        MaxAttempts = attempts;
        Place(0, "COLD");
        Place(12, Password);
        Place(192, "HOLD");
        _cells[30] = '(';
        _cells[33] = ')';
    }

    public Queue<HackingGuess> Scripted { get; } = new();
    public List<HackingHit> Selected { get; } = new();
    public bool Valid { get; set; } = true;
    public int Attempts { get; set; }

    public HackingGeometry Geometry => HackingGeometry.Standard;
    public int MaxAttempts { get; }
    public int AttemptsRemaining => Attempts;
    public bool StillValid => Valid;

    public char CellAt(int index) => _cells[index];

    public HackingHit? HitAt(int index)
    {
        foreach (var (start, word) in _words)
        {
            if (index >= start && index < start + word.Length)
                return new HackingHit(start, word.Length, HackingHitKind.Word);
        }
        return index >= 30 && index <= 33 ? new HackingHit(30, 4, HackingHitKind.Bracket) : null;
    }

    public HackingGuess Select(HackingHit hit)
    {
        Selected.Add(hit);
        if (Scripted.Count > 0)
            return Scripted.Dequeue();
        string word = new string(_cells, hit.Start, hit.Length);
        if (word == Password)
            return new HackingGuess(HackingGuessKind.Correct);
        Attempts--;
        if (Attempts <= 0)
            return new HackingGuess(HackingGuessKind.LockedOut);
        int likeness = 0;
        for (int i = 0; i < word.Length; i++)
            likeness += word[i] == Password[i] ? 1 : 0;
        return new HackingGuess(HackingGuessKind.Wrong, likeness);
    }

    private void Place(int start, string word)
    {
        _words.Add((start, word));
        for (int i = 0; i < word.Length; i++)
            _cells[start + i] = word[i];
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.Trade;
using System.Text;
using Xunit;



public class HackingMenuEdgeTests
{
    static HackingMenuModel Playing(FakeHackingSession session, HackingOptions? options = null)
    {
        var model = new HackingMenuModel(session, options);
        model.Handle(MenuInputAction.Accept);
        Assert.Equal(HackingPhase.Playing, model.Phase);
        return model;
    }

    [Fact]
    public void A_fresh_model_reports_the_session_board_attempts_and_the_two_hints()
    {
        Assert.Throws<ArgumentNullException>(() => new HackingMenuModel(null!));
        var model = new HackingMenuModel(new FakeHackingSession());

        Assert.Equal(HackingGeometry.Standard, model.Geometry);
        Assert.Equal(4, model.MaxAttempts);
        Assert.Equal(4, model.AttemptsRemaining);
        Assert.Equal("4 ATTEMPTS LEFT", model.AttemptsText);
        Assert.Equal(new[] { 'C', 'L', 'D', '.' }, new[] { model.CellAt(0), model.CellAt(2), model.CellAt(15), model.CellAt(5) });
        Assert.Equal(-1, model.Cursor);
        Assert.Null(model.Highlight);
        Assert.Equal(string.Empty, model.Prompt);
        Assert.Equal(new[] { (MenuInputAction.Accept, "Select"), (MenuInputAction.Back, "Exit") }, model.Hints.Select(h => (h.Action, h.Label)));
    }

    [Fact]
    public void Typing_ignores_bad_ticks_and_finishing_the_board_by_time_starts_play_on_the_first_cell()
    {
        var model = new HackingMenuModel(new FakeHackingSession());
        var changes = 0;
        model.Changed += () => changes++;

        model.Tick(0);
        model.Tick(-1);
        model.Tick(double.NaN);
        Assert.Equal(0, model.BoardTyped);
        Assert.Equal(0, changes);

        model.Tick((HackingGeometry.Standard.DisplayChars + 0.5) / 60.0);
        Assert.Equal(HackingPhase.Playing, model.Phase);
        Assert.Equal(HackingGeometry.Standard.DisplayChars, model.BoardTyped);
        Assert.Equal(0, model.Cursor);
        Assert.Equal("COLD", model.Prompt);
        model.Tick(10);
        Assert.Equal(HackingGeometry.Standard.DisplayChars, model.BoardTyped);
    }

    [Fact]
    public void The_cursor_steps_inside_a_column_and_only_cells_on_a_word_or_bracket_make_the_hover_sound()
    {
        var model = Playing(new FakeHackingSession());
        var sounds = new List<string>();
        var changes = 0;
        model.SoundRequested += sounds.Add;
        model.Changed += () => changes++;

        model.Hover(5);
        model.Handle(MenuInputAction.Right);
        model.Handle(MenuInputAction.Down);
        Assert.Equal(18, model.Cursor);
        model.Handle(MenuInputAction.Left);
        model.Handle(MenuInputAction.Up);
        Assert.Equal(5, model.Cursor);
        Assert.Empty(sounds);
        Assert.Equal(5, changes);

        Assert.True(model.Hover(5));
        Assert.Equal(5, changes);

        model.Hover(0);
        model.Handle(MenuInputAction.Down);
        Assert.Equal(new HackingHit(12, 4, HackingHitKind.Word), model.Highlight);
        Assert.Equal("CORD", model.Prompt);
        model.Handle(MenuInputAction.Up);
        Assert.Equal("COLD", model.Prompt);
        Assert.Equal(new[] { "hover_word", "hover_word", "hover_word" }, sounds);

        model.Hover(31);
        Assert.Equal(new HackingHit(30, 4, HackingHitKind.Bracket), model.Highlight);
        Assert.Equal("(..)", model.Prompt);
    }

    [Fact]
    public void Actions_the_hacking_board_does_not_use_are_not_handled_while_playing()
    {
        var model = Playing(new FakeHackingSession());

        Assert.False(model.Handle(MenuInputAction.Search));
        Assert.False(model.Handle(MenuInputAction.PageUp));
        Assert.Equal(0, model.Cursor);
    }

    [Fact]
    public void After_a_correct_guess_input_is_swallowed_until_the_hold_ends()
    {
        var session = new FakeHackingSession();
        session.Scripted.Enqueue(new HackingGuess(HackingGuessKind.Correct));
        var model = Playing(session);
        var finished = new List<HackingOutcome>();
        model.Finished += finished.Add;

        model.Handle(MenuInputAction.Accept);
        Assert.Equal(HackingPhase.Accepted, model.Phase);
        Assert.Equal(new[] { "COLD", "Access granted." }, model.Log);

        Assert.True(model.Handle(MenuInputAction.Back));
        Assert.True(model.Handle(MenuInputAction.Down));
        Assert.True(model.Handle(MenuInputAction.Accept));
        Assert.Equal(HackingPhase.Accepted, model.Phase);
        Assert.Equal(0, model.Cursor);
        Assert.Empty(finished);
        Assert.Null(model.Highlight);
    }

    [Fact]
    public void Log_lines_wrap_at_the_configured_width_and_the_attempt_label_comes_from_the_strings()
    {
        var options = new HackingOptions { LogColumns = 10, Strings = new HackingStrings { Denied = "Entry denied now", Attempts = "TRIES" } };
        var model = Playing(new FakeHackingSession(), options);

        model.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "COLD", "Entry", "denied now", "Likeness=3" }, model.Log);
        Assert.Equal("3 TRIES", model.AttemptsText);
        Assert.Equal(HackingPhase.Playing, model.Phase);
    }

    [Fact]
    public void Cancel_finishes_once_and_a_closed_board_ignores_input_and_time()
    {
        var model = Playing(new FakeHackingSession());
        var finished = new List<HackingOutcome>();
        var changes = 0;
        model.Finished += finished.Add;
        model.Changed += () => changes++;

        model.Cancel();
        model.Cancel();

        Assert.Equal(new[] { HackingOutcome.Cancelled }, finished);
        Assert.Equal(HackingPhase.Closed, model.Phase);
        Assert.Equal(1, changes);
        Assert.False(model.Handle(MenuInputAction.Accept));
        Assert.False(model.Hover(3));
        model.Tick(10);
        Assert.Equal(1, changes);
    }
}


}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.TextTags;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Radicle.Interop;
using Xunit;
using ItemType = Radicle.Interop.Native.TerminalItemType;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;




public class TerminalMenuEdgeTests
{
    const string Id = "term1";

    static FakeTerminalSource Single(string id, string header, string welcome, string body, params TerminalEntry[] entries)
    {
        var source = new FakeTerminalSource();
        source.Nodes[id] = FakeTerminalSource.Node(id, header, welcome, body, entries);
        return source;
    }

    static TerminalMenuModel Ready(FakeTerminalSource source, TerminalOptions? options = null, string root = "root")
    {
        var model = new TerminalMenuModel(source, Id, root, options);
        model.Handle(MenuInputAction.Accept);
        Assert.Equal(TerminalPhase.Ready, model.Phase);
        return model;
    }

    static TerminalEntry Plain(int i) => FakeTerminalSource.Entry($"e{i}", $"Entry {i}", TerminalEntryKind.Redraw);

    [Fact]
    public void Construction_rejects_a_missing_source_and_an_empty_terminal_or_root_id()
    {
        var source = Single("root", "H", "", "");

        Assert.Throws<ArgumentNullException>(() => new TerminalMenuModel(null!, Id, "root"));
        Assert.Throws<ArgumentNullException>(() => new TerminalMenuModel(source, null!, "root"));
        Assert.Throws<ArgumentException>(() => new TerminalMenuModel(source, "", "root"));
        Assert.Throws<ArgumentNullException>(() => new TerminalMenuModel(source, Id, null!));
        Assert.Throws<ArgumentException>(() => new TerminalMenuModel(source, Id, ""));
        Assert.Equal(Id, new TerminalMenuModel(source, Id, "root").TerminalId);
    }

    [Fact]
    public void The_selection_scrolls_one_row_at_a_time_and_wraps_back_to_the_top_and_bottom()
    {
        var source = Single("root", "H", "", "", Enumerable.Range(0, 5).Select(Plain).ToArray());
        var model = Ready(source, new TerminalOptions { VisibleRows = 2 });
        var sounds = new List<string>();
        model.SoundRequested += sounds.Add;

        Assert.Equal(2, model.VisibleRows);
        Assert.Equal((0, 0), (model.SelectedIndex, model.ScrollTop));
        var seen = new List<(int Cursor, int Scroll)>();
        for (int i = 0; i < 5; i++)
        {
            model.Handle(MenuInputAction.Down);
            seen.Add((model.SelectedIndex, model.ScrollTop));
        }
        Assert.Equal(new[] { (1, 0), (2, 1), (3, 2), (4, 3), (0, 0) }, seen);

        model.Handle(MenuInputAction.Up);
        Assert.Equal((4, 3), (model.SelectedIndex, model.ScrollTop));
        Assert.Equal(6, sounds.Count(s => s == "select_move"));

        Assert.True(model.Select(2));
        Assert.Equal((2, 2), (model.SelectedIndex, model.ScrollTop));
        Assert.True(model.Select(2));
        Assert.Equal(7, sounds.Count(s => s == "select_move"));
    }

    [Fact]
    public void Returning_to_a_node_restores_the_remembered_row_and_scrolls_it_into_view()
    {
        var source = Single("root", "H", "", "", Enumerable.Range(0, 5).Select(Plain).ToArray());
        var model = Ready(source, new TerminalOptions { VisibleRows = 2 });
        model.Select(4);

        Assert.True(model.Activate(4));
        model.Tick(1);

        Assert.Equal(TerminalPhase.Typing, model.Phase);
        Assert.Equal((4, 3), (model.SelectedIndex, model.ScrollTop));
    }

    [Fact]
    public void Select_is_refused_while_typing_and_for_an_index_outside_the_entries()
    {
        var source = Single("root", "H", "", "", Enumerable.Range(0, 2).Select(Plain).ToArray());
        var model = new TerminalMenuModel(source, Id, "root");

        Assert.False(model.Select(1));
        Assert.False(model.Activate(1));
        model.Handle(MenuInputAction.Accept);
        Assert.False(model.Select(-1));
        Assert.False(model.Select(2));
        Assert.False(model.Activate(2));
        Assert.True(model.Select(1));
    }

    [Fact]
    public void A_blocked_entry_shows_its_option_text_is_not_available_and_never_runs()
    {
        var source = Single("root", "H", "", "",
            FakeTerminalSource.Entry("a", "A", TerminalEntryKind.Redraw, unavailable: ""),
            FakeTerminalSource.Entry("b", "B", TerminalEntryKind.Unsupported),
            FakeTerminalSource.Entry("c", "C", TerminalEntryKind.Submenu),
            FakeTerminalSource.Entry("d", "D", TerminalEntryKind.Submenu, target: ""),
            FakeTerminalSource.Entry("e", "E", TerminalEntryKind.Redraw, unavailable: "Needs key"),
            FakeTerminalSource.Entry("f", "F", TerminalEntryKind.Redraw));
        var model = Ready(source, new TerminalOptions { UnavailableText = "N/A", UnsupportedText = "NOPE" });
        var sounds = new List<string>();
        model.SoundRequested += sounds.Add;
        var expected = new[] { "N/A", "NOPE", "N/A", "N/A", "Needs key", "" };

        for (int i = 0; i < expected.Length; i++)
        {
            model.Select(i);
            Assert.Equal(expected[i], model.Prompt);
            Assert.Equal(expected[i].Length == 0, model.IsEntryAvailable(i));
            if (expected[i].Length > 0) Assert.False(model.Activate(i));
        }

        Assert.Empty(source.Runs);
        Assert.Equal(TerminalPhase.Ready, model.Phase);
        Assert.DoesNotContain("terminal.accept", sounds);
        Assert.False(model.IsEntryAvailable(-1));
        Assert.False(model.IsEntryAvailable(6));
        Assert.Equal("", model.EntryText(6));
        Assert.Equal("", model.EntryText(-1));
    }

    [Fact]
    public void Running_an_entry_plays_the_enter_sound_and_both_hard_drive_sounds_in_that_order()
    {
        var source = Single("root", "H", "", "", Plain(0));
        var model = Ready(source);
        var sounds = new List<string>();
        model.SoundRequested += sounds.Add;

        Assert.True(model.Activate(0));

        Assert.Equal(new[] { "terminal.accept", "store_a", "store_b" }, sounds);
        Assert.Single(source.Runs);
    }

    [Fact]
    public void A_node_with_nothing_to_type_is_ready_at_once_and_has_no_selectable_entry()
    {
        var source = Single("root", "", "", "");
        var model = new TerminalMenuModel(source, Id, "root", new TerminalOptions { DefaultHeader = "" });
        var sounds = new List<string>();
        model.SoundRequested += sounds.Add;

        Assert.Equal(TerminalPhase.Ready, model.Phase);
        Assert.Equal(("", "", ""), (model.Header, model.Welcome, model.Body));
        Assert.Equal(1, model.PageCount);
        Assert.Empty(model.Entries);
        Assert.Equal(-1, model.SelectedIndex);
        Assert.True(model.Handle(MenuInputAction.Down));
        Assert.True(model.Handle(MenuInputAction.Accept));
        Assert.Empty(sounds);
        Assert.Empty(source.Runs);
        Assert.True(model.Handle(MenuInputAction.Back));
        Assert.Equal(TerminalPhase.Closed, model.Phase);
    }

    [Fact]
    public void An_empty_node_header_falls_back_to_the_default_header_option()
    {
        var model = Ready(Single("root", "", "", "body"), new TerminalOptions { DefaultHeader = "FALLBACK" });

        Assert.Equal("FALLBACK", model.Header);
    }

    [Fact]
    public void While_typing_back_finishes_the_text_silently_and_other_actions_are_swallowed()
    {
        var source = Single("root", "HEAD", "", "", Plain(0));
        var model = new TerminalMenuModel(source, Id, "root");
        var sounds = new List<string>();
        model.SoundRequested += sounds.Add;

        Assert.True(model.Handle(MenuInputAction.Search));
        Assert.Equal(TerminalPhase.Typing, model.Phase);
        Assert.Empty(sounds);
        Assert.True(model.Handle(MenuInputAction.Back));
        Assert.Equal(TerminalPhase.Ready, model.Phase);
        Assert.Equal(new[] { "type_loop_stop" }, sounds);
        Assert.Equal("HEAD", model.Header);
    }

    [Fact]
    public void Actions_the_terminal_does_not_use_are_not_handled_once_ready()
    {
        var model = Ready(Single("root", "H", "", "", Plain(0)));

        Assert.False(model.Handle(MenuInputAction.Search));
        Assert.False(model.Handle(MenuInputAction.Compare));
    }

    [Fact]
    public void Ticks_that_are_not_positive_finite_or_that_type_no_whole_character_raise_nothing()
    {
        var model = new TerminalMenuModel(Single("root", "ROBCO", "", ""), Id, "root");
        var changes = 0;
        model.Changed += () => changes++;

        model.Tick(0);
        model.Tick(-1);
        model.Tick(double.NaN);
        model.Tick(double.PositiveInfinity);
        model.Tick(0.001);
        Assert.Equal(0, changes);
        Assert.Equal("", model.Header);

        model.Tick(1.0 / 60);
        Assert.Equal(1, changes);
        Assert.Equal("R", model.Header);
    }

    [Fact]
    public void A_source_that_stops_being_valid_closes_the_terminal_on_the_next_input_and_later_input_is_refused()
    {
        var source = Single("root", "H", "", "", Plain(0));
        var model = Ready(source);
        var closes = 0;
        model.Closed += () => closes++;
        source.Valid = false;

        Assert.True(model.Handle(MenuInputAction.Up));
        Assert.Equal(TerminalPhase.Closed, model.Phase);
        Assert.False(model.Handle(MenuInputAction.Up));
        model.Tick(1);
        model.Close();
        Assert.Equal(1, closes);
        Assert.Equal("", model.Prompt);
    }

    [Fact]
    public void Back_while_an_entry_runs_closes_only_at_the_top_level()
    {
        var source = Single("root", "H", "", "",
            FakeTerminalSource.Entry("sub", "Sub", target: "sub"),
            Plain(1));
        source.Nodes["sub"] = FakeTerminalSource.Node("sub", "S", "", "", Plain(0));
        var model = Ready(source);

        Assert.True(model.Activate(0));
        model.Tick(1);
        model.Handle(MenuInputAction.Accept);
        Assert.Equal(1, model.Depth);
        Assert.True(model.Activate(0));
        Assert.True(model.Handle(MenuInputAction.Back));
        Assert.True(model.IsBusy);
        Assert.Equal(1, model.Depth);

        var top = Ready(Single("root", "H", "", "", Plain(0)));
        var closes = 0;
        top.Closed += () => closes++;
        Assert.True(top.Activate(0));
        Assert.True(top.Handle(MenuInputAction.Back));
        Assert.Equal(TerminalPhase.Closed, top.Phase);
        Assert.Equal(1, closes);
    }

    [Fact]
    public void Paging_hints_appear_only_with_several_pages_and_the_entries_wait_for_the_last_page()
    {
        var source = Single("root", "H", "", "aaaa bbbb cccc dddd eeee", Plain(0));
        var model = Ready(source, new TerminalOptions { Columns = 10, PageLines = 2 });
        var changes = 0;
        model.Changed += () => changes++;

        Assert.Equal(2, model.PageCount);
        Assert.Equal(new[] { "Accept", "Page up", "Page down", "Exit" }, model.Hints.Select(h => h.Label));
        Assert.Equal("aaaa bbbb\ncccc dddd", model.Body);
        Assert.Empty(model.Entries);
        Assert.Equal(-1, model.SelectedIndex);

        Assert.True(model.Handle(MenuInputAction.PageUp));
        Assert.Equal(0, model.Page);
        Assert.Equal(0, changes);

        Assert.True(model.Handle(MenuInputAction.PageDown));
        Assert.Equal(1, model.Page);
        Assert.Equal(1, changes);
        model.Handle(MenuInputAction.Accept);
        Assert.Equal("eeee", model.Body);
        Assert.Single(model.Entries);
        Assert.Equal(0, model.SelectedIndex);
        Assert.True(model.Handle(MenuInputAction.Right));
        Assert.Equal(1, model.Page);
    }

    [Fact]
    public void A_text_entry_changes_the_back_hint_even_at_the_top_level_and_accept_on_its_last_page_returns()
    {
        var source = Single("root", "H", "", "",
            FakeTerminalSource.Entry("log", "Log", TerminalEntryKind.Text, page: "Log text"));
        var model = Ready(source);

        Assert.True(model.Activate(0));
        model.Tick(1);
        model.Handle(MenuInputAction.Accept);

        Assert.True(model.IsShowingText);
        Assert.Equal("Back", model.Hints.Single(h => h.Action == MenuInputAction.Back).Label);
        Assert.Empty(model.Entries);
        model.Handle(MenuInputAction.Accept);
        Assert.False(model.IsShowingText);
        Assert.Equal("Exit", model.Hints.Single(h => h.Action == MenuInputAction.Back).Label);
    }

    [Fact]
    public void BuildLogin_shows_root_and_display_text_while_hiding_menu_and_hacking_clips()
    {
        var b = OpenCommonwealth.Services.Ui.Swf.TerminalArt.BuildLogin("WELCOME TO ROBCO", cursorOn: true);

        Assert.Contains(OpenCommonwealth.Services.Ui.Swf.TerminalArt.RootClip, b.Show);
        Assert.Contains(OpenCommonwealth.Services.Ui.Swf.TerminalArt.DisplayField, b.Show);
        Assert.Equal("WELCOME TO ROBCO", b.Text[OpenCommonwealth.Services.Ui.Swf.TerminalArt.DisplayField]);
        Assert.Contains(OpenCommonwealth.Services.Ui.Swf.TerminalArt.Cursor, b.Show);
        Assert.Contains(OpenCommonwealth.Services.Ui.Swf.TerminalArt.List, b.Hide);
    }

    private sealed class StubTerminalState : ITerminalSubjectState
    {
        public bool? IsLocked(string refKey) => true;
        public int? OpenState(string refKey) => 2;
        public bool? IsPowered(string refKey) => false;
        public bool? IsDestroyed(string refKey) => true;
        public bool? IsDead(string refKey) => true;
    }

    [Fact]
    public void TerminalSubjectEvaluatesCommonWorldConditions()
    {
        var subject = new TerminalSubject(new FakeRecordReader(), "000100:Fallout4.esm", "000200:Fallout4.esm", state: new StubTerminalState());
        static RecordCondition Cond(string name) =>
            new(new Radicle.Interop.RadicleCondition(0, 0, RadicleConditionIds.Id(name)!.Value, 0, 0, 0, 0, 0, 0, null, null), null, null, null, null);

        Assert.Equal(1.0, subject.Value(Cond("GetLocked")));
        Assert.Equal(2.0, subject.Value(Cond("GetOpenState")));
        Assert.Equal(0.0, subject.Value(Cond("IsPowered")));
        Assert.Equal(1.0, subject.Value(Cond("GetDestroyed")));
        Assert.Equal(1.0, subject.Value(Cond("GetDead")));
    }

    [Fact]
    public void DisplayImageEntryWithPathShowsDisplayImageClipAndClearsOnBack()
    {
        var source = new FakeTerminalSource();
        source.Nodes["root"] = FakeTerminalSource.Node("root", "H", "W", "",
            new TerminalEntry("img", "Diagram", TerminalEntryKind.Image, PageText: "Schematic", ImagePath: "Textures/Diagram.dds"));
        var model = new TerminalMenuModel(source, "term", "root");
        model.Handle(OpenCommonwealth.Services.Ui.Menus.MenuInputAction.Accept);
        model.Activate(0);
        model.Tick(10.0);
        model.Handle(OpenCommonwealth.Services.Ui.Menus.MenuInputAction.Accept);

        Assert.Equal("Textures/Diagram.dds", model.ActiveImagePath);
        var art = OpenCommonwealth.Services.Ui.Swf.TerminalArt.Build(model, new FakeMetrics(), true);
        Assert.Contains(OpenCommonwealth.Services.Ui.Swf.TerminalArt.DisplayImage, art.Show);
        Assert.DoesNotContain(OpenCommonwealth.Services.Ui.Swf.TerminalArt.DisplayImage, art.Hide);

        model.Handle(OpenCommonwealth.Services.Ui.Menus.MenuInputAction.Back);
        Assert.Null(model.ActiveImagePath);
        var after = OpenCommonwealth.Services.Ui.Swf.TerminalArt.Build(model, new FakeMetrics(), true);
        Assert.Contains(OpenCommonwealth.Services.Ui.Swf.TerminalArt.DisplayImage, after.Hide);
    }

    private sealed class FakeMetrics : OpenCommonwealth.Services.Ui.Swf.TerminalMetrics
    {
        public override double LineHeight => 20;
        public override double TerminalTextWidth(string text) => text.Length * 10;
        public override IReadOnlyList<double> LineWidths(string text) => [text.Length * 10];
    }

    [Fact]
    public void PlayerStatsTracksTerminalsHacked()
    {
        var stats = new OpenCommonwealth.Services.Ui.Character.PlayerStats();
        Assert.True(stats.Add(OpenCommonwealth.Services.Ui.Character.PlayerStats.TerminalsHacked));
        Assert.Equal(1, stats.Count(OpenCommonwealth.Services.Ui.Character.PlayerStats.TerminalsHacked));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Terminals;


internal static class TestTerminalActivation
{
    private sealed class Host(Func<TerminalFlowModel, bool> show, Action<string> refuse) : ITerminalActivationHost
    {
        public bool Show(TerminalFlowModel flow) => show(flow);
        public void Refuse(string reason) => refuse(reason);
    }

    public static TerminalActivation Create(ITerminalSource source, Func<TerminalFlowModel, bool> show, Action<string> refuse) =>
        new(source, new Host(show, refuse));
}
}
