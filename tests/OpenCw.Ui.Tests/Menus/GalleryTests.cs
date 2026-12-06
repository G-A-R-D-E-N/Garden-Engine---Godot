using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.DevConsole.DebugChecks;
using OpenCommonwealth.Services.Ui.Gallery;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.MainMenu;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Service;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class DebugChecksTests
{
    [Fact]
    public void List_parse_keeps_the_last_result_and_gives_a_box_without_one_the_NONE_state()
    {
        var list = RdfJson.ParseList(FakeRdfProcess.ListJson);

        Assert.Equal("C:\\ci\\results", list.ResultsRoot);
        var fixedBox = list.Boxes[0];
        Assert.Equal(new[] { "fast", "slow" }, fixedBox.Tiers);
        Assert.Equal("FAIL", fixedBox.Last.Status);
        Assert.Equal(new[] { "Registry.Foo" }, fixedBox.Last.Failing);
        Assert.Equal("FAIL 3/4 skip 1 12.5s", fixedBox.Last.Text);
        Assert.Equal("NONE", list.Boxes[1].Last.Status);
        Assert.Empty(list.Boxes[1].Last.Failing);
    }

    [Fact]
    public void List_parse_refuses_a_non_json_document_instead_of_showing_an_empty_list()
    {
        Assert.Throws<RdfException>(() => RdfJson.ParseList("Cannot find path 'x'."));
        Assert.Throws<RdfException>(() => RdfJson.ParseList("[1,2]"));
    }

    [Fact]
    public void Tests_parse_reads_names_and_the_unavailable_reason()
    {
        var names = RdfJson.ParseTests("""{"tests":["A.B","C.D"]}""");
        var none = RdfJson.ParseTests("""{"unavailable":"Catch2 binary not built"}""");
        var notBuilt = RdfJson.ParseTests("""{"version":1,"box":"G16","tier":"fast","available":false,"reason":"tests unavailable until the first run has built the box","count":0,"tests":[]}""");

        Assert.Equal(new[] { "A.B", "C.D" }, names.Tests);
        Assert.Null(names.Unavailable);
        Assert.Empty(none.Tests);
        Assert.Equal("Catch2 binary not built", none.Unavailable);
        Assert.Equal("tests unavailable until the first run has built the box", notBuilt.Unavailable);
    }

    [Fact]
    public void Event_parse_skips_log_noise_malformed_json_and_unknown_events()
    {
        Assert.Null(RdfJson.ParseEvent("plain log text"));
        Assert.Null(RdfJson.ParseEvent("{\"event\":\"test\",\"name\":"));
        Assert.Null(RdfJson.ParseEvent("""{"event":"surprise"}"""));
        Assert.Null(RdfJson.ParseEvent("""{"event":"test","status":"PASS"}"""));
        Assert.Null(RdfJson.ParseEvent(""));

        var test = RdfJson.ParseEvent("""{"event":"test","box":"G16","name":"A.B","status":"failed","seconds":2.5}""")!;
        Assert.Equal(("G16", "A.B", "failed", 2.5, true), (test.Box, test.Name, test.Status, test.Seconds, test.IsFailure));
        Assert.Equal("failed A.B (2.5s)", test.Describe());
        var passed = RdfJson.ParseEvent("""{"event":"test","name":"A.C","status":"passed","seconds":0.1}""")!;
        var skipped = RdfJson.ParseEvent("""{"event":"test","name":"A.D","status":"skipped","seconds":0}""")!;
        Assert.False(passed.IsFailure);
        Assert.False(skipped.IsFailure);
        Assert.True(skipped.IsSkip);
    }

    [Fact]
    public void Results_parse_reads_the_latest_index_document()
    {
        var list = RdfJson.ParseResults("""{"version":1,"results_root":"R","results":[{"id":"G16","last":{"status":"FAIL","sha":"abcdef0","passed":1,"total":2,"skip":0,"seconds":19,"at":"t","failing":["X.Y"],"error":"build-failed"},"running":null}]}""");

        Assert.Equal("R", list.ResultsRoot);
        Assert.Equal("FAIL 1/2 19s (build-failed)", list.Boxes.Single().Last.Text);
        Assert.Equal(new[] { "X.Y" }, list.Boxes.Single().Last.Failing);
    }

    [Fact]
    public async Task A_changed_run_reports_the_plan_and_every_boxs_done_line_and_returns_the_last()
    {
        var process = new FakeRdfProcess
        {
            Respond = args => (1, new[]
            {
                """{"event":"plan","boxes":["G15","G16"],"unknown":false}""",
                """{"event":"done","box":"G15","status":"PASS","line":"PASS G15 abcdef0 8/8 skip=0 20s"}""",
                """{"event":"done","box":"G16","status":"FAIL","line":"FAIL G16 abcdef0 1/2 skip=0 9s"}""",
            }, Array.Empty<string>()),
        };
        var client = new RdfClient(process);
        var seen = new List<RdfEvent>();

        var last = await client.RunChangedAsync("origin/main", seen.Add);

        Assert.Equal(new[] { "-Changed", "-Base", "origin/main", "-Json" }, process.Snapshot().Single());
        Assert.Equal("Plan: G15, G16", seen[0].Describe());
        Assert.Equal(new[] { false, true }, seen.Where(e => e.Kind == RdfEvent.Done).Select(e => e.IsFailure));
        Assert.Equal("G16", last!.Box);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task A_run_with_an_incomplete_plan_never_returns_an_early_pass(int exitCode)
    {
        var process = new FakeRdfProcess { Respond = _ => (exitCode, new[]
        {
            """{"event":"plan","boxes":["G15","G16"]}""",
            """{"event":"done","box":"G15","status":"PASS"}""",
        }, new[] { "launcher stopped" }) };

        var error = await Assert.ThrowsAsync<RdfException>(() => new RdfClient(process).RunChangedAsync(null, _ => { }));
        Assert.Contains("launcher stopped", error.Message);
    }

    [Fact]
    public async Task A_nonzero_exit_after_only_passing_results_is_an_error()
    {
        var process = new FakeRdfProcess { Respond = _ => (1, new[]
        {
            """{"event":"plan","boxes":["G15"]}""",
            """{"event":"done","box":"G15","status":"PASS"}""",
        }, Array.Empty<string>()) };
        await Assert.ThrowsAsync<RdfException>(() => new RdfClient(process).RunAllAsync(_ => { }));
    }

    [Fact]
    public async Task A_failing_run_streams_its_events_and_returns_the_done_line_despite_the_nonzero_exit()
    {
        var process = new FakeRdfProcess();
        var client = new RdfClient(process);
        var seen = new List<RdfEvent>();

        var done = await client.RunBoxAsync("fixed", null, null, seen.Add);

        Assert.Equal("FAIL Fixed abcdef0 1/2 skip=0 3s", done!.Line);
        Assert.True(done.IsFailure);
        Assert.Equal("C:\\ci\\results\\fixed.json", done.ResultPath);
        Assert.Equal(new[] { "start", "phase", "test", "test", "done" }, seen.Select(e => e.Kind));
        Assert.Equal(new[] { true, false }, seen.Where(e => e.Kind == RdfEvent.Test).Select(e => e.IsFailure));
        Assert.Equal(new[] { "-Box", "Fixed", "-Tier", "fast", "-Json" }, process.Snapshot().Last());
        Assert.False(client.IsBusy);
    }

    [Fact]
    public async Task A_run_for_one_test_passes_the_canonical_box_tier_and_test_as_separate_arguments()
    {
        var process = new FakeRdfProcess();
        var client = new RdfClient(process);

        await client.RunBoxAsync("FIXED", "SLOW", "Registry.Bar", _ => { });

        Assert.Equal(new[] { "-Box", "Fixed", "-Tier", "slow", "-Test", "Registry.Bar", "-Json" }, process.Snapshot().Last());
    }

    [Theory]
    [InlineData("nope", null, null, "Unknown box")]
    [InlineData("-All", null, null, "Not a valid box id")]
    [InlineData("bare", "slow", null, "Unknown tier")]
    [InlineData("Fixed", "fast", "Registry.Missing", "Unknown test")]
    [InlineData("Fixed", "fast", "-Json", "Unknown test")]
    public async Task Box_tier_and_test_values_the_launcher_did_not_list_never_reach_a_run(string box, string? tier, string? test, string message)
    {
        var process = new FakeRdfProcess();
        var client = new RdfClient(process);

        var error = await Assert.ThrowsAsync<RdfException>(() => client.RunBoxAsync(box, tier, test, _ => { }));

        Assert.Contains(message, error.Message);
        Assert.DoesNotContain(process.Snapshot(), call => call.Contains("-Json") && call[0] != "-List" && call[0] != "-Tests");
        Assert.False(client.IsBusy);
    }

    [Fact]
    public async Task A_single_test_is_refused_with_the_launchers_reason_when_the_box_cannot_run_one()
    {
        var process = new FakeRdfProcess();
        var inner = process.Respond;
        process.Respond = args => args[0] == "-Tests" ? (0, new[] { """{"unavailable":"no per-test filter for this suite"}""" }, Array.Empty<string>()) : inner(args);
        var client = new RdfClient(process);

        var error = await Assert.ThrowsAsync<RdfException>(() => client.RunBoxAsync("Fixed", "fast", "Registry.Foo", _ => { }));

        Assert.Contains("no per-test filter for this suite", error.Message);
        Assert.DoesNotContain(process.Snapshot(), call => call[0] == "-Box");
    }

    [Theory]
    [InlineData("origin/main", true)]
    [InlineData("HEAD~3", true)]
    [InlineData("nomad/dev", true)]
    [InlineData("-All", false)]
    [InlineData("a..b", false)]
    [InlineData("main; calc", false)]
    [InlineData("main$(x)", false)]
    [InlineData("", false)]
    public void A_base_ref_must_be_a_plain_ref_that_cannot_bind_as_a_launcher_parameter(string value, bool safe)
    {
        Assert.Equal(safe, RdfClient.IsSafeRef(value));
    }

    [Fact]
    public async Task Changed_with_an_unsafe_base_never_starts_the_launcher()
    {
        var process = new FakeRdfProcess();
        var client = new RdfClient(process);

        await Assert.ThrowsAsync<RdfException>(() => client.RunChangedAsync("-All", _ => { }));

        Assert.Empty(process.Snapshot());
    }

    [Fact]
    public async Task A_second_call_while_one_runs_is_refused_and_cancel_ends_the_first_without_leaving_the_client_busy()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var process = new FakeRdfProcess { Gate = () => { started.TrySetResult(); return blocked.Task; } };
        var client = new RdfClient(process);
        var first = client.RunAllAsync(_ => { });
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(client.IsBusy);
            await Assert.ThrowsAsync<RdfBusyException>(() => client.ListAsync());
        }
        finally
        {
            client.Cancel();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.False(client.IsBusy);
        Assert.Equal("fixed", (await client.ListAsync()).Boxes[0].Id.ToLowerInvariant());
    }

    [Fact]
    public async Task A_changed_run_that_selects_no_boxes_returns_a_no_checks_affected_result()
    {
        var process = new FakeRdfProcess { Respond = _ => (0, new[] { """{"event":"plan","boxes":[],"unknown":false}""" }, Array.Empty<string>()) };
        var client = new RdfClient(process);
        var seen = new List<RdfEvent>();

        var done = await client.RunChangedAsync(null, seen.Add);

        Assert.Equal(RdfEvent.NoChecksAffected, done!.Line);
        Assert.False(done.IsFailure);
        Assert.Equal(new[] { "plan", "done" }, seen.Select(e => e.Kind));

        process.Respond = _ => (0, new[] { """{"event":"plan","boxes":["G15"],"unknown":false}""" }, Array.Empty<string>());
        await Assert.ThrowsAsync<RdfException>(() => client.RunChangedAsync(null, _ => { }));

        process.Respond = _ => (0, new[] { """{"event":"plan","unknown":true}""" }, Array.Empty<string>());
        await Assert.ThrowsAsync<RdfException>(() => client.RunChangedAsync(null, _ => { }));
    }

    [Fact]
    public async Task Only_the_last_stderr_lines_of_a_noisy_failing_run_reach_the_error_text()
    {
        var noise = Enumerable.Range(1, 500).Select(i => "log " + i).ToArray();
        var process = new FakeRdfProcess { Respond = _ => (2, Array.Empty<string>(), noise) };
        var client = new RdfClient(process);

        var error = await Assert.ThrowsAsync<RdfException>(() => client.RunAllAsync(_ => { }));

        Assert.Contains("log 500", error.Message);
        Assert.DoesNotContain("log 400", error.Message);
    }

    static void Pump(DebugChecksController panel, Func<bool> until)
    {
        var limit = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < limit)
        {
            panel.Tick(0.01);
            if (until()) return;
            Thread.Sleep(5);
        }
        Assert.True(until());
    }

    [Fact]
    public void The_panel_cycles_tiers_refuses_a_second_run_and_refreshes_the_list_after_a_cancel()
    {
        var process = new FakeRdfProcess { Gate = () => new TaskCompletionSource().Task };
        var panel = new DebugChecksController(new RdfClient(process));
        Pump(panel, () => panel.Rows.RowCount > 4 && !panel.IsRunning);

        Assert.Equal("fast", panel.Tier);
        panel.Handle(MenuInputAction.Right);
        Assert.Equal("slow", panel.Tier);
        panel.Handle(MenuInputAction.Right);
        Assert.Equal("fast", panel.Tier);
        panel.Handle(MenuInputAction.Left);
        Assert.Equal("slow", panel.Tier);

        panel.RunAll();
        panel.RunChanged();
        Pump(panel, () => process.Snapshot().Any(c => c[0] == "-All"));
        Assert.Contains("already in progress", panel.Message);
        Assert.DoesNotContain(process.Snapshot(), c => c[0] == "-Changed");
        Assert.True(panel.IsRunning);

        panel.Cancel();
        Pump(panel, () => !panel.IsRunning && panel.Status.Contains("stale RUNNING"));

        Assert.Equal(2, process.Snapshot().Count(c => c[0] == "-List"));
    }

    [Fact]
    public async Task A_run_that_ends_without_a_done_event_reports_the_launchers_error_text()
    {
        var process = new FakeRdfProcess { Respond = _ => (2, new[] { "garbage" }, new[] { "rdf: git fetch failed" }) };
        var client = new RdfClient(process);

        var error = await Assert.ThrowsAsync<RdfException>(() => client.RunAllAsync(_ => { }));

        Assert.Contains("exit 2", error.Message);
        Assert.Contains("rdf: git fetch failed", error.Message);
    }

    [Fact]
    public async Task A_missing_launcher_script_is_a_clear_error_that_names_the_environment_variable()
    {
        var process = new RdfProcess(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "no-such-dir-" + Guid.NewGuid().ToString("N"), "rdf.ps1"));

        var error = await Assert.ThrowsAsync<RdfException>(() => process.RunAsync(new[] { "-List" }, _ => { }, _ => { }, CancellationToken.None));

        Assert.Contains(RdfClient.ScriptVariable, error.Message);
    }
}

