namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Travel;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

public class DestinationPickerTests
{
    static readonly DestinationEntry[] Entries =
    {
        new("a", "Alpha"),
        new("b", "Beta", true, "Too far."),
        new("c", "Gamma"),
    };

    static DestinationPickerController Make(List<string> commits, Func<bool>? valid = null, ActionResult? result = null,
                                            string? highlight = null)
    {
        var picker = DestinationPickerController.TryCreate("Go", "Go to {name}?", Entries, highlight, valid ?? (() => true), id =>
        {
            commits.Add(id);
            return result ?? new ActionResult(true);
        });
        Assert.NotNull(picker);
        return picker!;
    }

    [Fact]
    public void Selecting_asks_for_confirmation_and_confirming_commits_once_and_finishes()
    {
        var commits = new List<string>();
        var picker = Make(commits);

        picker.Handle(MenuInputAction.Accept);

        Assert.True(picker.IsConfirming);
        Assert.Equal("Go to Alpha?", picker.Header);
        Assert.Empty(commits);

        picker.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "a" }, commits);
        Assert.True(picker.IsFinished);
        Assert.True(picker.IsConfirmed);
    }

    [Fact]
    public void Back_from_the_confirmation_returns_to_the_list_and_back_from_the_list_closes()
    {
        var commits = new List<string>();
        var picker = Make(commits);
        picker.Handle(MenuInputAction.Accept);

        picker.Handle(MenuInputAction.Back);

        Assert.False(picker.IsConfirming);
        Assert.False(picker.IsFinished);

        picker.Handle(MenuInputAction.Back);

        Assert.True(picker.IsFinished);
        Assert.False(picker.IsConfirmed);
        Assert.Empty(commits);
    }

    [Fact]
    public void A_disabled_entry_says_its_reason_and_never_asks_for_confirmation()
    {
        var commits = new List<string>();
        var picker = Make(commits, highlight: "b");
        var sounds = new List<string>();
        picker.SoundRequested += sounds.Add;

        Assert.Equal("Too far.", picker.DetailLines.Single().Text);
        picker.Handle(MenuInputAction.Accept);

        Assert.Equal("Too far.", picker.Message);
        Assert.False(picker.IsConfirming);
        Assert.Equal(new[] { "menu.blocked" }, sounds);
    }

    [Fact]
    public void The_highlighted_destination_starts_selected()
    {
        var picker = Make(new List<string>(), highlight: "c");

        Assert.Equal("c", picker.Selected!.Id);
    }

    [Fact]
    public void A_commit_that_calls_back_into_the_picker_cannot_commit_twice()
    {
        var commits = new List<string>();
        DestinationPickerController? picker = null;
        picker = DestinationPickerController.TryCreate("Go", "Go to {name}?", Entries, null, () => true, id =>
        {
            commits.Add(id);
            picker!.Handle(MenuInputAction.Accept);
            picker.Handle(MenuInputAction.Accept);
            return new ActionResult(true);
        });
        picker!.Handle(MenuInputAction.Accept);

        picker.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "a" }, commits);
    }

    [Fact]
    public void A_failed_commit_shows_the_reason_and_returns_to_the_list_unfinished()
    {
        var commits = new List<string>();
        var picker = Make(commits, result: new ActionResult(false, "No route."));
        picker.Handle(MenuInputAction.Accept);

        picker.Handle(MenuInputAction.Accept);

        Assert.Equal("No route.", picker.Message);
        Assert.False(picker.IsFinished);
        Assert.False(picker.IsConfirming);
    }

    [Fact]
    public void A_failed_commit_without_a_reason_uses_the_standard_words()
    {
        var picker = Make(new List<string>(), result: new ActionResult(false));
        picker.Handle(MenuInputAction.Accept);

        picker.Handle(MenuInputAction.Accept);

        Assert.Equal(DestinationPickerController.FailedText, picker.Message);
    }

    [Fact]
    public void The_picker_closes_on_tick_once_the_context_is_no_longer_valid()
    {
        var alive = true;
        var picker = Make(new List<string>(), () => alive);

        picker.Tick(0.1);
        Assert.False(picker.IsFinished);

        alive = false;
        picker.Tick(0.1);

        Assert.True(picker.IsFinished);
        Assert.False(picker.IsConfirmed);
    }

    [Fact]
    public void Invalid_input_yields_no_picker()
    {
        var entries = new[] { new DestinationEntry("a", "Alpha") };
        Func<bool> yes = () => true;
        Func<string, ActionResult> ok = _ => new ActionResult(true);

        Assert.Null(DestinationPickerController.TryCreate("", "x {name}", entries, null, yes, ok));
        Assert.Null(DestinationPickerController.TryCreate("Go", "", entries, null, yes, ok));
        Assert.Null(DestinationPickerController.TryCreate("Go", "x", null, null, yes, ok));
        Assert.Null(DestinationPickerController.TryCreate("Go", "x", entries, null, null, ok));
        Assert.Null(DestinationPickerController.TryCreate("Go", "x", entries, null, yes, null));
        Assert.Null(DestinationPickerController.TryCreate("Go", "x", entries, null, () => false, ok));
        Assert.Null(DestinationPickerController.TryCreate("Go", "x",
            new[] { new DestinationEntry("a", "A"), new DestinationEntry("a", "B") }, null, yes, ok));
        Assert.Null(DestinationPickerController.TryCreate("Go", "x", new[] { new DestinationEntry(" ", "A") }, null, yes, ok));
    }

    [Fact]
    public void An_empty_list_opens_and_says_there_is_nowhere_to_go()
    {
        var picker = DestinationPickerController.TryCreate("Go", "x", Array.Empty<DestinationEntry>(), null, () => true,
            _ => new ActionResult(true));

        Assert.NotNull(picker);
        Assert.Equal(DestinationPickerController.EmptyText, picker!.DetailLines.Single().Text);
        picker.Handle(MenuInputAction.Accept);
        Assert.False(picker.IsConfirming);
    }

    sealed class FakeTravel : ITravelDestinations
    {
        public string Prompt { get; set; } = string.Empty;

        public IReadOnlyList<DestinationEntry> Destinations { get; set; } = Entries;

        public string? HighlightedId { get; set; }

        public bool IsValid { get; set; } = true;

        public List<string> Trips { get; } = new();

        public ActionResult Travel(string destinationId)
        {
            Trips.Add(destinationId);
            return new ActionResult(true);
        }
    }

    [Fact]
    public void The_travel_prompt_asks_with_the_default_question_and_sends_the_trip_to_the_provider()
    {
        var source = new FakeTravel();
        var picker = TravelPrompt.Create(source);

        Assert.NotNull(picker);
        Assert.Equal("Travel", picker!.Title);
        picker.Handle(MenuInputAction.Accept);
        Assert.Equal("Travel to Alpha?", picker.Header);
        picker.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "a" }, source.Trips);
    }

    [Fact]
    public void The_travel_prompt_uses_the_supplied_question_and_refuses_when_travel_is_not_valid_or_missing()
    {
        var source = new FakeTravel { Prompt = "Fast travel to {name}?" };
        var picker = TravelPrompt.Create(source)!;
        picker.Handle(MenuInputAction.Accept);

        Assert.Equal("Fast travel to Alpha?", picker.Header);
        Assert.Null(TravelPrompt.Create(new FakeTravel { IsValid = false }));
        Assert.Null(TravelPrompt.Create(null));
    }
}
}

