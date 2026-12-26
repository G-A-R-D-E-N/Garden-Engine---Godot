using OpenCommonwealth.Core;
using OpenCommonwealth.Generated;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.DevConsole;
using OpenCommonwealth.Services.Ui.DevConsole.DebugChecks;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class ConsoleCommandTableTests
{
    [Fact]
    public void InMemoryCommandsDispatchWithoutCaseSensitivityAndKeepFallback()
    {
        var host = new InMemoryConsoleHost();
        Assert.Equal("value set to 2", host.Execute("SET value 2", null).Lines[0].Text);
        Assert.Equal("value = 2", host.Execute("GeT value", null).Lines[0].Text);
        Assert.Equal("Usage: get <name>", host.Execute("GET", null).Lines[0].Text);
        Assert.Equal("Unknown command: missing", host.Execute("missing", null).Lines[0].Text);
    }

    [Fact]
    public void ChecksDispatchValidatesArgumentsAndDelegatesOtherCommands()
    {
        var inner = new InMemoryConsoleHost();
        var opened = 0;
        var host = new ChecksConsoleHost(inner, new RdfClient(new FakeRdfProcess()), (_, _) => { }, () => { opened++; return true; });
        Assert.Equal("Opened the checks panel.", host.Execute("CHECKS PANEL", null).Lines[0].Text);
        Assert.Equal(1, opened);
        Assert.Equal(ChecksConsoleHost.Usage, host.Execute("checks panel extra", null).Lines[0].Text);
        Assert.Equal(ChecksConsoleHost.Usage, host.Execute("checks run", null).Lines[0].Text);
        Assert.Equal("Not a valid base ref: ..", host.Execute("checks changed ..", null).Lines[0].Text);
        Assert.Equal("Nothing is running.", host.Execute("checks CANCEL", null).Lines[0].Text);
        Assert.Equal("hello", host.Execute("echo hello", null).Lines[0].Text);
    }

    [Fact]
    public void ChecksCommandsDispatchThroughTheGeneratedRegistry()
    {
        var inner = new InMemoryConsoleHost();
        var opened = 0;
        var host = new ChecksConsoleHost(inner, new RdfClient(new FakeRdfProcess()), (_, _) => { }, () => { opened++; return true; });
        Assert.Contains(OpenCwUiGeneratedRegistry.ConsoleCommands, entry => entry.PrimaryKey == "checks.panel");
        var context = new ConsoleCommandContext(host);
        Assert.True(OpenCwUiGeneratedRegistry.TryDispatchConsoleCommand("checks.panel", context, null, Array.Empty<EngineValue>(), out _));
        var result = Assert.IsType<ConsoleResult>(context.Result);
        Assert.Equal("Opened the checks panel.", result.Lines[0].Text);
        Assert.Equal(1, opened);
    }

    [Fact]
    public void RuntimeHostAddsDiagWhileDelegatingOtherCommands()
    {
        var inner = new InMemoryConsoleHost();
        var host = new RuntimeConsoleHost(
            inner,
            () => "Live quest / scene diagnostics (~)\nQuests: 2  Queued fragments: 1");

        var diag = host.Execute("diag", null);
        Assert.Equal(2, diag.Lines.Count);
        Assert.Equal("Live quest / scene diagnostics (~)", diag.Lines[0].Text);
        Assert.Equal("Quests: 2  Queued fragments: 1", diag.Lines[1].Text);
        Assert.Equal("Usage: diag", host.Execute("diag extra", null).Lines[0].Text);

        Assert.Equal("hello", host.Execute("echo hello", null).Lines[0].Text);

        var names = host.Complete(string.Empty);
        Assert.Contains("diag", names);
        Assert.Contains("echo", names);
    }

    [Theory]
    [InlineData("Vault111Cryo", true, false, "Cannot travel to Vault111Cryo: player is dead.")]
    [InlineData("Vault111Cryo", true, true, "Cannot travel to Vault111Cryo: player is dead.")]
    [InlineData("Vault111Cryo", false, true, "Cannot travel to Vault111Cryo: travel is already in progress.")]
    [InlineData("Vault111Cryo", false, false, "Cannot travel to Vault111Cryo: no compiled cell for it.")]
    public void TravelRefusalMessageExplainsDeadPlayerAndInFlightTravel(string label, bool dead, bool traveling, string expected)
    {
        Assert.Equal(expected, GameConsoleHost.TravelRefusalMessage(label, dead, traveling));
    }
}

public class ConsoleModelTests
{
    sealed class ScriptedHost : IConsoleHost
    {
        public Func<string, ConsoleTarget?, ConsoleResult> OnExecute { get; set; } = (_, _) => ConsoleResult.Info("ok");
        public Func<string, IReadOnlyList<string>> OnComplete { get; set; } = _ => Array.Empty<string>();
        public List<string> Prefixes { get; } = new();

        public ConsoleResult Execute(string line, ConsoleTarget? target) => OnExecute(line, target);

        public IReadOnlyList<string> Complete(string prefix)
        {
            Prefixes.Add(prefix);
            return OnComplete(prefix);
        }

        public ConsoleTarget? Pick(double x, double y) => null;
    }

    static (ConsoleModel Model, InMemoryConsoleHost Host) Make()
    {
        var host = new InMemoryConsoleHost().AddTarget(new ConsoleTarget("a", "Alpha"), 100, 100, 10);
        return (new ConsoleModel(host), host);
    }

    static void Run(ConsoleModel model, string text)
    {
        model.Input.Insert(text);
        Assert.True(model.Submit());
        model.Tick(0);
    }

    [Fact]
    public void Submit_echoes_at_once_and_the_host_runs_on_the_next_tick()
    {
        var (model, host) = Make();
        model.Input.Insert("echo hi");

        Assert.True(model.Submit());

        Assert.Equal(new[] { new ConsoleLine(ConsoleSeverity.Echo, "> echo hi") }, model.Lines);
        Assert.Empty(host.Executed);
        Assert.Equal(string.Empty, model.Input.Value);

        model.Tick(0);

        Assert.Equal(
            new[] { new ConsoleLine(ConsoleSeverity.Echo, "> echo hi"), new ConsoleLine(ConsoleSeverity.Info, "hi") },
            model.Lines);
        Assert.Equal("echo hi", host.Executed.Single().Line);
    }

    [Fact]
    public void An_empty_or_blank_submission_is_ignored()
    {
        var (model, _) = Make();
        model.Input.Insert("   ");

        Assert.False(model.Submit());

        Assert.Empty(model.Lines);
        Assert.Empty(model.History);
    }

    [Fact]
    public void Help_prints_the_host_list_without_reaching_the_host_and_is_case_insensitive()
    {
        var (model, host) = Make();

        Run(model, "HeLp");

        Assert.Equal(
            new[] { new ConsoleLine(ConsoleSeverity.Echo, "> HeLp"), new ConsoleLine(ConsoleSeverity.Info, "echo, get, listrefs, prid, set") },
            model.Lines);
        Assert.Empty(host.Executed);
    }