public class ExtrasSamplesTests
{
    static readonly DateTimeOffset Now = new(2026, 2, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_store_names_new_saves_in_sequence()
    {
        var store = new InMemorySaveStore(null, () => Now);

        Assert.True(store.SaveNew().Ok);
        Assert.True(store.SaveNew().Ok);

        Assert.Equal(new[] { "save_1", "save_2" }, store.List().Select(slot => slot.Id).ToArray());
        Assert.Equal(2, store.WriteCount);
    }

    [Fact]
    public void Overwriting_a_save_that_is_gone_fails_without_counting_a_write()
    {
        var store = new InMemorySaveStore(null, () => Now);

        var result = store.Overwrite("nope");

        Assert.False(result.Ok);
        Assert.Equal("That save is gone.", result.Reason);
        Assert.Equal(0, store.WriteCount);
    }

    [Fact]
    public void A_second_quicksave_replaces_the_first()
    {
        var store = new InMemorySaveStore(null, () => Now);

        store.Quicksave();
        store.Quicksave();

        var slot = Assert.Single(store.List());
        Assert.Equal(InMemorySaveStore.QuicksaveId, slot.Id);
        Assert.Equal(SaveKind.Quick, slot.Kind);
        Assert.Equal(2, store.WriteCount);
    }

    [Fact]
    public void A_queued_failure_applies_to_one_write_only()
    {
        var store = new InMemorySaveStore(null, () => Now) { FailNext = "Disk full." };

        var failed = store.SaveNew();
        var retried = store.SaveNew();

        Assert.Equal(new ActionResult(false, "Disk full."), failed);
        Assert.True(retried.Ok);
        Assert.Single(store.List());
    }

    [Fact]
    public void The_settable_query_reports_its_reason_only_when_blocked()
    {
        var gate = new SettableCanSave { Allowed = false, Reason = "In combat." };

        Assert.False(gate.CanSave(out var reason));
        Assert.Equal("In combat.", reason);

        gate.Allowed = true;

        Assert.True(gate.CanSave(out reason));
        Assert.Equal(string.Empty, reason);
    }

    [Fact]
    public void Taking_everything_from_the_sample_container_leaves_only_the_heavy_item()
    {
        var ctrl = new ContainerController(new SampleContainer());

        ctrl.Handle(MenuInputAction.Favourite);

        Assert.Equal(new[] { "Item D" }, WorkshopTestHelpers.RowTexts(ctrl.List));
        Assert.Equal("That is too heavy to lift.", ctrl.Message);
    }

    [Fact]
    public void The_sample_pickpocket_catches_the_player_on_the_watched_item()
    {
        var ctrl = new ContainerController(new SampleContainer(ContainerMode.Pickpocket));

        ctrl.Handle(MenuInputAction.Favourite);

        Assert.Equal(ContainerOutcome.Caught, ctrl.Outcome);
        Assert.True(ctrl.IsFinished);
    }
}

public class GallerySampleProgressionTests
{
    [Fact]
    public void The_sample_snapshot_is_valid_and_opens_a_level_up_session()
    {
        var service = new SampleProgression();

        Assert.True(service.Snapshot.IsValid);
        Assert.Equal(2, service.Snapshot.PerkPoints);
        Assert.Equal(PerkChartMode.Spend, LevelUpSession.TryOpen(service, false, false)?.Chart.Mode);
    }