namespace OpenCw.Ui.Tests
{
using System.Linq;
using OpenCommonwealth.Services.Ui.Gallery;
using OpenCommonwealth.Services.Ui.PipBoy;
using Xunit;

public class PipBoyMapFocusTests
{
    sealed class DataSource : IPipBoyTabSource
    {
        public PipBoyTab Tab => PipBoyTab.Data;

        public string? CurrentKey => null;

        public bool Select(string key) => true;

        public System.Collections.Generic.IReadOnlyList<PipBoySearchHit> Search(System.Collections.Generic.IReadOnlyList<string> tokens) =>
            System.Array.Empty<PipBoySearchHit>();
    }

    static (PipBoyModel Pip, MapTravelFlow Flow, MapFlowSource Source) Make()
    {
        var flow = new MapTravelFlow();
        flow.SetSources(new MapSource(GallerySamples.NewMap(), "world"), new MapSource(GallerySamples.NewLocalMap(), "local"));
        var source = new MapFlowSource(flow);
        var pip = new PipBoyModel();
        pip.Register(new DataSource());
        pip.Register(source);
        pip.Open(PipBoyTab.Data);
        return (pip, flow, source);
    }

    static PipBoySearchHit Hit(string key) => new(PipBoyTab.Map, key, string.Empty, string.Empty);