    [Fact]
    public void Help_with_no_host_commands_says_so()
    {
        var model = new ConsoleModel(new ScriptedHost());

        Run(model, "help");

        Assert.Equal(new ConsoleLine(ConsoleSeverity.Info, ConsoleModel.NoCommands), model.Lines[^1]);
    }

    [Fact]
    public void Clear_empties_the_output_but_keeps_the_command_history()
    {
        var (model, host) = Make();
        Run(model, "echo one");

        Run(model, "CLEAR");

        Assert.Empty(model.Lines);
        Assert.Equal(new[] { "echo one", "CLEAR" }, model.History);
        Assert.Single(host.Executed);
    }

    [Fact]
    public void Up_and_down_browse_history_and_down_past_the_newest_restores_the_draft()
    {
        var (model, _) = Make();
        Run(model, "echo a");
        Run(model, "echo b");
        Run(model, "echo c");
        model.Input.Insert("dr");

        Assert.True(model.Handle(MenuInputAction.Up));
        Assert.Equal("echo c", model.Input.Value);
        model.Handle(MenuInputAction.Up);
        Assert.Equal("echo b", model.Input.Value);
        model.Handle(MenuInputAction.Down);
        Assert.Equal("echo c", model.Input.Value);
        model.Handle(MenuInputAction.Down);
        Assert.Equal("dr", model.Input.Value);
        Assert.False(model.HistoryNext());
    }

    [Fact]
    public void Up_at_the_oldest_line_stays_there_and_an_empty_history_does_nothing()
    {
        var (model, _) = Make();
        Assert.False(model.HistoryPrevious());
        Run(model, "echo a");
        Run(model, "echo b");

        model.HistoryPrevious();
        model.HistoryPrevious();
        model.HistoryPrevious();

        Assert.Equal("echo a", model.Input.Value);
    }

    [Fact]
    public void A_resubmitted_line_moves_to_the_newest_slot_and_history_keeps_fifty()
    {
        var (model, _) = Make();
        Run(model, "echo a");
        Run(model, "echo b");
        Run(model, "echo a");

        Assert.Equal(new[] { "echo b", "echo a" }, model.History);

        for (var i = 0; i < 60; i++)
            Run(model, "echo l" + i);

        Assert.Equal(ConsoleModel.MaxHistory, model.History.Count);
        Assert.Equal("echo l10", model.History[0]);
        Assert.Equal("echo l59", model.History[^1]);
    }

    [Fact]
    public void A_throwing_host_adds_an_error_line_and_the_console_stays_usable()
    {
        var host = new ScriptedHost
        {
            OnExecute = (line, _) => line == "bad" ? throw new InvalidOperationException("boom") : ConsoleResult.Info("fine"),
        };
        var model = new ConsoleModel(host);

        Run(model, "bad");

        Assert.Equal(new ConsoleLine(ConsoleSeverity.Error, "boom"), model.Lines[^1]);
        Assert.True(model.IsOpen);

        Run(model, "good");

        Assert.Equal(new ConsoleLine(ConsoleSeverity.Info, "fine"), model.Lines[^1]);
    }

    [Fact]
    public void Host_severities_are_kept_and_a_returned_target_replaces_the_selection()
    {
        var host = new ScriptedHost
        {
            OnExecute = (_, _) => new ConsoleResult(
                new[] { new ConsoleLine(ConsoleSeverity.Warning, "careful") }, new ConsoleTarget("z", "Zed")),
        };
        var model = new ConsoleModel(host);

        Run(model, "anything");

        Assert.Equal(new ConsoleLine(ConsoleSeverity.Warning, "careful"), model.Lines[^1]);
        Assert.Equal("Target: Zed", model.TargetText);
    }

    [Fact]
    public void Picking_sets_and_clears_the_target_and_the_host_sees_it()
    {
        var (model, host) = Make();
        Assert.Equal("Target: none", model.TargetText);

        model.PickAt(105, 100);

        Assert.Equal("Target: Alpha", model.TargetText);
        Assert.Equal(new ConsoleLine(ConsoleSeverity.Info, "Picked Alpha."), model.Lines[^1]);

        Run(model, "echo x");

        Assert.Equal("a", host.Executed.Single().Target?.Id);

        model.PickAt(0, 0);

        Assert.Equal("Target: none", model.TargetText);
        Assert.Equal(new ConsoleLine(ConsoleSeverity.Info, ConsoleModel.TargetCleared), model.Lines[^1]);
        var count = model.Lines.Count;

        model.PickAt(0, 0);

        Assert.Equal(count, model.Lines.Count);
    }

    [Fact]
    public void The_prid_command_selects_a_reference_for_later_commands()
    {
        var (model, host) = Make();

        Run(model, "prid a");
        Run(model, "echo y");

        Assert.Equal("Target: Alpha", model.TargetText);
        Assert.Equal("a", host.Executed[1].Target?.Id);
    }

    [Fact]
    public void Input_is_cut_at_512_and_a_pasted_newline_becomes_a_space()
    {
        var (model, _) = Make();

        model.Input.Paste(new string('a', 600));

        Assert.Equal(ConsoleModel.MaxInput, model.Input.Value.Length);

        model.EditText(string.Empty, 0);
        model.Input.Paste("a\nb");

        Assert.Equal("a b", model.Input.Value);
    }

    [Theory]
    [InlineData(600, "line 100", "line 599")]
    [InlineData(1000, "line 500", "line 999")]
    public void Lines_past_the_limit_keep_only_the_newest_five_hundred(int count, string first, string last)
    {
        var (model, _) = Make();
        for (var i = 0; i < count; i++)
            model.Append(ConsoleSeverity.Info, "line " + i);

        model.Tick(0);

        Assert.Equal(ConsoleModel.MaxLines, model.Lines.Count);
        Assert.Equal(first, model.Lines[0].Text);
        Assert.Equal(last, model.Lines[^1].Text);
    }

    [Fact]
    public void Append_from_another_thread_waits_for_the_next_tick_and_strips_control_characters()
    {
        var (model, _) = Make();

        Task.Run(() => model.Append(ConsoleSeverity.Warning, "a\tb\nc")).Wait();

        Assert.Empty(model.Lines);

        model.Tick(0);

        Assert.Equal(new[] { new ConsoleLine(ConsoleSeverity.Warning, "a b c") }, model.Lines);
    }

    [Fact]
    public void Scrolling_up_keeps_the_view_still_when_lines_arrive_and_shows_more_below()
    {
        var (model, _) = Make();
        model.SetViewLines(5);
        for (var i = 0; i < 20; i++)
            model.Append(ConsoleSeverity.Info, "n" + i);
        model.Tick(0);
        Assert.Equal(new[] { "n15", "n16", "n17", "n18", "n19" }, model.VisibleLines.Select(l => l.Text));
        Assert.False(model.HasMoreBelow);

        model.Scroll(3);

        Assert.True(model.HasMoreBelow);
        Assert.Equal(new[] { "n12", "n13", "n14", "n15", "n16" }, model.VisibleLines.Select(l => l.Text));

        model.Append(ConsoleSeverity.Info, "n20");
        model.Tick(0);

        Assert.Equal(new[] { "n12", "n13", "n14", "n15", "n16" }, model.VisibleLines.Select(l => l.Text));
        Assert.Equal(4, model.ScrollOffset);

        model.ScrollToStart();
        Assert.Equal(16, model.ScrollOffset);
        model.Scroll(1000);
        Assert.Equal(16, model.ScrollOffset);
        model.ScrollToEnd();
        Assert.Equal(0, model.ScrollOffset);
        Assert.False(model.HasMoreBelow);
    }