    [Fact]
    public void The_sample_favourite_slots_open_the_cross_in_both_modes_and_include_an_unavailable_item()
    {
        var slots = GalleryCharacter.FavouriteSlots();

        Assert.Equal(FavouritesCrossModel.SlotCount, slots.Count);
        Assert.Equal(CrossMode.Assign, FavouritesCrossModel.TryOpen(CrossMode.Assign, slots, false, false)?.Mode);
        Assert.Equal(CrossMode.Quick, FavouritesCrossModel.TryOpen(CrossMode.Quick, slots, false, false)?.Mode);
        Assert.Contains(slots, s => s is { Available: false });
    }
}

public sealed class Track9Batch2DispatchTests
{
    [Fact]
    public void Setup_lookup_is_ordinal_and_reads_live_detection_values()
    {
        var steps = new InMemorySetupSteps([]);
        steps.ArchiveDetected = "Updated.BA2";
        Assert.Equal("Updated.BA2", steps.Detect(InMemorySetupSteps.ArchiveStep));
        Assert.True(steps.Validate(InMemorySetupSteps.ArchiveStep, "Updated.BA2").Ok);
        Assert.False(steps.Validate(InMemorySetupSteps.OutputStep, " ").Ok);
        Assert.Equal("", steps.Detect("Archive"));
        Assert.Equal("", steps.Detect(null!));
        Assert.Equal(new SetupValidation(true, ""), steps.Validate(null!, null!));
    }