    [Fact]
    public void Jump_to_a_world_marker_selects_it_zooms_to_the_midpoint_and_switches_the_tab()
    {
        var (pip, flow, _) = Make();

        Assert.True(pip.JumpTo(Hit("marker_a")));

        var map = flow.Map!;
        Assert.Equal(PipBoyTab.Map, pip.Tab);
        Assert.Equal(MapView.World, flow.View);
        Assert.Equal("marker_a", map.SelectedId);
        Assert.Equal(map.MinZoom + 0.5 * (map.MaxZoom - map.MinZoom), map.Zoom, 6);
    }

    [Fact]
    public void Jump_to_a_local_marker_switches_to_the_local_view()
    {
        var (pip, flow, _) = Make();
        var changes = new System.Collections.Generic.List<MapView>();
        flow.ViewChanged += changes.Add;

        Assert.True(pip.JumpTo(Hit("marker_f")));

        Assert.Equal(MapView.Local, flow.View);
        Assert.Equal("marker_f", flow.Map!.SelectedId);
        Assert.Equal(new[] { MapView.Local }, changes);
    }

    [Fact]
    public void Jump_to_an_unknown_or_undiscovered_marker_fails_and_shows_the_notice_for_two_seconds()
    {
        var (pip, flow, _) = Make();

        Assert.False(pip.JumpTo(Hit("nope")));
        Assert.False(pip.JumpTo(Hit("marker_d")));

        Assert.Equal(PipBoyTab.Data, pip.Tab);
        Assert.Equal(MapTravelFlow.NotFoundText, flow.Notice);
        flow.Tick(1.9);
        Assert.Equal(MapTravelFlow.NotFoundText, flow.Notice);
        flow.Tick(0.2);
        Assert.Equal(string.Empty, flow.Notice);
    }

    [Fact]
    public void Search_hits_jump_through_the_flow_too()
    {
        var (pip, flow, _) = Make();
        pip.Search("cache");

        Assert.True(pip.JumpToHit(0));

        Assert.Equal(MapView.Local, flow.View);
        Assert.Equal("marker_f", flow.Map!.SelectedId);
    }

    [Fact]
    public void Restoring_a_saved_cursor_selects_quietly_without_zooming_or_switching_view()
    {
        var (_, flow, source) = Make();
        var before = flow.Map!.Zoom;
        var views = 0;
        flow.ViewChanged += _ => views++;

        Assert.True(source.Select("marker_b"));

        Assert.Equal("marker_b", flow.Map.SelectedId);
        Assert.Equal(before, flow.Map.Zoom);
        Assert.Equal(0, views);
        Assert.False(source.Select("marker_f"));
    }

    [Fact]
    public void Changing_back_to_the_map_tab_does_not_refocus_the_last_marker()
    {
        var (pip, flow, _) = Make();
        pip.JumpTo(Hit("marker_a"));
        pip.SelectTab(PipBoyTab.Data);
        flow.Map!.SetZoom(flow.Map.MinZoom);
        var zoom = flow.Map.Zoom;

        pip.SelectTab(PipBoyTab.Map);

        Assert.Equal(zoom, flow.Map.Zoom);
    }

    [Fact]
    public void Search_covers_both_views_and_leaves_undiscovered_markers_out()
    {
        var (_, _, source) = Make();

        var hits = source.Search(new[] { "cache" });

        Assert.Equal(new[] { "marker_f" }, hits.Select(h => h.Key));
        Assert.DoesNotContain(source.Search(new[] { "site" }), h => h.Key == "marker_d");
    }