    [Fact]
    public void Page_keys_scroll_one_page_less_one_line_and_never_touch_the_input()
    {
        var (model, _) = Make();
        model.SetViewLines(5);
        for (var i = 0; i < 30; i++)
            model.Append(ConsoleSeverity.Info, "n" + i);
        model.Tick(0);
        model.Input.Insert("abc");

        model.Handle(MenuInputAction.PageUp);

        Assert.Equal(4, model.ScrollOffset);
        Assert.Equal("abc", model.Input.Value);

        model.Handle(MenuInputAction.PageDown);

        Assert.Equal(0, model.ScrollOffset);
    }

    [Fact]
    public void Tab_replaces_the_current_word_with_the_first_match_and_cycles()
    {
        var host = new ScriptedHost
        {
            OnComplete = prefix => prefix == "al" ? new[] { "alpha", "alpine" } : Array.Empty<string>(),
        };
        var model = new ConsoleModel(host);
        model.Input.Insert("x al");

        Assert.True(model.Complete());
        Assert.Equal("x alpha", model.Input.Value);
        Assert.True(model.Handle(MenuInputAction.TabNext));
        Assert.Equal("x alpine", model.Input.Value);
        model.Complete();
        Assert.Equal("x alpha", model.Input.Value);
        Assert.Equal("al", host.Prefixes[0]);
    }

    [Fact]
    public void Tab_with_no_matches_or_no_completion_support_changes_nothing()
    {
        var model = new ConsoleModel(new ScriptedHost());
        model.Input.Insert("zz");

        Assert.False(model.Complete());
        Assert.Equal("zz", model.Input.Value);
    }

    [Fact]
    public void Back_closes_once_and_reopening_clears_the_input_but_keeps_lines_history_and_target()
    {
        var (model, _) = Make();
        var finished = 0;
        model.Finished += () => finished++;
        model.PickAt(100, 100);
        Run(model, "echo keep");
        model.Input.Insert("draft");
        model.SetViewLines(1);
        model.Scroll(1);

        model.Handle(MenuInputAction.Back);
        model.Handle(MenuInputAction.Back);

        Assert.Equal(1, finished);
        Assert.False(model.IsOpen);
        Assert.False(model.Submit());

        model.Open();

        Assert.True(model.IsOpen);
        Assert.Equal(string.Empty, model.Input.Value);
        Assert.Equal(0, model.ScrollOffset);
        Assert.Equal(new[] { "echo keep" }, model.History);
        Assert.Equal("Target: Alpha", model.TargetText);
        Assert.Equal(
            new[]
            {
                new ConsoleLine(ConsoleSeverity.Info, "Picked Alpha."),
                new ConsoleLine(ConsoleSeverity.Echo, "> echo keep"),
                new ConsoleLine(ConsoleSeverity.Info, "keep"),
            },
            model.Lines);
    }

    [Fact]
    public void Accept_submits_the_line_typed()
    {
        var (model, host) = Make();
        model.Input.Insert("echo z");

        Assert.True(model.Handle(MenuInputAction.Accept));
        model.Tick(0);

        Assert.Equal("echo z", host.Executed.Single().Line);
    }

    [Fact]
    public void The_in_memory_host_runs_its_sample_commands()
    {
        var host = new InMemoryConsoleHost();

        Assert.Equal("No value named hp", host.Execute("get hp", null).Lines.Single().Text);
        Assert.Equal("hp set to 12", host.Execute("set hp 12", null).Lines.Single().Text);
        Assert.Equal("hp = 12", host.Execute("get hp", null).Lines.Single().Text);
        Assert.Equal(ConsoleSeverity.Error, host.Execute("set hp NaN", null).Lines.Single().Severity);
        Assert.Equal("Unknown command: foo", host.Execute("foo", null).Lines.Single().Text);
        Assert.Equal(new[] { "set" }, host.Complete("s"));
        Assert.Equal(5, host.Complete(string.Empty).Count);
        Assert.Null(host.Pick(1, 1));
    }

    [Fact]
    public void The_companion_console_recruits_reports_and_dismisses_and_leaves_other_commands_to_the_inner_host()
    {
        var roster = new CompanionRoster();
        var model = new ConsoleModel(new CompanionConsoleHost(new InMemoryConsoleHost(), roster));

        Run(model, "companion status");
        Run(model, "companion recruit 00AA:A.esm 0A01:A.esm");
        Run(model, "companion recruit 00AA:A.esm 0A01:A.esm");
        Run(model, "companion recruit 00AA:A.esm");
        Run(model, "echo hi");
        Run(model, "companion dismiss");
        Run(model, "companion dismiss");

        var replies = model.Lines.Where(line => line.Severity != ConsoleSeverity.Echo).ToArray();
        Assert.Equal("No companion.", replies[0].Text);
        Assert.Equal(ConsoleSeverity.Info, replies[1].Severity);
        Assert.Equal("Recruited without the script gate. Companion 00AA:A.esm (base 0A01:A.esm): Follow, Medium, Defensive.", replies[1].Text);
        Assert.Equal(ConsoleSeverity.Error, replies[2].Severity);
        Assert.Equal(CompanionConsoleHost.Usage, replies[3].Text);
        Assert.Equal("hi", replies[4].Text);
        Assert.Equal("Dismissed 00AA:A.esm. No companion.", replies[5].Text);
        Assert.Equal(ConsoleSeverity.Error, replies[6].Severity);
        Assert.Null(roster.Current);
    }

    [Fact]
    public void A_bare_companion_recruit_takes_the_nearest_npc_and_refuses_when_none_is_near()
    {
        var roster = new CompanionRoster();
        (string RefKey, string BaseKey)? near = null;
        var model = new ConsoleModel(new CompanionConsoleHost(new InMemoryConsoleHost(), roster, () => near));

        Run(model, "companion recruit");
        near = ("00BB:A.esm", "0B01:A.esm");
        Run(model, "companion recruit");

        var replies = model.Lines.Where(line => line.Severity != ConsoleSeverity.Echo).ToArray();
        Assert.Equal(ConsoleSeverity.Error, replies[0].Severity);
        Assert.StartsWith("No nearby NPC.", replies[0].Text);
        Assert.Equal(ConsoleSeverity.Info, replies[1].Severity);
        Assert.Equal(new CompanionEntry("00BB:A.esm", "0B01:A.esm", CompanionState.Follow, CompanionDistance.Medium, CompanionStance.Defensive), roster.Current);
    }