    [Theory]
    [InlineData(ContainerMode.Steal, "Steal", "$TAKE ALL")]
    [InlineData(ContainerMode.Pickpocket, "Pickpocket", "$TAKE ALL")]
    [InlineData(ContainerMode.Reload, "Reload", "$UNLOAD ALL")]
    [InlineData((ContainerMode)99, "Loot", "$TAKE ALL")]
    public void Container_labels_keep_aliases_and_unknown_defaults(ContainerMode mode, string title, string takeAll)
    {
        Assert.Equal(title, ContainerText.Mode(mode));
        Assert.Equal(takeAll, ContainerText.TakeAllLabel(mode));
    }

    [Fact]
    public void Mirror_dispatch_keeps_row_bounds_and_consumes_unmapped_edit_input()
    {
        var mirror = new MirrorCharGenController();
        Assert.Equal("", mirror.Label(-1));
        Assert.Equal("", mirror.ValueText(mirror.RowCount));
        Assert.Equal("Confirm", mirror.Label(3));
        Assert.Equal("", mirror.ValueText(3));

        mirror.NameModel.BeginEdit();
        Assert.True(mirror.Handle((MenuInputAction)999));
        Assert.True(mirror.NameModel.IsEditing);
        Assert.True(mirror.Handle(MenuInputAction.Back));
        Assert.False(mirror.NameModel.IsEditing);
    }
}
}