    [Fact]
    public void Every_sample_map_target_resolves_to_a_discovered_sample_marker()
    {
        var known = GallerySamples.Markers().Concat(GallerySamples.LocalMarkers()).Where(m => m.Discovered).Select(m => m.Id).ToHashSet();
        var targets = GallerySamples.Quests().Select(q => q.MapTarget)
            .Concat(GallerySamples.Workshops().Select(w => w.MapTarget))
            .Where(t => t is not null);

        Assert.All(targets, target => Assert.Contains(target!, known));
        Assert.Contains("marker_f", targets);
    }

    [Fact]
    public void Rebinding_after_a_jump_keeps_the_selection_and_only_closes_an_open_choice()
    {
        var (pip, flow, _) = Make();
        pip.JumpTo(Hit("marker_a"));
        flow.Accept();
        Assert.NotNull(flow.Choice);

        flow.Rebind();

        Assert.Null(flow.Choice);
        Assert.Equal("marker_a", flow.Map!.SelectedId);
    }

    [Fact]
    public void The_shell_flow_of_two_shown_calls_after_a_jump_keeps_the_selection()
    {
        var (pip, flow, _) = Make();

        pip.JumpTo(Hit("marker_b"));
        flow.Rebind();
        flow.Rebind();

        Assert.Equal("marker_b", flow.Map!.SelectedId);
    }

    static void AssertOnScreen(MapModel map, string id)
    {
        var (x, y) = map.DisplayPosition(map.Marker(id)!);
        Assert.InRange(x, 0, map.ViewWidth);
        Assert.InRange(y, 0, map.ViewHeight);
    }

    [Fact]
    public void Jumping_while_already_on_the_map_tab_leaves_the_marker_on_screen_at_the_new_zoom()
    {
        var (pip, flow, _) = Make();
        pip.Open(PipBoyTab.Map);
        Assert.Equal(PipBoyTab.Map, pip.Tab);

        Assert.True(pip.JumpTo(Hit("marker_b")));

        var map = flow.Map!;
        Assert.Equal("marker_b", map.SelectedId);
        Assert.Equal(map.MinZoom + 0.5 * (map.MaxZoom - map.MinZoom), map.Zoom, 6);
        AssertOnScreen(map, "marker_b");
    }

    [Fact]
    public void A_jump_that_switches_view_uses_the_current_viewport_for_the_target_map()
    {
        var (pip, flow, _) = Make();
        pip.JumpTo(Hit("marker_a"));
        flow.Map!.SetViewport(1000, 700);

        Assert.True(pip.JumpTo(Hit("marker_f")));

        var map = flow.Map!;
        Assert.Equal(MapView.Local, flow.View);
        Assert.Equal(1000, map.ViewWidth);
        Assert.Equal(700, map.ViewHeight);
        AssertOnScreen(map, "marker_f");
    }

    [Fact]
    public void A_refusal_reason_gets_a_full_stop_unless_it_already_ends_in_punctuation()
    {
        var rules = new FixedRules("Too heavy");
        var flow = new MapTravelFlow(rules);
        flow.SetSources(new MapSource(GallerySamples.NewMap(), "world"), null);
        flow.Pick("marker_a");
        flow.Accept();
        Assert.Equal("Too heavy. " + MapTravelFlow.PlaceMarkerQuestion, flow.Choice!.Prompt);

        var punctuated = new MapTravelFlow(new FixedRules("Too heavy!"));
        punctuated.SetSources(new MapSource(GallerySamples.NewMap(), "world"), null);
        punctuated.Pick("marker_a");
        punctuated.Accept();
        Assert.Equal("Too heavy! " + MapTravelFlow.PlaceMarkerQuestion, punctuated.Choice!.Prompt);
    }

    sealed class FixedRules : IMapTravelRules
    {
        private readonly string _reason;

        public FixedRules(string reason) => _reason = reason;

        public TravelVerdict CanFastTravel(MapMarker marker) => TravelVerdict.No(_reason);
    }
}
}