    static (ConsoleModel Model, InMemoryConsoleHost Inner, FakeRdfProcess Process) MakeChecks()
    {
        var inner = new InMemoryConsoleHost();
        var process = new FakeRdfProcess();
        ConsoleModel? model = null;
        var host = new ChecksConsoleHost(inner, new RdfClient(process), (severity, text) => model!.Append(severity, text));
        model = new ConsoleModel(host);
        return (model, inner, process);
    }

    static void WaitFor(ConsoleModel model, string text)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!model.Lines.Any(l => l.Text.Contains(text)) && DateTime.UtcNow < until)
        {
            model.Tick(0);
            System.Threading.Thread.Sleep(5);
        }
        Assert.Contains(model.Lines, l => l.Text.Contains(text));
    }

    [Fact]
    public void Checks_run_streams_each_test_then_the_launcher_verdict_and_the_failing_names_without_blocking_the_console()
    {
        var (model, _, process) = MakeChecks();

        Run(model, "checks run fixed");

        Assert.Equal("Running fixed...", model.Lines.Last().Text);
        WaitFor(model, "failing: Registry.Foo");
        Assert.Contains(new ConsoleLine(ConsoleSeverity.Error, "failed Registry.Foo (1.25s)"), model.Lines);
        Assert.Contains(new ConsoleLine(ConsoleSeverity.Info, "passed Registry.Bar (0.5s)"), model.Lines);
        Assert.Contains(new ConsoleLine(ConsoleSeverity.Error, "FAIL Fixed abcdef0 1/2 skip=0 3s"), model.Lines);
        Assert.Contains(new ConsoleLine(ConsoleSeverity.Info, "Result: C:\\ci\\results\\fixed.json"), model.Lines);
        Assert.Contains(new ConsoleLine(ConsoleSeverity.Error, "Fixed: FAIL 3/4 skip 1 12.5s"), model.Lines);
        Assert.Equal(new[] { "-Box", "Fixed", "-Tier", "fast", "-Json" }, process.Snapshot().First(c => c[0] == "-Box"));
    }

    [Fact]
    public void Checks_errors_from_validation_arrive_as_error_lines_and_other_commands_still_reach_the_wrapped_host()
    {
        var (model, inner, process) = MakeChecks();

        Run(model, "echo hi");
        Run(model, "checks run");
        Run(model, "checks bogus");
        Run(model, "checks changed --x");
        Run(model, "checks cancel");
        Run(model, "checks panel");

        Assert.Equal("echo hi", inner.Executed.Single().Line);
        Assert.Equal(4, model.Lines.Count(l => l.Severity == ConsoleSeverity.Error));
        Assert.Contains(model.Lines, l => l.Text == "Nothing is running.");
        Assert.Contains(model.Lines, l => l.Text == ChecksConsoleHost.PanelUnavailable);
        Assert.Empty(process.Snapshot());

        Run(model, "checks run nope");
        WaitFor(model, "Unknown box: nope");
        Assert.Contains(new ConsoleLine(ConsoleSeverity.Error, "Unknown box: nope"), model.Lines);
        Assert.DoesNotContain(process.Snapshot(), c => c[0] == "-Box");
    }

    [Fact]
    public void Help_lists_the_checks_command_next_to_the_wrapped_hosts_commands()
    {
        var (model, _, _) = MakeChecks();

        Run(model, "help");

        Assert.Contains("checks", model.Lines.Last().Text);
        Assert.Contains("echo", model.Lines.Last().Text);
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;


public sealed class ConsoleArtTests
{
    [Fact]
    public void The_target_history_and_typed_command_bind_the_three_real_fields()
    {
        var b = ConsoleArt.Build("Prid: 0001A332", ["a", "b"], "player.additem f 1");

        Assert.Equal("Prid: 0001A332", b.Text[ConsoleArt.SelectionField]);
        Assert.Equal("a\nb", b.Text[ConsoleArt.HistoryField]);
        Assert.Equal("player.additem f 1", b.Text[ConsoleArt.EntryField]);
    }

    [Fact]
    public void The_fixed_prompt_field_is_cleared_and_nothing_is_hidden_or_drawn()
    {
        var b = ConsoleArt.Build("", [], "");

        Assert.Equal("", b.Text[ConsoleArt.PromptField]);
        Assert.Empty(b.Hide);
        Assert.Empty(b.Sprites);
        Assert.Empty(b.HintBars);
    }

    [Fact]
    public void The_fields_live_under_the_slide_in_holder_and_the_required_set_is_the_three_dynamic_ones()
    {
        Assert.All(ConsoleArt.Required, p => Assert.StartsWith("AnimHolder_mc/Menu_mc/", p));
        Assert.Equal([ConsoleArt.EntryField, ConsoleArt.HistoryField, ConsoleArt.SelectionField], ConsoleArt.Required);
    }

    [Theory]
    [InlineData(21.6, 8)]
    [InlineData(18, 9)]
    [InlineData(17, 10)]
    [InlineData(200, 1)]
    [InlineData(0, 1)]
    [InlineData(-4, 1)]
    public void The_history_shows_as_many_whole_lines_as_fit_the_field_inside_its_gutters_and_the_two_pixel_leading_between_them(double lineHeight, int lines) =>
        Assert.Equal(lines, ConsoleArt.ViewLines(lineHeight));
}
}

namespace OpenCw.Ui.Tests
{
using System.Reflection;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.DevConsole;
using Xunit;

public class ServiceRecorder : DispatchProxy
{
    public List<string> Calls { get; private set; } = [];
    public Dictionary<string, object> Answers { get; private set; } = [];
    public Dictionary<string, object> Outs { get; private set; } = [];

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        var type = method!.ReturnType;
        if (method.Name.StartsWith("get_", StringComparison.Ordinal) && type.IsInterface)
        {
            var child = Create(type, typeof(ServiceRecorder));
            ((ServiceRecorder)child).Calls = Calls;
            ((ServiceRecorder)child).Answers = Answers;
            ((ServiceRecorder)child).Outs = Outs;
            return child;
        }
        Calls.Add(method.Name + "(" + string.Join(",", args ?? []) + ")");
        if (Outs.TryGetValue(method.Name, out var written)) args![^1] = written;
        if (Answers.TryGetValue(method.Name, out var answer)) return answer;
        if (type == typeof(bool)) return true;
        return type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
    }
}

public class GameConsoleCommandTests
{
    private const string Player = "000014:Fallout4.esm";