namespace OpenCw.Ui.Tests
{
using System.Text.RegularExpressions;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Gallery;
using OpenCommonwealth.Services.Ui.MainMenu;
using Xunit;


public class GallerySamplesTests
{
    static readonly Regex Neutral = new(@"^[A-Z][a-z]+( [A-Z]| \d+)$");

    static readonly GenericCharacterData Data = new();

    [Fact]
    public void Inventory_has_unique_ids_and_builds_a_model_with_a_capacity()
    {
        var items = GallerySamples.Inventory();
        var model = GallerySamples.NewInventory();

        Assert.Equal(items.Count, items.Select(i => i.Id).Distinct().Count());
        Assert.Equal(items.Count, model.Items.Count);
        Assert.Equal(GallerySamples.SampleWeightCapacity, model.Capacity);
    }

    [Fact]
    public void Inventory_has_an_equipped_item_with_a_comparable_alternative_in_its_slot()
    {
        var items = GallerySamples.Inventory();
        var equipped = items.Single(i => i.Equipped);

        Assert.Contains(items, i => !i.Equipped && i.EquipKey == equipped.EquipKey && i.StatList.Count > 0);
    }

    [Fact]
    public void Quests_mix_active_and_completed_and_notes_have_unique_ids()
    {
        var quests = GallerySamples.Quests();
        var notes = GallerySamples.Notes();

        Assert.Equal(quests.Count, quests.Select(q => q.Id).Distinct().Count());
        Assert.Contains(quests, q => q.Completed);
        Assert.Contains(quests, q => !q.Completed && q.Objectives.Any(o => !o.Completed && !o.Optional));
        Assert.Equal(notes.Count, notes.Select(n => n.Id).Distinct().Count());
        Assert.Equal(new[] { "quest_a", "quest_b", "quest_d" }, GallerySamples.NewQuestLog().Quests.Visible.Select(q => q.Id).ToArray());
    }