    private sealed class FakeWorld : IConsoleWorld
    {
        public List<string> Calls { get; } = [];
        public IEngineServices? Services { get; set; }
        public string PlayerKey => Player;
        public string? Resolve(string name) => name is "nothing" or "f" ? null : name;
        public string Describe(string key) => key;
        public bool MoveTo(string mover, string target) => Record($"moveto {mover} {target}").Applied;
        public (bool Applied, string Message) CenterOnCell(string cell) => Record("coc " + cell);
        public (bool Applied, string Message) CenterOnExterior(string worldspace, int x, int y) => Record($"cow {worldspace} {x} {y}");
        public (bool Applied, string Message) ToggleGodMode() => Record("tgm");
        public (bool Applied, string Message) ToggleNoClip() => Record("tcl");
        public ConsoleTarget? Pick(double x, double y) => new("clicked", "clicked");
        public bool IsLockable(string key) => key is "door" or "chest";
        public IRecordReader? Records { get; set; }
        public double? ClockGlobal(string editorId) => editorId == "TimeScale" ? 20 : null;
        public bool? SetClockGlobal(string editorId, double value) => editorId == "TimeScale" ? Record($"clock {editorId} {value}").Applied : null;
        public IReadOnlyList<string> HostileActors() => ["raider"];
        public IReadOnlyList<(string Label, string Key)> QuestTargets() => [("MQ101: marker", "marker")];
        public bool SetPosition(string key, int axis, double value) => Record($"setpos {key} {axis} {value}").Applied;
        public double? Heading(string key) => 90;
        public bool SetHeading(string key, double degrees) => Record($"setangle {key} {degrees}").Applied;
        public (bool Applied, string Message) SetWeather(string key, bool instant) => Record($"weather {key} {instant}");
        public (bool Applied, string Message) ToggleImmortal() => Record("tim");
        public (bool Applied, string Message) ToggleFreeCamera() => Record("tfc");
        public (bool Applied, string Message) ToggleHud() => Record("tm");
        public (bool Applied, string Message) SetFieldOfView(double degrees) => Record($"fov {degrees}");

        private (bool Applied, string Message) Record(string call)
        {
            Calls.Add(call);
            return (true, call);
        }
    }

    private static (ConsoleModel Model, FakeWorld World, ServiceRecorder Services) Make(Dictionary<string, string[]>? files = null)
    {
        var services = DispatchProxy.Create<IEngineServices, ServiceRecorder>();
        var recorder = (ServiceRecorder)services;
        recorder.Answers["IsQuestRunning"] = false;
        recorder.Answers["IsQuestCompleted"] = false;
        var world = new FakeWorld { Services = services };
        var model = new ConsoleModel(new GameConsoleHost(new InMemoryConsoleHost(), world))
        {
            ReadBatch = path => files?.GetValueOrDefault(path),
        };
        return (model, world, recorder);
    }

    [Fact]
    public void Reference_commands_act_on_the_prefix_or_the_selected_reference_through_the_papyrus_services()
    {
        var (model, world, services) = Make();

        model.RunNow("player.additem caps 100");
        model.RunNow("player.setav health 500");
        model.RunNow("prid door");
        model.RunNow("disable");
        model.RunNow("enable");
        model.RunNow("000014:Fallout4.esm.moveto door");

        Assert.Equal(
            [
                $"AddItem({Player},caps,100,False)",
                $"SetActorValue({Player},health,500)",
                "SetReferenceEnabled(door,False,False)",
                "SetReferenceEnabled(door,True,False)",
            ],
            services.Calls);
        Assert.Equal([$"moveto {Player} door"], world.Calls);
    }

    [Fact]
    public void A_bare_hex_id_that_is_not_an_editor_id_names_a_base_game_form()
    {
        var (model, _, services) = Make();

        model.RunNow("player.additem f 5");

        Assert.Equal([$"AddItem({Player},00000F:Fallout4.esm,5,False)"], services.Calls);
    }

    [Theory]
    [InlineData("setstage MQ101 100", "SetQuestStage(MQ101,100)")]
    [InlineData("completequest MQ101", "CompleteQuest(MQ101)")]
    public void A_stopped_quest_is_started_before_its_stage_changes(string line, string change)
    {
        var (model, _, services) = Make();

        model.RunNow(line);

        Assert.Equal(["IsQuestStopped(MQ101)", "StartQuest(MQ101)", change], services.Calls);
    }

    [Fact]
    public void Quest_commands_use_the_quest_service_and_a_running_quest_is_not_restarted()
    {
        var (model, _, services) = Make();
        services.Answers["IsQuestRunning"] = true;
        services.Answers["IsQuestStopped"] = false;
        services.Answers["GetQuestStage"] = 30;

        model.RunNow("startquest MQ101");
        model.RunNow("resetquest MQ101");
        model.RunNow("setstage MQ101 40");
        var stage = model.RunNow("getstage MQ101");

        Assert.Equal("MQ101: stage 30, running.", Assert.Single(stage).Text);
        Assert.Single(services.Calls, call => call.StartsWith("StartQuest", StringComparison.Ordinal));
        Assert.Contains("ResetQuest(MQ101)", services.Calls);
        Assert.Contains("SetQuestStage(MQ101,40)", services.Calls);
    }

    [Fact]
    public void Travel_and_toggle_commands_go_to_the_world()
    {
        var (model, world, _) = Make();

        foreach (var line in new[] { "coc Vault111Cryo", "cow Commonwealth -18 22", "tgm", "TCL" }) model.RunNow(line);

        Assert.Equal(["coc Vault111Cryo", "cow Commonwealth -18 22", "tgm", "tcl"], world.Calls);
    }

    [Theory]
    [InlineData("disable", "No reference selected. Use prid <ref>, click one, or type player.<command>.")]
    [InlineData("prid nothing", "Unknown form: nothing")]
    [InlineData("nothing.enable", "Unknown form: nothing")]
    [InlineData("setstage MQ101", "Usage: setstage <quest> <stage>")]
    [InlineData("setstage MQ101 -1", "Usage: setstage <quest> <stage>")]
    [InlineData("player.additem caps 0", "Usage: [ref.]additem <item> [count]")]
    [InlineData("player.setav health NaN", "Usage: [ref.]setav <value name> <number>")]
    [InlineData("cow Commonwealth a b", "Usage: cow <worldspace> <x> <y>")]
    [InlineData("bat", "Usage: bat <file>")]
    [InlineData("bat missing", "bat: file not found: missing")]
    public void Bad_lines_report_an_error_and_change_nothing(string line, string error)
    {
        var (model, world, services) = Make();

        var output = Assert.Single(model.RunNow(line));

        Assert.Equal((ConsoleSeverity.Error, error), (output.Severity, output.Text));
        Assert.Empty(world.Calls);
        Assert.Empty(services.Calls);
    }

    [Fact]
    public void Commands_without_a_papyrus_session_say_so()
    {
        var (model, world, _) = Make();
        world.Services = null;

        Assert.Equal("No active Papyrus session.", Assert.Single(model.RunNow("setstage MQ101 10")).Text);
    }

    [Fact]
    public void Clicking_selects_the_reference_that_later_commands_use()
    {
        var (model, _, services) = Make();

        model.PickAt(10, 20);
        model.RunNow("disable");

        Assert.Equal(["SetReferenceEnabled(clicked,False,False)"], services.Calls);
    }

    [Fact]
    public void Bat_runs_each_line_in_order_keeps_the_selection_and_skips_comments()
    {
        var (model, world, services) = Make(new() { ["intro"] = ["; skip to the vault", "", "prid door", "  disable  ", "# done", "tgm"] });

        var output = model.RunNow("bat \"intro\"");

        Assert.Equal(["SetReferenceEnabled(door,False,False)"], services.Calls);
        Assert.Equal(["tgm"], world.Calls);
        Assert.Equal(["> prid door", "Selected door.", "> disable", "Disabled door.", "> tgm", "tgm"], output.Select(line => line.Text));
    }

    [Fact]
    public void A_bat_file_that_runs_itself_stops_at_the_depth_limit()
    {
        var (model, world, _) = Make(new() { ["loop"] = ["tgm", "bat loop"] });

        var output = model.RunNow("bat loop");

        Assert.Equal(ConsoleModel.MaxBatchDepth, world.Calls.Count);
        Assert.Equal("bat: nested too deeply.", output[^1].Text);
    }
    [Fact]
    public void Sqv_lists_and_reads_quest_variables_through_the_quest_service()
    {
        var (model, _, services) = Make();
        services.Answers["GetQuestVariableNames"] = new List<string> { "StageHint", "Counter" };
        services.Answers["GetQuestVariable"] = 7.0;
        var all = model.RunNow("sqv MQ101");
        Assert.Equal(["StageHint = 7", "Counter = 7"], all.Select(line => line.Text).ToArray());
        Assert.Equal("MQ101.Counter = 7", model.RunNow("sqv MQ101 Counter")[^1].Text);
        Assert.Contains(model.RunNow("help"), line => line.Text.Contains("sqv"));
    }
    [Fact]
    public void Kill_reports_death_survival_and_a_missing_actor()
    {
        var (model, _, services) = Make();
        services.Outs["TryGetActorDead"] = true;
        Assert.Equal("Killed raider.", model.RunNow("raider.kill")[^1].Text);
        Assert.Contains("TryKillActor(raider,)", services.Calls);

        services.Outs["TryGetActorDead"] = false;
        Assert.Equal("raider did not die (essential or protected).", model.RunNow("raider.kill")[^1].Text);

        services.Answers["TryKillActor"] = false;
        var missing = model.RunNow("player.kill")[^1];
        Assert.Equal(ConsoleSeverity.Error, missing.Severity);
        Assert.Equal($"Could not kill {Player}: no loaded actor with combat state.", missing.Text);
    }

    [Fact]
    public void Resurrect_only_acts_on_a_loaded_dead_actor()
    {
        var (model, _, services) = Make();
        services.Outs["TryGetActorDead"] = false;
        Assert.Equal("raider is not dead.", model.RunNow("raider.resurrect")[^1].Text);
        Assert.DoesNotContain("TryResurrectActor(raider)", services.Calls);

        services.Outs["TryGetActorDead"] = true;
        Assert.Equal("Resurrected raider.", model.RunNow("raider.resurrect")[^1].Text);
        Assert.Contains("TryResurrectActor(raider)", services.Calls);

        services.Answers["TryGetActorDead"] = false;
        Assert.Equal("Could not resurrect raider: no loaded actor with combat state.", model.RunNow("raider.resurrect")[^1].Text);
    }

    [Fact]
    public void Lock_and_unlock_reach_the_world_lock_state_only_for_lockable_references()
    {
        var (model, _, services) = Make();
        services.Answers["WorldIsLocked"] = true;
        Assert.Equal("Locked door.", model.RunNow("door.lock")[^1].Text);
        services.Answers["WorldIsLocked"] = false;
        Assert.Equal("Unlocked chest.", model.RunNow("chest.unlock")[^1].Text);
        Assert.Contains("WorldSetLocked(door,True,False)", services.Calls);
        Assert.Contains("WorldSetLocked(chest,False,False)", services.Calls);

        services.Calls.Clear();
        Assert.Equal("raider is not a door, container or terminal.", model.RunNow("raider.lock")[^1].Text);
        Assert.Empty(services.Calls);
    }

    [Fact]
    public void Removeitem_getav_and_modav_use_the_inventory_and_actor_value_services()
    {
        var (model, _, services) = Make();
        services.Answers["GetItemCount"] = 3;
        Assert.Equal($"Removed 2 caps from {Player}; 3 left.", model.RunNow("player.removeitem caps 2")[^1].Text);
        Assert.Contains($"RemoveItem({Player},caps,2,False,)", services.Calls);
        services.Answers["RemoveItem"] = false;
        Assert.Equal($"Could not remove caps from {Player}.", model.RunNow("player.removeitem caps")[^1].Text);
        Assert.Equal("Usage: [ref.]removeitem <item> [count]", model.RunNow("player.removeitem caps 0")[^1].Text);

        services.Outs["TryGetActorValue"] = new ActorValueEntry("health", 100, 80, -30, 5, 5);
        Assert.Equal($"health on {Player}: 80 (base 100, permanent 5, temporary 5, damage -30).", model.RunNow("player.getav health")[^1].Text);

        Assert.Equal($"Modified health by -2.5 on {Player}.", model.RunNow("player.modav health -2.5")[^1].Text);
        Assert.Contains($"ModifyActorValue({Player},health,Permanent,-2.5)", services.Calls);
        Assert.Equal("Usage: [ref.]modav <value name> <number>", model.RunNow("player.modav health lots")[^1].Text);
    }