    [Fact]
    public void Map_markers_lie_inside_the_bounds_and_include_one_undiscovered_marker()
    {
        var markers = GallerySamples.Markers();
        var bounds = GallerySamples.WorldBounds;

        Assert.Equal(markers.Count, markers.Select(m => m.Id).Distinct().Count());
        Assert.All(markers, m =>
        {
            Assert.InRange(m.X, bounds.MinX, bounds.MaxX);
            Assert.InRange(m.Y, bounds.MinY, bounds.MaxY);
        });
        Assert.Single(markers, m => !m.Discovered);
        Assert.Contains(markers, m => m.CanFastTravel);
        Assert.Equal(markers.Count - 1, GallerySamples.NewMap().VisibleMarkers.Count);
    }

    [Fact]
    public void Radio_builds_a_model_with_every_station()
    {
        Assert.Equal(GallerySamples.Stations().Count, GallerySamples.NewRadio().Stations.Count);
    }

    [Fact]
    public void Sample_names_are_neutral_placeholders()
    {
        var names = GallerySamples.Inventory().Select(i => i.Name)
            .Concat(GallerySamples.Quests().Select(q => q.Name))
            .Concat(GallerySamples.Quests().SelectMany(q => q.Objectives).Select(o => o.Text))
            .Concat(GallerySamples.Notes().Select(n => n.Title))
            .Concat(GallerySamples.Markers().Select(m => m.Name))
            .Concat(GallerySamples.Stations().Select(s => s.Name))
            .Concat(GallerySamples.Subtitles.Select(s => s.Speaker))
            .ToArray();

        Assert.All(names, name => Assert.Matches(Neutral, name));
    }

    [Fact]
    public void Loading_tips_subtitles_and_toasts_cover_what_the_demos_need()
    {
        Assert.Equal(3, GallerySamples.LoadingTips.Count);
        Assert.Equal(new[] { "Speaker A", "Speaker B" }, GallerySamples.Subtitles.Select(s => s.Speaker).Distinct());
        Assert.Equal(Enum.GetValues<OpenCommonwealth.Services.Ui.Hud.ToastKind>().Length, GallerySamples.Toasts.Select(t => t.Kind).Distinct().Count());
    }

    [Fact]
    public void Sample_saves_list_every_kind_for_two_characters()
    {
        var saves = new SampleSaves().List();

        Assert.Equal(saves.Count, saves.Select(s => s.Id).Distinct().Count());
        Assert.Equal(new[] { SaveKind.Manual, SaveKind.Quick, SaveKind.Auto }.OrderBy(k => k), saves.Select(s => s.Kind).Distinct().OrderBy(k => k));
        Assert.Equal(2, saves.Select(s => s.Character).Distinct().Count());
    }