    private static FakeRecordReader Forms()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Fallout4.esm", "GLOB", "TimeScale");
        reader.Add("000002:Fallout4.esm", "GLOB", "WorkshopCount");
        reader.Add("000003:Fallout4.esm", "PERK", "Gunslinger", "Gunslinger");
        reader.Add("000004:Fallout4.esm", "GMST", "fJumpHeightMin").Scalars[GmstSettings.FloatPath] = "90";
        reader.Add("000005:Fallout4.esm", "WTHR", "CommonwealthClear");
        return reader;
    }

    [Fact]
    public void Global_setting_and_search_commands_read_the_records()
    {
        var (model, world, services) = Make();
        world.Records = Forms();

        Assert.Equal("Set 000001:Fallout4.esm to 5.", model.RunNow("set 000001:Fallout4.esm to 5")[^1].Text);
        model.RunNow("set 000002:Fallout4.esm to 3");
        Assert.Equal("000001:Fallout4.esm = 20", model.RunNow("show 000001:Fallout4.esm")[^1].Text);
        Assert.Equal("fJumpHeightMin = 90", model.RunNow("getgs fJumpHeightMin")[^1].Text);
        Assert.Equal(["PERK Gunslinger \"Gunslinger\" (000003:Fallout4.esm)"], model.RunNow("help slinger").Select(line => line.Text));
        Assert.Equal("value set to 2", model.RunNow("set value 2")[^1].Text);

        Assert.Equal(["clock TimeScale 5"], world.Calls);
        Assert.Equal(["SetGlobalValue(000002:Fallout4.esm,3)"], services.Calls);
    }

    [Fact]
    public void Perk_equip_and_place_commands_act_on_the_reference()
    {
        var (model, world, services) = Make();
        world.Records = Forms();
        services.Answers["PlaceAtReference"] = "placed:1";

        model.RunNow("player.addperk 000003:Fallout4.esm");
        model.RunNow("player.removeperk 000003:Fallout4.esm");
        model.RunNow("player.equipitem caps");
        model.RunNow("player.unequipitem caps");
        model.RunNow("player.placeatme raider 2");
        Assert.Equal("000002:Fallout4.esm is not a perk.", model.RunNow("player.addperk 000002:Fallout4.esm")[^1].Text);

        Assert.Equal(
            [
                $"TryAddActorPerk({Player},000003:Fallout4.esm)",
                $"TryRemoveActorPerk({Player},000003:Fallout4.esm)",
                $"EquipItem({Player},caps,False,False)",
                $"UnequipItem({Player},caps,False,False)",
                $"PlaceAtReference({Player},raider,2,False,False)",
            ],
            services.Calls);
    }

    [Fact]
    public void Position_weather_and_toggle_commands_reach_the_world_and_services()
    {
        var (model, world, services) = Make();
        world.Records = Forms();

        foreach (var line in new[]
        {
            "door.setpos y 12.5", "door.setangle z 45", "fw 000005:Fallout4.esm", "sw 000005:Fallout4.esm",
            "tim", "tfc", "tm", "fov 90", "movetoqt",
            "setobjectivedisplayed MQ101 10 1", "setobjectivecompleted MQ101 10 0", "completeallobjectives MQ101", "door.markfordelete",
        }) model.RunNow(line);

        Assert.Equal(
            [
                "setpos door 1 12.5", "setangle door 45", "weather 000005:Fallout4.esm True", "weather 000005:Fallout4.esm False",
                "tim", "tfc", "tm", "fov 90", $"moveto {Player} marker",
            ],
            world.Calls);
        Assert.Equal(
            [
                "SetObjectiveDisplayed(MQ101,10,True,False)",
                "SetObjectiveCompleted(MQ101,10,False)",
                "CompleteAllObjectives(MQ101)",
                "DeleteReference(door)",
            ],
            services.Calls);
        Assert.Equal("door z = 90", model.RunNow("door.getangle z")[^1].Text);
        Assert.Equal("MQ101: marker", model.RunNow("sqt")[^1].Text);
        Assert.Equal("The player cannot be deleted.", model.RunNow("player.markfordelete")[^1].Text);
        Assert.Equal("Usage: [ref.]setangle z <degrees>", model.RunNow("door.setangle x 5")[^1].Text);
    }

    [Fact]
    public void Killall_kills_the_hostile_actors()
    {
        var (model, _, services) = Make();
        services.Outs["TryGetActorDead"] = true;

        Assert.Equal("Killed 1 hostile actors.", model.RunNow("killall")[^1].Text);
        Assert.Contains("TryKillActor(raider,)", services.Calls);
    }

    [Fact]
    public void Help_lists_the_registered_reference_commands()
    {
        var (model, _, _) = Make();
        var listed = model.RunNow("help")[^1].Text.Split(", ");
        foreach (var name in new[] { "getav", "kill", "lock", "modav", "removeitem", "resurrect", "unlock" })
            Assert.Contains(name, listed);
        Assert.Equal("No reference selected. Use prid <ref>, click one, or type player.<command>.", model.RunNow("kill")[^1].Text);
    }

    [Theory]
    [InlineData("bat ../secret")]
    [InlineData("bat C:\\secret.txt")]
    [InlineData("bat sub/intro")]
    public void Bat_rejects_paths_outside_the_console_folder(string line)
    {
        var (model, _, services) = Make(new() { ["../secret"] = ["tgm"], ["C:\\secret.txt"] = ["tgm"], ["sub/intro"] = ["tgm"] });
        var output = Assert.Single(model.RunNow(line));
        Assert.Equal(ConsoleSeverity.Error, output.Severity);
        Assert.Empty(services.Calls);
    }
    [Fact]
    public void Picking_a_world_object_routes_to_the_console_target_like_prid()
    {
        var (model, _, services) = Make();
        model.PickAt(320, 180);
        Assert.Equal("clicked", model.Target?.Id);
        model.RunNow("setstage MQ101 55");
        Assert.Contains("SetQuestStage(MQ101,55)", services.Calls);
        Assert.Contains(model.Lines, line => line.Text.Contains("Picked clicked"));
    }

    [Fact]
    public void Coc_entry_selector_prefers_in_bounds_persistent_coc_marker_and_deprioritizes_ambient_markers()
    {
        Assert.True(CocEntrySelector.IsInCellBounds(-16188.5, -31296.6, -4, -8));
        Assert.False(CocEntrySelector.IsInCellBounds(-12288.0, -31296.6, -4, -8));
        Assert.False(CocEntrySelector.IsInCellBounds(-16384.1, -31296.6, -4, -8));

        var withCoc = new[]
        {
            new CocEntryCandidate("24081A:Fallout4.esm", "AMBIntSubwayWind2DRad01LPmarker", "SOUN", false, -14616.2, -29095.1),
            new CocEntryCandidate("0C447C:Fallout4.esm", "Door01", "DOOR", true, -15000, -30000),
            new CocEntryCandidate("019000:Fallout4.esm", "COCMarkerHeading", "STAT", false, -16188.5, -31296.6),
        };
        Assert.Equal("019000:Fallout4.esm", CocEntrySelector.Pick(withCoc));

        var withoutCoc = new[]
        {
            new CocEntryCandidate("24081A:Fallout4.esm", "AMBIntSubwayWind2DRad01LPmarker", "SOUN", false, -14616.2, -29095.1),
            new CocEntryCandidate("000002:Test.esm", "Light01", "LIGH", false, -14600, -29000),
            new CocEntryCandidate("14536F:Fallout4.esm", "MapMarker", "STAT", false, -15200, -30100),
            new CocEntryCandidate("0C447C:Fallout4.esm", "Door01", "DOOR", true, -15000, -30000),
        };
        Assert.Equal("0C447C:Fallout4.esm", CocEntrySelector.Pick(withoutCoc));

        var markerOverAmbient = new[]
        {
            new CocEntryCandidate("24081A:Fallout4.esm", "AMBIntSubwayWind2DRad01LPmarker", "SOUN", false, -14616.2, -29095.1),
            new CocEntryCandidate("000003:Test.esm", "Wall01", "STAT", false, -14600, -29000),
            new CocEntryCandidate("14536F:Fallout4.esm", "XMarkerHeading", "STAT", false, -15200, -30100),
        };
        Assert.Equal("14536F:Fallout4.esm", CocEntrySelector.Pick(markerOverAmbient));

        var statOverSound = new[]
        {
            new CocEntryCandidate("24081A:Fallout4.esm", "AMBIntSubwayWind2DRad01LPmarker", "SOUN", false, -14616.2, -29095.1),
            new CocEntryCandidate("000003:Test.esm", "Wall01", "STAT", false, -14600, -29000),
        };
        Assert.Equal("000003:Test.esm", CocEntrySelector.Pick(statOverSound));

        var mapMarkerOverHiddenDoor = new[]
        {
            new CocEntryCandidate("248AAE:Fallout4.esm", "InvisibleLoad01HiddenMinUse", "DOOR", true, -89362.9, 90996.2),
            new CocEntryCandidate("0998E3:Fallout4.esm", "AutoloadDoorNoText", "DOOR", true, -88784.0, 90556.0),
            new CocEntryCandidate("14536F:Fallout4.esm", "MapMarker", "STAT", false, -88784.0, 90556.0),
        };
        Assert.Equal("14536F:Fallout4.esm", CocEntrySelector.Pick(mapMarkerOverHiddenDoor));
    }

    [Theory]
    [InlineData(true, true, true, false)]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, true, true)]
    public void Coc_travel_clears_active_chargen_camera_without_restoring_seat_return_pose(
        bool seated,
        bool papyrusActive,
        bool menuActive,
        bool isTraveling)
    {
        var camera = new CharGenCameraState();
        if (papyrusActive) camera.SetPapyrusActive(true);
        if (menuActive) camera.SetMenuActive(true);
        camera.Orbit(0.4f);
        camera.RotateCharacter(0.6f);

        Assert.True(camera.IsActive);
        Assert.Equal(seated || menuActive, camera.RunsMirrorSequence(seated, hasSpouse: true));

        var (model, world, _) = Make();
        Assert.Equal("coc SanctuaryExt", model.RunNow("coc SanctuaryExt")[^1].Text);
        Assert.Contains("coc SanctuaryExt", world.Calls);

        int teleportCalls = 0;
        int leaveSeatCalls = 0;
        bool currentlySeated = seated;
        void LeaveSeat(bool restoreReturnPose)
        {
            leaveSeatCalls++;
            currentlySeated = false;
            if (CharGenCamera.ShouldTeleportToSeatReturn(restoreReturnPose, wasSeatedCamera: true, hasReturnPose: true))
                teleportCalls++;
        }

        bool clearedImmediately = CharGenCamera.ClearAfterTravel(
            isTraveling,
            camera.IsActive,
            () => CharGenCamera.CompleteExit(camera, clearedByTravel: true, currentlySeated, inCharGenCamera: true, LeaveSeat));

        if (isTraveling)
        {
            Assert.False(clearedImmediately);
            Assert.True(camera.IsActive);
            Assert.Equal(0, leaveSeatCalls);
            Assert.Equal(0, teleportCalls);

            Assert.True(CharGenCamera.ClearAfterTravel(
                isTraveling: false,
                camera.IsActive,
                () => CharGenCamera.CompleteExit(camera, clearedByTravel: true, currentlySeated, inCharGenCamera: true, LeaveSeat)));
        }
        else
        {
            Assert.True(clearedImmediately);
        }

        Assert.False(camera.IsActive);
        Assert.False(camera.PapyrusActive);
        Assert.False(camera.MenuActive);
        Assert.False(camera.RunsMirrorSequence(seated: false, hasSpouse: false));
        Assert.Equal(0f, camera.OrbitYaw);
        Assert.Equal(0f, camera.TurntableYaw);
        Assert.Equal(seated ? 1 : 0, leaveSeatCalls);
        Assert.Equal(0, teleportCalls);
        Assert.False(CharGenCamera.ClearAfterTravel(isTraveling: false, camera.IsActive, () => Assert.Fail("already cleared")));

        var normalCamera = new CharGenCameraState();
        normalCamera.SetMenuActive(true);
        int normalTeleports = 0;
        CharGenCamera.CompleteExit(
            normalCamera,
            clearedByTravel: false,
            isSeated: seated,
            inCharGenCamera: true,
            restoreReturnPose =>
            {
                if (CharGenCamera.ShouldTeleportToSeatReturn(restoreReturnPose, wasSeatedCamera: true, hasReturnPose: true))
                    normalTeleports++;
            });
        Assert.False(normalCamera.IsActive);
        Assert.Equal(seated ? 1 : 0, normalTeleports);
    }

    [Fact]
    public void Console_supports_tfc_freeze_flag_and_common_debug_commands()
    {
        var world = new ExtendedConsoleWorld();
        var host = new GameConsoleHost(new InMemoryConsoleHost(), world);

        var tfc1 = host.Execute("tfc 1", null);
        Assert.Contains("frozen", tfc1.Lines[0].Text, StringComparison.OrdinalIgnoreCase);
        Assert.True(world.LastFreeCameraFreeze);

        Assert.Contains("1.5", host.Execute("sgtm 1.5", null).Lines[0].Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("tai", host.Execute("tai", null).Lines[0].Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("tcai", host.Execute("tcai", null).Lines[0].Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("tdetect", host.Execute("tdetect", null).Lines[0].Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("tmm", host.Execute("tmm 1 1", null).Lines[0].Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("looks", host.Execute("slm", null).Lines[0].Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("scrapall", host.Execute("scrapall", null).Lines[0].Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("scale", host.Execute("player.setscale 1.2", null).Lines[0].Text, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ExtendedConsoleWorld : IConsoleWorld
    {
        public bool LastFreeCameraFreeze { get; private set; }
        public IEngineServices? Services => null;
        public string PlayerKey => "000014:Fallout4.esm";
        public string? Resolve(string name) => null;
        public string Describe(string key) => key;
        public bool MoveTo(string mover, string target) => false;
        public (bool Applied, string Message) CenterOnCell(string cell) => (true, cell);
        public (bool Applied, string Message) CenterOnExterior(string worldspace, int x, int y) => (true, worldspace);
        public (bool Applied, string Message) ToggleGodMode() => (true, "tgm");
        public (bool Applied, string Message) ToggleNoClip() => (true, "tcl");
        public bool IsLockable(string key) => false;
        public ConsoleTarget? Pick(double x, double y) => null;
        public IRecordReader? Records => null;
        public double? ClockGlobal(string editorId) => null;
        public bool? SetClockGlobal(string editorId, double value) => null;
        public IReadOnlyList<string> HostileActors() => [];
        public IReadOnlyList<(string Label, string Key)> QuestTargets() => [];
        public bool SetPosition(string key, int axis, double value) => false;
        public double? Heading(string key) => null;
        public bool SetHeading(string key, double degrees) => false;
        public (bool Applied, string Message) SetWeather(string key, bool instant) => (true, key);
        public (bool Applied, string Message) ToggleImmortal() => (true, "tim");
        public (bool Applied, string Message) ToggleFreeCamera() => ToggleFreeCamera(false);
        public (bool Applied, string Message) ToggleFreeCamera(bool freezeWorld)
        {
            LastFreeCameraFreeze = freezeWorld;
            return (true, freezeWorld ? "Free camera: on (frozen)" : "Free camera: on");
        }
        public (bool Applied, string Message) ToggleHud() => (true, "tm");
        public (bool Applied, string Message) SetFieldOfView(double degrees) => (true, "fov");
        public (bool Applied, string Message) SetGlobalTimeMultiplier(double multiplier) => (true, $"sgtm {multiplier}");
        public (bool Applied, string Message) ToggleAi() => (true, "tai");
        public (bool Applied, string Message) ToggleCombatAi() => (true, "tcai");
        public (bool Applied, string Message) ToggleDetection() => (true, "tdetect");
        public (bool Applied, string Message) ToggleMapMarkers(bool show, bool fastTravel) => (true, "tmm");
        public (bool Applied, string Message) ShowLooksMenu(string reference) => (true, "looks");
        public (bool Applied, string Message) SetScale(string reference, double scale) => (true, $"scale {scale}");
        public (bool Applied, string Message) ScrapAll() => (true, "scrapall");
    }
}
}