    [Fact]
    public void Deleting_a_sample_save_removes_it_once_and_instances_do_not_share_state()
    {
        var saves = new SampleSaves();
        var id = saves.List()[0].Id;

        Assert.True(saves.Delete(id));
        Assert.False(saves.Delete(id));
        Assert.DoesNotContain(saves.List(), s => s.Id == id);
        Assert.Contains(new SampleSaves().List(), s => s.Id == id);
    }

    [Fact]
    public void Character_factories_build_fresh_models_from_the_generic_provider()
    {
        var allocation = GalleryCharacter.Allocation(Data);
        var sheet = GalleryCharacter.Sheet(Data);
        var levelUp = GalleryCharacter.LevelUp(Data);

        Assert.Equal(Data.StatPoints, allocation.Pool);
        Assert.Equal(Data.StatPoints, allocation.Remaining);
        Assert.Equal(Data.DerivedStats.Count, sheet.Rows.Count);
        Assert.Equal(new[] { "p1", "p3" }, levelUp.Perks.Visible.Select(e => e.Def.Id));
        Assert.NotSame(allocation, GalleryCharacter.Allocation(Data));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Settings;
using Xunit;


public sealed class Track9DispatchTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Display.vsync")]
    public void UnknownSettingIdsProduceNoEffect(string? id)
    {
        Assert.Empty(SettingsEffects.Map(id!, SettingValue.Toggle(true)));
    }

    [Fact]
    public void UnknownHudElementHasNoVisibilityGroupOrLayoutSlot()
    {
        var unknown = (HudElement)int.MaxValue;
        var hud = new HudState();

        Assert.True(hud.IsShown(unknown));
        Assert.Equal("element", Assert.Throws<ArgumentOutOfRangeException>(() => HudSlots.Key(unknown)).ParamName);

        hud.PushHidden();
        Assert.False(hud.IsShown(unknown));
        Assert.True(hud.IsShown(HudElement.Subtitles));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.DevConsole.DebugChecks;
using OpenCommonwealth.Services.Ui.Menus;
using Xunit;


sealed class FakeRdfProcess : IRdfProcess
{
    public const string ListJson = """
        {"version":1,"results_root":"C:\\ci\\results","boxes":[
          {"id":"Fixed","title":"Fixed box","kind":"engine","tags":["papyrus"],"tiers":["fast","slow"],
           "last":{"status":"FAIL","sha":"abc1234","passed":3,"total":4,"skip":1,"seconds":12.5,"at":"2026-11-19T10:00:00Z","failing":["Registry.Foo"]}},
          {"id":"bare","title":"Bare","kind":"radicle","tags":[],"tiers":["fast"]}]}
        """;

    public static readonly string[] RunLines =
    {
        """{"event":"start","box":"Fixed","tier":"fast"}""",
        "plain log text from the launcher",
        """{"event":"phase","box":"Fixed","name":"test","total":2}""",
        """{"event":"test","box":"Fixed","name":"Registry.Foo","status":"failed","seconds":1.25}""",
        """{"event":"test","box":"Fixed","name":"Registry.Bar","status":"passed","seconds":0.5}""",
        """{"event":"surprise","x":1}""",
        """{"event":"done","box":"Fixed","status":"FAIL","exit_code":1,"result_path":"C:\\ci\\results\\fixed.json","line":"FAIL Fixed abcdef0 1/2 skip=0 3s"}""",
    };

    public List<string[]> Calls { get; } = new();

    public Func<string[], (int Code, string[] Out, string[] Err)> Respond { get; set; } = args =>
    {
        if (args[0] == "-List") return (0, new[] { ListJson }, Array.Empty<string>());
        if (args[0] == "-Tests") return (0, new[] { """{"tests":["Registry.Foo","Registry.Bar"]}""" }, Array.Empty<string>());
        return (1, RunLines, Array.Empty<string>());
    };

    public Func<Task>? Gate { get; set; }

    public async Task<int> RunAsync(IReadOnlyList<string> args, Action<string> onStdout, Action<string> onStderr, CancellationToken cancel)
    {
        var copy = args.ToArray();
        lock (Calls) Calls.Add(copy);
        if (Gate is not null && copy[0] != "-List") await Gate().WaitAsync(cancel);
        var (code, output, errors) = Respond(copy);
        foreach (var line in output) onStdout(line);
        foreach (var line in errors) onStderr(line);
        return code;
    }

    public string[][] Snapshot()
    {
        lock (Calls) return Calls.ToArray();
    }
}

}
