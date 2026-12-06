using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenCommonwealth;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Gallery;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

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
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Gallery;
using OpenCommonwealth.Services.Ui.Menus;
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

namespace OpenCw.Ui.Tests
{
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Services.Ui.Gallery;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;
using Radicle.Interop;
using OpenCommonwealth.Tests;
using Xunit;


public class PipboyLiveArtTests
{
    private const string Info = "Menu_mc/BottomBar_mc/Info_mc/";
    private const string Page = "Menu_mc/Header_mc/PageHeader_mc/";
    private const string Carousel = "Menu_mc/Header_mc/TabHeader_mc/AlphaHolder/";

    private sealed class FakeMetrics : ISwfMetrics
    {
        public bool Origin(string path, out double x, out double y)
        {
            (x, y) = path switch
            {
                Page + "Selector_Left" => (10.0, 2.0),
                Page + "Selector_Right" => (200.0, 2.0),
                Page + "LeftBorder" => (0.0, 60.0),
                Page + "RightBorder" => (300.0, 60.0),
                "Menu_mc/Header_mc/TabHeader_mc" => (50.0, 0.0),
                _ => (0.0, 0.0),
            };
            return true;
        }

        public bool TextSpan(string path, string text, out double left, out double right)
        {
            left = path.StartsWith(Page, StringComparison.Ordinal) ? 100 : 0;
            right = left + text.Length * 10;
            return true;
        }
    }

    [Fact]
    public void Prefs_read_the_pipboy_section_floats_and_clamp()
    {
        var c = PipboyPrefs.Parse("[Interface]\nfPipboyEffectColorR=0.5\n[Pipboy]\nfPipboyEffectColorR=0.25\nfPipboyEffectColorG=2\nfPipboyEffectColorB=0\n");
        Assert.Equal(0.25, c.R, 9);
        Assert.Equal(1.0, c.G, 9);
        Assert.Equal(HudColor.Min, c.B, 9);
        Assert.Equal(PipboyPrefs.Default, PipboyPrefs.Parse(null));
        Assert.Equal(0.08, PipboyPrefs.Default.R, 9);
        Assert.Equal(1.0, PipboyPrefs.Default.G, 9);
        Assert.Equal(0.09, PipboyPrefs.Default.B, 9);
        Assert.Equal(PipboyPrefs.Default, PipboyPrefs.Load(Path.Combine(Path.GetTempPath(), "ge-nope-" + Guid.NewGuid().ToString("N") + ".ini")));
    }

    [Fact]
    public void Condition_body_path_uses_the_flag_number()
    {
        Assert.Equal("Interface/Components/ConditionClips/Condition_Body_0.swf", PipboyArt.ConditionBody(0));
        Assert.Equal("Interface/Components/ConditionClips/Condition_Body_3.swf", PipboyArt.ConditionBody(3));
        Assert.Equal("StatusTab_mc/ConditionBoy_mc", PipboyArt.ConditionHost);
    }

    [Fact]
    public void Plans_pick_the_movie_and_the_art_or_drawn_parts()
    {
        var status = PipboyPages.Plan(PipBoyTab.Stats, StatusSubTab.Status, DataPage.Quests)!;
        Assert.Equal(PipboyArt.StatsMovie, status.Movie);
        Assert.False(status.ArtList);
        Assert.True(status.ArtDetail);
        var perks = PipboyPages.Plan(PipBoyTab.Stats, StatusSubTab.Perks, DataPage.Quests)!;
        Assert.True(perks.ArtList);
        Assert.Equal("PerksTab_mc/List_mc", perks.ListAnchor);
        Assert.Contains("PerksTab_mc/Description_tf", perks.Required);
        var inv = PipboyPages.Plan(PipBoyTab.Inventory, StatusSubTab.Status, DataPage.Quests)!;
        Assert.Equal(PipboyInvArt.Movie, inv.Movie);
        Assert.True(inv.ArtList);
        Assert.True(inv.ArtDetail);
        Assert.Contains("ItemCard_mc", inv.Required);
        Assert.True(PipboyPages.Plan(PipBoyTab.Radio, StatusSubTab.Status, DataPage.Quests)!.ArtDetail);
        Assert.Equal(PipboyPages.DataMovie, PipboyPages.Plan(PipBoyTab.Data, StatusSubTab.Status, DataPage.Statistics)!.Movie);
        Assert.Equal(PipboyPages.RadioMovie, PipboyPages.Plan(PipBoyTab.Radio, StatusSubTab.Status, DataPage.Quests)!.Movie);
        Assert.Null(PipboyPages.Plan(PipBoyTab.Data, StatusSubTab.Status, DataPage.Notes));
    }

    [Fact]
    public void Usable_needs_a_plan_and_every_required_node()
    {
        var plan = PipboyPages.Plan(PipBoyTab.Radio, StatusSubTab.Status, DataPage.Quests)!;
        Assert.True(PipboyPages.Usable(plan, _ => true));
        Assert.False(PipboyPages.Usable(plan, p => p != "DeadWave_mc"));
        Assert.False(PipboyPages.Usable(null, _ => true));
    }

    [Fact]
    public void Shell_binds_the_stats_footer_with_the_level_meter_and_drops_the_percent()
    {
        var b = PipboyShell.Bind(PipBoyTab.Stats, [PipBoyTab.Stats], null, new SamplePlayerStatus(), null);
        Assert.Equal("LEVEL 7", b.Text[Info + "LVL_tf"]);
        Assert.Equal(0.5, b.FillX[Info + "XPMeter_mc/Fill_mc"], 9);
        Assert.Contains("Menu_mc/ButtonHintBar_mc", b.Hide);
        Assert.Contains("Menu_mc/Header_mc/LeftTriggerButton_mc", b.Hide);
        Assert.Contains("Menu_mc/Header_mc/RightTriggerButton_mc", b.Hide);
    }

    [Fact]
    public void Shell_draws_the_none_info_frame_without_text_on_the_radio_page()
    {
        var b = PipboyShell.Bind(PipBoyTab.Radio, [PipBoyTab.Radio], null, new SamplePlayerStatus(), null);
        Assert.Contains(PipboyShell.InfoClip, b.Hide);
        Assert.Equal(new SwfSprite(PipboyShell.InfoTemplate(PipboyShell.NoneInfoFrame), PipboyShell.BottomBar, 0, 0, 1), Assert.Single(b.Sprites));
        Assert.Empty(b.Text.Keys.Where(k => k.StartsWith(Info)));
    }

    private static InventoryListView InventoryOf(string category)
    {
        var view = new InventoryListView(new InventoryModel(new[]
        {
            new InventoryItem("w", "Weapon", "Weapons", 1, 1), new InventoryItem("a", "Armor", "Apparel", 1, 1),
            new InventoryItem("d", "Stim", "Aid", 1, 1), new InventoryItem("m", "Thing", "Misc", 1, 1),
        }));
        view.Inventory.SetCategory(category);
        return view;
    }

    [Theory]
    [InlineData("Weapons", 1)]
    [InlineData("Apparel", 2)]
    [InlineData("Aid", 3)]
    [InlineData("Misc", 4)]
    [InlineData(null, 4)]
    public void Shell_picks_the_inventory_info_frame_from_the_category(string? category, int frame)
    {
        Assert.Equal(frame, PipboyShell.InventoryFrame(category));
        var view = InventoryOf(category ?? "Misc");
        var b = PipboyShell.Bind(PipBoyTab.Inventory, [PipBoyTab.Inventory], view, new SamplePlayerStatus(), null);
        Assert.Equal(PipboyShell.InfoTemplate(frame), b.Sprites[0].Template);
        Assert.Equal(PipBoyFooter.Segments(PipBoyTab.Inventory, new SamplePlayerStatus())[0], b.Sprites[1].Label!.Text);
    }

    [Fact]
    public void Shell_scales_the_real_hp_meter_clips_on_the_aid_frame_only()
    {
        var status = new SamplePlayerStatus();
        var fill = PipboyShell.TemplatePath(PipboyShell.AidInfoFrame, PipboyShell.HpFill);
        var ghost = PipboyShell.TemplatePath(PipboyShell.AidInfoFrame, PipboyShell.HpGhost);
        var aid = PipboyShell.Bind(PipBoyTab.Inventory, [PipBoyTab.Inventory], InventoryOf("Aid"), status, null);
        Assert.Equal(3, aid.Sprites.Count);
        Assert.All(aid.Sprites, s => Assert.Null(s.Bar));
        Assert.Equal(status.Health!.Value / status.MaxHealth!.Value, aid.FillX[fill], 9);
        Assert.Equal((status.Health.Value + status.PendingHealthGain!.Value) / status.MaxHealth.Value, aid.FillX[ghost], 9);
        Assert.DoesNotContain(ghost, aid.Hide);
        var weapons = PipboyShell.Bind(PipBoyTab.Inventory, [PipBoyTab.Inventory], InventoryOf("Weapons"), status, null);
        Assert.Equal(3, weapons.Sprites.Count);
        Assert.DoesNotContain(fill, weapons.FillX.Keys);
        var unknown = PipboyShell.Bind(PipBoyTab.Inventory, [PipBoyTab.Inventory], InventoryOf("Aid"), null, null);
        Assert.Equal(0, unknown.FillX[fill]);
        Assert.Contains(ghost, unknown.Hide);
    }

    private sealed class HealthStatus(double? health, double? max, double? gain) : IPipBoyStatusSource
    {
        public double? Health => health;
        public double? MaxHealth => max;
        public int? Level => null;
        public double? LevelProgress => null;
        public double? ActionPoints => null;
        public double? MaxActionPoints => null;
        public double? CarryWeight => null;
        public double? CarryCapacity => null;
        public long? Caps => null;
        public DateTime? WorldTime => null;
        public string? Location => null;
        public double? PendingHealthGain => gain;
    }

    [Theory]
    [InlineData(40.0, 100.0, 20.0, 0.6)]
    [InlineData(90.0, 100.0, 50.0, 1.0)]
    [InlineData(40.0, 100.0, 0.0, null)]
    [InlineData(40.0, 100.0, null, null)]
    [InlineData(40.0, 0.0, 10.0, null)]
    [InlineData(null, 100.0, 10.0, null)]
    public void Ghost_fraction_adds_the_pending_gain_clamps_and_hides_without_one(double? health, double? max, double? gain, double? expected)
    {
        var ghost = PipboyShell.GhostFraction(new HealthStatus(health, max, gain));
        Assert.Equal(expected.HasValue, ghost.HasValue);
        if (expected.HasValue)
            Assert.Equal(expected.Value, ghost!.Value, 9);
    }

    [Fact]
    public void Health_fraction_is_zero_when_health_or_max_is_unknown()
    {
        Assert.Equal(0.4, PipboyShell.HealthFraction(new HealthStatus(40, 100, null)), 9);
        Assert.Equal(0, PipboyShell.HealthFraction(new HealthStatus(40, null, null)));
        Assert.Equal(0, PipboyShell.HealthFraction(null));
    }

    [Fact]
    public void Shell_draws_the_inventory_info_frame_with_weight_and_caps_at_the_xfl_positions()
    {
        var status = new SamplePlayerStatus();
        var segments = PipBoyFooter.Segments(PipBoyTab.Inventory, status);
        var b = PipboyShell.Bind(PipBoyTab.Inventory, [PipBoyTab.Inventory], null, status, null);
        Assert.Contains(PipboyShell.InfoClip, b.Hide);
        Assert.False(b.Text.ContainsKey(Info + "HP_tf"));
        Assert.Equal(3, b.Sprites.Count);
        Assert.Equal(new SwfSprite(PipboyShell.InfoTemplate(PipboyShell.MiscInfoFrame), PipboyShell.BottomBar, 0, 0, 1), b.Sprites[0]);
        var weight = b.Sprites[1];
        var caps = b.Sprites[2];
        Assert.Equal(segments[0], weight.Label!.Text);
        Assert.Equal(segments[1], caps.Label!.Text);
        Assert.Equal((PipboyShell.Weight.X, PipboyShell.Weight.Y), (weight.X, weight.Y));
        Assert.Equal((PipboyShell.Caps.X, PipboyShell.Caps.Y), (caps.X, caps.Y));
        Assert.All(new[] { weight, caps }, s => Assert.Equal(PipboyShell.BottomBar, s.Parent));
    }

    [Fact]
    public void Shell_draws_the_data_info_frame_with_a_blank_location_and_the_map_adds_the_place()
    {
        var status = new SamplePlayerStatus();
        var segments = PipBoyFooter.Segments(PipBoyTab.Map, status);
        var data = PipboyShell.Bind(PipBoyTab.Data, [PipBoyTab.Data], null, status, null);
        Assert.Equal(PipboyShell.InfoTemplate(PipboyShell.DataInfoFrame), data.Sprites[0].Template);
        Assert.Equal(new[] { segments[0], segments[1], " " }, data.Sprites.Skip(1).Select(s => s.Label!.Text));
        var map = PipboyShell.Bind(PipBoyTab.Map, [PipBoyTab.Map], null, status, null);
        Assert.Equal(new[] { segments[0], segments[1], segments[2] }, map.Sprites.Skip(1).Select(s => s.Label!.Text));
        Assert.Equal(SwfAlign.Right, map.Sprites[3].Label!.Align);
    }

    [Fact]
    public void Shell_info_frame_shows_dashes_without_a_status_source()
    {
        var b = PipboyShell.Bind(PipBoyTab.Inventory, [PipBoyTab.Inventory], null, null, null);
        Assert.Equal(new[] { PipBoyFooter.Unknown, PipBoyFooter.Unknown }, b.Sprites.Skip(1).Select(s => s.Label!.Text));
    }

    [Fact]
    public void Shell_keeps_the_stats_info_frame_on_the_stats_page()
    {
        var b = PipboyShell.Bind(PipBoyTab.Stats, [PipBoyTab.Stats], null, new SamplePlayerStatus(), null);
        Assert.Empty(b.Sprites);
        Assert.DoesNotContain(PipboyShell.InfoClip, b.Hide);
    }

    [Fact]
    public void Shell_registers_one_template_per_info_frame_on_the_info_clip_and_omits_the_damage_widget_without_data()
    {
        var templates = PipboyShell.Templates().ToList();
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, templates.Select(t => t.Frame));
        Assert.Equal(templates.Count, templates.Select(t => t.Name).Distinct().Count());
        Assert.All(templates, t => Assert.Equal(PipboyShell.InfoClip, t.Path));
        Assert.Equal(new[] { PipboyShell.DamageWidget }, templates[0].Omit);
        Assert.Equal(new[] { PipboyShell.DamageWidget }, templates[1].Omit);
        Assert.All(templates.Skip(2), t => Assert.Null(t.Omit));
    }

    [Fact]
    public void Shell_labels_the_pages_and_hides_the_ones_the_menu_does_not_have()
    {
        var b = PipboyShell.Bind(PipBoyTab.Inventory, [PipBoyTab.Stats, PipBoyTab.Inventory], null, null, null);
        Assert.Equal("STAT", b.Text[Page + "STAT_tf"]);
        Assert.Equal("INV", b.Text[Page + "INV_tf"]);
        Assert.Contains(Page + "DATA_tf", b.Hide);
        Assert.Contains(Page + "MAP_tf", b.Hide);
        Assert.Contains(Page + "RADIO_tf", b.Hide);
    }

    [Fact]
    public void Shell_puts_the_selectors_twelve_and_a_half_outside_the_current_page_label()
    {
        var b = PipboyShell.Bind(PipBoyTab.Stats, [PipBoyTab.Stats, PipBoyTab.Inventory], null, null, new FakeMetrics());
        Assert.Equal(new SwfPlace(1, 100 - 12.5 - 10, 0), b.Place[Page + "Selector_Left"]);
        Assert.Equal(new SwfPlace(1, 140 + 12.5 - 200, 0), b.Place[Page + "Selector_Right"]);
        Assert.Equal(2, b.Sprites.Count);
        var left = b.Sprites[0];
        Assert.Equal(0, left.X);
        Assert.Equal(87.5, left.Bar!.Width, 9);
        Assert.Equal(58.5, left.Y, 9);
        var right = b.Sprites[1];
        Assert.Equal(152.5, right.X);
        Assert.Equal(147.5, right.Bar!.Width, 9);
    }

    [Fact]
    public void Shell_carousel_does_not_wrap_and_hides_with_a_single_tab()
    {
        var view = new InventoryListView(GallerySamples.NewInventory());
        var tabs = view.Tabs;
        Assert.True(tabs.Count > 2);
        var b = PipboyShell.Bind(PipBoyTab.Inventory, [PipBoyTab.Inventory], view, null, null);
        Assert.Equal(tabs[0].ToUpperInvariant(), b.Text[Carousel + "Selected/textField_tf"]);
        Assert.Equal(tabs[1].ToUpperInvariant(), b.Text[Carousel + "RightOne/textField_tf"]);
        Assert.Equal(tabs[2].ToUpperInvariant(), b.Text[Carousel + "RightTwo/textField_tf"]);
        Assert.Contains(Carousel + "LeftOne", b.Hide);
        Assert.Contains(Carousel + "LeftTwo", b.Hide);
        var radio = new RadioListView(GallerySamples.NewRadio());
        Assert.Contains("Menu_mc/Header_mc/TabHeader_mc", PipboyShell.Bind(PipBoyTab.Radio, [PipBoyTab.Radio], radio, null, null).Hide);
    }

    [Fact]
    public void Shell_centres_the_carousel_on_the_page_label_and_spaces_the_slots()
    {
        var view = new InventoryListView(GallerySamples.NewInventory());
        var b = PipboyShell.Bind(PipBoyTab.Inventory, [PipBoyTab.Inventory], view, null, new FakeMetrics());
        Assert.Equal(new SwfPlace(1, (100 + 130) / 2.0 - 50, 0), b.Place["Menu_mc/Header_mc/TabHeader_mc"]);
        var selectedWidth = view.Tabs[0].Length * 10.0;
        var rightWidth = view.Tabs[1].Length * 10.0;
        Assert.Equal(selectedWidth / 2 + rightWidth / 2 + 12.5, b.Place[Carousel + "RightOne"].Tx, 9);
        Assert.False(b.Place.ContainsKey(Carousel + "LeftOne"));
    }

    [Fact]
    public void Quests_page_shows_the_objectives_list_with_marks_and_hides_the_other_sub_pages()
    {
        var view = new QuestListView(GallerySamples.NewQuestLog());
        var b = PipboyDataArt.Quests(view);
        Assert.Contains("StatsTab_mc", b.Hide);
        Assert.Contains("WorkshopsTab_mc", b.Hide);
        Assert.Contains("QuestsTab_mc/VaultBoyHolder_mc", b.Hide);
        Assert.Contains("QuestsTab_mc/ObjectivesList_mc", b.Show);
        Assert.Equal("Sample quest with a finished step and an optional step.", b.Text["QuestsTab_mc/Description_tf"]);
        var rows = b.Lists["QuestsTab_mc/ObjectivesList_mc"];
        Assert.Equal(["[x] Objective 1", "[ ] Objective 2", "[ ] Objective 3 (optional)"], rows.Select(r => r.Text));
        Assert.Equal(3, b.Lists["QuestsTab_mc/QuestsList_mc"].Count);
        Assert.True(b.Lists["QuestsTab_mc/QuestsList_mc"][0].Selected);
    }

    [Fact]
    public void Statistics_page_lists_categories_and_the_selected_categorys_values()
    {
        var log = GallerySamples.NewQuestLog();
        log.SetPage(DataPage.Statistics);
        var b = PipboyDataArt.Statistics(new StatisticsListView(log));
        Assert.Contains("StatsTab_mc", b.Show);
        Assert.Contains("QuestsTab_mc", b.Hide);
        Assert.Equal(3, b.Lists["StatsTab_mc/CategoryList_mc"].Count);
        Assert.Equal(["Count 1  12", "Count 2  3.5"], b.Lists["StatsTab_mc/ValueList_mc"].Select(r => r.Text));
        Assert.Contains("StatsTab_mc/ValueList_mc/ScrollUp", b.Hide);
    }

    [Fact]
    public void Workshops_page_draws_the_list_and_leaves_the_card_to_the_drawn_panel()
    {
        var log = GallerySamples.NewQuestLog();
        log.SetPage(DataPage.Workshops);
        var b = PipboyDataArt.Workshops(new WorkshopListView(log));
        Assert.Contains("WorkshopsTab_mc", b.Show);
        Assert.Contains("WorkshopsTab_mc/ItemCard_mc", b.Hide);
        Assert.Equal(3, b.Lists["WorkshopsTab_mc/List_mc"].Count);
    }

    [Fact]
    public void Radio_page_shows_the_wave_only_while_a_station_plays()
    {
        var radio = GallerySamples.NewRadio();
        var view = new RadioListView(radio);
        var idle = PipboyDataArt.Radio(view);
        Assert.Contains("RadioWave_mc", idle.Hide);
        Assert.DoesNotContain("DeadWave_mc", idle.Hide);
        Assert.Equal(4, idle.Lists["List_mc"].Count);
        radio.Play(radio.Stations[0].Id);
        var playing = PipboyDataArt.Radio(view);
        Assert.Contains("RadioWave_mc", playing.Show);
        Assert.Contains("DeadWave_mc", playing.Hide);
    }

    [Fact]
    public void Radio_page_draws_the_now_playing_lines_as_one_wrapped_text_sprite_on_the_list()
    {
        var radio = GallerySamples.NewRadio();
        var view = new RadioListView(radio);
        radio.Play(radio.Stations[0].Id);
        var text = Assert.Single(PipboyDataArt.Radio(view).Sprites);
        Assert.Equal("List_mc", text.Parent);
        Assert.Equal(276, text.Y);
        Assert.True(text.Label!.Wrap);
        Assert.Equal(string.Join("\n", radio.NowPlayingLines), text.Label.Text);
    }

    [Fact]
    public void Inventory_page_draws_the_selected_item_on_the_card_top_to_bottom()
    {
        var item = new InventoryItem("a", "Item a", "Cat A", 2.5, 10, 3, Stats: [new ItemStat("Damage", 12.5)]);
        var b = PipboyInvArt.Page(new InventoryListView(new InventoryModel([item])));
        var cards = b.Sprites.Where(s => s.Template == ItemCardArt.Entry).ToList();
        Assert.Equal(3, cards.Count);
        Assert.Equal(3, b.Sprites.Count);
        Assert.All(b.Sprites, s => Assert.Equal("ItemCard_mc", s.Parent));
        Assert.All(b.Sprites, s => Assert.Equal(1.0, s.Scale));
        var ordered = cards.OrderBy(s => s.Y).ToList();
        Assert.Equal(["Damage", "wt", "val"], ordered.Select(s => s.Overrides![ItemCardArt.LabelField].Text).ToList());
        Assert.Equal(["12.5", "2.5", "10"], ordered.Select(s => s.Overrides![ItemCardArt.ValueField].Text).ToList());
    }

    [Fact]
    public void Inventory_page_card_draws_no_compare_text_while_comparing()
    {
        var worn = new InventoryItem("a", "Item a", "Weapon", 2, 10, 1, true, Equippable: true, Stats: [new ItemStat("Damage", 10)]);
        var other = new InventoryItem("b", "Item b", "Weapon", 3, 20, 1, Equippable: true, Stats: [new ItemStat("Damage", 12.5)]);
        var view = new InventoryListView(new InventoryModel([worn, other]));
        view.Inventory.Select("b");
        var texts = (SwfBindings b) => b.Sprites.SelectMany(s => s.Overrides!.Values).Select(set => set.Text).OfType<string>().ToList();
        Assert.True(view.IsComparing);
        Assert.DoesNotContain(texts(PipboyInvArt.Page(view)), text => text.Contains(" > ") || text.Contains(" vs "));
        view.Handle(MenuInputAction.Compare);
        Assert.False(view.IsComparing);
        Assert.Equal(["val", "wt", "Damage"], texts(PipboyInvArt.Page(view)).Where(text => text is "wt" or "val" or "Damage").ToList());
    }

    [Fact]
    public void Inventory_page_card_rates_each_stat_against_the_equipped_counterpart()
    {
        var worn = new InventoryItem("a", "Item a", "Weapon", 2, 10, 1, true, Equippable: true, Stats: [new ItemStat("Damage", 10)]);
        var other = new InventoryItem("b", "Item b", "Weapon", 3, 20, 1, Equippable: true, Stats: [new ItemStat("Damage", 12.5)]);
        var view = new InventoryListView(new InventoryModel([worn, other]));
        view.Inventory.Select("b");

        var frames = (SwfBindings b) => b.Sprites.OrderBy(s => s.Y)
            .Select(s => (s.Overrides![ItemCardArt.LabelField].Text, s.Overrides.GetValueOrDefault(ItemCardArt.ComparisonField)?.Frame)).ToList();

        Assert.Equal([("Damage", (int?)1), ("wt", 4), ("val", 1)], frames(PipboyInvArt.Page(view)));
        view.Handle(MenuInputAction.Compare);
        Assert.All(frames(PipboyInvArt.Page(view)), entry => Assert.Null(entry.Frame));
    }

    [Fact]
    public void Inventory_page_card_rates_a_weight_difference_below_one()
    {
        var worn = new InventoryItem("a", "Item a", "Weapon", 5.5, 10, 1, true, Equippable: true);
        var other = new InventoryItem("b", "Item b", "Weapon", 6, 10, 1, Equippable: true);
        var view = new InventoryListView(new InventoryModel([worn, other]));
        view.Inventory.Select("b");
        Assert.Equal(4, PipboyInvArt.Page(view).Sprites.Single(s => s.Overrides![ItemCardArt.LabelField].Text == "wt").Overrides![ItemCardArt.ComparisonField].Frame);
    }

    [Fact]
    public void Inventory_page_card_pairs_an_effect_with_its_duration_as_one_timed_entry()
    {
        var item = new InventoryItem("a", "Item a", "Aid", 1, 5, 1, Stats: [new ItemStat("Rads", 10), new ItemStat("Rads" + ItemStat.DurationSuffix, 30)]);
        var b = PipboyInvArt.Page(new InventoryListView(new InventoryModel([item])));

        var timed = Assert.Single(b.Sprites, s => s.Template == ItemCardArt.TimedEntry);
        Assert.Equal("Rads", timed.Overrides![ItemCardArt.LabelField].Text);
        Assert.Equal("10", timed.Overrides[ItemCardArt.ValueField].Text);
        Assert.Equal(3, b.Sprites.Count);
    }

    [Fact]
    public void Inventory_page_card_is_empty_without_a_selection()
    {
        Assert.Empty(PipboyInvArt.Page(new InventoryListView(new InventoryModel([]))).Sprites);
    }

    [Fact]
    public void Stats_special_list_is_windowed_to_the_art_rows_not_the_drawn_row_count()
    {
        var status = GallerySamples.NewStatus(new SamplePlayerStatus());
        status.SetSubTab(StatusSubTab.Special);
        var view = new StatusListView(status);
        view.SetViewRows(40);
        var b = PipboyDataArt.Stats(view);
        Assert.Equal(7, b.Lists["SPECIALTab_mc/List_mc"].Count);
        Assert.Contains("SPECIALTab_mc/List_mc", b.Show);
    }

    private static AssetResolver? OpenArchive() => Fo4Data.Assets();

    private static HashSet<string>? Paths(AssetResolver archive, string movie)
    {
        if (archive.Read(movie) is not { } bytes)
            return null;
        using var stage = SwfStage.Read(bytes);
        var paths = new HashSet<string>();
        void Walk(SwfNode n)
        {
            paths.Add(n.Path);
            foreach (var c in n.Children)
                Walk(c);
        }
        Walk(stage.Root);
        return paths;
    }

    [InterfaceArchiveFact]
    public void Every_shell_and_page_node_the_live_layer_needs_exists_in_the_real_movies()
    {
        using var archive = OpenArchive();
        if (archive is null)
            return;
        var shell = Paths(archive, PipboyArt.ShellMovie);
        Assert.NotNull(shell);
        Assert.Empty(PipboyShell.Required.Where(p => !shell!.Contains(p)));
        foreach (var tab in new[] { PipBoyTab.Stats, PipBoyTab.Inventory, PipBoyTab.Data, PipBoyTab.Radio })
            foreach (var sub in Enum.GetValues<StatusSubTab>())
                foreach (var data in Enum.GetValues<DataPage>())
                    if (PipboyPages.Plan(tab, sub, data) is { } plan)
                    {
                        var page = Paths(archive, plan.Movie);
                        Assert.NotNull(page);
                        Assert.Empty(plan.Required.Where(p => !page!.Contains(p)));
                    }
    }

    [InterfaceArchiveFact]
    public void Every_bound_path_of_the_live_page_builders_exists_in_the_real_movies()
    {
        using var archive = OpenArchive();
        if (archive is null)
            return;
        var log = GallerySamples.NewQuestLog();
        var radio = GallerySamples.NewRadio();
        radio.Play(radio.Stations[0].Id);
        var status = GallerySamples.NewStatus(new SamplePlayerStatus());
        var special = GallerySamples.NewStatus(new SamplePlayerStatus());
        special.SetSubTab(StatusSubTab.Special);
        log.SetPage(DataPage.Statistics);
        var stats = PipboyDataArt.Statistics(new StatisticsListView(log));
        log.SetPage(DataPage.Workshops);
        var workshops = PipboyDataArt.Workshops(new WorkshopListView(log));
        log.SetPage(DataPage.Quests);
        var cases = new (string Movie, SwfBindings B)[]
        {
            (PipboyArt.StatsMovie, PipboyDataArt.Stats(new StatusListView(status))),
            (PipboyArt.StatsMovie, PipboyDataArt.Stats(new StatusListView(special))),
            (PipboyInvArt.Movie, PipboyInvArt.Page(new InventoryListView(GallerySamples.NewInventory()))),
            (PipboyPages.DataMovie, PipboyDataArt.Quests(new QuestListView(log))),
            (PipboyPages.DataMovie, stats),
            (PipboyPages.DataMovie, workshops),
            (PipboyPages.RadioMovie, PipboyDataArt.Radio(new RadioListView(radio))),
        };
        foreach (var (movie, b) in cases)
        {
            var paths = Paths(archive, movie);
            Assert.NotNull(paths);
            var bound = b.Hide.Concat(b.Show).Concat(b.Text.Keys).Concat(b.FillX.Keys).Concat(b.Lists.Keys).Concat(b.Sprites.Select(s => s.Parent)).Distinct().ToList();
            var missing = bound.Where(p => !paths!.Contains(p)).ToList();
            Assert.True(missing.Count == 0, movie + ": " + string.Join(", ", missing));
        }
    }

    [Fact]
    public void The_condition_figure_movies_and_anchors_exist_in_the_real_archive()
    {
        using var archive = OpenArchive();
        if (archive is null)
            return;
        var body = Paths(archive, PipboyArt.ConditionBody(PipboyArt.ConditionBodyFlags));
        Assert.NotNull(body);
        Assert.Contains(PipboyArt.ConditionHeadAnchor, body!);
        Assert.NotNull(Paths(archive, PipboyArt.ConditionHead));
        Assert.Contains(PipboyArt.ConditionHost, Paths(archive, PipboyArt.StatsMovie)!);
    }

    [Fact]
    public void PrefsGarbageValueFallsBackPerChannel()
    {
        var c = PipboyPrefs.Parse("[Pipboy]\nfPipboyEffectColorR=abc\nfPipboyEffectColorG=NaN\nfPipboyEffectColorB=0.5\n");
        Assert.Equal(PipboyPrefs.Default.R, c.R);
        Assert.Equal(PipboyPrefs.Default.G, c.G);
        Assert.Equal(0.5, c.B);
    }

    [Fact]
    public void PrefsMissingSectionIgnoresOtherSections()
    {
        Assert.Equal(PipboyPrefs.Default, PipboyPrefs.Parse("[Interface]\nfPipboyEffectColorR=0.5\nfPipboyEffectColorG=0.5\n"));
    }

    [Fact]
    public void PrefsCrlfFileParses()
    {
        var c = PipboyPrefs.Parse("[General]\r\nx=1\r\n[Pipboy]\r\nfPipboyEffectColorR=0.25\r\nfPipboyEffectColorG=0.5\r\nfPipboyEffectColorB=0.75\r\n");
        Assert.Equal(new HudColor(0.25, 0.5, 0.75), c);
    }

    [Fact]
    public void HitRowMapsPointerToAbsoluteRow()
    {
        Assert.Equal(0, PipboyPages.HitRow(0, 20, 100, 90, 100, 9));
        Assert.Equal(1, PipboyPages.HitRow(0, 20, 100, 90, 115, 9));
        Assert.Equal(8, PipboyPages.HitRow(0, 20, 100, 90, 189.9, 9));
        Assert.Equal(6, PipboyPages.HitRow(5, 20, 100, 90, 115, 9));
        Assert.Equal(-1, PipboyPages.HitRow(0, 20, 100, 90, 99.9, 9));
        Assert.Equal(-1, PipboyPages.HitRow(0, 20, 100, 90, 190, 9));
        Assert.Equal(-1, PipboyPages.HitRow(0, 3, 100, 90, 150, 9));
        Assert.Equal(2, PipboyPages.HitRow(0, 3, 100, 90, 125, 9));
        Assert.Equal(-1, PipboyPages.HitRow(0, 0, 100, 90, 100, 9));
        Assert.Equal(-1, PipboyPages.HitRow(0, 20, 100, 0, 100, 9));
        Assert.Equal(-1, PipboyPages.HitRow(0, 20, 100, 90, 100, 0));
    }

    [Fact]
    public void PlansCarryListAnchorsAndContentTop()
    {
        foreach (var tab in new[] { PipBoyTab.Inventory, PipBoyTab.Radio })
        {
            var plan = PipboyPages.Plan(tab, StatusSubTab.Status, DataPage.Quests)!;
            Assert.True(plan.ArtList);
            Assert.Equal("List_mc", plan.ListAnchor);
            Assert.Contains(plan.ListAnchor, plan.Required);
        }
        Assert.Null(PipboyPages.Plan(PipBoyTab.Stats, StatusSubTab.Status, DataPage.Quests)!.ListAnchor);
        Assert.Equal("SPECIALTab_mc/List_mc", PipboyPages.Plan(PipBoyTab.Stats, StatusSubTab.Special, DataPage.Quests)!.ListAnchor);
        Assert.Equal("QuestsTab_mc/QuestsList_mc", PipboyPages.Plan(PipBoyTab.Data, StatusSubTab.Status, DataPage.Quests)!.ListAnchor);
        Assert.Equal(PipboyPages.RadioContentTop, PipboyPages.Plan(PipBoyTab.Radio, StatusSubTab.Status, DataPage.Quests)!.ContentTop);
        Assert.Equal(PipboyPages.ContentTop, PipboyPages.Plan(PipBoyTab.Inventory, StatusSubTab.Status, DataPage.Quests)!.ContentTop);
    }

    [Fact]
    public void ContentRectSitsBelowRadioWave()
    {
        var radio = PipboyPages.Content(PipboyPages.Plan(PipBoyTab.Radio, StatusSubTab.Status, DataPage.Quests));
        var inv = PipboyPages.Content(PipboyPages.Plan(PipBoyTab.Inventory, StatusSubTab.Status, DataPage.Quests));
        Assert.Equal(PipboyPages.RadioContentTop, radio.Y);
        Assert.Equal(PipboyPages.ContentBottom, radio.Y + radio.Height);
        Assert.Equal(PipboyPages.ContentTop, inv.Y);
        Assert.Equal(PipboyPages.ContentBottom, inv.Y + inv.Height);
        Assert.Equal(PipboyPages.ContentTop, PipboyPages.Content(null).Y);
    }

    [Fact]
    public void PagePathsAndSlotPathsAreDistinctAndRooted()
    {
        var paths = new[] { PipBoyTab.Stats, PipBoyTab.Inventory, PipBoyTab.Data, PipBoyTab.Map, PipBoyTab.Radio }.Select(PipboyShell.PagePath).ToList();
        Assert.Equal(5, paths.Distinct().Count());
        Assert.All(paths, path => Assert.StartsWith("Menu_mc/Header_mc/PageHeader_mc/", path));
        Assert.EndsWith("STAT_tf", paths[0]);
        var slots = PipboyShell.Slots.Select(slot => PipboyShell.SlotPath(slot.Slot)).ToList();
        Assert.Equal(PipboyShell.Slots.Length, slots.Distinct().Count());
        Assert.All(slots, path => Assert.EndsWith("/textField_tf", path));
        Assert.Contains(PipboyShell.Slots, slot => slot.Offset == 0);
    }

    [Fact]
    public void PersistentWindowKeepsItsFirstRowWhenAVisibleRowIsSelected()
    {
        var items = Enumerable.Range(0, 20).Select(i => new InventoryItem($"i{i:00}", $"Item i{i:00}", "Cat A", 1, 10, 1, false)).ToArray();
        var view = new InventoryListView(new InventoryModel(items));
        var scroll = new SwfScroll();
        view.Select(15);
        var first = SwfScroll.Window(scroll, "List_mc", PipboyDataArt.Rows(view)).First;
        Assert.Equal(7, first);
        foreach (var visible in new[] { 10, 7, 15, 12 })
        {
            view.Select(visible);
            PipboyInvArt.Page(view, scroll);
            Assert.Equal(first, scroll.First("List_mc"));
        }
        view.Select(5);
        PipboyInvArt.Page(view, scroll);
        Assert.Equal(5, scroll.First("List_mc"));
        view.Select(15);
        view.Select(10);
        Assert.Equal(2, SwfBindings.Window(PipboyDataArt.Rows(view)).First);
    }

    private static InventoryListView TwentyItems() =>
        new(new InventoryModel(Enumerable.Range(0, 20).Select(i => new InventoryItem($"i{i:00}", $"Item i{i:00}", "Cat A", 1, 10, 1, false)).ToArray()));

    [Fact]
    public void WheelMovesTheFirstRowOneRowPerNotchAndClamps()
    {
        var scroll = new SwfScroll();
        Assert.Equal(1, scroll.Wheel("List_mc", 20, 1));
        Assert.Equal(2, scroll.Wheel("List_mc", 20, 1));
        Assert.Equal(1, scroll.Wheel("List_mc", 20, -1));
        Assert.Equal(0, scroll.Wheel("List_mc", 20, -1));
        Assert.Equal(0, scroll.Wheel("List_mc", 20, -1));
        for (var i = 0; i < 30; i++)
            scroll.Wheel("List_mc", 20, 1);
        Assert.Equal(11, scroll.First("List_mc"));
        Assert.Equal(0, scroll.Wheel("Short", 5, 1));
        Assert.Equal(0, scroll.Wheel("Empty", 0, 1));
        Assert.Equal(0, scroll.First("Short"));
    }

    [Fact]
    public void WheelClampsTheSelectionIntoTheWindowOnly()
    {
        Assert.Equal(3, PipboyPages.ClampSelection(3, 1, 20, 9));
        Assert.Equal(1, PipboyPages.ClampSelection(0, 1, 20, 9));
        Assert.Equal(9, PipboyPages.ClampSelection(15, 1, 20, 9));
        Assert.Equal(19, PipboyPages.ClampSelection(19, 11, 20, 9));
        Assert.Equal(2, PipboyPages.ClampSelection(2, 0, 3, 9));
        Assert.Equal(-1, PipboyPages.ClampSelection(-1, 4, 20, 9));
        Assert.Equal(0, PipboyPages.ClampSelection(0, 0, 0, 9));
    }

    [Fact]
    public void WheelKeepsTheWindowAndTheHitTestOnTheSameFirstRow()
    {
        var view = TwentyItems();
        var scroll = new SwfScroll();
        PipboyInvArt.Page(view, scroll);
        for (var notch = 1; notch <= 4; notch++)
        {
            var first = scroll.Wheel("List_mc", view.RowCount, 1);
            var keep = PipboyPages.ClampSelection(view.SelectedIndex, first, view.RowCount, SwfBindings.ListRows);
            if (keep != view.SelectedIndex)
                view.Select(keep);
            var window = PipboyInvArt.Page(view, scroll);
            Assert.Equal(notch, scroll.First("List_mc"));
            Assert.Equal(notch, view.SelectedIndex);
            Assert.Equal("Item i" + notch.ToString("00"), window.Lists["List_mc"][0].Text.Split("  ")[0]);
            Assert.Equal(notch, PipboyPages.HitRow(scroll.First("List_mc"), view.RowCount, 100, 90, 100, SwfBindings.ListRows));
        }
        view.Select(8);
        PipboyInvArt.Page(view, scroll);
        scroll.Wheel("List_mc", view.RowCount, 1);
        Assert.Equal(8, PipboyPages.ClampSelection(view.SelectedIndex, 5, view.RowCount, SwfBindings.ListRows));
        Assert.Equal(8, view.SelectedIndex);
        var shown = PipboyInvArt.Page(view, scroll);
        Assert.Equal(5, scroll.First("List_mc"));
        Assert.True(shown.Lists["List_mc"].Any(row => row.Selected));
    }

    [Fact]
    public void WheelWithoutTheSelectionClampIsPulledBackByTheWindow()
    {
        var view = TwentyItems();
        var scroll = new SwfScroll();
        PipboyInvArt.Page(view, scroll);
        scroll.Wheel("List_mc", view.RowCount, 1);
        PipboyInvArt.Page(view, scroll);
        Assert.Equal(0, scroll.First("List_mc"));
    }

    [Fact]
    public void StarCellsSitLeftOfTheListRowByRow()
    {
        var (x, y, w, h) = PipboyPages.StarRect(100, 50, 90, 9, 0);
        Assert.Equal((90.0, 50.0, 10.0, 10.0), (x, y, w, h));
        var third = PipboyPages.StarRect(100, 50, 90, 9, 2);
        Assert.Equal((90.0, 70.0), (third.X, third.Y));
        var rows = Enumerable.Range(0, 9).Select(slot => PipboyPages.StarRect(100, 50, 90, 9, slot)).ToList();
        Assert.Equal(9, rows.Select(r => r.Y).Distinct().Count());
        Assert.All(rows, r => Assert.True(r.X + r.Width <= 100));
        for (var slot = 0; slot < 9; slot++)
            Assert.Equal(slot, PipboyPages.HitRow(0, 20, 50, 90, rows[slot].Y + rows[slot].Height / 2, 9));
    }

    [Fact]
    public void StarsFollowTheListTypeNotTheSelection()
    {
        var view = TwentyItems();
        Assert.IsAssignableFrom<IFavouriteListView>(view);
        Assert.Contains(MenuInputAction.Favourite, view.Hints.Select(h => h.Action));
        view.Select(-1);
        Assert.IsAssignableFrom<IFavouriteListView>(view);
        Assert.IsAssignableFrom<IFavouriteListView>(new QuestListView(GallerySamples.NewQuestLog()));
        Assert.IsNotAssignableFrom<IFavouriteListView>(new RadioListView(GallerySamples.NewRadio()));
        Assert.IsNotAssignableFrom<IFavouriteListView>(new StatusListView(GallerySamples.NewStatus(new SamplePlayerStatus())));
    }

    [Fact]
    public void WheelOnlyAppliesToListsLongerThanTheWindow()
    {
        Assert.False(PipboyPages.CanScroll(0, 9));
        Assert.False(PipboyPages.CanScroll(9, 9));
        Assert.True(PipboyPages.CanScroll(10, 9));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;


[Collection("PlayerProgression")]
public class BrowseProgressionTests : IDisposable
{
    public BrowseProgressionTests()
    {
        PlayerExperience.Current.Clear();
        PlayerPerks.Current.Clear();
    }

    public void Dispose()
    {
        PlayerExperience.Current.Clear();
        PlayerPerks.Current.Clear();
    }

    private static IReadOnlyList<SpecialEntry> Sheet(params double[] values) =>
        PlayerSpecialRows.Ids.Select((id, i) => new SpecialEntry(id, id, values[i])).ToArray();

    private sealed class Source(IReadOnlyList<SpecialEntry> special, IReadOnlyList<OwnedPerk>? perks = null, Func<string, PerkSlot?>? slot = null) : IBrowseProgressionSource
    {
        public IReadOnlyList<SpecialEntry> Special() => special;
        public IReadOnlyList<OwnedPerk> Perks() => perks ?? Array.Empty<OwnedPerk>();
        public PerkSlot? Slot(string perkId) => slot?.Invoke(perkId);
    }

    [Fact]
    public void Source_supplies_owned_perk_details()
    {
        var source = new Source(Sheet(5, 5, 5, 5, 5, 5, 5),
            new[] { new OwnedPerk("perk", "Perk", 1, new[] { "First rank" }) });
        using var progression = new BrowseProgression(source);
        var perk = Assert.Single(progression.Snapshot.Chart.Entries.Where(e => e.Kind == PerkChartKind.Perk));
        Assert.Equal("Perk", perk.Name);
    }

    [Fact]
    public void Owned_perks_carry_the_grid_slot_the_source_reads_so_the_art_can_place_the_chart()
    {
        var perks = new[] { new OwnedPerk("perk", "Perk", 2, new[] { "One", "Two" }), new OwnedPerk("loose", "Loose", 1, new[] { "Only" }) };
        var slotted = new Source(Sheet(5, 5, 5, 5, 5, 5, 5), perks, id => id == "perk" ? new PerkSlot(3, 4) : null);
        using var progression = new BrowseProgression(slotted);
        var entries = progression.Snapshot.Chart.Entries;
        var placed = entries.Single(e => e.Id == "perk");
        var loose = entries.Single(e => e.Id == "loose");

        Assert.Equal(3, placed.Column);
        Assert.Equal((3, 4), placed.Ranks[0].RequiredAttribute);
        Assert.Null(placed.Ranks[1].RequiredAttribute);
        Assert.Equal(new LevelUpCell(4, 3), LevelUpArt.CellOf(placed));
        Assert.Null(loose.Column);
        Assert.False(LevelUpArt.CanPlace(entries));
        Assert.True(LevelUpArt.CanPlace(entries.Where(e => e.Id != "loose").ToList()));
    }

    [Fact]
    public void A_source_with_no_slot_reader_leaves_owned_perks_unplaced()
    {
        using var progression = new BrowseProgression(new Source(Sheet(5, 5, 5, 5, 5, 5, 5), new[] { new OwnedPerk("perk", "Perk", 1, new[] { "One" }) }));

        Assert.Null(progression.Snapshot.Chart.Entries.Single(e => e.Id == "perk").Column);
    }

    [Fact]
    public void Unspent_perk_points_are_level_minus_one_minus_attribute_spend()
    {
        Assert.Equal(0, ProgressionCurve.UnspentPerkPoints(1, new[] { 0, 0, 0, 0, 0, 0, 0 }));
        Assert.Equal(4, ProgressionCurve.UnspentPerkPoints(6, new[] { 1, 0, 0, 0, 0, 0, 0 }));
    }

    [Fact]
    public void Level_follows_experience_and_grants_spendable_perk_points()
    {
        using var progression = new BrowseProgression();
        PlayerExperience.Current.Add(50_000);

        Assert.Equal(35, PlayerExperience.Current.Level);
        Assert.Equal(35, progression.Snapshot.Level);
        Assert.Equal(34, progression.Snapshot.PerkPoints);
        Assert.True(progression.Snapshot.Chart.Entries.Any(e => e.Kind == PerkChartKind.Attribute && e.Available));
        Assert.True(progression.Snapshot.IsValid);
        Assert.Equal(7, progression.Snapshot.Chart.Entries.Count(e => e.Kind == PerkChartKind.Attribute));
        Assert.True(progression.Snapshot.Chart.Revision > 0);
    }

    [Fact]
    public void Attributes_come_from_the_stored_sheet_else_default_to_five()
    {
        using var stored = new BrowseProgression(new Source(Sheet(1, 2, 3, 4, 5, 6, 10)));
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 10 }, stored.Snapshot.Chart.Attributes);
        using var partial = new BrowseProgression(new Source(Sheet(1, 2, 3, 4, 5, 6, 7).Take(3).ToArray()));
        Assert.All(partial.Snapshot.Chart.Attributes, a => Assert.Equal(5, a));
    }

    [Fact]
    public void Dispose_stops_listening_to_experience()
    {
        var progression = new BrowseProgression();
        int raised = 0;
        progression.Changed += () => raised++;
        progression.Dispose();
        PlayerExperience.Current.Add(1);
        PlayerPerks.Current.Add("01000800");
        Assert.Equal(0, raised);
    }

    [Fact]
    public void Owned_perks_refresh_the_browse_chart()
    {
        PlayerPerks.Current.Clear();
        using var progression = new BrowseProgression();
        Assert.Empty(progression.Snapshot.Chart.Entries.Where(e => e.Kind == PerkChartKind.Perk));
        PlayerPerks.Current.Add("01000800");
        Assert.Single(progression.Snapshot.Chart.Entries.Where(e => e.Kind == PerkChartKind.Perk));
    }

    [Fact]
    public void TryChoose_spends_attribute_points_when_the_player_has_levels()
    {
        using var progression = new BrowseProgression();
        Assert.Equal(ChooseResult.NoPoints, progression.TryChoose("attr0", 6));
        PlayerExperience.Current.Add(50_000);
        Assert.Equal(34, progression.Snapshot.PerkPoints);
        Assert.Equal(ChooseResult.Ok, progression.TryChoose("attr0", 6));
        Assert.Equal(6, progression.Snapshot.Chart.Attributes[0]);
        Assert.Equal(33, progression.Snapshot.PerkPoints);
    }

    [Fact]
    public void Spent_points_survive_a_save_round_trip_and_are_not_regranted()
    {
        PlayerExperience.Current.Add(50_000);
        using (var first = new BrowseProgression())
        {
            var points = first.Snapshot.PerkPoints;
            Assert.Equal(ChooseResult.Ok, first.TryChoose("attr0", 6));
            Assert.Equal(points - 1, first.Snapshot.PerkPoints);
        }
        var saved = PlayerExperience.Current.Sections();
        PlayerExperience.Current.Clear();
        PlayerExperience.Current.Apply(saved);
        using var reloaded = new BrowseProgression();
        Assert.Equal(6, reloaded.Snapshot.Chart.Attributes[0]);
        Assert.Equal(PlayerExperience.Current.Level - 2, reloaded.Snapshot.PerkPoints);
    }

    [Fact]
    public void Applying_a_save_with_the_same_total_but_new_spends_refreshes_a_live_chart()
    {
        PlayerExperience.Current.Add(50_000);
        using var progression = new BrowseProgression(new Source(Sheet(5, 5, 5, 5, 5, 5, 5)));
        Assert.Equal(5, progression.Snapshot.Chart.Attributes[0]);
        var save = System.Text.Encoding.UTF8.GetBytes("{\"total\":50000,\"spent\":[2,0,0,0,0,0,1]}");
        PlayerExperience.Current.Apply(new Dictionary<string, byte[]> { [PlayerExperience.SectionName] = save });
        Assert.Equal(7, progression.Snapshot.Chart.Attributes[0]);
        Assert.Equal(6, progression.Snapshot.Chart.Attributes[6]);
        Assert.Equal(31, progression.Snapshot.PerkPoints);
    }

    [Fact]
    public void Pipboy_sheet_and_level_up_chart_agree_after_a_reload_without_double_counting()
    {
        PlayerExperience.Current.Add(50_000);
        var stored = Sheet(5, 5, 5, 5, 5, 5, 5);
        using (var first = new BrowseProgression(new Source(stored)))
        {
            Assert.Equal(ChooseResult.Ok, first.TryChoose("attr0", 6));
            Assert.Equal(ChooseResult.Ok, first.TryChoose("attr6", 6));
        }
        var saved = PlayerExperience.Current.Sections();
        PlayerExperience.Current.Clear();
        PlayerExperience.Current.Apply(saved);
        using var reloaded = new BrowseProgression(new Source(stored));
        var shown = PlayerSpecialRows.WithSpent(stored, PlayerExperience.Current.Spent);
        Assert.Equal(new[] { 6, 5, 5, 5, 5, 5, 6 }, shown.Select(r => (int)r.Value));
        Assert.Equal(shown.Select(r => (int)r.Value), reloaded.Snapshot.Chart.Attributes);
        Assert.Equal(5, (int)stored[0].Value);
    }

    [Fact]
    public void WithSpent_caps_at_ten_and_leaves_an_incomplete_sheet_alone()
    {
        var spent = new[] { 9, 0, 0, 0, 0, 0, 0 };
        Assert.Equal(10, PlayerSpecialRows.WithSpent(Sheet(5, 5, 5, 5, 5, 5, 5), spent)[0].Value);
        var partial = Sheet(5, 5, 5, 5, 5, 5, 5).Take(3).ToArray();
        Assert.Same(partial, PlayerSpecialRows.WithSpent(partial, spent));
    }

    [Fact]
    public void Effective_adds_spent_to_the_named_special_and_passes_other_ids_through()
    {
        var spent = new[] { 1, 0, 0, 2, 0, 3, 0 };
        Assert.Equal(8, PlayerSpecialRows.Effective("Agility", 5, spent));
        Assert.Equal(7, PlayerSpecialRows.Effective("Charisma", 5, spent));
        Assert.Equal(5, PlayerSpecialRows.Effective("Perception", 5, spent));
        Assert.Equal(10, PlayerSpecialRows.Effective("Agility", 9, spent));
        Assert.Equal(42, PlayerSpecialRows.Effective("Health", 42, spent));
        Assert.Equal(5, PlayerSpecialRows.Effective("Agility", 5, new[] { 3 }));
    }

    [Fact]
    public void Spent_is_clamped_on_load_and_a_missing_section_clears_it()
    {
        var bad = System.Text.Encoding.UTF8.GetBytes("{\"total\":10,\"spent\":[999,-4,1]}");
        PlayerExperience.Current.Apply(new Dictionary<string, byte[]> { [PlayerExperience.SectionName] = bad });
        Assert.Equal(new[] { 255, 0, 1, 0, 0, 0, 0 }, PlayerExperience.Current.Spent);
        PlayerExperience.Current.Apply(new Dictionary<string, byte[]>());
        Assert.All(PlayerExperience.Current.Spent, v => Assert.Equal(0, v));
    }
}
}

namespace OpenCw.Ui.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Gallery;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Tests;
using Xunit;

public class PipBoyMapFeatureTests
{
    [Theory]
    [InlineData(@"Landscape\Roads\RoadStr01.nif", false, MapFeatureKind.Road)]
    [InlineData("meshes/landscape/sidewalks/SidewalkCurb01.nif", false, MapFeatureKind.Road)]
    [InlineData(@"\Landscape\RRTracks\Track01.nif", true, MapFeatureKind.Road)]
    [InlineData(@"Architecture\Buildings\House01.nif", true, MapFeatureKind.Object)]
    [InlineData(@"Architecture\Buildings\House01.nif", false, null)]
    [InlineData(@"Landscape\Trees\TreeElm01.nif", true, null)]
    [InlineData(@"Landscape\Rocks\RockCliff01.nif", true, null)]
    [InlineData("", true, null)]
    [InlineData(null, true, null)]
    public void Roads_are_known_by_their_model_folder_and_large_objects_by_having_a_distant_model(string? model, bool distant, MapFeatureKind? kind)
    {
        Assert.Equal(kind, MapFeatures.Kind(model, distant));
    }

    [Fact]
    public void A_placed_box_lands_on_the_map_where_a_marker_at_the_same_spot_does()
    {
        var records = new FakeRecordReader();
        var world = records.Add("world", "WRLD");
        world.Scalars[WorldMapFeed.NwCellXPath] = "-2";
        world.Scalars[WorldMapFeed.NwCellYPath] = "2";
        world.Scalars[WorldMapFeed.SeCellXPath] = "2";
        world.Scalars[WorldMapFeed.SeCellYPath] = "-2";
        var spot = records.Add("spot", "REFR");
        spot.Scalars[WorldMapFeed.PositionXPath] = "1000";
        spot.Scalars[WorldMapFeed.PositionYPath] = "3000";
        world.MapMarkers.Add("spot");
        var marker = WorldMapFeed.Read(records, "world")!.Markers.Single();
        var corners = MapFeatures.Corners(1000, 3000, (1, 0), (0, 1), -50, -20, 50, 20);
        Assert.Equal((marker.X, marker.Y), (corners.Average(corner => corner.X), corners.Average(corner => corner.Y)));
        Assert.Equal([(950d, -2980d), (1050d, -2980d), (1050d, -3020d), (950d, -3020d)], corners);
    }

    [Fact]
    public void A_turned_and_scaled_box_keeps_its_long_side_along_the_turned_axis()
    {
        var corners = MapFeatures.Corners(0, 0, (0, -2), (2, 0), 0, -10, 100, 10);
        Assert.Equal([(-20d, 0d), (-20d, 200d), (20d, 200d), (20d, 0d)], corners);
    }
}

public class PipBoyMapTests
{
    [Fact]
    public void Every_pip_boy_that_opens_lists_the_five_pages_in_game_order_and_shows_the_map_label()
    {
        var game = new[] { PipBoyTab.Stats, PipBoyTab.Inventory, PipBoyTab.Data, PipBoyTab.Map, PipBoyTab.Radio };
        var tabs = PipBoyTabPlan.Tabs(false, true, true, true, false, true);
        Assert.Equal(game, tabs);
        Assert.Equal(game, PipBoyTabPlan.Header(tabs.Reverse()));
        Assert.Equal([PipBoyTab.Inventory, PipBoyTab.Map], PipBoyTabPlan.Tabs(false, true, false));
        Assert.Empty(PipBoyTabPlan.Tabs(false, false, false));
        var b = PipboyShell.Bind(PipBoyTab.Stats, tabs, null, new SamplePlayerStatus(), null);
        Assert.All(game, tab => Assert.DoesNotContain(PipboyShell.PagePath(tab), b.Hide));
        Assert.Contains(PipboyShell.PagePath(PipBoyTab.Map), PipboyShell.Bind(PipBoyTab.Stats, [PipBoyTab.Stats], null, new SamplePlayerStatus(), null).Hide);
    }

    [Fact]
    public void A_map_flow_with_no_sources_reports_the_world_map_as_unavailable()
    {
        var flow = new MapTravelFlow(null);
        flow.SetSources(null, null);
        Assert.Equal(MapView.World, flow.View);
        Assert.False(flow.SourceAvailable);
        Assert.Equal("WORLD MAP UNAVAILABLE", flow.UnavailableText);
    }

    [Fact]
    public void Terrain_raster_puts_the_north_west_sample_first_and_maps_world_points_onto_its_texels()
    {
        var bounds = new MapBounds(-512, -256, 256, 512);
        var grid = MapTerrain.Rasterise(bounds, 128, (i, j) => i + 1000f * j);
        Assert.Equal((7, 7), (grid.Width, grid.Height));
        Assert.Equal(-4 + 2000f, grid.Heights[0]);
        Assert.Equal(2 + 2000f, grid.Heights[6]);
        Assert.Equal(-4 - 4000f, grid.Heights[6 * 7]);
        Assert.Equal((-4 - 4000f, 2 + 2000f), (grid.Low, grid.High));
        Assert.Equal(new MapBounds(-576, -320, 320, 576), grid.Rect);
        Assert.Equal(0, grid.Texel(-512, -256).X, 9);
        Assert.Equal(0, grid.Texel(-512, -256).Y, 9);
        Assert.Equal(6, grid.Texel(256, 512).X, 9);
        Assert.Equal(6, grid.Texel(256, 512).Y, 9);
        var (x, y) = grid.Texel(128, -128);
        Assert.Equal(1 + 1000f, grid.Heights[(int)Math.Round(y) * 7 + (int)Math.Round(x)]);
    }

    [Fact]
    public void Terrain_raster_halves_its_detail_until_the_longest_side_fits_one_texture()
    {
        var grid = MapTerrain.Rasterise(new MapBounds(0, 0, 128d * 5000, 128d * 100), 128, (i, j) => i);
        Assert.Equal((1251, 26), (grid.Width, grid.Height));
        Assert.Equal(4f, grid.Heights[1]);
        Assert.Equal(4 * 128d, grid.Rect.Width / grid.Width);
        Assert.Throws<ArgumentOutOfRangeException>(() => MapTerrain.Rasterise(new MapBounds(0, 0, 1, 1), 0, (_, _) => 0));
    }

    [Fact]
    public void The_player_arrow_keeps_its_place_and_heading_on_the_world_map()
    {
        var data = new WorldMapData(new MapBounds(-40960, -40960, 40960, 40960), [new OpenCommonwealth.Services.Ui.PipBoy.MapMarker("near", "Near", "location", 1000, 2000), new OpenCommonwealth.Services.Ui.PipBoy.MapMarker("far", "Far", "location", 30000, 30000)]);
        var world = data.NewModel();
        world.SetPlayer(1200, 1800, 0.5);
        Assert.Equal(1200d, world.PlayerX);
        Assert.Equal(1800d, world.PlayerY);
        Assert.Equal(0.5, world.PlayerHeading);
    }

    [Fact]
    public void The_map_page_plan_fills_the_map_window_of_its_movie_and_registers_both_frames_of_every_marker_symbol()
    {
        var plan = PipboyPages.Plan(PipBoyTab.Map, StatusSubTab.Status, DataPage.Quests)!;
        Assert.Equal(PipboyMapArt.Movie, plan.Movie);
        Assert.False(plan.ArtList);
        Assert.Equal((PipboyMapArt.MaskX, PipboyMapArt.MaskY, PipboyMapArt.MaskWidth, PipboyMapArt.MaskHeight), PipboyPages.Content(plan));
        Assert.True(PipboyPages.Usable(plan, _ => true));
        Assert.False(PipboyPages.Usable(plan, path => path != PipboyMapArt.Markers));
        var templates = PipboyMapArt.Templates().ToList();
        Assert.Equal(PipboyMapArt.Symbols.Count * 2 + 2, templates.Count);
        Assert.Equal(templates.Count, templates.Select(t => t.Name).Distinct().Count());
        Assert.Equal(81, PipboyMapArt.Symbols.Count);
        Assert.Equal("VaultMarker0", PipboyMapArt.Template(15, true));
        Assert.Equal("VaultMarker1", PipboyMapArt.Template(15, false));
        Assert.Contains(templates, t => t.Name == "VaultMarker1" && t.Symbol == "VaultMarker" && t.Frame == 1);
    }

    [Fact]
    public void A_marker_type_outside_the_symbol_table_draws_the_neutral_point_of_interest_symbol()
    {
        Assert.Contains(PipboyMapArt.UnknownSymbol, PipboyMapArt.Symbols);
        Assert.Equal("CaveMarker0", PipboyMapArt.Template(0, true));
        Assert.Equal("PackMarker1", PipboyMapArt.Template(80, false));
        Assert.Equal("POIMarker0", PipboyMapArt.Template(81, true));
        Assert.Equal("POIMarker0", PipboyMapArt.Template(200, true));
        Assert.Equal("POIMarker1", PipboyMapArt.Template(WorldMapFeed.UnknownIcon, false));
    }

    private static FakeRecordReader World(string worldFlags = "0")
    {
        var records = new FakeRecordReader();
        var world = records.Add("world", "WRLD");
        world.Scalars[WorldMapFeed.NwCellXPath] = "-2";
        world.Scalars[WorldMapFeed.NwCellYPath] = "3";
        world.Scalars[WorldMapFeed.SeCellXPath] = "1";
        world.Scalars[WorldMapFeed.SeCellYPath] = "-1";
        world.Scalars[WorldMapFeed.WorldFlagsPath] = worldFlags;
        void Marker(string id, string? editorId, string? name, string? x, string? y, string? flags, string? icon)
        {
            var record = records.Add(id, "REFR", editorId, name);
            if (x is not null) record.Scalars[WorldMapFeed.PositionXPath] = x;
            if (y is not null) record.Scalars[WorldMapFeed.PositionYPath] = y;
            if (flags is not null) record.Scalars[WorldMapFeed.MarkerFlagsPath] = flags;
            if (icon is not null) record.Scalars[WorldMapFeed.MarkerIconPath] = icon;
            world.MapMarkers.Add(id);
        }
        Marker("both", "VaultMarkerRef", "Vault 111", "100", "200.5", "3", "15");
        Marker("seen", null, "Old Farm", "-4000", "8000", "1", "99");
        Marker("travel", "HiddenRef", null, "500", "600", "6", null);
        Marker("bare", null, null, "0", "0", null, "26");
        Marker("lost", null, "No place", null, "5", "3", "1");
        return records;
    }

    [Fact]
    public void World_map_read_takes_bounds_from_the_corner_cells_flips_north_up_and_keeps_each_record_flag_apart()
    {
        var data = WorldMapFeed.Read(World(), "world")!;
        Assert.Equal(new MapBounds(-2 * 4096, -4 * 4096, 2 * 4096, 4096), data.Bounds);
        Assert.Equal(["both", "seen", "travel", "bare"], data.Markers.Select(m => m.Id));
        Assert.Equal(["Vault 111", "Old Farm", "HiddenRef", WorldMapFeed.UnnamedMarker], data.Markers.Select(m => m.Name));
        Assert.Equal([(100, -200.5), (-4000, -8000), (500, -600), (0, 0)], data.Markers.Select(m => (m.X, m.Y)));
        Assert.Equal([15, 99, WorldMapFeed.UnknownIcon, 26], data.Markers.Select(m => m.Icon));
        Assert.Equal([true, true, false, false], data.Markers.Select(m => m.Visible));
        Assert.Equal([true, false, true, false], data.Markers.Select(m => m.CanFastTravel));
        Assert.Equal([false, false, true, false], data.Markers.Select(m => m.ShowAllHidden));
        Assert.All(data.Markers, m => Assert.False(m.Discovered));
        Assert.All(data.Markers, m => Assert.Equal(WorldMapFeed.MarkerType, m.Type));

        Assert.Equal([true, false, true, false], data.Markers.Select(m => m.CanTravelTo));
        var closed = WorldMapFeed.Read(World("2"), "world")!.Markers;
        Assert.All(closed, m => Assert.False(m.CanFastTravel));
        Assert.Equal([true, false, true, false], closed.Select(m => m.CanTravelTo));
        Assert.Equal([true, false, true, false], WorldMapFeed.Read(World("1"), "world")!.Markers.Select(m => m.CanFastTravel));
        Assert.Null(WorldMapFeed.Read(World(), "elsewhere"));
        var flat = World();
        flat.Records["world"].Scalars[WorldMapFeed.SeCellXPath] = "-3";
        Assert.Null(WorldMapFeed.Read(flat, "world"));
    }

    [Fact]
    public void A_marker_the_record_shows_is_drawn_undiscovered_and_refuses_travel_until_something_discovers_it()
    {
        var data = WorldMapFeed.Read(World(), "world")!;
        var map = data.NewModel();
        map.SetViewport(data.Bounds.Width / 100, data.Bounds.Height / 100);
        Assert.Equal(["both", "seen"], map.VisibleMarkers.Select(m => m.Id));
        Assert.Equal(["VaultMarker1", "POIMarker1"], PipboyMapArt.Page(map, MapView.World, 0, 0, 1).Sprites.Select(s => s.Template));
        Assert.False(map.SelectMarker("travel", false));
        Assert.True(map.SelectMarker("both", false));
        Assert.Null(map.RequestFastTravel());
        var both = map.Marker("both")!;
        Assert.True(both.CanFastTravel);
        Assert.False(new MapTravelRules(true).CanFastTravel(both).Allowed);
        Assert.Equal(MapGlyph.LocationUndiscovered, MapGlyphs.Of(both));
        Assert.Equal(["both"], map.Search(["vault"]).Select(h => h.Key));
        Assert.Equal(["both", "seen"], map.Search([]).Select(h => h.Key));

        var added = WorldMapFeed.Flagged(map.Marker("travel")!, true, true, true);
        Assert.True(added.OnMap);
        Assert.True(added.CanFastTravel);
        Assert.False(added.Discovered);
        Assert.True(added.ShowAllHidden);
        Assert.False(WorldMapFeed.Flagged(both, true, true, false).CanFastTravel);
        Assert.False(WorldMapFeed.Flagged(both, false, true, true).OnMap);

        var found = both with { Discovered = true };
        Assert.True(new MapTravelRules(true).CanFastTravel(found).Allowed);
        Assert.Equal("VaultMarker0", PipboyMapArt.Template(found.Icon, found.Discovered));
        Assert.True((found with { Visible = false }).OnMap);
    }

    [Fact]
    public void Player_heading_is_zero_facing_north_and_turns_clockwise_and_a_vertical_look_keeps_the_last_heading()
    {
        Assert.Equal(0, MapCamera.Heading(0, -1, 2), 9);
        Assert.Equal(Math.PI / 2, MapCamera.Heading(1, 0, 2), 9);
        Assert.Equal(Math.PI, Math.Abs(MapCamera.Heading(0, 1, 2)), 9);
        Assert.Equal(-Math.PI / 2, MapCamera.Heading(-1, 0, 2), 9);
        Assert.Equal(Math.PI / 4, MapCamera.Heading(0.01, -0.01, 2), 9);
        Assert.Equal(2, MapCamera.Heading(0, 0, 2));
        Assert.Equal(2, MapCamera.Heading(1e-5, -1e-5, 2));
        Assert.Equal(2, MapCamera.Heading(double.NaN, 1, 2));
    }

    [Fact]
    public void Map_page_puts_each_marker_the_arrow_and_the_selected_name_at_their_place_on_the_stage()
    {
        var markers = new[]
        {
            new OpenCommonwealth.Services.Ui.PipBoy.MapMarker("vault", "Vault 111", "location", -2000, -1000, Icon: 15),
            new OpenCommonwealth.Services.Ui.PipBoy.MapMarker("hidden", "Hidden", "location", 1000, 1000, Discovered: false, Icon: 26),
            new OpenCommonwealth.Services.Ui.PipBoy.MapMarker("away", "Away", "location", 900000, 0, Icon: 3),
        };
        var map = new MapModel(new MapBounds(-4096, -4096, 4096, 4096), 800, 400, markers, 0.05, 0.25);
        map.SetPlayer(500, -700, 0.75);
        var b = PipboyMapArt.Page(map, MapView.World, 100, 50, 0.5);
        Assert.Subset(b.Show, new HashSet<string> { PipboyMapArt.Holder, PipboyMapArt.Terrain, PipboyMapArt.Markers });
        Assert.Contains(PipboyMapArt.Selection, b.Hide);
        Assert.Equal(["VaultMarker0", PipboyMapArt.PlayerSymbol], b.Sprites.Select(s => s.Template));
        Assert.All(b.Sprites, s => Assert.Equal(PipboyMapArt.Markers, s.Parent));
        var at = map.WorldToScreen(-2000, -1000);
        var vault = b.Sprites[0];
        Assert.Equal(100 + at.X * 0.5, vault.X, 9);
        Assert.Equal(50 + at.Y * 0.5 - PipboyMapArt.MarkerHolderY, vault.Y, 9);
        Assert.Equal(PipboyMapArt.MarkerScale(MapView.World, map.ZoomT, false), vault.Scale, 9);
        var me = map.WorldToScreen(500, -700);
        var arrow = b.Sprites[1];
        Assert.Equal(100 + me.X * 0.5, arrow.X, 9);
        Assert.Equal(50 + me.Y * 0.5 - PipboyMapArt.MarkerHolderY, arrow.Y, 9);
        Assert.Equal(0.75, arrow.Rotation);

        map.ShowUndiscovered = true;
        Assert.True(map.SelectMarker("hidden", false));
        var picked = PipboyMapArt.Page(map, MapView.World, 100, 50, 0.5, new MapWaypoint("world", 0, 0));
        Assert.Equal(["VaultMarker0", "FarmMarker1", PipboyMapArt.WaypointSymbol, PipboyMapArt.PlayerSymbol], picked.Sprites.Select(s => s.Template));
        Assert.DoesNotContain(PipboyMapArt.Selection, picked.Hide);
        Assert.Equal("Hidden", picked.Text[PipboyMapArt.SelectionName]);
        var spot = map.WorldToScreen(1000, 1000);
        var scale = PipboyMapArt.MarkerScale(MapView.World, map.ZoomT, true);
        Assert.Equal(scale, picked.Sprites[1].Scale, 9);
        var place = picked.Place[PipboyMapArt.Selection];
        Assert.Equal(100 + spot.X * 0.5 - PipboyMapArt.SelectionX, place.Tx, 9);
        Assert.Equal(50 + spot.Y * 0.5 + PipboyMapArt.SymbolHeight * scale - PipboyMapArt.SelectionY, place.Ty, 9);
        Assert.NotEqual(picked.Signature(), b.Signature());
        map.SetPlayer(500, -700, 1.5);
        Assert.NotEqual(picked.Signature(), PipboyMapArt.Page(map, MapView.World, 100, 50, 0.5, new MapWaypoint("world", 0, 0)).Signature());
    }

    [Fact]
    public void Map_marker_size_follows_the_movie_zoom_rule_for_both_views()
    {
        Assert.Equal(2 * 0.75, PipboyMapArt.MarkerScale(MapView.World, 0, false), 9);
        Assert.Equal(0.5 * 5, PipboyMapArt.MarkerScale(MapView.World, 1, false), 9);
        Assert.Equal(2.5 * 0.75, PipboyMapArt.MarkerScale(MapView.World, 0, true), 9);
        Assert.Equal(1.5 * 2, PipboyMapArt.MarkerScale(MapView.Local, 1, false), 9);
    }

    [Fact]
    public void Map_ground_picks_the_coarsest_blocks_that_still_give_a_texel_per_screen_pixel()
    {
        var layout = new MapGroundLayout("Commonwealth", -96, -96, 4, 32);
        Assert.Equal(32, layout.Side(0.001));
        Assert.Equal(16, layout.Side(0.005));
        Assert.Equal(8, layout.Side(0.01));
        Assert.Equal(4, layout.Side(0.02));
        Assert.Equal(4, layout.Side(1));
        Assert.Equal(8, new MapGroundLayout("W", 0, 0, 8, 8).Side(1));
    }

    [Fact]
    public void Map_ground_blocks_cover_an_area_from_the_north_west_and_sit_on_the_map_with_north_up()
    {
        var layout = new MapGroundLayout("Commonwealth", -96, -96, 4, 32);
        var world = new MapBounds(-135168, -106496, 118784, 147456);
        var blocks = layout.Covering(32, world).ToArray();
        Assert.Equal(9, blocks.Length);
        Assert.Equal(new MapGroundLayout.Block(32, -64, 0), blocks[0]);
        Assert.Equal(new MapGroundLayout.Block(32, 0, -64), blocks[8]);
        var sanctuary = new MapGroundLayout.Block(4, -20, 20);
        Assert.Equal(new MapBounds(-81920, -98304, -65536, -81920), layout.Rect(sanctuary));
        Assert.Equal([sanctuary], layout.Covering(4, layout.Rect(sanctuary)));
        Assert.Empty(layout.Covering(4, new MapBounds(10, 10, 5, 5)));
        Assert.Equal(@"textures\terrain\commonwealth\commonwealth.4.-20.20.dds", layout.File(sanctuary));
    }

    [Fact]
    public void Map_ground_wants_the_whole_world_coarse_and_only_the_viewed_part_finer()
    {
        var layout = new MapGroundLayout("Commonwealth", -96, -96, 4, 32);
        var world = new MapBounds(-135168, -106496, 118784, 147456);
        Assert.Equal(9, layout.Wanted(0.001, world, world).Count);
        var near = layout.Wanted(0.1, world, new MapBounds(-82000, -89000, -79000, -87000));
        Assert.Equal(13, near.Count);
        Assert.Equal(near.Count, near.Distinct().Count());
        Assert.Equal([new(16, -32, 16), new(8, -24, 16), new(4, -24, 20), new(4, -20, 20)], near.Skip(9));
        Assert.Equal(9, layout.Wanted(0.1, world, new MapBounds(900000, 900000, 900100, 900100)).Count);
    }

    [Theory]
    [InlineData(100000, 100000, 400, 300, 0.004)]
    [InlineData(100000, 100000, 300, 400, 0.004)]
    [InlineData(200000, 50000, 400, 300, 0.006)]
    [InlineData(50000, 200000, 400, 300, 0.008)]
    public void World_map_at_its_widest_covers_the_whole_page_and_never_shows_past_the_world_edge(double wide, double tall, double pageWide, double pageTall, double zoom)
    {
        var model = new WorldMapData(new MapBounds(100, -50, 100 + wide, -50 + tall), []).NewModel();
        model.SetViewport(pageWide, pageTall);
        Assert.Equal(zoom, model.Zoom, 9);
        Assert.Equal(0, model.ZoomT, 9);
        foreach (var (dx, dy) in new[] { (-1e9, 1e9), (1e9, -1e9), (-1e9, -1e9), (1e9, 1e9) })
        {
            model.PanByWorld(dx, dy);
            var (left, top) = model.WorldToScreen(100, -50);
            var (right, bottom) = model.WorldToScreen(100 + wide, -50 + tall);
            Assert.True(left <= 1e-6 && top <= 1e-6 && right >= pageWide - 1e-6 && bottom >= pageTall - 1e-6);
            Assert.Equal(0, Math.Min(right - left - pageWide, bottom - top - pageTall), 6);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void World_map_fills_the_page_in_both_modes_and_drag_and_zoom_hold_the_ground_under_the_pointer(bool isometric)
    {
        var bounds = new MapBounds(-200000, -150000, 200000, 150000);
        var model = new WorldMapData(bounds, []).NewModel();
        model.SetViewport(800, 500);
        model.Isometric = isometric;
        Assert.Equal(0, model.ZoomT, 9);
        foreach (var (dx, dy) in new[] { (-1e9, 1e9), (1e9, -1e9), (-1e9, -1e9), (1e9, 1e9), (0.0, 0.0) })
        {
            model.PanByWorld(dx, dy);
            foreach (var (sx, sy) in new[] { (0.0, 0.0), (800.0, 0.0), (0.0, 500.0), (800.0, 500.0) })
            {
                var (x, y) = model.ScreenToWorld(sx, sy);
                Assert.True(x >= bounds.MinX - 1e-6 && x <= bounds.MaxX + 1e-6 && y >= bounds.MinY - 1e-6 && y <= bounds.MaxY + 1e-6);
            }
        }
        model.SetZoomT(0.5);
        model.CenterOn(1000, 2000);
        var held = model.ScreenToWorld(300, 200);
        model.DragByScreen(40, -25);
        var dragged = model.WorldToScreen(held.X, held.Y);
        Assert.Equal(340, dragged.X, 6);
        Assert.Equal(175, dragged.Y, 6);
        var anchor = model.ScreenToWorld(620, 410);
        model.SetZoomT(0.8, 620, 410);
        var zoomed = model.WorldToScreen(anchor.X, anchor.Y);
        Assert.Equal(620, zoomed.X, 6);
        Assert.Equal(410, zoomed.Y, 6);
        var before = model.WorldToScreen(model.CenterX + 100, model.CenterY);
        MapCamera.PanArrow(model, 1, 0);
        var after = model.WorldToScreen(model.CenterX, model.CenterY);
        Assert.Equal(400, after.X, 6);
        Assert.Equal(before.Y - (isometric ? before.Y - 250 : 0), after.Y, 6);
    }

    [Fact]
    public void Isometric_map_matches_its_camera_lifts_points_by_ground_height_and_turns_the_player_arrow_with_the_view()
    {
        var model = new MapModel(new MapBounds(-100000, -100000, 100000, 100000), 1000, 600, null, 0.001, 1);
        model.SetZoom(0.1);
        model.CenterOn(2000, -3000);
        model.SetPlayer(2500, -2500, 0.7);
        Assert.Equal(0.7, model.ScreenHeading, 9);
        Assert.Equal(((1.0, 0.0, 0.0), (0.0, 0.0, -1.0), (0.0, 1.0, 0.0)), model.CameraAxes);
        var flat = model.WorldToScreen(2500, -2500);
        model.Height = (x, y) => 0.05 * x - 0.02 * y;
        Assert.Equal(flat, model.WorldToScreen(2500, -2500));
        model.Isometric = true;
        Assert.Equal(0.1, model.Zoom, 9);
        var (right, up, back) = model.CameraAxes;
        Assert.Equal(0, right.X * up.X + right.Y * up.Y + right.Z * up.Z, 9);
        Assert.Equal(1, back.X * back.X + back.Y * back.Y + back.Z * back.Z, 9);
        Assert.Equal(Math.Sin(MapModel.TiltPitch), back.Y, 9);
        foreach (var (x, y) in new[] { (2500.0, -2500.0), (-4000.0, 1500.0), (2000.0, -3000.0) })
        {
            var (px, py, pz) = (x - model.CenterX, model.Height(x, y) - model.CentreHeight, y - model.CenterY);
            var seen = model.WorldToScreen(x, y);
            Assert.Equal((px * right.X + py * right.Y + pz * right.Z) * model.Zoom + 500, seen.X, 6);
            Assert.Equal(-(px * up.X + py * up.Y + pz * up.Z) * model.Zoom + 300, seen.Y, 6);
            var back2 = model.ScreenToWorld(seen.X, seen.Y);
            Assert.Equal(x, back2.X, 3);
            Assert.Equal(y, back2.Y, 3);
        }
        model.Height = null;
        var player = model.WorldToScreen(2500, -2500);
        var ahead = model.WorldToScreen(2500 + 100 * Math.Sin(0.7), -2500 - 100 * Math.Cos(0.7));
        Assert.Equal(Math.Atan2(ahead.X - player.X, -(ahead.Y - player.Y)), model.ScreenHeading, 9);
        var loaded = 6 * WorldMapFeed.CellSize;
        model.SetZoom(model.SpanX / (0.875 * loaded));
        Assert.True(model.SpanX > model.ViewWidth);
        Assert.Equal(0.5, MapSkyCamera.Fade(model, 3), 6);
        Assert.Equal(model.SpanX / model.Zoom, model.Seen.Width, 6);
    }

    [Fact]
    public void Terrain_grid_gives_the_ground_height_between_its_samples_and_haze_thins_out_on_the_way_down()
    {
        var grid = new MapTerrainGrid(2, 2, [0f, 10f, 20f, 30f], 0, 30, new MapBounds(0, 0, 200, 200));
        Assert.Equal(0, grid.At(50, 50), 9);
        Assert.Equal(5, grid.At(100, 50), 9);
        Assert.Equal(15, grid.At(100, 100), 9);
        Assert.Equal(30, grid.At(1e9, 1e9), 9);
        Assert.Equal(0, grid.At(double.NaN, 0), 9);
        Assert.Equal(1, MapHaze.Density(0), 9);
        Assert.True(MapHaze.Density(0.2) is > 0 and < 1);
        Assert.True(MapHaze.Density(0.1) > MapHaze.Density(0.3));
        Assert.Equal(0, MapHaze.Density(WorldMapData.OpenZoomT), 9);
        Assert.Equal(0, MapHaze.Density(double.NaN), 9);
    }

    [Fact]
    public void World_map_keeps_its_zoom_step_when_the_page_changes_size_and_never_pans_past_the_world_edge()
    {
        var model = new WorldMapData(new MapBounds(0, 0, 1000, 1000), []).NewModel();
        model.SetViewport(400, 300);
        model.SetZoomT(1);
        model.SetViewport(500, 300);
        Assert.Equal(1, model.ZoomT, 9);
        model.PanByWorld(-1e6, -1e6);
        var (west, north) = model.ScreenToWorld(0, 0);
        Assert.Equal(0, west, 6);
        Assert.Equal(0, north, 6);
        model.PanByWorld(1e6, 1e6);
        var (east, south) = model.ScreenToWorld(500, 300);
        Assert.Equal(1000, east, 6);
        Assert.Equal(1000, south, 6);
    }

    [Fact]
    public void World_map_is_cut_down_to_where_the_world_has_land()
    {
        var data = new WorldMapData(new MapBounds(-1000, -1000, 1000, 1000), []);
        Assert.Equal(new MapBounds(-200, -1000, 300, 400), data.Within(new MapBounds(-200, -5000, 300, 400)).Bounds);
        Assert.Equal(data.Bounds, data.Within(new MapBounds(2000, 2000, 3000, 3000)).Bounds);
    }

    [Fact]
    public void Map_sky_camera_sees_exactly_the_map_view_and_fades_out_past_the_loaded_cells()
    {
        var model = new MapModel(new MapBounds(-100000, -100000, 100000, 100000), 1000, 500, null, 0.001, 1);
        model.SetZoom(0.1);
        model.CenterOn(2000, -3000);
        var size = MapSkyCamera.Size(model, 0.5);
        var (x, z) = MapSkyCamera.Centre(model, 0.5);
        Assert.Equal(2500, size, 9);
        Assert.Equal((1000.0, -1500.0), (x, z));
        var corner = MapSkyCamera.Screen(model, x + size, z + size / 2, 0.5);
        Assert.Equal(1000, corner.X, 6);
        Assert.Equal(500, corner.Y, 6);
        Assert.Equal(1, MapSkyCamera.Fade(model, 3), 9);
        model.SetZoom(1000 / (0.875 * 6 * WorldMapFeed.CellSize));
        Assert.Equal(0.5, MapSkyCamera.Fade(model, 3), 6);
        model.SetZoom(1000 / (6 * WorldMapFeed.CellSize));
        Assert.Equal(0, MapSkyCamera.Fade(model, 3), 9);
        Assert.Equal(0, MapSkyCamera.Fade(model, 0), 9);
    }

    [Fact]
    public void Indoors_the_cut_sits_just_over_the_head_and_keeps_one_floor()
    {
        var slab = LocalMap.Slab(1.6, interior: true, covered: false);
        Assert.Equal(1.6 + LocalMap.HeadRoom, slab.Cut, 6);
        Assert.Equal(LocalMap.FloorDepth, slab.Depth, 6);
        Assert.True(slab.Holds(0));
        Assert.False(slab.Holds(3.5));
        Assert.False(slab.Holds(-5));
    }

    [Fact]
    public void Outdoors_under_a_roof_cuts_over_the_head_and_under_open_sky_looks_from_above()
    {
        var roofed = LocalMap.Slab(10, interior: false, covered: true);
        Assert.Equal(10 + LocalMap.HeadRoom, roofed.Cut, 6);
        Assert.True(roofed.Holds(-100));
        var open = LocalMap.Slab(10, interior: false, covered: false);
        Assert.Equal(10 + LocalMap.SkyHeight, open.Cut, 6);
        Assert.True(open.Holds(10 + 50));
        Assert.True(open.Holds(10 - 300));
    }

    [Fact]
    public void The_camera_frame_follows_the_map_centre_and_zoom()
    {
        var map = new MapModel(new MapBounds(-1000, -2000, 3000, 2000), 800, 400);
        map.SetZoomT(1);
        map.CenterOn(500, -250);
        var (x, z, size) = LocalMap.Frame(map, 0.01);
        Assert.Equal(map.CenterX * 0.01, x, 9);
        Assert.Equal(map.CenterY * 0.01, z, 9);
        Assert.Equal(400 / map.Zoom * 0.01, size, 9);
    }

    [Fact]
    public void The_isometric_tilt_turns_the_ground_squeezes_depth_and_lifts_height()
    {
        var tilt = MapTilt.Isometric;
        var floor = tilt.Project(3, 0, 10);
        var east = tilt.Project(4, 0, 10);
        var south = tilt.Project(3, 0, 11);
        Assert.Equal(tilt.Right.X, east.X - floor.X, 9);
        Assert.Equal(-tilt.Right.Z * tilt.Rise, east.Y - floor.Y, 9);
        Assert.True(south.X > floor.X && south.Y > floor.Y);
        Assert.Equal(floor.Y - tilt.Lean, tilt.Project(3, 1, 10).Y, 9);
        var back = tilt.Ground(floor.X, floor.Y);
        Assert.Equal(3, back.X, 9);
        Assert.Equal(10, back.Z, 9);
        Assert.Equal(0, tilt.Heading(tilt.Ahead.X, tilt.Ahead.Z), 9);
        Assert.Equal(Math.PI / 2, tilt.Heading(tilt.Right.X, tilt.Right.Z), 9);
        var flat = new MapTilt(90, 0);
        Assert.Equal(3, flat.Project(3, 7, 10).X, 9);
        Assert.Equal(10, flat.Project(3, 7, 10).Y, 9);
        Assert.Equal(Math.PI / 2, flat.Heading(1, 0), 9);
    }

    [Fact]
    public void The_hovering_camera_looks_straight_down_and_still_centres_the_asked_spot()
    {
        var tilt = MapTilt.Isometric;
        var spot = tilt.Project(3, 0, 10);
        var camera = tilt.Hover(spot.X, spot.Y, 400);
        var (size, offset) = tilt.Lens(18, 398, 400);
        Assert.Equal(400, camera.Y, 9);
        var ahead = (3 - camera.X) * tilt.Ahead.X + (10 - camera.Z) * tilt.Ahead.Z;
        var right = (3 - camera.X) * tilt.Right.X + (10 - camera.Z) * tilt.Right.Z;
        Assert.Equal(0, right, 9);
        Assert.Equal(offset, ahead * 398 / 400, 9);
        Assert.Equal(Math.Tan(tilt.PitchDegrees * Math.PI / 180), camera.Y / ahead, 9);
        Assert.Equal(18 / tilt.Rise * 398 / 400, size, 9);
    }

    [Fact]
    public void A_new_local_map_opens_close_on_the_player_and_can_zoom_out_to_the_whole_place()
    {
        var bounds = new MapBounds(-7000, -7000, 7000, 7000);
        var map = MapTilt.Model(bounds, [], 100, -200, 0.5, LocalMap.RoomMetres * 70, LocalMap.ClosestMetres * 70);
        Assert.Equal(LocalMap.RoomMetres * 70, map.ViewHeight / map.Zoom, 6);
        Assert.Equal(100, map.CenterX, 6);
        Assert.Equal(-200, map.CenterY, 6);
        Assert.Equal(0.5, map.PlayerHeading, 9);
        Assert.Equal(LocalMap.ClosestMetres * 70, map.ViewHeight / map.MaxZoom, 6);
        Assert.True(map.ViewHeight / map.MinZoom >= bounds.Height);
    }

    [Fact]
    public void Doors_on_other_floors_or_outside_the_map_are_left_out()
    {
        var slab = LocalMap.Slab(1.6, interior: true, covered: false);
        var bounds = new MapBounds(0, 0, 100, 100);
        var doors = new[]
        {
            new LocalMapDoor("here", "Concord", 10, 20, 0.1),
            new LocalMapDoor("upstairs", "Roof", 10, 20, 4),
            new LocalMapDoor("cellar", "Cellar", 10, 20, -9),
            new LocalMapDoor("far", "Elsewhere", 500, 20, 0.1),
            new LocalMapDoor("plain", string.Empty, 30, 40, 0.1),
        };
        var markers = LocalMap.Doors(doors, slab, bounds);
        Assert.Equal(new[] { "here", "plain" }, markers.Select(m => m.Id));
        Assert.Equal("Concord", markers[0].Name);
        Assert.Equal(LocalMap.UnnamedDoor, markers[1].Name);
        Assert.All(markers, m => Assert.True(m.Discovered && !m.CanFastTravel && m.Type == LocalMap.DoorType));
        Assert.Equal(MapGlyph.Door, MapGlyphs.Of(markers[0]));
    }

    [Fact]
    public void The_fog_records_where_the_player_walked_and_keeps_everything_else_hidden()
    {
        var fog = new LocalMapFog(0, 0, 60, 30);
        Assert.Equal(0, fog.Cells.Count(cell => cell != 0));
        Assert.False(fog.Seen(10, 10));
        Assert.True(fog.Stamp(10, 10));
        Assert.True(fog.Seen(10, 10));
        Assert.True(fog.Seen(10 + LocalMapFog.Reach - LocalMapFog.Texel, 10));
        Assert.False(fog.Seen(10 + LocalMapFog.Reach + LocalMapFog.Texel, 10));
        Assert.False(fog.Seen(50, 10));
        var known = fog.Cells.Count(cell => cell != 0);
        Assert.False(fog.Stamp(10.2, 10.2));
        Assert.Equal(known, fog.Cells.Count(cell => cell != 0));
        Assert.True(fog.Stamp(50, 10));
        Assert.True(fog.Seen(50, 10) && fog.Seen(10, 10));
        Assert.False(fog.Seen(30, 10));
        Assert.False(fog.Seen(-500, 10));
        Assert.Equal(fog.Wide * fog.Deep, fog.Cells.Length);
        Assert.True(fog.Wide * LocalMapFog.Texel >= 60 + 4 * LocalMapFog.Reach);
    }

    [Fact]
    public void A_wall_cut_at_waist_height_gives_its_floor_plan_line()
    {
        double[] wall = [0, 0, 0, 4, 0, 0, 4, 3, 0, 0, 0, 0, 4, 3, 0, 0, 3, 0, 0, 5, 0, 4, 5, 0, 4, 9, 0];
        var lines = new List<float>();
        LocalMap.Slice(wall, 1, 10, lines);
        Assert.Equal(8, lines.Count);
        Assert.All(new[] { lines[1], lines[3], lines[5], lines[7] }, z => Assert.Equal(0f, z));
        var xs = new[] { lines[0], lines[2], lines[4], lines[6] };
        Assert.Equal(0f, xs.Min());
        Assert.Equal(40f, xs.Max());
        Assert.Equal(lines[2], lines[4], 4);
    }
}

public class PipBoyMapSwitchTests
{
    private static MapModel Model() => new(new MapBounds(0, 0, 100, 100), 100, 100, new[] { new MapMarker("far", "Far Town", "location", 80, 80, CanFastTravel: true) }, 0.25, 8);

    private static MapTravelFlow Flow(bool world = true, bool local = true)
    {
        var flow = new MapTravelFlow(null);
        flow.SetSources(world ? new MapSource(Model(), "world") : null, local ? new MapSource(Model(), "local") : null);
        return flow;
    }

    [Fact]
    public void The_switch_action_is_bound_to_R_on_the_keyboard_and_the_left_stick_click_on_a_pad()
    {
        var mapper = new MenuInputMapper();
        Assert.Equal(MenuInputAction.SwitchView, Assert.Single(mapper.Map(MenuInputEvent.FromKey(MenuKey.R, true))).Action);
        Assert.Equal(MenuInputAction.SwitchView, Assert.Single(mapper.Map(MenuInputEvent.FromPad(MenuPadButton.LeftStick, true))).Action);
        Assert.Equal("R", MenuInputBindings.PrimaryLabel(MenuInputAction.SwitchView, MenuDevice.Keyboard));
        Assert.Equal("LS", MenuInputBindings.PrimaryLabel(MenuInputAction.SwitchView, MenuDevice.Controller));
        Assert.Equal(MenuPadButton.LeftStick, MenuInputBindings.PadButtonFor(MenuInputAction.SwitchView));
        Assert.False(MenuInputRepeater.IsRepeatable(MenuInputAction.SwitchView));
    }

    [Fact]
    public void A_menu_that_rebinds_R_keeps_its_own_action_on_that_key()
    {
        var mapper = new MenuInputMapper { KeyOverrides = SpecialMenuArt.KeyOverrides };
        Assert.Equal(MenuInputAction.Favourite, Assert.Single(mapper.Map(MenuInputEvent.FromKey(MenuKey.R, true))).Action);
    }

    [Fact]
    public void The_switch_action_flips_between_the_world_and_local_map_and_back()
    {
        var flow = Flow();
        var views = new List<MapView>();
        var sounds = new List<string>();
        flow.ViewChanged += views.Add;
        flow.SoundRequested += sounds.Add;

        Assert.True(flow.Handle(MenuInputAction.SwitchView));
        Assert.Equal(MapView.Local, flow.View);
        Assert.True(flow.Handle(MenuInputAction.SwitchView));
        Assert.Equal(MapView.World, flow.View);
        Assert.Equal(new[] { MapView.Local, MapView.World }, views);
        Assert.Equal(new[] { "Transition", "Transition" }, sounds);
    }

    [Fact]
    public void The_switch_action_does_nothing_when_there_is_no_other_map()
    {
        var flow = Flow(local: false);

        Assert.False(flow.Handle(MenuInputAction.SwitchView));
        Assert.Equal(MapView.World, flow.View);
        Assert.Null(flow.SwitchHint);
    }

    [Fact]
    public void The_switch_action_waits_while_a_choice_is_open()
    {
        var flow = Flow();
        flow.Pick("far");
        flow.Accept();
        Assert.True(flow.IsModalOpen);

        Assert.True(flow.Handle(MenuInputAction.SwitchView));
        Assert.Equal(MapView.World, flow.View);
        Assert.True(flow.IsModalOpen);
        Assert.Null(flow.SwitchHint);
    }

    [Fact]
    public void The_switch_hint_names_the_map_the_button_goes_to()
    {
        var flow = Flow();
        Assert.Equal(new MenuHint(MenuInputAction.SwitchView, MapTravelFlow.LocalMapHint), flow.SwitchHint);
        flow.Handle(MenuInputAction.SwitchView);
        Assert.Equal(new MenuHint(MenuInputAction.SwitchView, MapTravelFlow.WorldMapHint), flow.SwitchHint);
    }

    [Fact]
    public void The_map_page_bar_shows_the_switch_with_the_games_own_words_key_and_pad_glyph()
    {
        var words = SwfTranslations.Parse(System.Text.Encoding.UTF8.GetBytes("$Local Map\tLOCAL MAP\n$World Map\tWORLD MAP\n"));
        var flow = Flow();

        var toLocal = PipboyHints.Real(PipBoyTab.Map, [flow.SwitchHint!], words);
        flow.Handle(MenuInputAction.SwitchView);
        var toWorld = PipboyHints.Real(PipBoyTab.Map, [flow.SwitchHint!], words);

        Assert.Equal(new MenuHint(MenuInputAction.SwitchView, "LOCAL MAP"), Assert.Single(toLocal));
        Assert.Equal(new MenuHint(MenuInputAction.SwitchView, "WORLD MAP"), Assert.Single(toWorld));
        Assert.Empty(PipboyHints.Real(PipBoyTab.Inventory, [flow.SwitchHint!], words));
        var key = Assert.Single(SwfHintBars.Build(toLocal, false));
        var pad = Assert.Single(SwfHintBars.Build(toLocal, true));
        Assert.Equal(("R", SwfHintBars.NoGlyph, "LOCAL MAP"), (key.Key, key.Glyph, key.Text));
        Assert.Equal(("LS", 'H', "LOCAL MAP"), (pad.Key, pad.Glyph, pad.Text));
    }
}
}

namespace OpenCw.Ui.Tests
{

public class MapModelGap9Tests
{
    static MapModel Make(params MapMarker[] markers) =>
        new(new MapBounds(0, 0, 1000, 1000), 800, 500, markers, 0.75, 5.0);

    static MapModel WorldModel() => new(new MapBounds(0, 0, 1000, 1000), 500, 500, new[]
    {
        new MapMarker("far", "Far Town", "location", 800, 800, CanFastTravel: true),
        new MapMarker("fog", "Hidden Ruin", "location", 500, 500, Discovered: false, CanFastTravel: true),
    }, 0.25, 8);

    static (MapTravelFlow Flow, List<string> Sounds, List<FastTravelRequest> Travels) MakeFlow()
    {
        var flow = new MapTravelFlow();
        var sounds = new List<string>();
        var travels = new List<FastTravelRequest>();
        flow.SoundRequested += sounds.Add;
        flow.FastTravelRequested += travels.Add;
        flow.SetSources(new MapSource(WorldModel(), "world"), null);
        return (flow, sounds, travels);
    }

    [Fact]
    public void Stepping_the_zoom_moves_t_by_the_delta_and_clamps_at_both_ends()
    {
        var map = Make();
        Assert.Equal(0.0, map.ZoomT, 12);

        map.StepZoomT(0.5);
        Assert.Equal(0.5, map.ZoomT, 12);
        Assert.Equal(2.875, map.Zoom, 12);

        map.StepZoomT(0.25);
        Assert.Equal(0.75, map.ZoomT, 12);
        Assert.Equal(3.9375, map.Zoom, 12);

        map.StepZoomT(-1.5);
        Assert.Equal(0.0, map.ZoomT, 12);
        Assert.Equal(0.75, map.Zoom, 12);

        map.StepZoomT(7);
        Assert.Equal(1.0, map.ZoomT, 12);
        Assert.Equal(5.0, map.Zoom, 12);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Stepping_by_a_non_finite_delta_changes_nothing(double delta)
    {
        var map = Make();
        map.StepZoomT(0.5);

        map.StepZoomT(delta);

        Assert.Equal(2.875, map.Zoom, 12);
        Assert.Equal((500.0, 500.0), (map.CenterX, map.CenterY));
    }

    [Fact]
    public void Stepping_around_an_anchor_keeps_the_world_point_under_it()
    {
        var map = Make();

        map.StepZoomT(0.5, 200, 120);

        Assert.Equal(2.875, map.Zoom, 12);
        Assert.Equal(700.0 / 3 + 200 / 2.875, map.CenterX, 9);
        Assert.Equal(980.0 / 3 + 130 / 2.875, map.CenterY, 9);
        var (wx, wy) = map.ScreenToWorld(200, 120);
        Assert.Equal(700.0 / 3, wx, 9);
        Assert.Equal(980.0 / 3, wy, 9);
    }

    [Fact]
    public void Stepping_a_map_with_a_single_zoom_level_keeps_that_level()
    {
        var map = new MapModel(new MapBounds(0, 0, 1000, 1000), 800, 500, null, 2.0, 2.0);

        map.StepZoomT(0.5);

        Assert.Equal(0.0, map.ZoomT, 12);
        Assert.Equal(2.0, map.Zoom, 12);
    }

    [Fact]
    public void Clearing_the_selection_unselects_without_moving_the_camera_or_removing_the_marker()
    {
        var map = Make(new MapMarker("a", "Alpha", "location", 100, 200, CanFastTravel: true),
                       new MapMarker("b", "Beta", "location", 700, 800));
        Assert.True(map.Select("a"));
        Assert.Equal("a", map.SelectedId);
        var centre = (map.CenterX, map.CenterY);

        map.ClearSelection();

        Assert.Null(map.SelectedId);
        Assert.Null(map.CurrentKey);
        Assert.Equal(centre, (map.CenterX, map.CenterY));
        Assert.Equal(new[] { "a", "b" }, map.VisibleMarkers.Select(m => m.Id).ToArray());
        Assert.Null(map.RequestFastTravel());
        Assert.Equal(new FastTravelRequest("a", 100, 200), map.RequestFastTravel("a"));
    }

    [Fact]
    public void Cycling_after_clearing_starts_from_the_ends_again()
    {
        var map = Make(new MapMarker("a", "Alpha", "location", 100, 200), new MapMarker("b", "Beta", "location", 700, 800));
        Assert.True(map.Select("a"));
        map.ClearSelection();

        Assert.True(map.Cycle(-1));
        Assert.Equal("b", map.SelectedId);

        map.ClearSelection();
        Assert.True(map.Cycle(1));
        Assert.Equal("a", map.SelectedId);
    }

    [Fact]
    public void The_player_position_starts_unknown_and_centring_on_it_does_nothing()
    {
        var map = Make();

        Assert.Null(map.PlayerX);
        Assert.Null(map.PlayerY);
        Assert.False(map.CenterOnPlayer());
        Assert.Equal((500.0, 500.0), (map.CenterX, map.CenterY));
    }

    [Fact]
    public void Setting_the_player_records_both_axes_without_moving_the_camera_and_the_latest_wins()
    {
        var map = Make();
        map.SetZoomT(1);

        map.SetPlayer(250, 750);

        Assert.Equal(250.0, map.PlayerX);
        Assert.Equal(750.0, map.PlayerY);
        Assert.Equal((500.0, 500.0), (map.CenterX, map.CenterY));

        map.SetPlayer(10.5, 20.25);

        Assert.Equal(10.5, map.PlayerX);
        Assert.Equal(20.25, map.PlayerY);
    }

    [Fact]
    public void Centring_on_the_player_moves_the_camera_there_within_the_clamped_range()
    {
        var map = Make();
        map.SetZoomT(1);
        map.SetPlayer(250, 750);

        Assert.True(map.CenterOnPlayer());
        Assert.Equal((250.0, 750.0), (map.CenterX, map.CenterY));

        map.SetPlayer(10, 990);

        Assert.True(map.CenterOnPlayer());
        Assert.Equal((80.0, 950.0), (map.CenterX, map.CenterY));
        Assert.Equal(10.0, map.PlayerX);
        Assert.Equal(990.0, map.PlayerY);
    }

    [Fact]
    public void An_undiscovered_travel_offer_carries_its_prompt_choices_cancel_index_target_and_generation()
    {
        var (flow, _, _) = MakeFlow();
        flow.Map!.ShowUndiscovered = true;
        Assert.True(flow.Pick("fog"));

        flow.Accept();

        var choice = flow.Choice!;
        Assert.Equal(MapTravelFlow.UndiscoveredPrompt, choice.Prompt);
        Assert.Equal("Cannot travel to an undiscovered location. Place a marker here?", choice.Prompt);
        Assert.Null(choice.Reason);
        Assert.Equal(new[]
        {
            new MapChoiceOption("YES", MapChoiceAction.PlaceMarker),
            new MapChoiceOption("NO", MapChoiceAction.Decline),
        }, choice.Options.ToArray());
        Assert.Equal(1, choice.CancelIndex);
        Assert.Equal(("fog", 500.0, 500.0, 0), (choice.MarkerId, choice.X, choice.Y, choice.Generation));
    }

    [Fact]
    public void Accepting_with_a_marker_already_set_offers_move_remove_or_cancel_at_the_cursor()
    {
        var (flow, sounds, _) = MakeFlow();
        flow.Accept((300, 400));
        Assert.Equal(new MapWaypoint("world", 300, 400), flow.Waypoint);
        Assert.Null(flow.Choice);

        flow.Accept((600, 700));

        var choice = flow.Choice!;
        Assert.Equal("Move the marker?", choice.Prompt);
        Assert.Null(choice.Reason);
        Assert.Equal(new[]
        {
            new MapChoiceOption("MOVE MARKER", MapChoiceAction.MoveMarker),
            new MapChoiceOption("REMOVE MARKER", MapChoiceAction.RemoveMarker),
            new MapChoiceOption("CANCEL", MapChoiceAction.Decline),
        }, choice.Options.ToArray());
        Assert.Equal(2, choice.CancelIndex);
        Assert.Equal((null, 600.0, 700.0, 1), (choice.MarkerId, choice.X, choice.Y, choice.Generation));
        Assert.Equal(0, flow.ChoiceIndex);

        sounds.Clear();
        Assert.True(flow.Choose(0));

        Assert.Equal(new MapWaypoint("world", 600, 700), flow.Waypoint);
        Assert.Equal(new[] { "Confirm" }, sounds.ToArray());
        Assert.Null(flow.Choice);
    }

    [Fact]
    public void Choosing_remove_clears_the_marker_and_back_on_the_offer_picks_cancel_and_keeps_it()
    {
        var (flow, sounds, _) = MakeFlow();
        flow.Accept((300, 400));
        flow.Accept((600, 700));

        Assert.True(flow.Handle(MenuInputAction.Back));

        Assert.Equal(new MapWaypoint("world", 300, 400), flow.Waypoint);
        Assert.Equal("Cancel", sounds.Last());

        flow.Accept((600, 700));
        sounds.Clear();
        Assert.True(flow.Choose(1));

        Assert.Null(flow.Waypoint);
        Assert.Equal(new[] { "Confirm" }, sounds.ToArray());
    }

    [Fact]
    public void An_offer_made_before_the_marker_changed_externally_is_dropped_without_effect()
    {
        var (flow, sounds, travels) = MakeFlow();
        Assert.True(flow.Pick("far"));
        flow.Accept();
        Assert.Equal(0, flow.Choice!.Generation);
        flow.SetWaypointExternal(new MapWaypoint("world", 1, 2));
        sounds.Clear();

        Assert.False(flow.Choose(0));

        Assert.Empty(travels);
        Assert.Empty(sounds);
        Assert.Null(flow.Choice);
        Assert.Equal(new MapWaypoint("world", 1, 2), flow.Waypoint);
    }
}

public class MapTravelFlowTests
{
    [Fact]
    public void ReopenedFlowCanRestoreThePreviousWaypoint()
    {
        MapWaypoint? saved = null;
        var first = Make();
        first.Flow.WaypointChanged += waypoint => saved = waypoint;
        first.Flow.Accept((321, 456));
        Assert.Equal(new MapWaypoint("world", 321, 456), saved);

        var reopened = Make();
        reopened.Flow.SetWaypointExternal(saved);
        Assert.Equal(saved, reopened.Flow.Waypoint);
    }

    sealed class CountingRules : IMapTravelRules
    {
        public int Calls { get; private set; }

        public TravelVerdict Verdict { get; set; } = TravelVerdict.Yes;

        public TravelVerdict CanFastTravel(MapMarker marker)
        {
            Calls++;
            return Verdict;
        }
    }

    sealed class Rig
    {
        public MapTravelFlow Flow = null!;
        public List<FastTravelRequest> Travels = new();
        public List<string> Sounds = new();
        public int Changes;
    }

    static MapModel WorldModel() => new(new MapBounds(0, 0, 1000, 1000), 500, 500, new[]
    {
        new MapMarker("far", "Far Town", "location", 800, 800, CanFastTravel: true),
        new MapMarker("blocked", "Blocked Camp", "location", 200, 800, CanFastTravel: false),
        new MapMarker("fog", "Hidden Ruin", "location", 500, 500, Discovered: false, CanFastTravel: true),
        new MapMarker("door", "Door", "door", 100, 100, CanFastTravel: true),
        new MapMarker("way", "Marker", "waypoint", 900, 100),
    }, 0.25, 8);

    static MapModel LocalModel() => new(new MapBounds(0, 0, 100, 100), 100, 100, new[]
    {
        new MapMarker("loc1", "Cache", "location", 20, 30),
    }, 0.75, 2.0);

    static Rig Make(IMapTravelRules? rules = null, bool world = true, bool local = false)
    {
        var rig = new Rig { Flow = new MapTravelFlow(rules) };
        rig.Flow.FastTravelRequested += rig.Travels.Add;
        rig.Flow.SoundRequested += rig.Sounds.Add;
        rig.Flow.Changed += () => rig.Changes++;
        rig.Flow.SetSources(world ? new MapSource(WorldModel(), "world") : null,
                            local ? new MapSource(LocalModel(), "local") : null);
        return rig;
    }

    static MapMarker Marker(string type, bool discovered = true, bool travel = true) =>
        new("m", "M", type, 1, 1, discovered, travel);

    [Theory]
    [InlineData("Quest_Door", "questdoor")]
    [InlineData("Way Point", "waypoint")]
    [InlineData("LOCATION", "location")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Marker_types_are_compared_without_case_spaces_or_underscores(string? type, string expected)
    {
        Assert.Equal(expected, MapMarkerKinds.Normalize(type));
    }

    [Theory]
    [InlineData("waypoint", true)]
    [InlineData("Way_Point", true)]
    [InlineData("location", false)]
    [InlineData(null, false)]
    public void Only_the_waypoint_type_is_a_waypoint(string? type, bool expected)
    {
        Assert.Equal(expected, MapMarkerKinds.IsWaypoint(type));
    }

    [Theory]
    [InlineData("door", true)]
    [InlineData("Quest", true)]
    [InlineData("quest door", true)]
    [InlineData("PLAYER", true)]
    [InlineData("location", false)]
    [InlineData("waypoint", false)]
    [InlineData(null, false)]
    public void Doors_quests_and_the_player_are_never_travel_targets(string? type, bool expected)
    {
        Assert.Equal(expected, MapMarkerKinds.IsNeverTravelTarget(type));
    }

    [Fact]
    public void Only_ordinary_markers_on_the_world_map_can_be_travel_targets()
    {
        Assert.True(MapTravelStructure.CanTarget(MapView.World, Marker("location")));
        Assert.False(MapTravelStructure.CanTarget(MapView.Local, Marker("location")));
        Assert.False(MapTravelStructure.CanTarget(MapView.World, Marker("waypoint")));
        Assert.False(MapTravelStructure.CanTarget(MapView.World, Marker("Quest_Door")));
        Assert.False(MapTravelStructure.CanTarget(MapView.World, Marker("player")));
    }

    [Fact]
    public void A_verdict_carries_whether_travel_is_allowed_and_an_optional_reason()
    {
        Assert.Equal(new TravelVerdict(true, null), TravelVerdict.Yes);
        Assert.Equal(new TravelVerdict(false, null), TravelVerdict.No());
        Assert.Equal("Too heavy", TravelVerdict.No("Too heavy").Reason);
        Assert.False(TravelVerdict.No("Too heavy").Allowed);
        Assert.True(new OpenMapTravelRules().CanFastTravel(Marker("location", travel: false)).Allowed);
    }

    [Theory]
    [InlineData("Too heavy", "Too heavy. Place a marker here?")]
    [InlineData("Too heavy!", "Too heavy! Place a marker here?")]
    [InlineData("  Too far?  ", "Too far? Place a marker here?")]
    [InlineData("Too far.", "Too far. Place a marker here?")]
    [InlineData("", "Cannot travel there. Place a marker here?")]
    [InlineData("   ", "Cannot travel there. Place a marker here?")]
    [InlineData(null, "Cannot travel there. Place a marker here?")]
    public void A_refusal_prompt_ends_its_reason_with_punctuation_before_the_marker_question(string? reason, string expected)
    {
        var rig = Make(new CountingRules { Verdict = TravelVerdict.No(reason) });
        rig.Flow.Pick("far");

        rig.Flow.Accept();

        var choice = rig.Flow.Choice!;
        Assert.Equal(expected, choice.Prompt);
        Assert.Equal(new[] { "YES", "NO" }, choice.Options.Select(o => o.Label));
        Assert.Equal(new[] { MapChoiceAction.PlaceMarker, MapChoiceAction.Decline }, choice.Options.Select(o => o.Action));
        Assert.Equal(1, choice.CancelIndex);
        Assert.Equal("far", choice.MarkerId);
    }

    [Fact]
    public void A_travel_offer_names_the_town_and_offers_yes_no_and_place_marker_with_no_as_the_cancel()
    {
        var rig = Make();
        rig.Flow.Pick("far");

        rig.Flow.Accept();

        var choice = rig.Flow.Choice!;
        Assert.True(rig.Flow.IsModalOpen);
        Assert.Equal("Travel to Far Town?", choice.Prompt);
        Assert.Equal(new[] { "YES", "NO", "PLACE MARKER" }, choice.Options.Select(o => o.Label));
        Assert.Equal(new[] { MapChoiceAction.Travel, MapChoiceAction.Decline, MapChoiceAction.PlaceMarker },
            choice.Options.Select(o => o.Action));
        Assert.Equal(1, choice.CancelIndex);
        Assert.Equal(("far", 800.0, 800.0), (choice.MarkerId, choice.X, choice.Y));
        Assert.Equal(0, rig.Flow.ChoiceIndex);
    }

    [Fact]
    public void Moving_inside_an_open_offer_clamps_at_both_ends_and_plays_the_focus_sound_only_when_it_moves()
    {
        var rig = Make();
        rig.Flow.Pick("far");
        rig.Flow.Accept();
        rig.Sounds.Clear();

        rig.Flow.MoveChoice(-1);
        Assert.Equal(0, rig.Flow.ChoiceIndex);
        Assert.Empty(rig.Sounds);

        rig.Flow.MoveChoice(5);
        Assert.Equal(2, rig.Flow.ChoiceIndex);
        rig.Flow.MoveChoice(1);
        Assert.Equal(2, rig.Flow.ChoiceIndex);
        Assert.Equal(new[] { "Focus" }, rig.Sounds);
    }

    [Fact]
    public void While_an_offer_is_open_every_action_is_taken_by_it_and_back_declines()
    {
        var rig = Make();
        rig.Flow.Pick("far");
        rig.Flow.Accept();

        Assert.True(rig.Flow.Handle(MenuInputAction.Left));
        Assert.True(rig.Flow.Handle(MenuInputAction.Down));
        Assert.Equal(1, rig.Flow.ChoiceIndex);
        Assert.True(rig.Flow.Handle(MenuInputAction.Up));
        Assert.Equal(0, rig.Flow.ChoiceIndex);
        Assert.True(rig.Flow.IsModalOpen);

        Assert.True(rig.Flow.Handle(MenuInputAction.Back));

        Assert.False(rig.Flow.IsModalOpen);
        Assert.Empty(rig.Travels);
        Assert.Contains("Cancel", rig.Sounds);
        Assert.False(rig.Flow.Back());
    }

    [Fact]
    public void Without_an_offer_only_accept_is_handled()
    {
        var rig = Make();

        Assert.False(rig.Flow.Handle(MenuInputAction.Up));
        Assert.False(rig.Flow.Handle(MenuInputAction.Back));
        Assert.True(rig.Flow.Handle(MenuInputAction.Accept));
    }

    [Fact]
    public void Accepting_again_while_an_offer_is_open_chooses_the_highlighted_option()
    {
        var rig = Make();
        rig.Flow.Pick("far");
        rig.Flow.Accept();

        rig.Flow.Accept();

        Assert.Equal(new FastTravelRequest("far", 800, 800), Assert.Single(rig.Travels));
        Assert.False(rig.Flow.IsModalOpen);
        Assert.Contains("Confirm", rig.Sounds);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    public void Choosing_an_option_that_does_not_exist_leaves_the_offer_open(int index)
    {
        var rig = Make();
        rig.Flow.Pick("far");
        rig.Flow.Accept();

        Assert.False(rig.Flow.Choose(index));

        Assert.True(rig.Flow.IsModalOpen);
        Assert.Empty(rig.Travels);
    }

    [Fact]
    public void Picking_selects_once_rolls_over_once_and_refuses_unknown_markers_and_an_open_offer()
    {
        var rig = Make();

        Assert.True(rig.Flow.Pick("far"));
        Assert.True(rig.Flow.Pick("far"));
        Assert.Equal(1, rig.Sounds.Count(s => s == "MapRollover"));
        Assert.Equal("far", rig.Flow.Map!.SelectedId);

        Assert.False(rig.Flow.Pick("nope"));
        Assert.Equal("far", rig.Flow.Map.SelectedId);

        rig.Flow.Accept();
        Assert.False(rig.Flow.Pick("blocked"));
        Assert.Equal("far", rig.Flow.Map.SelectedId);
    }

    [Fact]
    public void The_legend_toggles_with_its_label_and_cannot_be_toggled_during_an_offer_or_without_a_map()
    {
        var rig = Make();
        Assert.False(rig.Flow.LegendVisible);
        Assert.Equal("SHOW LEGEND", rig.Flow.LabelFor(MapAction.Legend));

        Assert.True(rig.Flow.ToggleLegend());
        Assert.True(rig.Flow.LegendVisible);
        Assert.Equal("HIDE LEGEND", rig.Flow.LabelFor(MapAction.Legend));

        Assert.True(rig.Flow.ToggleLegend());
        Assert.False(rig.Flow.LegendVisible);

        rig.Flow.Pick("far");
        rig.Flow.Accept();
        Assert.False(rig.Flow.ToggleLegend());
        Assert.False(rig.Flow.LegendVisible);

        Assert.False(new MapTravelFlow().ToggleLegend());
    }

    [Fact]
    public void Action_labels_name_the_other_view_for_the_switch()
    {
        var rig = Make(local: true);

        Assert.Equal("FAST TRAVEL", rig.Flow.LabelFor(MapAction.FastTravel));
        Assert.Equal("PLACE MARKER", rig.Flow.LabelFor(MapAction.PlaceMarker));
        Assert.Equal(MapView.World, rig.Flow.View);
        Assert.Equal("LOCAL MAP", rig.Flow.LabelFor(MapAction.SwitchView));

        Assert.True(rig.Flow.Switch());

        Assert.Equal(MapView.Local, rig.Flow.View);
        Assert.Equal("WORLD MAP", rig.Flow.LabelFor(MapAction.SwitchView));
        Assert.Contains("Transition", rig.Sounds);
    }

    [Fact]
    public void Switching_needs_the_other_map_and_the_models_list_the_world_before_the_local_map()
    {
        var worldOnly = Make();
        Assert.False(worldOnly.Flow.CanSwitch);
        Assert.False(worldOnly.Flow.Switch());
        Assert.Single(worldOnly.Flow.Models);

        var both = Make(local: true);
        Assert.True(both.Flow.CanSwitch);
        Assert.Equal(2, both.Flow.Models.Count);
        Assert.Same(both.Flow.Map, both.Flow.Models[0]);
    }

    [Fact]
    public void A_missing_marker_notice_stays_through_ignored_ticks_and_clears_after_two_seconds_with_one_change()
    {
        var rig = Make();

        Assert.False(rig.Flow.FocusMarker("nope"));
        Assert.Equal(MapTravelFlow.NotFoundText, rig.Flow.Notice);
        rig.Changes = 0;

        rig.Flow.Tick(0);
        rig.Flow.Tick(-1);
        rig.Flow.Tick(double.NaN);
        rig.Flow.Tick(1.5);
        Assert.Equal("MARKER NOT FOUND", rig.Flow.Notice);
        Assert.Equal(0, rig.Changes);

        rig.Flow.Tick(0.5);
        Assert.Equal("", rig.Flow.Notice);
        Assert.Equal(1, rig.Changes);

        rig.Flow.Tick(1);
        Assert.Equal(1, rig.Changes);
    }

    [Fact]
    public void The_verdict_only_asks_the_host_for_discovered_travellable_markers_on_the_world_map()
    {
        var rules = new CountingRules();
        var rig = Make(rules, local: true);

        Assert.Equal(TravelVerdict.No(), rig.Flow.VerdictFor(WorldModel().Marker("blocked")!));
        Assert.Equal(TravelVerdict.No(), rig.Flow.VerdictFor(WorldModel().Marker("fog")!));
        Assert.Equal(TravelVerdict.No(), rig.Flow.VerdictFor(WorldModel().Marker("door")!));
        Assert.Equal(TravelVerdict.No(), rig.Flow.VerdictFor(WorldModel().Marker("way")!));
        Assert.Equal(0, rules.Calls);

        Assert.Equal(TravelVerdict.Yes, rig.Flow.VerdictFor(WorldModel().Marker("far")!));
        Assert.Equal(1, rules.Calls);

        rig.Flow.Switch();
        Assert.Equal(TravelVerdict.No(), rig.Flow.VerdictFor(Marker("location")));
        Assert.Equal(1, rules.Calls);
    }

    [Fact]
    public void A_host_refusal_reason_is_passed_through_the_verdict()
    {
        var rules = new CountingRules { Verdict = TravelVerdict.No("Overburdened") };
        var rig = Make(rules);

        var verdict = rig.Flow.VerdictFor(WorldModel().Marker("far")!);

        Assert.False(verdict.Allowed);
        Assert.Equal("Overburdened", verdict.Reason);
    }

    [Fact]
    public void A_flow_with_no_sources_offers_no_actions_and_ignores_input()
    {
        var flow = new MapTravelFlow();

        Assert.Empty(flow.Actions());
        Assert.Equal("", flow.InstructionText());
        Assert.Null(flow.Map);
        Assert.Null(flow.ContextId);
        Assert.Empty(flow.Models);
        Assert.False(flow.Pick("far"));
        flow.Accept();
        Assert.False(flow.IsModalOpen);
        Assert.True(flow.Handle(MenuInputAction.Accept));
    }
}

public sealed class MusicPlaylistTests
{
    private sealed class SelectionHost(Func<int, int> pick) : IAudioSelectionHost
    {
        public int Pick(int count) => pick(count);
    }

    [Fact]
    public void NoFilesGivesNoTrack() => Assert.Null(MusicPlaylist.Next([], "a.xwm", new SelectionHost(_ => 0)));

    [Fact]
    public void ASingleFileIsPlayedAgain() => Assert.Equal("a.xwm", MusicPlaylist.Next(["a.xwm"], "a.xwm", new SelectionHost(_ => 0)));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void TheFollowUpIsNeverTheTrackThatJustEnded(int roll)
    {
        string[] files = ["a.xwm", "b.xwm", "c.xwm"];
        var next = MusicPlaylist.Next(files, "B.XWM", new SelectionHost(count => Math.Min(roll, count - 1)));
        Assert.NotNull(next);
        Assert.NotEqual("b.xwm", next);
    }

    [Fact]
    public void TheFirstTrackMayBeAnyFile()
    {
        string[] files = ["a.xwm", "b.xwm"];
        Assert.Equal("a.xwm", MusicPlaylist.Next(files, null, new SelectionHost(_ => 0)));
        Assert.Equal("b.xwm", MusicPlaylist.Next(files, null, new SelectionHost(count => count - 1)));
    }

    [Fact]
    public void TheRollIsOnlyAskedForTheRemainingCount()
    {
        int asked = 0;
        MusicPlaylist.Next(["a.xwm", "b.xwm", "c.xwm"], "a.xwm", new SelectionHost(count => { asked = count; return 0; }));
        Assert.Equal(2, asked);
    }

    private const string Stale = "STALE WORLD: 1 of 3 compiled scenes were built against another plugin set";

    [Fact]
    public void NoLimitedLineAndNoNoticeShowsNothing() => Assert.Null(PlayBannerText.Compose(null, null));

    [Fact]
    public void ANoticeAloneIsShownUnchanged() => Assert.Equal(Stale, PlayBannerText.Compose(null, Stale));

    [Fact]
    public void ThePapyrusLimitedLineAloneIsShown() =>
        Assert.Equal(PlayBannerText.PapyrusLimited(), PlayBannerText.Compose(PlayBannerText.PapyrusLimited(), null));

    [Fact]
    public void ADataVerdictNoticeDoesNotOverwriteThePapyrusLimitedLine()
    {
        var text = PlayBannerText.Compose(PlayBannerText.PapyrusLimited(), Stale);
        Assert.StartsWith(PlayBannerText.PapyrusLimited(), text);
        Assert.EndsWith(Stale, text);
    }
}

public class MusicTracksTests
{
    [Fact]
    public void UnplayableTracksAreSkippedAndEachTrackIsTriedAtMostOnce()
    {
        var tried = new List<int>();
        int result = MusicTracks.PlayFirstAvailable(3, 2, i => { tried.Add(i); return i == 1; });
        Assert.Equal(1, result);
        Assert.Equal(new[] { 2, 0, 1 }, tried);
        tried.Clear();
        Assert.Equal(-1, MusicTracks.PlayFirstAvailable(3, 1, i => { tried.Add(i); return false; }));
        Assert.Equal(new[] { 1, 2, 0 }, tried);
        Assert.Equal(-1, MusicTracks.PlayFirstAvailable(0, 0, _ => throw new Exception()));
        tried.Clear();
        Assert.Equal(0, MusicTracks.PlayFirstAvailable(3, -1, i => { tried.Add(i); return i == 0; }));
        Assert.Equal(new[] { 2, 0 }, tried);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(4, 2)]
    public void AdvancePicksADifferentIndexWhenMoreThanOneTrackExists(int count, int current)
    {
        for (int i = 0; i < 32; i++)
        {
            int next = MusicTracks.Advance(count, current);
            Assert.InRange(next, 0, Math.Max(0, count - 1));
            if (count > 1) Assert.NotEqual(current, next);
            else Assert.Equal(0, next);
        }
    }
}

public class PipBoyDataPagesTests
{
    static Quest Open(string id, string? target, bool completed = false) =>
        new(id, "Quest " + id, "Group", "Text", new[] { new QuestObjective(id + "1", "Step") }, completed, MapTarget: target);

    static QuestLogModel Log(IEnumerable<Quest> quests, IEnumerable<Workshop>? workshops = null, IEnumerable<StatEntry>? stats = null) =>
        new(quests, null, workshops is null ? null : new WorkshopLog(workshops), stats is null ? null : new StatisticsLog(stats));

    static Workshop[] Shops() => new[]
    {
        new Workshop("w1", "beta", Rating: 1, MapTarget: "m_beta"),
        new Workshop("w2", "Alpha", Rating: -1, Raiders: true),
        new Workshop("w3", "Charlie", Raiders: true),
        new Workshop("w4", "Delta"),
    };

    [Fact]
    public void Workshops_sort_by_name_ordinally_with_the_attention_suffix_beating_the_raider_one()
    {
        var log = Log(new[] { Open("a", null) }, Shops());
        var view = new WorkshopListView(log);

        Assert.Equal(new[] { "Alpha [NEEDS ATTENTION]", "Charlie [RAIDERS]", "Delta", "beta" },
                     Enumerable.Range(0, view.RowCount).Select(view.RowText));
    }

    [Fact]
    public void Workshop_metrics_run_in_the_fixed_order_with_unknown_values_and_rating_words()
    {
        var shop = new Workshop("w", "Site", new[]
        {
            new WorkshopMetric("Water", 4.25, 1),
            new WorkshopMetric("people", 6, -1),
            new WorkshopMetric("Power", null),
            new WorkshopMetric("Beds", 2.256),
        });

        Assert.Equal(new[]
        {
            "People  6  ALERT", "Food  --", "Water  4.25  RISING", "Power  --", "Defense  --", "Beds  2.26", "Happiness  --",
        }, WorkshopLog.MetricLines(shop));
        Assert.Equal(WorkshopLog.MetricNames.Select(name => name + "  --"), WorkshopLog.MetricLines(new Workshop("x", "Empty")));
    }

    [Fact]
    public void An_empty_workshop_page_says_so()
    {
        var log = Log(new[] { Open("a", null) }, new Workshop[0]);
        var view = new WorkshopListView(log);

        Assert.Equal("NO WORKSHOPS", log.Workshops!.EmptyMessage);
        Assert.Equal("NO WORKSHOPS", view.Summary);
        Assert.Equal(0, view.RowCount);
    }

    [Fact]
    public void Statistics_group_by_category_in_first_appearance_order_and_keep_each_entry()
    {
        var stats = new StatisticsLog(new[]
        {
            new StatEntry("k1", "One", "1", "Zed"),
            new StatEntry("k2", "Two", "2", "Alpha"),
            new StatEntry("k3", "Three", "3", "Zed"),
            new StatEntry("k4", "Four", "4"),
        });

        Assert.Equal(new[] { "Zed", "Alpha", "General" }, stats.Categories.Select(c => c.Name));
        Assert.Equal(new[] { "One", "Three" }, stats.Categories[0].Entries.Select(e => e.Label));
        Assert.Equal(string.Empty, stats.EmptyMessage);
        Assert.Equal("NO STATISTICS", new StatisticsLog().EmptyMessage);
    }

    [Fact]
    public void The_statistics_list_shows_categories_and_counts_and_replacing_data_rebuilds_it()
    {
        var log = Log(new[] { Open("a", null) }, null,
                      new[] { new StatEntry("k1", "One", "1", "Zed"), new StatEntry("k2", "Two", "2", "Zed") });
        var view = new StatisticsListView(log);

        Assert.Equal("Zed", view.RowText(0));
        Assert.Equal("2", view.RowDetail(0));
        Assert.Equal("1 categories", view.Summary);

        log.Statistics!.Replace(new[] { new StatEntry("k9", "Nine", "9", "Beta") });

        Assert.Equal("Beta", view.RowText(0));
        Assert.Equal("Beta", view.Selected!.Name);
    }

    [Fact]
    public void The_sub_tab_list_grows_only_with_the_pages_the_log_offers()
    {
        var plain = new QuestListView(Log(new[] { Open("a", null) }));
        var stats = new QuestListView(Log(new[] { Open("a", null) }, null, new[] { new StatEntry("k", "One", "1") }));
        var both = new QuestListView(Log(new[] { Open("a", null) }, Shops(), new[] { new StatEntry("k", "One", "1") }));

        Assert.Equal(new[] { "Active", "Completed", "All", "Notes" }, plain.Tabs);
        Assert.Equal(new[] { "Active", "Completed", "All", "Notes", "Statistics" }, stats.Tabs);
        Assert.Equal(new[] { "Active", "Completed", "All", "Notes", "Workshops", "Statistics" }, both.Tabs);
    }

    [Fact]
    public void Selecting_the_workshop_and_statistics_tabs_switches_the_page_and_back()
    {
        var log = Log(new[] { Open("a", null) }, Shops(), new[] { new StatEntry("k", "One", "1") });
        var view = new QuestListView(log);

        view.SelectTab(4);
        Assert.Equal(DataPage.Workshops, log.Page);
        Assert.Equal(4, view.TabIndex);

        view.SelectTab(5);
        Assert.Equal(DataPage.Statistics, log.Page);
        Assert.Equal(5, view.TabIndex);

        view.SelectTab(0);
        Assert.Equal(DataPage.Quests, log.Page);
        Assert.Equal(0, view.TabIndex);
    }

    [Fact]
    public void Statistics_without_workshops_sit_at_the_fifth_tab()
    {
        var log = Log(new[] { Open("a", null) }, null, new[] { new StatEntry("k", "One", "1") });
        var view = new QuestListView(log);

        view.SelectTab(4);

        Assert.Equal(DataPage.Statistics, log.Page);
        Assert.Equal(4, view.TabIndex);
    }

    [Fact]
    public void Keys_and_search_reach_workshops_and_statistics()
    {
        var log = Log(new[] { Open("a", null) }, Shops(), new[] { new StatEntry("k", "One", "1", "Zed") });

        var hit = Assert.Single(log.Search(ListSearch.Tokenize("charlie")));
        Assert.Equal("workshop:w3", hit.Key);

        Assert.True(log.Select("workshop:w3"));
        Assert.Equal(DataPage.Workshops, log.Page);
        Assert.Equal("workshop:w3", log.CurrentKey);

        Assert.True(log.Select("stats:Zed"));
        Assert.Equal(DataPage.Statistics, log.Page);
        Assert.Equal("stats:Zed", log.CurrentKey);

        Assert.False(log.Select("workshop:nope"));
        Assert.False(log.Select("stats:nope"));
        Assert.Equal(DataPage.Statistics, log.Page);
    }

    [Fact]
    public void Show_on_map_tracks_the_quest_first_then_raises_the_request_each_time()
    {
        var log = Log(new[] { Open("a", "m_a") });
        var view = new QuestListView(log);
        var commands = new List<QuestEvent>();
        var requests = new List<ShowOnMapResult>();
        view.Command += commands.Add;
        view.MapRequested += requests.Add;

        Assert.True(view.ShowOnMap());

        Assert.Equal("a", log.TrackedId);
        Assert.Equal(new[] { new QuestEvent(QuestEventKind.Track, "a") }, commands);
        Assert.Equal(new[] { "m_a" }, requests.Select(r => r.TargetId));

        Assert.True(view.ShowOnMap());

        Assert.Equal("a", log.TrackedId);
        Assert.Single(commands);
        Assert.Equal(2, requests.Count);
    }

    [Fact]
    public void Show_on_map_is_refused_without_a_target_or_for_a_completed_quest()
    {
        var none = new QuestListView(Log(new[] { Open("a", null) }));
        var done = Log(new[] { Open("a", "m_a", completed: true) });
        done.SetStatusFilter(QuestStatusFilter.All);
        var finished = new QuestListView(done);

        Assert.False(none.ShowOnMap());
        Assert.False(none.Handle(MenuInputAction.Compare));
        Assert.DoesNotContain(none.Hints, h => h.Action == MenuInputAction.Compare);
        Assert.False(finished.ShowOnMap());
        Assert.Null(done.TrackedId);
    }

    [Fact]
    public void The_compare_key_runs_show_on_map_and_its_hint_appears_only_with_a_target()
    {
        var log = Log(new[] { Open("a", "m_a") });
        var view = new QuestListView(log);
        var requests = new List<ShowOnMapResult>();
        view.MapRequested += requests.Add;

        Assert.Contains(new MenuHint(MenuInputAction.Compare, "Show on map"), view.Hints);
        Assert.True(view.Handle(MenuInputAction.Compare));
        Assert.Single(requests);
    }

    [Fact]
    public void A_workshop_shows_on_map_without_tracking_anything()
    {
        var log = Log(new[] { Open("a", "m_a") }, Shops());
        var view = new WorkshopListView(log);
        var requests = new List<ShowOnMapResult>();
        view.MapRequested += requests.Add;
        log.SetPage(DataPage.Workshops);

        Assert.True(view.Select(3));
        Assert.Contains(new MenuHint(MenuInputAction.Compare, "Show on map"), view.Hints);
        Assert.True(view.Handle(MenuInputAction.Accept));

        Assert.Equal(new[] { "m_beta" }, requests.Select(r => r.TargetId));
        Assert.Null(requests[0].Tracked);
        Assert.Null(log.TrackedId);

        Assert.True(view.Select(0));
        Assert.False(view.ShowOnMap());
        Assert.DoesNotContain(view.Hints, h => h.Action == MenuInputAction.Compare);
    }

    [Fact]
    public void A_failed_map_jump_neither_tracks_the_quest_nor_raises_the_request()
    {
        var log = Log(new[] { Open("a", "m_a") });
        var view = new QuestListView(log);
        var commands = new List<QuestEvent>();
        var requests = new List<ShowOnMapResult>();
        view.Command += commands.Add;
        view.MapRequested += requests.Add;
        var asked = new List<string>();
        view.MapJump = target =>
        {
            asked.Add(target);
            return false;
        };

        Assert.False(view.ShowOnMap());

        Assert.Equal(new[] { "m_a" }, asked);
        Assert.Null(log.TrackedId);
        Assert.Empty(commands);
        Assert.Empty(requests);
    }

    [Fact]
    public void A_successful_map_jump_tracks_the_quest_and_raises_the_request()
    {
        var log = Log(new[] { Open("a", "m_a") });
        var view = new QuestListView(log);
        var commands = new List<QuestEvent>();
        var requests = new List<ShowOnMapResult>();
        view.Command += commands.Add;
        view.MapRequested += requests.Add;
        view.MapJump = _ => true;

        Assert.True(view.ShowOnMap());

        Assert.Equal("a", log.TrackedId);
        Assert.Single(commands);
        Assert.Single(requests);
    }

    [Fact]
    public void A_failed_workshop_jump_raises_nothing()
    {
        var log = Log(new[] { Open("a", null) }, Shops());
        var view = new WorkshopListView(log);
        var requests = new List<ShowOnMapResult>();
        view.MapRequested += requests.Add;
        view.MapJump = _ => false;
        log.SetPage(DataPage.Workshops);
        view.Select(3);

        Assert.False(view.ShowOnMap());
        Assert.Empty(requests);
    }

    [Fact]
    public void A_workshop_without_a_target_offers_no_show_on_map_hint_at_all()
    {
        var log = Log(new[] { Open("a", null) }, Shops());
        var view = new WorkshopListView(log);
        log.SetPage(DataPage.Workshops);

        view.Select(3);
        Assert.Contains(view.Hints, h => h.Action == MenuInputAction.Accept && h.Label == "Show on map");

        view.Select(0);
        Assert.DoesNotContain(view.Hints, h => h.Action == MenuInputAction.Accept);
        Assert.DoesNotContain(view.Hints, h => h.Label == "Show on map");
    }
}

public class PipBoyDataTabsTests
{
    static QuestLogModel Log(bool workshops, bool statistics) =>
        new(Enumerable.Empty<Quest>(), null, workshops ? new WorkshopLog() : null,
            statistics ? new StatisticsLog(new[] { new StatEntry("k1", "One", "1", "Zed") }) : null);

    [Fact]
    public void Tab_names_append_workshops_then_statistics_only_when_those_logs_exist()
    {
        Assert.Equal(new[] { "Active", "Completed", "All", "Notes" }, DataTabs.Of(Log(false, false)));
        Assert.Equal(new[] { "Active", "Completed", "All", "Notes", "Workshops" }, DataTabs.Of(Log(true, false)));
        Assert.Equal(new[] { "Active", "Completed", "All", "Notes", "Statistics" }, DataTabs.Of(Log(false, true)));
        Assert.Equal(new[] { "Active", "Completed", "All", "Notes", "Workshops", "Statistics" }, DataTabs.Of(Log(true, true)));
    }

    [Fact]
    public void Quest_pages_index_by_status_filter_and_the_other_pages_follow_the_notes_tab()
    {
        var log = Log(true, true);

        Assert.Equal(0, DataTabs.IndexOf(log));
        log.SetStatusFilter(QuestStatusFilter.Completed);
        Assert.Equal(1, DataTabs.IndexOf(log));
        log.SetStatusFilter(QuestStatusFilter.All);
        Assert.Equal(2, DataTabs.IndexOf(log));

        log.SetPage(DataPage.Notes);
        Assert.Equal(3, DataTabs.IndexOf(log));
        log.SetPage(DataPage.Workshops);
        Assert.Equal(4, DataTabs.IndexOf(log));
        log.SetPage(DataPage.Statistics);
        Assert.Equal(5, DataTabs.IndexOf(log));
    }

    [Fact]
    public void The_statistics_tab_moves_up_one_slot_when_there_is_no_workshops_tab()
    {
        var log = Log(false, true);

        log.SetPage(DataPage.Statistics);

        Assert.Equal(4, DataTabs.IndexOf(log));
    }

    [Fact]
    public void Applying_a_status_tab_sets_the_filter_and_returns_to_the_quests_page()
    {
        var log = Log(true, true);
        log.SetPage(DataPage.Notes);

        DataTabs.Apply(log, 1);

        Assert.Equal(DataPage.Quests, log.Page);
        Assert.Equal(QuestStatusFilter.Completed, log.StatusFilter);

        DataTabs.Apply(log, 2);

        Assert.Equal(QuestStatusFilter.All, log.StatusFilter);
        Assert.Equal(DataPage.Quests, log.Page);
    }

    [Fact]
    public void Applying_the_notes_workshops_and_statistics_tabs_switches_page_by_name()
    {
        var log = Log(false, true);

        DataTabs.Apply(log, 3);
        Assert.Equal(DataPage.Notes, log.Page);

        DataTabs.Apply(log, 4);
        Assert.Equal(DataPage.Statistics, log.Page);

        var both = Log(true, true);
        DataTabs.Apply(both, 4);
        Assert.Equal(DataPage.Workshops, both.Page);
        DataTabs.Apply(both, 5);
        Assert.Equal(DataPage.Statistics, both.Page);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    [InlineData(99)]
    public void Applying_an_out_of_range_tab_changes_nothing(int index)
    {
        var log = Log(false, false);
        log.SetStatusFilter(QuestStatusFilter.Completed);
        log.SetPage(DataPage.Notes);

        DataTabs.Apply(log, index);

        Assert.Equal(DataPage.Notes, log.Page);
        Assert.Equal(QuestStatusFilter.Completed, log.StatusFilter);
    }
}

public class PipBoyFooterTests
{
    sealed class FakeStatus : IPipBoyStatusSource
    {
        public double? Health { get; set; }

        public double? MaxHealth { get; set; }

        public int? Level { get; set; }

        public double? LevelProgress { get; set; }

        public double? ActionPoints { get; set; }

        public double? MaxActionPoints { get; set; }

        public double? CarryWeight { get; set; }

        public double? CarryCapacity { get; set; }

        public long? Caps { get; set; }

        public DateTime? WorldTime { get; set; }

        public string? Location { get; set; }
    }

    [Fact]
    public void Stats_bar_floors_values_and_shows_only_the_level_number()
    {
        var source = new FakeStatus
        {
            Health = 87.9, MaxHealth = 120.4, Level = 7, LevelProgress = 0.425, ActionPoints = 59.9, MaxActionPoints = 60,
        };

        Assert.Equal(new[] { "HP  87/120", "LEVEL 7", "AP  59/60" }, PipBoyFooter.Segments(PipBoyTab.Stats, source));
        Assert.Equal("HP  87/120    LEVEL 7    AP  59/60", PipBoyFooter.Text(PipBoyTab.Stats, source));
    }

    [Fact]
    public void Stats_bar_never_shows_negative_health_and_prints_dashes_for_unknown_values()
    {
        var source = new FakeStatus { Health = -4, MaxHealth = null, Level = null };

        Assert.Equal(new[] { "HP  0/--", "LEVEL --", "AP  --/--" }, PipBoyFooter.Segments(PipBoyTab.Stats, source));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    public void Action_points_show_dashes_when_the_maximum_is_missing_or_zero(double? max)
    {
        var source = new FakeStatus { ActionPoints = 30, MaxActionPoints = max };

        Assert.Equal("AP  --/--", PipBoyFooter.Segments(PipBoyTab.Stats, source)[2]);
    }

    [Fact]
    public void Inventory_bar_shows_weight_with_capacity_and_caps()
    {
        var source = new FakeStatus { CarryWeight = 140.7, CarryCapacity = 200, Caps = 1234 };

        Assert.Equal(new[] { "140/200", "1234" }, PipBoyFooter.Segments(PipBoyTab.Inventory, source));
    }

    [Fact]
    public void Inventory_bar_drops_the_capacity_when_unknown_and_caps_out_at_one_million()
    {
        var source = new FakeStatus { CarryWeight = 12, CarryCapacity = null, Caps = 1_000_000 };

        Assert.Equal(new[] { "12", "1000000+" }, PipBoyFooter.Segments(PipBoyTab.Inventory, source));

        source.Caps = 999_999;
        Assert.Equal("999999", PipBoyFooter.Segments(PipBoyTab.Inventory, source)[1]);

        source.Caps = null;
        source.CarryWeight = null;
        Assert.Equal(new[] { "--", "--" }, PipBoyFooter.Segments(PipBoyTab.Inventory, source));
    }

    [Theory]
    [InlineData(0, 5, "12:05 AM")]
    [InlineData(9, 30, "9:30 AM")]
    [InlineData(12, 0, "12:00 PM")]
    [InlineData(23, 59, "11:59 PM")]
    public void Data_bar_uses_a_twelve_hour_clock(int hour, int minute, string expected)
    {
        var source = new FakeStatus { WorldTime = new DateTime(2287, 10, 23, hour, minute, 0) };

        Assert.Equal(new[] { "10.23.2287", expected }, PipBoyFooter.Segments(PipBoyTab.Data, source));
    }

    [Fact]
    public void Map_bar_adds_the_location_only_when_one_is_known()
    {
        var source = new FakeStatus { WorldTime = new DateTime(2287, 1, 2, 15, 4, 0), Location = "Sample Town" };

        Assert.Equal(new[] { "1.2.2287", "3:04 PM", "Sample Town" }, PipBoyFooter.Segments(PipBoyTab.Map, source));

        source.Location = " ";
        Assert.Equal(2, PipBoyFooter.Segments(PipBoyTab.Map, source).Count);
    }

    [Fact]
    public void Time_is_dashes_when_the_world_clock_is_unknown()
    {
        var source = new FakeStatus();

        Assert.Equal(new[] { "--.--.----", "--:-- --" }, PipBoyFooter.Segments(PipBoyTab.Data, source));
    }

    [Fact]
    public void Radio_bar_is_empty_and_a_missing_source_prints_dashes()
    {
        Assert.Empty(PipBoyFooter.Segments(PipBoyTab.Radio, new FakeStatus()));
        Assert.Empty(PipBoyFooter.Segments(PipBoyTab.Radio, null));
        Assert.Equal(new[] { "--" }, PipBoyFooter.Segments(PipBoyTab.Stats, null));
        Assert.Equal(string.Empty, PipBoyFooter.Text(PipBoyTab.Radio, null));
    }

    [Theory]
    [InlineData(0.57)]
    [InlineData(1.0)]
    [InlineData(null)]
    public void Level_text_carries_no_experience_percentage(double? progress)
    {
        var source = new FakeStatus { Level = 3, LevelProgress = progress };

        Assert.Equal("LEVEL 3", PipBoyFooter.Segments(PipBoyTab.Stats, source)[1]);
    }

    [Fact]
    public void Date_is_unpadded_month_and_day()
    {
        var source = new FakeStatus { WorldTime = new DateTime(2287, 3, 5, 8, 0, 0) };

        Assert.Equal("3.5.2287", PipBoyFooter.Segments(PipBoyTab.Data, source)[0]);
    }
}

public sealed class PipboyHintsTests
{
    private static readonly SwfTranslations Words = SwfTranslations.Parse(
        Encoding.UTF8.GetBytes("$SORT\tsort-text\n$FAV\tfav-text\n$Show on Map\tmap-text\n$TuneToStation\ttune-text\n$RadioOff\toff-text\n$SHOW EFFECTS\tshow-text\n"));

    private static IReadOnlyList<MenuHint> Real(PipBoyTab tab, params MenuHint[] hints) => PipboyHints.Real(tab, hints, Words);

    [Fact]
    public void Inventory_keeps_sort_and_favourite_with_the_translated_labels_and_drops_the_ge_only_ones()
    {
        var real = Real(PipBoyTab.Inventory,
            new MenuHint(MenuInputAction.Accept, "Actions"),
            new MenuHint(MenuInputAction.Back, "Back"),
            new MenuHint(MenuInputAction.Sort, "Sort: Name ascending"),
            new MenuHint(MenuInputAction.Compare, "Hide compare"),
            new MenuHint(MenuInputAction.Favourite, "Remove favourite"),
            new MenuHint(MenuInputAction.Search, "Search all"),
            new MenuHint(MenuInputAction.TabPrev, "Previous: STAT"),
            new MenuHint(MenuInputAction.TabNext, "Next: DATA"));

        Assert.Equal(new[] { (MenuInputAction.Sort, "sort-text"), (MenuInputAction.Favourite, "fav-text") }, real.Select(h => (h.Action, h.Label)));
    }

    [Fact]
    public void Inventory_quantity_prompt_maps_to_the_accept_and_cancel_keys()
    {
        var real = Real(PipBoyTab.Inventory, new MenuHint(MenuInputAction.Accept, "Accept"), new MenuHint(MenuInputAction.Back, "Cancel"));

        Assert.Equal(new[] { (MenuInputAction.Accept, SwfBindings.Clean(PipboyHints.AcceptKey)), (MenuInputAction.Back, SwfBindings.Clean(PipboyHints.CancelKey)) }, real.Select(h => (h.Action, h.Label)));
    }

    [Fact]
    public void Quests_and_workshops_show_on_map_uses_the_real_label_on_the_data_tab_only()
    {
        Assert.Equal("map-text", Assert.Single(Real(PipBoyTab.Data, new MenuHint(MenuInputAction.Compare, "Show on map"))).Label);
        Assert.Equal("map-text", Assert.Single(Real(PipBoyTab.Data, new MenuHint(MenuInputAction.Accept, "Show on map"))).Label);
        Assert.Empty(Real(PipBoyTab.Stats, new MenuHint(MenuInputAction.Compare, "Show on map")));
    }

    [Fact]
    public void Workshop_accept_and_compare_show_on_map_collapse_to_one_hint()
    {
        var real = Real(PipBoyTab.Data, new MenuHint(MenuInputAction.Accept, "Show on map"), new MenuHint(MenuInputAction.Compare, "Show on map"));

        var only = Assert.Single(real);
        Assert.Equal((MenuInputAction.Accept, "map-text"), (only.Action, only.Label));
    }

    [Fact]
    public void Tracking_toggle_maps_to_the_toggle_active_key_and_falls_back_to_the_cleaned_key()
    {
        var real = Assert.Single(Real(PipBoyTab.Data, new MenuHint(MenuInputAction.Accept, "Stop tracking")));

        Assert.Equal(SwfBindings.Clean(PipboyHints.ToggleActiveKey), real.Label);
    }

    [Fact]
    public void Radio_uses_tune_and_radio_off()
    {
        Assert.Equal("tune-text", Assert.Single(Real(PipBoyTab.Radio, new MenuHint(MenuInputAction.Accept, "Play"))).Label);
        Assert.Equal("off-text", Assert.Single(Real(PipBoyTab.Radio, new MenuHint(MenuInputAction.Accept, "Stop"))).Label);
    }

    [Fact]
    public void Stats_effects_toggle_maps_to_show_and_hide_effects_and_rank_and_use_hints_drop()
    {
        Assert.Equal("show-text", Assert.Single(Real(PipBoyTab.Stats, new MenuHint(MenuInputAction.Favourite, "Show effects"))).Label);
        Assert.Equal(SwfBindings.Clean(PipboyHints.HideEffectsKey), Assert.Single(Real(PipBoyTab.Stats, new MenuHint(MenuInputAction.Favourite, "Hide effects"))).Label);
        Assert.Empty(Real(PipBoyTab.Stats,
            new MenuHint(MenuInputAction.Accept, "Use"),
            new MenuHint(MenuInputAction.Favourite, "Next rank"),
            new MenuHint(MenuInputAction.Compare, "Previous rank")));
    }

    [Fact]
    public void The_map_tab_has_no_real_hint_mapping_yet()
    {
        Assert.Empty(Real(PipBoyTab.Map, new MenuHint(MenuInputAction.Accept, "Choose"), new MenuHint(MenuInputAction.Back, "Cancel"), new MenuHint(MenuInputAction.Compare, "Find player")));
    }
}

public class PipboyInvArtTests
{
    private const string Info = "Menu_mc/BottomBar_mc/Info_mc/";
    private const string Carousel = "Menu_mc/Header_mc/TabHeader_mc/AlphaHolder/";

    private static InventoryListView ViewOf(params InventoryItem[] items) => new(new InventoryModel(items));

    private static InventoryItem Item(string id, string category, double weight = 1, double value = 10, int count = 1, bool equipped = false) =>
        new(id, "Item " + id, category, weight, value, count, equipped);

    private static InventoryListView Numbered(int count)
    {
        var items = Enumerable.Range(0, count).Select(i => Item($"i{i:00}", "Cat A")).ToArray();
        return ViewOf(items);
    }

    [Fact]
    public void ShellBindsTheFooterSegmentsInOrderAndHidesTheSlotsTheInventoryDoesNotUse()
    {
        var source = new SamplePlayerStatus();
        var segments = PipBoyFooter.Segments(PipBoyTab.Inventory, source);
        var b = PipboyInvArt.Shell(ViewOf(Item("a", "Cat A")), source);
        Assert.Equal(2, segments.Count);
        Assert.Equal(segments[0], b.Text[Info + "HP_tf"]);
        Assert.Equal(segments[1], b.Text[Info + "LVL_tf"]);
        Assert.DoesNotContain(Info + "HP_tf", b.Hide);
        Assert.DoesNotContain(Info + "LVL_tf", b.Hide);
        Assert.Contains(Info + "AP_tf", b.Hide);
        Assert.False(b.Text.ContainsKey(Info + "AP_tf"));
        Assert.Contains(Info + "XPMeter_mc", b.Hide);
        Assert.Empty(b.FillX);
        Assert.Contains("Menu_mc/Header_mc/LeftTriggerButton_mc", b.Hide);
        Assert.Contains("Menu_mc/Header_mc/RightTriggerButton_mc", b.Hide);
    }

    [Fact]
    public void ShellShowsDashesWithoutAStatusSource()
    {
        var b = PipboyInvArt.Shell(ViewOf(Item("a", "Cat A")), null);
        Assert.Equal(PipBoyFooter.Unknown, b.Text[Info + "HP_tf"]);
        Assert.Contains(Info + "LVL_tf", b.Hide);
        Assert.Contains(Info + "AP_tf", b.Hide);
    }

    [Fact]
    public void ShellFillsTheTabCarouselAroundTheCurrentTabAndWrapsAtTheEnds()
    {
        var view = ViewOf(Item("a", "Cat A"), Item("b", "Cat B"), Item("c", "Cat C"));
        Assert.Equal(new[] { "All", "Cat A", "Cat B", "Cat C", "Favourites" }, view.Tabs);
        var b = PipboyInvArt.Shell(view, null);
        Assert.Equal("ALL", b.Text[Carousel + "Selected/textField_tf"]);
        Assert.Equal("CAT A", b.Text[Carousel + "RightOne/textField_tf"]);
        Assert.Equal("CAT B", b.Text[Carousel + "RightTwo/textField_tf"]);
        Assert.Equal("FAVOURITES", b.Text[Carousel + "LeftOne/textField_tf"]);
        Assert.Equal("CAT C", b.Text[Carousel + "LeftTwo/textField_tf"]);
        view.SelectTab(2);
        b = PipboyInvArt.Shell(view, null);
        Assert.Equal("CAT B", b.Text[Carousel + "Selected/textField_tf"]);
        Assert.Equal("CAT C", b.Text[Carousel + "RightOne/textField_tf"]);
        Assert.Equal("CAT A", b.Text[Carousel + "LeftOne/textField_tf"]);
    }

    [Fact]
    public void ShellHidesCarouselSlotsThatWouldRepeatATab()
    {
        var view = ViewOf();
        Assert.Equal(2, view.Tabs.Count);
        var b = PipboyInvArt.Shell(view, null);
        Assert.Equal("ALL", b.Text[Carousel + "Selected/textField_tf"]);
        Assert.Equal("FAVOURITES", b.Text[Carousel + "RightOne/textField_tf"]);
        foreach (var slot in new[] { "LeftOne", "RightTwo", "LeftTwo" })
        {
            Assert.Contains(Carousel + slot, b.Hide);
            Assert.False(b.Text.ContainsKey(Carousel + slot + "/textField_tf"));
        }
    }

    [Fact]
    public void PageListsTheVisibleItemsMarksTheCursorAndAppendsTheSortDetail()
    {
        var view = ViewOf(Item("a", "Cat A", weight: 2.5, count: 3), Item("b", "Cat A", equipped: true), Item("c", "Cat B"));
        view.Select(1);
        var b = PipboyInvArt.Page(view);
        var rows = b.Lists["List_mc"];
        Assert.Equal(new[] { "Item a (3)  2.5 wt", "Item b (equipped)  1 wt", "Item c  1 wt" }, rows.Select(r => r.Text));
        Assert.Equal(new[] { false, true, false }, rows.Select(r => r.Selected));
        view.Inventory.SetSort(InventorySort.Value);
        Assert.Equal("Item a (3)  10", PipboyInvArt.Page(view).Lists["List_mc"][0].Text);
    }

    [Fact]
    public void PageFollowsTheCategoryTabAndTheFavouritesFilter()
    {
        var view = ViewOf(Item("a", "Cat A"), Item("b", "Cat B"), Item("c", "Cat B"));
        view.SelectTab(2);
        Assert.Equal(new[] { "Item b", "Item c" }, PipboyInvArt.Page(view).Lists["List_mc"].Select(r => r.Text.Split("  ")[0]));
        view.SelectTab(view.Tabs.Count - 1);
        Assert.Empty(PipboyInvArt.Page(view).Lists["List_mc"]);
        view.SelectTab(0);
        view.Select(2);
        Assert.Equal(new InventoryEvent(InventoryEventKind.AssignFavourite, "c", 1, 1), view.Inventory.ToggleFavouriteCurrent());
        view.SelectTab(view.Tabs.Count - 1);
        Assert.Equal(new[] { "Item c" }, PipboyInvArt.Page(view).Lists["List_mc"].Select(r => r.Text.Split("  ")[0]));
    }

    [Fact]
    public void PageHidesTheTemplateListsAndBorderAndTheScrollChevronsThatHaveNothingToShow()
    {
        var b = PipboyInvArt.Page(Numbered(3));
        Assert.Contains("ComponentList_mc", b.Hide);
        Assert.Contains("ComponentOwnersList_mc", b.Hide);
        Assert.Contains("List_mc/border", b.Hide);
        Assert.Contains("List_mc/ScrollUp", b.Hide);
        Assert.Contains("List_mc/ScrollDown", b.Hide);
        Assert.DoesNotContain("List_mc", b.Hide);
    }

    [Fact]
    public void PageWindowsLongListsToNineRowsAroundTheCursorAndShowsTheMatchingChevrons()
    {
        var view = Numbered(20);
        var b = PipboyInvArt.Page(view);
        Assert.Equal(SwfBindings.ListRows, b.Lists["List_mc"].Count);
        Assert.Equal("Item i00", b.Lists["List_mc"][0].Text.Split("  ")[0]);
        Assert.Contains("List_mc/ScrollUp", b.Hide);
        Assert.DoesNotContain("List_mc/ScrollDown", b.Hide);
        view.Select(12);
        b = PipboyInvArt.Page(view);
        var rows = b.Lists["List_mc"];
        Assert.Equal(SwfBindings.ListRows, rows.Count);
        Assert.Equal("Item i12", rows.Single(r => r.Selected).Text.Split("  ")[0]);
        Assert.Equal("Item i04", rows[0].Text.Split("  ")[0]);
        Assert.DoesNotContain("List_mc/ScrollUp", b.Hide);
        Assert.DoesNotContain("List_mc/ScrollDown", b.Hide);
        view.Select(19);
        b = PipboyInvArt.Page(view);
        Assert.DoesNotContain("List_mc/ScrollUp", b.Hide);
        Assert.Contains("List_mc/ScrollDown", b.Hide);
    }

    [Fact]
    public void PageOfAnEmptyInventoryHasNoRowsAndNoChevrons()
    {
        var b = PipboyInvArt.Page(ViewOf());
        Assert.Empty(b.Lists["List_mc"]);
        Assert.Contains("List_mc/ScrollUp", b.Hide);
        Assert.Contains("List_mc/ScrollDown", b.Hide);
    }
}

public class PipBoyInventoryTests
{
    static InventoryItem[] Items() => new[]
    {
        new InventoryItem("rifle", "Hunting Rifle", "Weapons", 6, 100, Recent: 5, Equippable: true,
                          Stats: new[] { new ItemStat("damage", 20) }),
        new InventoryItem("pistol", "Plain Pistol", "Weapons", 3, 45, Equipped: true, Recent: 2, Equippable: true,
                          Stats: new[] { new ItemStat("damage", 12), new ItemStat("spread", 4, false) }),
        new InventoryItem("tonic", "Tonic", "Aid", 0.5, 40, Count: 5, Recent: 3, Usable: true),
        new InventoryItem("coat", "Leather Coat", "Apparel", 8, 30, Recent: 4, EquipSlot: "body", Equippable: true),
        new InventoryItem("hat", "Cap", "Apparel", 1, 10, Recent: 9, EquipSlot: "head", Equippable: true),
        new InventoryItem("junk", "Scrap Metal", "Misc", 1, 2, Count: 10, Recent: 1),
    };

    static InventoryModel Make(int slots = 8, IFavouriteStore? store = null) => new(Items(), slots, store);

    static string[] Ids(InventoryModel model) => model.View.Visible.Select(i => i.Id).ToArray();

    [Fact]
    public void Default_order_is_name_ascending_ignoring_case()
    {
        Assert.Equal(new[] { "hat", "rifle", "coat", "pistol", "junk", "tonic" }, Ids(Make()));
    }

    [Fact]
    public void Each_sort_key_orders_by_its_own_field_with_a_sensible_default_direction()
    {
        var model = Make();

        model.SetSort(InventorySort.Weight);
        Assert.Equal(new[] { "tonic", "hat", "junk", "pistol", "rifle", "coat" }, Ids(model));

        model.SetSort(InventorySort.Value);
        Assert.Equal(new[] { "rifle", "pistol", "tonic", "coat", "hat", "junk" }, Ids(model));

        model.SetSort(InventorySort.ValuePerWeight);
        Assert.Equal(new[] { "tonic", "rifle", "pistol", "hat", "coat", "junk" }, Ids(model));

        model.SetSort(InventorySort.Recent);
        Assert.Equal(new[] { "hat", "rifle", "coat", "tonic", "pistol", "junk" }, Ids(model));

        model.SetSort(InventorySort.Recent, false);
        Assert.Equal(new[] { "junk", "pistol", "tonic", "coat", "rifle", "hat" }, Ids(model));
    }

    [Fact]
    public void Value_per_weight_handles_weightless_items_without_dividing_by_zero()
    {
        Assert.Equal(double.PositiveInfinity, new InventoryItem("a", "A", "Misc", 0, 5).ValuePerWeight);
        Assert.Equal(0.0, new InventoryItem("b", "B", "Misc", 0, 0).ValuePerWeight);
        Assert.Equal(4.0, new InventoryItem("c", "C", "Misc", 2, 8).ValuePerWeight);
    }

    [Fact]
    public void Category_filter_text_filter_and_category_cycling_narrow_the_list()
    {
        var model = Make();

        model.SetCategory("Weapons");
        Assert.Equal(new[] { "rifle", "pistol" }, Ids(model));

        model.SetCategory(null);
        model.SetSearch("apparel");
        Assert.Equal(new[] { "hat", "coat" }, Ids(model));

        model.SetSearch("rifle");
        Assert.Equal(new[] { "rifle" }, Ids(model));

        model.SetSearch(null);
        Assert.Equal(new[] { "Weapons", "Aid", "Apparel", "Misc" }, model.Categories);
    }

    [Fact]
    public void Burden_sums_weight_times_count_and_reports_over_encumbrance()
    {
        var model = Make();
        model.Capacity = 30;

        Assert.Equal(30.5, model.Burden.Carried);
        Assert.True(model.Burden.IsOverEncumbered);
        Assert.Equal(-0.5, model.Burden.Remaining);

        model.Capacity = 100;
        Assert.False(model.Burden.IsOverEncumbered);
        Assert.Equal(69.5, model.Burden.Remaining);

        model.SetCount("junk", 4);
        Assert.Equal(24.5, model.Burden.Carried);
    }

    [Fact]
    public void Compare_shows_candidate_against_the_equipped_item_of_the_same_slot()
    {
        var model = Make();
        model.Select("rifle");

        var view = model.CompareWithEquipped();

        Assert.NotNull(view);
        Assert.Equal(new[] { "damage", "spread", "Weight", "Value" }, view!.Rows.Select(r => r.Name));
        var damage = view.Rows[0];
        Assert.Equal(12.0, damage.Left);
        Assert.Equal(20.0, damage.Right);
        Assert.True(damage.RightIsBetter);
        var spread = view.Rows[1];
        Assert.Equal(4.0, spread.Left);
        Assert.Equal(0.0, spread.Right);
        Assert.True(spread.RightIsBetter);
        Assert.True(view.Rows[2].RightIsWorse);
        Assert.True(view.Rows[3].RightIsBetter);
    }

    [Fact]
    public void Compare_is_absent_for_equipped_items_non_equippables_and_slots_with_nothing_worn()
    {
        var model = Make();

        model.Select("pistol");
        Assert.Null(model.CompareWithEquipped());
        model.Select("tonic");
        Assert.Null(model.CompareWithEquipped());
        model.Select("coat");
        Assert.Null(model.CompareWithEquipped());
        model.SetEquipped("hat", true);
        Assert.Null(model.CompareWithEquipped());
    }

    [Fact]
    public void Equipping_replaces_the_item_worn_in_the_same_slot_only()
    {
        var model = Make();
        model.SetEquipped("hat", true);

        model.SetEquipped("rifle", true);

        Assert.True(model.Items.Single(i => i.Id == "rifle").Equipped);
        Assert.False(model.Items.Single(i => i.Id == "pistol").Equipped);
        Assert.True(model.Items.Single(i => i.Id == "hat").Equipped);
    }

    [Fact]
    public void Commands_are_plain_events_and_do_not_change_the_inventory()
    {
        var model = Make();

        model.Select("rifle");
        Assert.Equal(new InventoryEvent(InventoryEventKind.Equip, "rifle"), model.Equip());
        Assert.False(model.Items.Single(i => i.Id == "rifle").Equipped);

        model.Select("pistol");
        Assert.Equal(new InventoryEvent(InventoryEventKind.Unequip, "pistol"), model.Unequip());
        Assert.Null(model.Equip());

        model.Select("tonic");
        Assert.Equal(new InventoryEvent(InventoryEventKind.Use, "tonic"), model.Use());
        Assert.Null(model.Equip());

        model.Select("junk");
        Assert.Null(model.Use());
        Assert.Equal(5, model.Items.Single(i => i.Id == "tonic").Count);
    }

    [Fact]
    public void Drop_clamps_the_count_and_refuses_equipped_items_and_non_positive_counts()
    {
        var model = Make();
        model.Select("junk");

        Assert.Equal(new InventoryEvent(InventoryEventKind.Drop, "junk", 3), model.Drop(3));
        Assert.Equal(new InventoryEvent(InventoryEventKind.Drop, "junk", 10), model.Drop(99));
        Assert.Equal(new InventoryEvent(InventoryEventKind.Drop, "junk", 1), model.Drop());
        Assert.Null(model.Drop(0));
        Assert.Null(model.Drop(-2));

        model.Select("pistol");
        Assert.Null(model.Drop());
    }

    [Fact]
    public void Removing_the_last_of_an_item_drops_it_from_the_list_and_frees_its_favourite_slot()
    {
        var model = Make();
        model.Select("tonic");
        model.AssignFavourite(2);

        model.SetCount("tonic", 0);

        Assert.DoesNotContain("tonic", Ids(model));
        Assert.Null(model.ItemInSlot(2));
        Assert.Equal(0, model.SlotOf("tonic"));
        Assert.Equal("junk", model.View.Current!.Id);
        Assert.Equal("junk", model.CurrentKey);
    }

    [Fact]
    public void Assigning_a_favourite_moves_it_between_slots_and_replaces_the_occupant()
    {
        var model = Make();
        model.Select("tonic");

        Assert.Equal(new InventoryEvent(InventoryEventKind.AssignFavourite, "tonic", 1, 3), model.AssignFavourite(3));
        Assert.Equal(3, model.SlotOf("tonic"));

        model.AssignFavourite(1);
        Assert.Equal(1, model.SlotOf("tonic"));
        Assert.Null(model.ItemInSlot(3));

        model.Select("rifle");
        model.AssignFavourite(1);
        Assert.Equal("rifle", model.ItemInSlot(1)?.Id);
        Assert.Equal(0, model.SlotOf("tonic"));

        Assert.Equal(new InventoryEvent(InventoryEventKind.UnassignFavourite, "rifle", 1, 1), model.UnassignFavourite(1));
        Assert.Null(model.UnassignFavourite(1));
    }

    [Fact]
    public void Favourite_slots_reject_out_of_range_numbers()
    {
        var model = Make(slots: 4);

        Assert.Null(model.AssignFavourite(0));
        Assert.Null(model.AssignFavourite(5));
        Assert.Null(model.AssignFavourite(-1));
        Assert.Null(model.ItemInSlot(0));
        Assert.Null(model.ItemInSlot(5));
        Assert.Equal(4, model.SlotCount);
    }

    [Fact]
    public void Toggling_a_favourite_takes_the_first_free_slot_then_releases_it_and_stops_when_full()
    {
        var model = Make(slots: 1);

        model.Select("rifle");
        Assert.Equal(1, model.ToggleFavouriteCurrent()?.Slot);
        model.Select("tonic");
        Assert.Null(model.ToggleFavouriteCurrent());
        Assert.Equal(0, model.SlotOf("tonic"));

        model.Select("rifle");
        Assert.Equal(InventoryEventKind.UnassignFavourite, model.ToggleFavouriteCurrent()?.Kind);
        Assert.Equal(0, model.SlotOf("rifle"));
    }

    [Fact]
    public void Favourites_only_shows_just_the_slotted_items_and_follows_later_changes()
    {
        var model = Make();
        model.Select("tonic");
        model.AssignFavourite(1);
        model.Select("rifle");
        model.AssignFavourite(2);

        model.SetFavouritesOnly(true);
        Assert.Equal(new[] { "rifle", "tonic" }, Ids(model));

        model.UnassignFavourite(2);
        Assert.Equal(new[] { "tonic" }, Ids(model));

        model.SetFavouritesOnly(false);
        Assert.Equal(6, Ids(model).Length);
    }

    [Fact]
    public void Quick_equip_equips_unequips_or_uses_according_to_what_is_in_the_slot()
    {
        var model = Make();
        model.Select("rifle");
        model.AssignFavourite(1);
        model.Select("pistol");
        model.AssignFavourite(2);
        model.Select("tonic");
        model.AssignFavourite(3);
        model.Select("junk");
        model.AssignFavourite(4);

        Assert.Equal(new InventoryEvent(InventoryEventKind.Equip, "rifle"), model.QuickEquip(1));
        Assert.Equal(new InventoryEvent(InventoryEventKind.Unequip, "pistol"), model.QuickEquip(2));
        Assert.Equal(new InventoryEvent(InventoryEventKind.Use, "tonic"), model.QuickEquip(3));
        Assert.Null(model.QuickEquip(4));
        Assert.Null(model.QuickEquip(5));
    }

    [Fact]
    public void Favourite_slots_persist_through_the_store_and_garbage_entries_are_ignored()
    {
        var store = new InMemoryFavouriteStore();
        var first = Make(store: store);
        first.Select("tonic");
        first.AssignFavourite(2);

        Assert.Equal(2, Make(store: store).SlotOf("tonic"));

        var dirty = new InMemoryFavouriteStore(new[] { "x", "0:a", "99:b", "abc:c", ":d", "2:tonic", "3:" });
        var loaded = Make(store: dirty);
        Assert.Equal(2, loaded.SlotOf("tonic"));
        Assert.Equal(0, loaded.SlotOf("a"));
        Assert.Equal(0, loaded.SlotOf("b"));
        Assert.Equal(0, loaded.SlotOf("c"));
        Assert.Equal(0, loaded.SlotOf("d"));
    }

    [Fact]
    public void Selecting_a_filtered_out_item_clears_the_filters_so_search_jumps_work()
    {
        var model = Make();
        model.SetCategory("Aid");
        model.SetSearch("tonic");

        Assert.True(model.Select("rifle"));

        Assert.Null(model.Category);
        Assert.Equal("rifle", model.CurrentKey);
        Assert.False(model.Select("nope"));
    }

    [Fact]
    public void Global_search_hits_cover_every_item_not_just_the_visible_ones()
    {
        var model = Make();
        model.SetCategory("Aid");

        var hits = model.Search(ListSearch.Tokenize("scrap"));

        var hit = Assert.Single(hits);
        Assert.Equal(new PipBoySearchHit(PipBoyTab.Inventory, "junk", "Scrap Metal", "Misc x10"), hit);
    }

    [Fact]
    public void Upsert_adds_new_items_and_replaces_existing_ones_by_id()
    {
        var model = Make();

        model.Upsert(new InventoryItem("cap", "Round Token", "Misc", 0, 1, Count: 50));
        model.Upsert(new InventoryItem("junk", "Scrap Metal", "Misc", 1, 2, Count: 12));

        Assert.Contains("cap", Ids(model));
        Assert.Equal(12, model.Items.Single(i => i.Id == "junk").Count);
        Assert.Equal(7, model.Items.Count);
    }

    [Fact]
    public void Negative_slot_count_is_treated_as_no_slots()
    {
        var model = Make(slots: -3);

        Assert.Equal(0, model.SlotCount);
        model.Select("rifle");
        Assert.Null(model.ToggleFavouriteCurrent());
    }
}

public class PipBoyInventoryViewTests
{
    static InventoryItem[] Items() => new[]
    {
        new InventoryItem("rifle", "Hunting Rifle", "Weapons", 6, 100, Recent: 5, Equippable: true,
                          Stats: new[] { new ItemStat("damage", 20) }),
        new InventoryItem("pistol", "Plain Pistol", "Weapons", 3, 45, Equipped: true, Recent: 2, Equippable: true,
                          Stats: new[] { new ItemStat("damage", 12), new ItemStat("spread", 4, false) }),
        new InventoryItem("tonic", "Tonic", "Aid", 0.5, 40, Count: 5, Recent: 3, Usable: true),
        new InventoryItem("coat", "Leather Coat", "Apparel", 8, 30, Recent: 4, EquipSlot: "body", Equippable: true),
        new InventoryItem("hat", "Cap", "Apparel", 1, 10, Recent: 9, EquipSlot: "head", Equippable: true),
        new InventoryItem("junk", "Scrap Metal", "Misc", 1, 2, Count: 10, Recent: 1),
    };

    static (InventoryListView View, List<InventoryEvent> Events) Make(double capacity = 0)
    {
        var view = new InventoryListView(new InventoryModel(Items(), 8, null, capacity));
        var events = new List<InventoryEvent>();
        view.Command += events.Add;
        return (view, events);
    }

    static string[] Labels(IReadOnlyList<InventoryAction> actions) => actions.Select(a => a.Label).ToArray();

    [Fact]
    public void Sub_tabs_are_all_each_category_then_favourites_and_left_right_cycle_them()
    {
        var (view, _) = Make();

        Assert.Equal(new[] { "All", "Weapons", "Aid", "Apparel", "Misc", "Favourites" }, view.Tabs);
        Assert.Equal(0, view.TabIndex);

        view.SelectTab(1);
        Assert.Equal(1, view.TabIndex);
        Assert.Equal(2, view.RowCount);

        view.SelectTab(5);
        Assert.Equal(5, view.TabIndex);
        Assert.Equal(0, view.RowCount);

        Assert.True(view.Handle(MenuInputAction.Right));
        Assert.Equal(0, view.TabIndex);
        Assert.Equal(6, view.RowCount);
        view.Handle(MenuInputAction.Left);
        Assert.Equal(5, view.TabIndex);
    }

    [Fact]
    public void Sorting_by_the_same_key_twice_flips_direction_and_cycling_walks_the_keys()
    {
        var (view, _) = Make();
        Assert.Equal(0, view.SortIndex);
        Assert.False(view.SortDescending);

        view.SortBy(1);
        Assert.Equal(1, view.SortIndex);
        Assert.Equal("Tonic (5)", view.RowText(0));

        view.SortBy(1);
        Assert.True(view.SortDescending);
        Assert.Equal("Leather Coat", view.RowText(0));

        var (fresh, _) = Make();
        fresh.CycleSort();
        Assert.Equal(0, fresh.SortIndex);
        Assert.True(fresh.SortDescending);
        fresh.CycleSort();
        Assert.Equal(1, fresh.SortIndex);
        Assert.False(fresh.SortDescending);
    }

    [Fact]
    public void Rows_show_counts_and_equipped_state_and_the_detail_column_follows_the_sort()
    {
        var (view, _) = Make();

        Assert.Equal("Cap", view.RowText(0));
        Assert.Equal("Plain Pistol (equipped)", view.RowText(3));
        Assert.Equal("Scrap Metal (10)", view.RowText(4));
        Assert.Equal("6 wt", view.RowDetail(1));
        Assert.Equal("0.5 wt", view.RowDetail(5));
        Assert.Equal(string.Empty, view.RowText(99));

        view.SortBy(2);
        Assert.Equal("2", view.RowDetail(0));
        view.SortBy(2);
        Assert.Equal("100", view.RowDetail(0));
    }

    [Fact]
    public void Accept_offers_the_actions_that_fit_the_item()
    {
        var (view, _) = Make();
        IReadOnlyList<InventoryAction>? offered = null;
        view.ActionsRequested += actions => offered = actions;

        view.Select(1);
        Assert.True(view.Handle(MenuInputAction.Accept));
        Assert.Equal(new[] { "Equip", "Drop one", "Add favourite" }, Labels(offered!));

        view.Select(5);
        view.Handle(MenuInputAction.Accept);
        Assert.Equal(new[] { "Use", "Drop one", "Drop all (5)", "Add favourite" }, Labels(offered!));

        view.Select(3);
        view.Handle(MenuInputAction.Accept);
        Assert.Equal(new[] { "Unequip", "Add favourite" }, Labels(offered!));

        view.Select(4);
        view.Handle(MenuInputAction.Accept);
        Assert.Equal(new[] { "Drop one", "Drop...", "Drop all (10)", "Add favourite" }, Labels(offered!));
    }

    [Fact]
    public void Running_an_action_raises_the_command_for_the_host()
    {
        var (view, events) = Make();
        IReadOnlyList<InventoryAction>? offered = null;
        view.ActionsRequested += actions => offered = actions;

        view.Select(1);
        view.Handle(MenuInputAction.Accept);
        Assert.True(view.Run(offered![0]));

        view.Select(4);
        view.Handle(MenuInputAction.Accept);
        Assert.True(view.Run(offered![2]));

        Assert.Equal(new[]
        {
            new InventoryEvent(InventoryEventKind.Equip, "rifle"),
            new InventoryEvent(InventoryEventKind.Drop, "junk", 10),
        }, events);
    }

    [Fact]
    public void Favourite_assigns_a_slot_and_the_star_toggle_releases_it()
    {
        var (view, events) = Make();
        view.Select(1);

        Assert.True(view.Handle(MenuInputAction.Favourite));
        Assert.True(view.RowIsFavourite(1));
        Assert.Contains(new MenuHint(MenuInputAction.Favourite, "Remove favourite"), view.Hints);

        Assert.True(view.ToggleFavouriteAt(1));
        Assert.False(view.RowIsFavourite(1));
        Assert.Equal(new[] { InventoryEventKind.AssignFavourite, InventoryEventKind.UnassignFavourite }, events.Select(e => e.Kind));
    }

    [Fact]
    public void Compare_shows_the_selection_against_the_equipped_item_and_can_be_toggled_off()
    {
        var (view, _) = Make();

        view.Select(1);
        Assert.True(view.IsComparing);
        Assert.Equal("Plain Pistol (equipped)  vs  Hunting Rifle", view.CompareHeading);
        Assert.Equal(4, view.CompareRows.Count);

        view.Select(5);
        Assert.False(view.IsComparing);

        view.Select(1);
        Assert.True(view.Handle(MenuInputAction.Compare));
        Assert.False(view.IsComparing);
        Assert.Contains(new MenuHint(MenuInputAction.Compare, "Show compare"), view.Hints);
        view.Handle(MenuInputAction.Compare);
        Assert.True(view.IsComparing);
    }

    [Fact]
    public void Summary_reports_carried_weight_and_over_encumbrance()
    {
        Assert.Equal("6 shown, carrying 30.5 of 30 (overburdened)", Make(30).View.Summary);
        Assert.Equal("6 shown, carrying 30.5", Make().View.Summary);
        Assert.Equal("6 shown, carrying 30.5 of 100", Make(100).View.Summary);
    }

    [Fact]
    public void Scrolling_follows_the_cursor_and_paging_moves_by_a_page_minus_one()
    {
        var (view, _) = Make();
        var changes = 0;
        view.Changed += () => changes++;

        view.SetViewRows(3);
        view.Select(5);
        Assert.Equal(3, view.ScrollTop);
        view.Select(0);
        Assert.Equal(0, view.ScrollTop);

        view.Handle(MenuInputAction.PageDown);
        Assert.Equal(2, view.SelectedIndex);
        Assert.False(view.Select(99));
        Assert.Equal(4, changes);
    }

    [Fact]
    public void Quick_equip_and_slot_assignment_go_through_the_command_event()
    {
        var (view, events) = Make();
        view.Select(1);

        Assert.True(view.AssignSlot(2));
        Assert.True(view.QuickEquip(2));
        Assert.False(view.QuickEquip(3));

        Assert.Equal(new[] { InventoryEventKind.AssignFavourite, InventoryEventKind.Equip }, events.Select(e => e.Kind));
    }

    [Fact]
    public void Search_selection_through_the_model_is_visible_to_the_view_after_a_refresh()
    {
        var (view, _) = Make();
        view.SelectTab(3);

        Assert.True(view.Inventory.Select("junk"));
        view.Refresh();

        Assert.Equal(0, view.TabIndex);
        Assert.Equal("Scrap Metal (10)", view.RowText(view.SelectedIndex));
    }

    [Fact]
    public void The_drop_action_opens_the_selector_from_the_action_list_without_an_event()
    {
        var (view, events) = Make();
        view.Select(4);
        var drop = view.CurrentActions().Single(action => action.Label == "Drop...");

        Assert.False(view.Run(drop));

        Assert.NotNull(view.Quantity);
        Assert.Equal("junk", view.Quantity!.ItemId);
        Assert.Empty(events);
    }

    [Fact]
    public void Stacks_of_five_or_fewer_get_no_drop_dots_action()
    {
        var (view, _) = Make();
        view.Select(5);

        Assert.DoesNotContain(view.CurrentActions(), action => action.Label == "Drop...");
    }

    [Fact]
    public void An_open_selector_freezes_selection_activation_favourites_tabs_and_sort()
    {
        var (view, events) = Make();
        view.Select(4);
        view.BeginDrop();
        var tab = view.TabIndex;
        var sort = view.SortIndex;
        var shown = view.RowText(view.SelectedIndex);

        Assert.False(view.Select(0));
        Assert.False(view.Activate(0));
        Assert.False(view.ToggleFavouriteAt(0));
        view.SelectTab(2);
        view.CycleTab(1);
        view.SortBy(2);
        view.CycleSort();

        Assert.Equal(shown, view.RowText(view.SelectedIndex));
        Assert.Equal(tab, view.TabIndex);
        Assert.Equal(sort, view.SortIndex);
        Assert.Empty(events);
        Assert.Equal("junk", view.Quantity!.ItemId);
        Assert.Equal(0, view.Inventory.SlotOf("junk"));
    }

    [Fact]
    public void Selection_works_again_once_the_selector_closes()
    {
        var (view, _) = Make();
        view.Select(4);
        view.BeginDrop();
        view.CancelDrop();

        Assert.True(view.Select(0));
    }
}

public class PipBoyListViewTests
{
    sealed record Item(string Id, string Name);

    sealed class Probe : PipBoyListView<Item>
    {
        public Probe(MenuList<Item> list)
            : base(list)
        {
        }

        public List<string> Calls { get; } = new();

        public bool IsLocked { get; set; }

        public string[] TabList { get; set; } = ["All"];

        public int Tab { get; set; }

        public string[] SortList { get; set; } = [];

        public int Sort { get; set; } = -1;

        public bool Desc { get; set; }

        public PipBoyCompare? Cmp { get; set; }

        public bool CanCompare { get; set; }

        public bool AcceptResult { get; set; }

        public bool FavouriteResult { get; set; }

        public string? FavLabel { get; set; }

        public string AcceptText { get; set; } = "Select";

        public HashSet<string> FavouriteIds { get; } = new();

        public MenuHint[] Extras { get; set; } = [];

        public override IReadOnlyList<string> Tabs => TabList;

        public override int TabIndex => Tab;

        public override IReadOnlyList<string> SortNames => SortList;

        public override int SortIndex => Sort;

        public override bool SortDescending => Desc;

        protected override bool Locked => IsLocked;

        protected override PipBoyCompare? Compare => Cmp;

        protected override bool HasCompare => CanCompare;

        protected override string AcceptLabel => AcceptText;

        protected override string? FavouriteLabel => FavLabel;

        protected override IEnumerable<MenuHint> ExtraHints => Extras;

        protected override string TextOf(Item item) => item.Name;

        protected override string DetailOf(Item item) => "d-" + item.Id;

        protected override bool IsFavourite(Item item) => FavouriteIds.Contains(item.Id);

        protected override bool ToggleFavourite()
        {
            Calls.Add("fav");
            return FavouriteResult;
        }

        protected override bool OnAccept(Item item)
        {
            Calls.Add("accept:" + item.Id);
            return AcceptResult;
        }

        protected override void SelectionChanged() => Calls.Add("sel");

        protected override void ApplyTab(int index)
        {
            Calls.Add("tab:" + index);
            Tab = index;
        }

        protected override void ApplySort(int index, bool descending)
        {
            Calls.Add("sort:" + index + ":" + descending);
            Sort = index;
            Desc = descending;
        }
    }

    static List<Item> Items(int count) =>
        Enumerable.Range(0, count).Select(i => new Item("i" + i, "Item" + i.ToString("00"))).ToList();

    static Probe Make(int count = 12) => Make(Items(count));

    static Probe Make(List<Item> items) => new(new MenuList<Item>(items, i => i.Id, i => i.Name));

    [Fact]
    public void A_new_view_shows_ten_rows_with_the_first_item_selected()
    {
        var view = Make();

        Assert.Equal(10, view.ViewRows);
        Assert.Equal(12, view.RowCount);
        Assert.Equal(0, view.SelectedIndex);
        Assert.True(view.HasSelection);
        Assert.Equal("i0", view.Selected!.Id);
        Assert.Equal(0, view.ScrollTop);
        Assert.Equal("12 shown", view.Summary);
    }

    sealed class PlainTabs : PipBoyListView<Item>
    {
        public PlainTabs()
            : base(new MenuList<Item>(new List<Item>(), i => i.Id, i => i.Name))
        {
        }

        protected override string TextOf(Item item) => item.Name;
    }

    [Fact]
    public void The_defaults_of_a_view_with_no_overrides_are_one_tab_no_sorts_and_no_hints_but_back()
    {
        var view = new PlainTabs();

        Assert.Equal(new[] { "All" }, view.Tabs.ToArray());
        Assert.Equal(0, view.TabIndex);
        Assert.Empty(view.SortNames);
        Assert.Equal(-1, view.SortIndex);
        Assert.False(view.SortDescending);
        Assert.False(view.IsComparing);
        Assert.False(view.HasSelection);
        Assert.Equal("0 shown", view.Summary);
        Assert.Equal(new[] { new MenuHint(MenuInputAction.Back, "Back") }, view.Hints.ToArray());
    }

    [Fact]
    public void Paging_moves_by_one_less_than_the_window_and_the_window_follows_the_cursor()
    {
        var view = Make();

        Assert.True(view.Handle(MenuInputAction.PageDown));
        Assert.Equal(9, view.SelectedIndex);
        Assert.Equal(0, view.ScrollTop);

        view.Handle(MenuInputAction.PageDown);
        Assert.Equal(11, view.SelectedIndex);
        Assert.Equal(2, view.ScrollTop);

        view.Handle(MenuInputAction.PageUp);
        Assert.Equal(2, view.SelectedIndex);
        Assert.Equal(2, view.ScrollTop);
    }

    [Fact]
    public void Shrinking_the_window_shortens_the_page_step()
    {
        var view = Make();
        var changes = 0;
        view.Changed += () => changes++;

        view.SetViewRows(4);

        Assert.Equal(4, view.ViewRows);
        Assert.Equal(1, changes);
        view.Handle(MenuInputAction.PageDown);
        Assert.Equal(3, view.SelectedIndex);
        Assert.Equal(0, view.ScrollTop);
        view.Handle(MenuInputAction.PageDown);
        Assert.Equal(6, view.SelectedIndex);
        Assert.Equal(3, view.ScrollTop);
        view.Handle(MenuInputAction.PageDown);
        view.Handle(MenuInputAction.PageDown);
        Assert.Equal(11, view.SelectedIndex);
        Assert.Equal(8, view.ScrollTop);
    }

    [Fact]
    public void A_window_of_zero_rows_becomes_one_row_and_steps_a_page_by_one()
    {
        var view = Make();

        view.SetViewRows(0);

        Assert.Equal(1, view.ViewRows);
        view.Handle(MenuInputAction.PageDown);
        Assert.Equal(1, view.SelectedIndex);
        Assert.Equal(1, view.ScrollTop);
    }

    [Fact]
    public void Setting_the_window_to_its_current_size_does_not_notify()
    {
        var view = Make();
        var changes = 0;
        view.Changed += () => changes++;

        view.SetViewRows(10);

        Assert.Equal(0, changes);
    }

    [Fact]
    public void Walking_the_cursor_back_up_scrolls_only_when_it_leaves_the_top_of_the_window()
    {
        var view = Make(6);
        view.SetViewRows(3);

        for (var i = 0; i < 4; i++) view.Handle(MenuInputAction.Down);
        Assert.Equal(4, view.SelectedIndex);
        Assert.Equal(2, view.ScrollTop);

        view.Handle(MenuInputAction.Up);
        Assert.Equal(3, view.SelectedIndex);
        Assert.Equal(2, view.ScrollTop);

        view.Handle(MenuInputAction.Up);
        Assert.Equal(2, view.ScrollTop);

        view.Handle(MenuInputAction.Up);
        Assert.Equal(1, view.SelectedIndex);
        Assert.Equal(1, view.ScrollTop);
    }

    [Fact]
    public void Growing_the_window_past_the_list_pulls_the_scroll_back_to_zero()
    {
        var view = Make(6);
        view.SetViewRows(3);
        for (var i = 0; i < 5; i++) view.Handle(MenuInputAction.Down);
        Assert.Equal(3, view.ScrollTop);

        view.SetViewRows(10);

        Assert.Equal(0, view.ScrollTop);
        Assert.Equal(5, view.SelectedIndex);
    }

    [Fact]
    public void Moving_reports_a_selection_change_only_when_the_cursor_actually_moved()
    {
        var view = Make();
        var changes = 0;
        view.Changed += () => changes++;

        Assert.True(view.Handle(MenuInputAction.Up));
        Assert.Empty(view.Calls);
        Assert.Equal(1, changes);

        Assert.True(view.Handle(MenuInputAction.Down));
        Assert.Equal(new[] { "sel" }, view.Calls);
        Assert.Equal(2, changes);
        Assert.Equal(1, view.SelectedIndex);
    }

    [Fact]
    public void Select_accepts_only_rows_that_exist_and_reports_a_change_only_for_a_new_row()
    {
        var view = Make();
        var changes = 0;
        view.Changed += () => changes++;

        Assert.True(view.Select(0));
        Assert.Equal(0, changes);
        Assert.Empty(view.Calls);

        Assert.True(view.Select(3));
        Assert.Equal(3, view.SelectedIndex);
        Assert.Equal(1, changes);
        Assert.Equal(new[] { "sel" }, view.Calls);

        Assert.False(view.Select(-1));
        Assert.False(view.Select(12));
        Assert.Equal(3, view.SelectedIndex);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void A_locked_view_ignores_tab_sort_and_selection_requests()
    {
        var view = Make();
        view.TabList = ["A", "B", "C"];
        view.SortList = ["Name", "Group"];
        view.IsLocked = true;

        view.SelectTab(1);
        view.CycleTab(1);
        view.SortBy(0);
        view.CycleSort();
        Assert.False(view.Select(2));
        Assert.False(view.Activate(2));
        Assert.False(view.ToggleFavouriteAt(2));
        Assert.True(view.Handle(MenuInputAction.Left));
        Assert.True(view.Handle(MenuInputAction.Right));

        Assert.Empty(view.Calls);
        Assert.Equal(0, view.SelectedIndex);
    }

    [Fact]
    public void Selecting_a_tab_applies_it_once_and_ignores_the_current_or_missing_tab()
    {
        var view = Make();
        view.TabList = ["A", "B", "C"];
        var changes = 0;
        view.Changed += () => changes++;

        view.SelectTab(1);
        view.SelectTab(1);
        view.SelectTab(3);
        view.SelectTab(-1);

        Assert.Equal(new[] { "tab:1" }, view.Calls);
        Assert.Equal(1, view.TabIndex);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Left_and_right_cycle_the_tabs_and_wrap_at_both_ends()
    {
        var view = Make();
        view.TabList = ["A", "B", "C"];

        Assert.True(view.Handle(MenuInputAction.Left));
        Assert.Equal(2, view.TabIndex);
        Assert.True(view.Handle(MenuInputAction.Right));
        Assert.Equal(0, view.TabIndex);
        view.Handle(MenuInputAction.Right);
        Assert.Equal(1, view.TabIndex);

        Assert.Equal(new[] { "tab:2", "tab:0", "tab:1" }, view.Calls);
    }

    [Fact]
    public void Sorting_by_a_column_flips_to_descending_only_when_it_is_already_the_ascending_sort()
    {
        var view = Make();
        view.SortList = ["Name", "Group"];

        view.SortBy(0);
        view.SortBy(0);
        view.SortBy(0);
        view.SortBy(1);
        view.SortBy(2);
        view.SortBy(-1);

        Assert.Equal(new[] { "sort:0:False", "sort:0:True", "sort:0:False", "sort:1:False" }, view.Calls);
    }

    [Fact]
    public void The_sort_key_steps_through_each_column_ascending_then_descending_and_wraps()
    {
        var view = Make();
        view.SortList = ["Name", "Group"];
        var changes = 0;
        view.Changed += () => changes++;

        Assert.True(view.Handle(MenuInputAction.Sort));
        Assert.Equal(1, changes);
        for (var i = 0; i < 4; i++) Assert.True(view.Handle(MenuInputAction.Sort));

        Assert.Equal(
            new[] { "sort:0:False", "sort:0:True", "sort:1:False", "sort:1:True", "sort:0:False" },
            view.Calls);
        Assert.Equal(5, changes);
    }

    [Fact]
    public void The_sort_key_does_nothing_and_is_not_consumed_when_the_view_has_no_sorts()
    {
        var view = Make();

        Assert.False(view.Handle(MenuInputAction.Sort));

        Assert.Empty(view.Calls);
    }

    [Fact]
    public void Accept_reports_success_and_notifies_only_when_the_item_handler_accepts()
    {
        var view = Make();
        var changes = 0;
        view.Changed += () => changes++;

        Assert.False(view.Handle(MenuInputAction.Accept));
        Assert.Equal(0, changes);

        view.AcceptResult = true;
        Assert.True(view.Handle(MenuInputAction.Accept));
        Assert.Equal(1, changes);
        Assert.Equal(new[] { "accept:i0", "accept:i0" }, view.Calls);
    }

    [Fact]
    public void Accept_on_an_empty_list_is_refused_without_asking_the_handler()
    {
        var view = Make(0);
        view.AcceptResult = true;

        Assert.False(view.Handle(MenuInputAction.Accept));
        Assert.True(view.Handle(MenuInputAction.Down));

        Assert.Empty(view.Calls);
        Assert.False(view.HasSelection);
        Assert.Equal(-1, view.SelectedIndex);
    }

    [Fact]
    public void Activating_a_row_selects_it_then_accepts_it()
    {
        var view = Make();
        view.AcceptResult = true;

        Assert.True(view.Activate(2));

        Assert.Equal(2, view.SelectedIndex);
        Assert.Equal(new[] { "sel", "accept:i2" }, view.Calls);
    }

    [Fact]
    public void Activating_a_row_the_handler_refuses_still_moves_the_selection()
    {
        var view = Make();

        Assert.False(view.Activate(2));
        Assert.False(view.Activate(40));

        Assert.Equal(2, view.SelectedIndex);
        Assert.Equal(new[] { "sel", "accept:i2" }, view.Calls);
    }

    [Fact]
    public void The_favourite_key_reports_what_the_subclass_toggle_returned()
    {
        var view = Make();
        var changes = 0;
        view.Changed += () => changes++;

        Assert.False(view.Handle(MenuInputAction.Favourite));
        Assert.Equal(0, changes);

        view.FavouriteResult = true;
        Assert.True(view.Handle(MenuInputAction.Favourite));
        Assert.Equal(1, changes);
        Assert.Equal(new[] { "fav", "fav" }, view.Calls);
    }

    [Fact]
    public void Toggling_the_favourite_of_a_row_selects_it_first_and_fails_for_a_missing_row()
    {
        var view = Make();

        Assert.False(view.ToggleFavouriteAt(4));
        Assert.Equal(4, view.SelectedIndex);

        view.FavouriteResult = true;
        Assert.True(view.ToggleFavouriteAt(5));
        Assert.False(view.ToggleFavouriteAt(99));

        Assert.Equal(5, view.SelectedIndex);
        Assert.Equal(new[] { "sel", "fav", "sel", "fav" }, view.Calls);
    }

    [Fact]
    public void Compare_data_shows_until_the_compare_key_hides_it_and_again_after_it_is_pressed_a_second_time()
    {
        var view = Make();
        view.CanCompare = true;
        var rows = new[] { new StatComparison("Weight", 1, 2, false) };
        view.Cmp = new PipBoyCompare("Rifle vs Pistol", rows);

        Assert.True(view.IsComparing);
        Assert.Equal("Rifle vs Pistol", view.CompareHeading);
        Assert.Equal(rows, view.CompareRows.ToArray());

        Assert.True(view.Handle(MenuInputAction.Compare));
        Assert.False(view.IsComparing);
        Assert.Equal(string.Empty, view.CompareHeading);
        Assert.Empty(view.CompareRows);

        Assert.True(view.Handle(MenuInputAction.Compare));
        Assert.True(view.IsComparing);
        Assert.Equal("Rifle vs Pistol", view.CompareHeading);
    }

    [Fact]
    public void Without_compare_support_the_compare_key_is_not_consumed_and_no_compare_is_shown()
    {
        var view = Make();

        Assert.False(view.Handle(MenuInputAction.Compare));

        Assert.False(view.IsComparing);
        Assert.Equal(string.Empty, view.CompareHeading);
        Assert.Empty(view.CompareRows);
    }

    [Fact]
    public void Keys_the_view_does_not_map_are_not_consumed()
    {
        var view = Make();
        view.TabList = ["A", "B"];

        Assert.False(view.Handle(MenuInputAction.Back));
        Assert.False(view.Handle(MenuInputAction.Search));
        Assert.False(view.Handle(MenuInputAction.TabPrev));
        Assert.False(view.Handle(MenuInputAction.TabNext));

        Assert.Empty(view.Calls);
        Assert.Equal(0, view.TabIndex);
    }

    [Fact]
    public void Hints_list_accept_back_sort_compare_favourite_then_the_extras_in_that_order()
    {
        var view = Make();
        view.SortList = ["Name", "Group"];
        view.Sort = 1;
        view.Desc = true;
        view.CanCompare = true;
        view.FavLabel = "Track";
        view.AcceptText = "Open";
        view.Extras = [new MenuHint(MenuInputAction.Search, "Find")];

        Assert.Equal(
            new[]
            {
                new MenuHint(MenuInputAction.Accept, "Open"),
                new MenuHint(MenuInputAction.Back, "Back"),
                new MenuHint(MenuInputAction.Sort, "Sort: Group descending"),
                new MenuHint(MenuInputAction.Compare, "Hide compare"),
                new MenuHint(MenuInputAction.Favourite, "Track"),
                new MenuHint(MenuInputAction.Search, "Find"),
            },
            view.Hints.ToArray());

        view.Handle(MenuInputAction.Compare);

        Assert.Equal(new MenuHint(MenuInputAction.Compare, "Show compare"), view.Hints.Single(h => h.Action == MenuInputAction.Compare));
    }

    [Fact]
    public void The_sort_hint_names_the_first_column_ascending_when_no_sort_is_active()
    {
        var view = Make();
        view.SortList = ["Name", "Group"];

        Assert.Equal(new MenuHint(MenuInputAction.Sort, "Sort: Name ascending"), view.Hints.Single(h => h.Action == MenuInputAction.Sort));
    }

    [Fact]
    public void Hints_for_an_empty_list_drop_accept_compare_and_favourite()
    {
        var view = Make(0);
        view.SortList = ["Name"];
        view.Sort = 0;
        view.CanCompare = true;
        view.FavLabel = "Track";
        view.Extras = [new MenuHint(MenuInputAction.Search, "Find")];

        Assert.Equal(
            new[]
            {
                new MenuHint(MenuInputAction.Back, "Back"),
                new MenuHint(MenuInputAction.Sort, "Sort: Name ascending"),
                new MenuHint(MenuInputAction.Search, "Find"),
            },
            view.Hints.ToArray());
    }

    [Fact]
    public void Row_accessors_return_blank_or_false_outside_the_visible_rows()
    {
        var view = Make();
        view.FavouriteIds.Add("i1");

        Assert.Equal("Item03", view.RowText(3));
        Assert.Equal("d-i3", view.RowDetail(3));
        Assert.True(view.RowIsFavourite(1));
        Assert.False(view.RowIsFavourite(0));

        Assert.Equal(string.Empty, view.RowText(-1));
        Assert.Equal(string.Empty, view.RowText(12));
        Assert.Equal(string.Empty, view.RowDetail(-1));
        Assert.Equal(string.Empty, view.RowDetail(12));
        Assert.False(view.RowIsFavourite(-1));
        Assert.False(view.RowIsFavourite(12));
    }

    [Fact]
    public void Search_members_do_nothing_and_leave_every_row_visible()
    {
        var view = Make();
        var changes = 0;
        view.Changed += () => changes++;

        view.SetSearch("Item05");
        view.BeginSearch();
        view.EndSearch(true);

        Assert.Equal(12, view.RowCount);
        Assert.Equal(string.Empty, view.SearchText);
        Assert.False(view.IsSearching);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Refresh_keeps_the_selected_item_by_key_when_rows_before_it_disappear()
    {
        var items = Items(3);
        var view = Make(items);
        view.Select(1);

        items.RemoveAt(0);
        view.Refresh();

        Assert.Equal(0, view.SelectedIndex);
        Assert.Equal("i1", view.Selected!.Id);
    }

    [Fact]
    public void Refresh_clamps_the_cursor_when_the_selected_item_is_gone_and_clears_it_when_the_list_empties()
    {
        var items = Items(3);
        var view = Make(items);
        view.Select(2);

        items.RemoveRange(1, 2);
        view.Refresh();
        Assert.Equal(0, view.SelectedIndex);
        Assert.Equal("i0", view.Selected!.Id);

        items.Clear();
        view.Refresh();
        Assert.Equal(-1, view.SelectedIndex);
        Assert.False(view.HasSelection);
        Assert.Null(view.Selected);
        Assert.Equal("0 shown", view.Summary);
    }
}

public class PipBoyListViewDefaultsTests
{
    sealed class Bare : PipBoyListView<string>
    {
        public Bare(params string[] items)
            : base(new MenuList<string>(items, s => s, s => s))
        {
        }

        protected override string TextOf(string item) => item;
    }

    [Fact]
    public void A_view_that_overrides_only_the_row_text_has_one_all_tab_no_sorts_and_no_search()
    {
        var view = new Bare("a", "b", "c");

        Assert.Equal(new[] { "All" }, view.Tabs);
        Assert.Equal(0, view.TabIndex);
        Assert.Empty(view.SortNames);
        Assert.Equal(-1, view.SortIndex);
        Assert.False(view.SortDescending);
        Assert.Equal("", view.SearchText);
        Assert.False(view.IsSearching);
        Assert.Equal("3 shown", view.Summary);
    }

    [Fact]
    public void With_a_selection_the_hints_are_select_then_back_and_without_one_only_back()
    {
        Assert.Equal(
            new[]
            {
                new MenuHint(MenuInputAction.Accept, "Select"),
                new MenuHint(MenuInputAction.Back, "Back"),
            },
            new Bare("a").Hints);
        Assert.Equal(new[] { new MenuHint(MenuInputAction.Back, "Back") }, new Bare().Hints);
    }

    [Fact]
    public void Rows_read_their_text_and_have_no_detail_and_are_never_favourites()
    {
        var view = new Bare("a", "b");

        Assert.Equal("b", view.RowText(1));
        Assert.Equal("", view.RowDetail(1));
        Assert.False(view.RowIsFavourite(1));
        Assert.Equal("", view.RowText(-1));
        Assert.Equal("", view.RowText(2));
        Assert.Equal("", view.RowDetail(2));
        Assert.False(view.RowIsFavourite(-1));
    }

    [Fact]
    public void There_is_no_compare_panel_by_default()
    {
        var view = new Bare("a");

        Assert.False(view.IsComparing);
        Assert.Equal("", view.CompareHeading);
        Assert.Empty(view.CompareRows);
        Assert.False(view.Handle(MenuInputAction.Compare));
    }

    [Theory]
    [InlineData(MenuInputAction.Accept)]
    [InlineData(MenuInputAction.Favourite)]
    [InlineData(MenuInputAction.Compare)]
    [InlineData(MenuInputAction.Sort)]
    [InlineData(MenuInputAction.Back)]
    [InlineData(MenuInputAction.Search)]
    public void Actions_the_view_does_not_implement_are_not_handled(MenuInputAction action)
    {
        var view = new Bare("a", "b");
        var changes = 0;
        view.Changed += () => changes++;

        Assert.False(view.Handle(action));

        Assert.Equal(0, changes);
        Assert.Equal(0, view.SelectedIndex);
    }

    [Fact]
    public void Tab_keys_are_handled_but_change_nothing_with_a_single_tab()
    {
        var view = new Bare("a", "b");
        var changes = 0;
        view.Changed += () => changes++;

        Assert.True(view.Handle(MenuInputAction.Left));
        Assert.True(view.Handle(MenuInputAction.Right));
        view.SelectTab(0);
        view.SelectTab(1);
        view.SortBy(0);
        view.CycleSort();

        Assert.Equal(0, changes);
        Assert.Equal(0, view.TabIndex);
    }

    [Fact]
    public void Activating_or_favouriting_a_row_selects_it_even_though_the_view_does_nothing_with_it()
    {
        var view = new Bare("a", "b", "c");

        Assert.False(view.Activate(1));
        Assert.Equal(1, view.SelectedIndex);
        Assert.Equal("b", view.Selected);

        Assert.False(view.ToggleFavouriteAt(2));
        Assert.Equal(2, view.SelectedIndex);

        Assert.False(view.Activate(3));
        Assert.Equal(2, view.SelectedIndex);
    }

    [Fact]
    public void Moving_the_cursor_raises_changed_once_per_move()
    {
        var view = new Bare("a", "b", "c");
        var changes = 0;
        view.Changed += () => changes++;

        Assert.True(view.Handle(MenuInputAction.Down));
        Assert.Equal(1, view.SelectedIndex);
        Assert.Equal(1, changes);

        Assert.True(view.Handle(MenuInputAction.Up));
        Assert.Equal(0, view.SelectedIndex);
        Assert.Equal(2, changes);
    }
}

public class PipBoyLiveStoresTests
{
    static readonly string[] Special = ["Strength", "Perception", "Endurance", "Charisma", "Intelligence", "Agility", "Luck"];

    static Func<string, double?> AllStored(string? missing = null, double value = 5) => id => id == missing ? null : value;

    [Fact]
    public void Radiation_row_stays_absent_while_no_maximum_is_known()
    {
        var vitals = new PlayerVitals(100, 100, 50, 50);
        vitals.AddRads(250);

        var model = new PlayerStatusModel(new LivePlayerStatus(vitals: vitals));

        Assert.Equal(250.0, vitals.Rads);
        Assert.Null(model.RadiationFraction);
    }

    [Fact]
    public void Limbs_are_unknown_until_set_and_only_a_limb_at_zero_is_crippled()
    {
        var limbs = new PlayerLimbs();
        var model = new PlayerStatusModel(new LivePlayerStatus(limbs: limbs));
        Assert.Empty(model.Condition);

        limbs.Set(LimbKind.LeftLeg, 0, true);
        limbs.Set(LimbKind.Head, 0.5, true);
        limbs.Set(LimbKind.RightArm, double.NaN);

        var rows = model.Condition;
        Assert.Equal(new[] { "limb:head", "limb:leftleg" }, rows.Select(row => row.Key));
        Assert.Equal(("50%", false), (rows[0].Text, rows[0].Crippled));
        Assert.Equal(("CRIPPLED", true), (rows[1].Text, rows[1].Crippled));

        limbs.Set(LimbKind.Head, 7);
        Assert.Equal(1.0, limbs.Get(LimbKind.Head)!.Fraction);
        limbs.Clear();
        Assert.Empty(model.Condition);
    }

    [Theory]
    [InlineData(null, 5.0, true)]
    [InlineData("Luck", 5.0, false)]
    [InlineData(null, 0.0, false)]
    [InlineData(null, double.NaN, false)]
    public void The_special_sheet_shows_only_when_all_seven_are_stored_and_positive(string? missing, double value, bool shown)
    {
        var rows = PlayerSpecialRows.Build(AllStored(missing, value));

        Assert.Equal(shown ? Special : Array.Empty<string>(), rows.Select(row => row.Id));
    }

    [Fact]
    public void Special_rows_are_named_from_records_and_the_status_model_adds_the_special_tab_on_request()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:a.esm", "AVIF", "Strength", "Strength Name");
        var rows = PlayerSpecialRows.Build(AllStored());

        var named = new RecordPlayerStatusSource(new LivePlayerStatus(special: rows), reader).Special;
        Assert.Equal("Strength Name", named[0].Name);
        Assert.Equal("Perception", named[1].Name);

        var model = new PlayerStatusModel(new LivePlayerStatus(special: named), null, true, false, true);
        Assert.Equal(new[] { "STATUS", "SPECIAL" }, model.SubTabLabels);
        model.SetSubTab(StatusSubTab.Special);
        Assert.Equal("special:Strength", model.View.Visible.First().Key);
        Assert.Equal(new[] { "STATUS" }, new PlayerStatusModel(new LivePlayerStatus(), null, true).SubTabLabels);
        Assert.Equal(new[] { "STATUS", "SPECIAL", "PERKS" }, new PlayerStatusModel(new LivePlayerStatus(), null, true, true, true).SubTabLabels);
    }

    [Fact]
    public void The_live_footer_reports_stored_values_and_leaves_unsourced_ones_unknown()
    {
        var vitals = new PlayerVitals(100, 40, 50, 10);
        var status = new LivePipBoyStatus(vitals, () => 3, () => 10.0, () => 50.0);

        Assert.Equal(new[] { "HP  40/100", "LEVEL 3", "AP  10/50" }, PipBoyFooter.Segments(PipBoyTab.Stats, status));
        Assert.Equal(new[] { "--", "--" }, PipBoyFooter.Segments(PipBoyTab.Inventory, status));
        Assert.Equal(new[] { "--.--.----", "--:-- --" }, PipBoyFooter.Segments(PipBoyTab.Data, status));
        Assert.Equal(new[] { "HP  --/--", "LEVEL --", "AP  --/--" }, PipBoyFooter.Segments(PipBoyTab.Stats, new LivePipBoyStatus(null, () => null, () => null, () => null)));
    }

    [Fact]
    public void Stat_counters_rise_only_for_known_keys_and_positive_amounts()
    {
        var stats = new PlayerStats();

        Assert.False(stats.Add("nonsense"));
        Assert.False(stats.Add(PlayerStats.Kills, 0));
        Assert.False(stats.Add(PlayerStats.Kills, -2));
        Assert.True(stats.IsEmpty);
        Assert.True(stats.Add(PlayerStats.Kills));
        Assert.True(stats.Add(PlayerStats.Kills, 2));
        Assert.Equal(3L, stats.Count(PlayerStats.Kills));
        Assert.Equal(0L, stats.Count(PlayerStats.LocksPicked));
    }

    [Fact]
    public void Stat_counters_round_trip_through_the_save_section_and_a_missing_section_clears_them()
    {
        var saved = new PlayerStats();
        saved.Add(PlayerStats.Kills, 4);
        saved.Add(PlayerStats.LocksPicked);
        var loaded = new PlayerStats();
        loaded.Apply(saved.Sections());

        Assert.Equal((4L, 1L), (loaded.Count(PlayerStats.Kills), loaded.Count(PlayerStats.LocksPicked)));
        Assert.Empty(new PlayerStats().Sections());
        loaded.Apply(new Dictionary<string, byte[]>());
        Assert.True(loaded.IsEmpty);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"kills\":-1}")]
    [InlineData("{\"kills\":\"many\"}")]
    [InlineData("{\"kills\":null}")]
    [InlineData("not json")]
    public void A_malformed_stats_section_throws_and_keeps_the_current_counters(string payload)
    {
        var stats = new PlayerStats();
        stats.Add(PlayerStats.Kills, 2);

        Assert.Throws<FormatException>(() => stats.Apply(new Dictionary<string, byte[]> { [PlayerStats.SectionName] = Encoding.UTF8.GetBytes(payload) }));
        Assert.Equal(2L, stats.Count(PlayerStats.Kills));

        stats.Apply(new Dictionary<string, byte[]> { [PlayerStats.SectionName] = "{\"future\":9,\"kills\":1}"u8.ToArray() });
        Assert.Equal(1L, stats.Count(PlayerStats.Kills));
        Assert.Single(stats.Sections());
        Assert.DoesNotContain("future", Encoding.UTF8.GetString(stats.Sections()[PlayerStats.SectionName]));
    }

    [Fact]
    public void Settlements_are_listed_once_per_workshop_and_round_trip_through_the_save_section()
    {
        var known = new PlayerSettlements();

        Assert.False(known.Note("", "Workshop"));
        Assert.False(known.Note("000A:a.esm", " "));
        Assert.True(known.Note("000B:a.esm", "Workshop"));
        Assert.True(known.Note("000A:a.esm", "Workshop"));
        Assert.True(known.Note("000A:a.esm", "Sanctuary Workshop"));
        Assert.Equal(new[] { "000A:a.esm", "000B:a.esm" }, known.All.Select(row => row.Id));

        var loaded = new PlayerSettlements();
        loaded.Apply(known.Sections());
        Assert.Equal(known.All, loaded.All);
        Assert.Throws<FormatException>(() => loaded.Apply(new Dictionary<string, byte[]> { [PlayerSettlements.SectionName] = "[{\"id\":\"x\"}]"u8.ToArray() }));
        Assert.Equal(2, loaded.All.Count);
        loaded.Apply(new Dictionary<string, byte[]>());
        Assert.True(loaded.IsEmpty);
    }

    [Fact]
    public void Data_pages_exist_only_for_a_store_with_rows()
    {
        Assert.Null(PlayerDataLogs.Statistics(new PlayerStats()));
        Assert.Null(PlayerDataLogs.Workshops(new PlayerSettlements()));

        var stats = new PlayerStats();
        stats.Add(PlayerStats.Kills, 12);
        var settlements = new PlayerSettlements();
        settlements.Note("000A:a.esm", "Sanctuary Workshop");
        var log = new QuestLogModel(Array.Empty<Quest>(), null, PlayerDataLogs.Workshops(settlements), PlayerDataLogs.Statistics(stats));

        Assert.Equal(new[] { "Sanctuary Workshop" }, log.Workshops!.Items.Select(shop => shop.Name));
        var entry = log.Statistics!.Categories.Single().Entries.Single();
        Assert.Equal(("Actors killed", "12"), (entry.Label, entry.Value));
    }

    static WorldMapData World(params MapMarker[] markers) => new(new MapBounds(-40000, -40000, 40000, 40000), markers);

    [Fact]
    public void The_xp_curve_totals_and_levels_meet_at_each_threshold()
    {
        var curve = XpCurve.Default;

        Assert.Equal(new long[] { 0, 200, 475, 825 }, new[] { 1, 2, 3, 4 }.Select(curve.TotalFor));
        Assert.Equal(new long[] { 0, 0 }, new[] { 0, -5 }.Select(curve.TotalFor));
        Assert.Equal(new[] { 1, 2, 2, 3, 1 }, new long[] { 199, 200, 474, 475, 0 }.Select(curve.LevelAt));
        Assert.Equal(0.0, curve.Progress(200, 2));
        Assert.Equal(137.0 / 275, curve.Progress(337, 2), 9);
        Assert.Equal(0.0, curve.Progress(long.MaxValue, XpCurve.MaxLevel));
        Assert.Equal(new long[] { 5, 5, 50 }, new[] { 1, 0, 10 }.Select(XpCurve.KillXp));
    }

    [Fact]
    public void The_xp_curve_reads_both_settings_or_keeps_the_default_pair()
    {
        static XpCurve Read(string? baseValue, string? bumpValue)
        {
            var reader = new FakeRecordReader();
            if (baseValue is not null) reader.Add("000001:a.esm", "GMST", XpCurve.BaseSetting).Scalars[RecordCrimeFacts.IntegerPath] = baseValue;
            if (bumpValue is not null) reader.Add("000002:a.esm", "GMST", XpCurve.BumpSetting).Scalars[RecordCrimeFacts.IntegerPath] = bumpValue;
            return XpCurve.Read(reader);
        }

        Assert.Equal(new XpCurve(100, 10), Read("100", "10"));
        Assert.Equal(new XpCurve(100, 0), Read("100", "0"));
        Assert.Equal(XpCurve.Default, Read("100", null));
        Assert.Equal(XpCurve.Default, Read(null, "10"));
        Assert.Equal(XpCurve.Default, Read("0", "10"));
        Assert.Equal(XpCurve.Default, Read("100", "-1"));
        Assert.Equal(XpCurve.Default, Read("100", "x"));
    }

    [Fact]
    public void An_unresolved_victim_level_awards_no_kill_xp()
    {
        Assert.Equal(50L, XpCurve.KillXpOf(10, null));
        Assert.Null(XpCurve.KillXpOf(1, "template stats"));
        Assert.Null(XpCurve.KillXpOf(0, "zone"));
    }

    [Fact]
    public void Experience_awards_raise_the_level_and_ignore_non_positive_amounts()
    {
        var xp = new PlayerExperience();
        var changes = 0;
        xp.Changed += () => changes++;

        Assert.True(xp.IsEmpty);
        Assert.Equal(1, xp.Level);
        Assert.False(xp.Add(0));
        Assert.False(xp.Add(-10));
        Assert.Equal(0, changes);
        Assert.True(xp.Add(199));
        Assert.Equal(1, xp.Level);
        Assert.True(xp.Add(1));
        Assert.Equal((200L, 2), (xp.Total, xp.Level));
        Assert.Equal(0.0, xp.Progress);
        Assert.Equal(2, changes);
        xp.Add(long.MaxValue);
        Assert.Equal(long.MaxValue, xp.Total);
        xp.Clear();
        Assert.Equal((0L, 1), (xp.Total, xp.Level));
    }

    [Fact]
    public void A_new_curve_rederives_the_level_from_the_stored_total()
    {
        var xp = new PlayerExperience();
        xp.Add(475);
        Assert.Equal(3, xp.Level);
        var changes = 0;
        xp.Changed += () => changes++;

        xp.Curve = new XpCurve(1000, 0);
        Assert.Equal(1, xp.Level);
        xp.Curve = new XpCurve(1000, 0);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Experience_saves_round_trips_and_rejects_malformed_sections()
    {
        var xp = new PlayerExperience();
        Assert.Empty(xp.Sections());
        xp.Add(500);
        var saved = xp.Sections();

        var loaded = new PlayerExperience();
        loaded.Apply(saved);
        Assert.Equal((500L, 3), (loaded.Total, loaded.Level));
        loaded.Apply(new Dictionary<string, byte[]>());
        Assert.True(loaded.IsEmpty);

        loaded.Apply(saved);
        foreach (var bad in new[] { "[]", "{}", "{\"total\":-1}", "{\"total\":\"x\"}", "not json" })
        {
            var sections = new Dictionary<string, byte[]> { [PlayerExperience.SectionName] = Encoding.UTF8.GetBytes(bad) };
            Assert.Throws<FormatException>(() => loaded.Apply(sections));
            Assert.Equal(500L, loaded.Total);
        }
    }

    [Fact]
    public void A_teammate_shares_xp_only_while_it_is_a_teammate()
    {
        var teammates = new PlayerTeammates();

        teammates.SetGivesXp("00A", true);
        Assert.False(teammates.GivesXp("00A"));
        teammates.Set("00A", true);
        teammates.SetGivesXp("00A", true);
        Assert.True(teammates.GivesXp("00A"));
        teammates.SetGivesXp("00A", false);
        Assert.False(teammates.GivesXp("00A"));
        teammates.SetGivesXp("00A", true);
        teammates.Set("00A", false);
        teammates.Set("00A", true);
        Assert.False(teammates.GivesXp("00A"));
        teammates.SetGivesXp("00A", true);
        teammates.Clear();
        Assert.False(teammates.GivesXp("00A"));
    }

    [Fact]
    public void The_live_footer_reports_every_sourced_field()
    {
        var when = new DateTime(2287, 10, 23, 15, 5, 0);
        var place = "Sanctuary";
        var status = new LivePipBoyStatus(new PlayerVitals(100, 40, 50, 10), () => 3, () => 10.0, () => 50.0,
                                          () => 0.5, () => 12.0, () => 42L, () => when, () => place);

        Assert.Equal("LEVEL 3", PipBoyFooter.Segments(PipBoyTab.Stats, status)[1]);
        Assert.Equal(new[] { "12", "42" }, PipBoyFooter.Segments(PipBoyTab.Inventory, status));
        Assert.Equal(new[] { "10.23.2287", "3:05 PM" }, PipBoyFooter.Segments(PipBoyTab.Data, status));
        Assert.Equal(new[] { "10.23.2287", "3:05 PM", "Sanctuary" }, PipBoyFooter.Segments(PipBoyTab.Map, status));
        place = " ";
        Assert.Equal(2, PipBoyFooter.Segments(PipBoyTab.Map, status).Count);
    }

    [Fact]
    public void CarryWeightRetriesWhenRecordsBecomeAvailable()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:a.esm", "MISC", "Wrench").Scalars["MISC\\Weight"] = "1.5";
        var items = new RecordItems(reader);
        var available = false;
        var stacks = new List<InventoryStack> { new("000001:a.esm", 2) };
        var reading = new CarryWeightReading(() => stacks, () => available ? items : null);
        Assert.Null(reading.Weight);
        available = true;
        Assert.Equal(3.0, reading.Weight);
    }

    [Fact]
    public void InventoryLedgerMutationsUpdateThePlayerCarryWeight()
    {
        const string player = "000014:Base.esm";
        const string chest = "000100:Base.esm";
        const string item = "000001:a.esm";
        var reader = new FakeRecordReader();
        reader.Add(item, "MISC", "Wrench").Scalars["MISC\\Weight"] = "1.5";
        var items = new PlayerItems();
        var ledger = new ContainerLedger();
        ledger.Freeze(chest, Array.Empty<InventoryStack>());
        var access = new LedgerInventoryAccess(ledger, items, key => key == player);
        var reading = new CarryWeightReading(() => items.Stacks, () => new RecordItems(reader));

        Assert.Equal(0, reading.Weight);
        Assert.True(access.TryAdd(player, item, 4));
        Assert.Equal(4, access.Count(player, item));
        Assert.Equal(6, reading.Weight);
        Assert.Equal(2, access.Move(player, chest, item, 2));
        Assert.Equal(3, reading.Weight);
        Assert.Equal(2, access.Move(player, null, null, int.MaxValue));
        Assert.Equal(0, access.Count(player, null));
        Assert.Equal(0, reading.Weight);
        Assert.Equal(2, access.Move(chest, player, null, int.MaxValue));
        Assert.Equal(3, reading.Weight);
    }

    [Fact]
    public void Carry_weight_sums_stacks_and_rereads_records_only_when_the_stacks_change()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:a.esm", "MISC", "Wrench").Scalars["MISC\\Weight"] = "1.5";
        reader.Add("000002:a.esm", "MISC", "Spring").Scalars["MISC\\Weight"] = "0.25";
        reader.Add("000003:a.esm", "MISC", "Mystery");
        var items = new RecordItems(reader);
        var stacks = new List<InventoryStack>();
        var reading = new CarryWeightReading(() => stacks, () => items);

        Assert.Equal(0.0, reading.Weight);
        stacks.Add(new InventoryStack("000001:a.esm", 2));
        stacks.Add(new InventoryStack("000002:a.esm", 4));
        Assert.Equal(4.0, reading.Weight);
        var calls = reader.SignatureCalls;
        Assert.Equal(4.0, reading.Weight);
        Assert.Equal(calls, reader.SignatureCalls);
        stacks[1] = new InventoryStack("000002:a.esm", 8);
        Assert.Equal(5.0, reading.Weight);
        stacks.Add(new InventoryStack("000003:a.esm", 1));
        Assert.Null(reading.Weight);
        Assert.Null(new CarryWeightReading(() => stacks, () => null).Weight);
    }

    [Fact]
    public void The_data_tab_without_notes_drops_the_page_and_refuses_it()
    {
        var log = new QuestLogModel(Enumerable.Empty<Quest>(), null, new WorkshopLog(), new StatisticsLog(new[] { new StatEntry("k1", "One", "1", "Zed") }), false);

        Assert.False(log.NotesOffered);
        Assert.Equal(new[] { "Active", "Completed", "All", "Workshops", "Statistics" }, DataTabs.Of(log));
        log.SetPage(DataPage.Notes);
        Assert.Equal(DataPage.Quests, log.Page);
        log.SetPage(DataPage.Workshops);
        Assert.Equal(3, DataTabs.IndexOf(log));
        DataTabs.Apply(log, 4);
        Assert.Equal(DataPage.Statistics, log.Page);
        DataTabs.Apply(log, 1);
        Assert.Equal((DataPage.Quests, QuestStatusFilter.Completed), (log.Page, log.StatusFilter));
        Assert.Throws<InvalidOperationException>(() => log.AddNote("t", "x"));
    }
}

public class PipBoyMapCameraTests
{
    static MapModel Make(params MapMarker[] markers) =>
        new(new MapBounds(0, 0, 1000, 1000), 800, 500, markers, 0.75, 5.0);

    [Fact]
    public void Zoom_t_maps_linearly_between_the_model_limits()
    {
        var map = Make();

        Assert.Equal(0.0, map.ZoomT, 9);
        map.SetZoomT(0.5);
        Assert.Equal(0.75 + 0.5 * 4.25, map.Zoom, 9);
        map.SetZoomT(5);
        Assert.Equal(5.0, map.Zoom, 9);
        Assert.Equal(1.0, map.ZoomT, 9);
        map.SetZoomT(double.NaN);
        Assert.Equal(5.0, map.Zoom, 9);
    }

    [Fact]
    public void One_wheel_notch_changes_t_by_fifteen_hundredths_and_clamps_at_the_ends()
    {
        var map = Make();
        map.SetZoomT(0.5);

        MapCamera.ZoomNotch(map, true);
        Assert.Equal(0.65, map.ZoomT, 9);
        MapCamera.ZoomNotch(map, false);
        MapCamera.ZoomNotch(map, false);
        Assert.Equal(0.35, map.ZoomT, 9);

        map.SetZoomT(0.95);
        MapCamera.ZoomNotch(map, true);
        Assert.Equal(1.0, map.ZoomT, 9);
    }

    [Fact]
    public void A_notch_around_an_anchor_keeps_the_world_point_under_it()
    {
        var map = Make();
        map.SetZoomT(0.3);
        var (wx, wy) = map.ScreenToWorld(200, 120);

        MapCamera.ZoomNotch(map, true, 200, 120);

        var (ax, ay) = map.ScreenToWorld(200, 120);
        Assert.Equal(wx, ax, 6);
        Assert.Equal(wy, ay, 6);
    }

    [Fact]
    public void The_right_stick_zoom_is_frame_rate_independent_and_honours_the_deadzone()
    {
        var one = Make();
        var two = Make();
        one.SetZoomT(0.5);
        two.SetZoomT(0.5);

        Assert.True(MapCamera.ZoomStick(one, 1.0, 1.0 / 30.0));
        MapCamera.ZoomStick(two, 1.0, 1.0 / 60.0);
        MapCamera.ZoomStick(two, 1.0, 1.0 / 60.0);

        Assert.Equal(0.55, one.ZoomT, 9);
        Assert.Equal(one.ZoomT, two.ZoomT, 9);
        Assert.False(MapCamera.ZoomStick(one, 0.1, 1.0 / 30.0));
        Assert.False(MapCamera.ZoomStick(one, double.NaN, 1.0 / 30.0));
        Assert.Equal(0.55, one.ZoomT, 9);
    }

    [Fact]
    public void An_arrow_press_pans_thirty_pixels_and_a_drag_scales_by_the_view()
    {
        var map = Make();
        map.SetZoom(2);
        var start = map.CenterX;

        MapCamera.PanArrow(map, 1, 0);
        Assert.Equal(start + 15, map.CenterX, 9);

        map.CenterOn(500, 500);
        MapCamera.Drag(map, MapView.Local, 10, 0);
        Assert.Equal(500 - 10 * 2.75 / 2, map.CenterX, 9);

        map.CenterOn(500, 500);
        MapCamera.Drag(map, MapView.World, 10, 0);
        Assert.Equal(495, map.CenterX, 9);

        MapCamera.Drag(map, MapView.World, double.NaN, 1);
        MapCamera.PanArrow(map, double.PositiveInfinity, 0);
        Assert.Equal(495, map.CenterX, 9);
    }

    [Fact]
    public void The_gutter_lets_the_view_run_six_percent_of_the_viewport_past_the_bounds()
    {
        var plain = Make();
        var padded = Make();
        padded.GutterFraction = MapModel.SpecGutter;
        plain.SetZoom(1);
        padded.SetZoom(1);

        plain.CenterOn(0, 0);
        padded.CenterOn(0, 0);

        Assert.Equal(400, plain.CenterX, 9);
        Assert.Equal(250, plain.CenterY, 9);
        Assert.Equal(400 - 0.06 * 800, padded.CenterX, 9);
        Assert.Equal(250 - 0.06 * 500, padded.CenterY, 9);
    }

    [Fact]
    public void Clamping_to_the_edge_keeps_inside_points_and_insets_thirty_at_the_top_and_ten_elsewhere()
    {
        Assert.Equal((100.0, 100.0), MapCamera.ClampToEdge(100, 100, 800, 500));

        var right = MapCamera.ClampToEdge(4900, 250, 800, 500);
        Assert.Equal(790, right.X, 9);
        Assert.Equal(250, right.Y, 9);

        var top = MapCamera.ClampToEdge(400, -1000, 800, 500);
        Assert.Equal(400, top.X, 9);
        Assert.Equal(30, top.Y, 9);

        var bottom = MapCamera.ClampToEdge(400, 5000, 800, 500);
        Assert.Equal(490, bottom.Y, 9);

        var left = MapCamera.ClampToEdge(-900, 250, 800, 500);
        Assert.Equal(10, left.X, 9);
    }

    [Fact]
    public void The_edge_point_lies_on_the_line_from_the_centre_to_the_marker()
    {
        var (x, y) = MapCamera.ClampToEdge(1600, 1250, 800, 500);

        Assert.Equal(688, x, 9);
        Assert.Equal(490, y, 9);
        Assert.Equal((1600 - 400) / (double)(1250 - 250), (x - 400) / (y - 250), 9);
    }

    [Fact]
    public void Only_quest_kinds_are_clamped_and_they_stay_pickable_on_the_edge()
    {
        var quest = new MapMarker("q", "Dig", "Quest Door", 5000, 500);
        var place = new MapMarker("p", "Far", "Location", 5000, 500);
        var map = Make(quest, place);
        map.SetZoom(1);
        map.CenterOn(500, 500);

        var clamped = map.DisplayPosition(quest);
        var plain = map.DisplayPosition(place);

        Assert.Equal(790, clamped.X, 9);
        Assert.Equal(250, clamped.Y, 9);
        Assert.Equal(4900, plain.X, 9);
        Assert.Equal("q", map.NearestToScreen(790, 250, 10)?.Id);
        Assert.Null(map.NearestToScreen(780, 100, 10));
    }

    [Fact]
    public void Picking_by_pixels_matches_the_old_world_distance_pick_for_inside_markers()
    {
        var map = Make(new MapMarker("a", "A", "Location", 500, 500), new MapMarker("b", "B", "Location", 520, 500));
        map.SetZoom(2);
        map.CenterOn(500, 500);

        Assert.Equal("a", map.NearestToScreen(400, 250, 10)?.Id);
        Assert.Equal("b", map.NearestToScreen(440, 250, 10)?.Id);
        Assert.Null(map.NearestToScreen(600, 250, 10));
    }

    [Fact]
    public void The_label_box_goes_under_the_marker_flips_above_at_the_bottom_and_stays_inside()
    {
        Assert.Equal(new MapLabelBox(350, 210), MapCamera.PlaceLabel(400, 200, 100, 20, 800, 500));
        Assert.Equal(new MapLabelBox(350, 460), MapCamera.PlaceLabel(400, 490, 100, 20, 800, 500));
        Assert.Equal(new MapLabelBox(0, 10 + 5), MapCamera.PlaceLabel(5, 5, 100, 20, 800, 500));
        Assert.Equal(new MapLabelBox(700, 210), MapCamera.PlaceLabel(790, 200, 100, 20, 800, 500));
        Assert.Equal(0, MapCamera.PlaceLabel(400, 200, 900, 20, 800, 500).X);
    }

    [Theory]
    [InlineData("Location", MapGlyph.Location)]
    [InlineData("Settlement", MapGlyph.SettlementOwned)]
    [InlineData("settlement_raider", MapGlyph.SettlementRaider)]
    [InlineData("Quest Door", MapGlyph.Quest)]
    [InlineData("Power Armor", MapGlyph.PowerArmor)]
    [InlineData("Door", MapGlyph.Door)]
    [InlineData("Waypoint", MapGlyph.Waypoint)]
    [InlineData("Type 1", MapGlyph.Location)]
    [InlineData("", MapGlyph.Location)]
    public void Each_kind_maps_to_one_glyph_class_and_unknown_kinds_are_locations(string type, MapGlyph expected)
    {
        Assert.Equal(expected, MapGlyphs.Of(new MapMarker("m", "M", type, 0, 0)));
    }

    [Fact]
    public void An_undiscovered_location_is_hollow_but_other_kinds_keep_their_class()
    {
        Assert.Equal(MapGlyph.LocationUndiscovered, MapGlyphs.Of(new MapMarker("m", "M", "Location", 0, 0, false)));
        Assert.Equal(MapGlyph.Quest, MapGlyphs.Of(new MapMarker("m", "M", "Quest", 0, 0, false)));
    }

    [Fact]
    public void Marker_scale_follows_the_spec_table_for_both_views()
    {
        Assert.Equal(2.0, MapGlyphs.Scale(MapView.Local, 0, false), 9);
        Assert.Equal(1.5, MapGlyphs.Scale(MapView.Local, 1, false), 9);
        Assert.Equal(2.0, MapGlyphs.Scale(MapView.World, 0, false), 9);
        Assert.Equal(0.5, MapGlyphs.Scale(MapView.World, 1, false), 9);
        Assert.Equal(2.5, MapGlyphs.Scale(MapView.Local, 0, true), 9);
        Assert.Equal(1.875, MapGlyphs.Scale(MapView.Local, 1, true), 9);
        Assert.Equal(0.625, MapGlyphs.Scale(MapView.World, 1, true), 9);
        Assert.Equal(2.5 + 0.5 * (0.625 - 2.5), MapGlyphs.Scale(MapView.World, 0.5, true), 9);
        Assert.Equal(0.5, MapGlyphs.Scale(MapView.World, 7, false), 9);
    }

    [Fact]
    public void The_legend_lists_each_drawn_class_once_in_a_fixed_order_with_plain_words()
    {
        var drawn = new[]
        {
            new MapMarker("a", "A", "Quest", 0, 0),
            new MapMarker("b", "B", "Location", 0, 0),
            new MapMarker("c", "C", "Quest Door", 0, 0),
            new MapMarker("d", "D", "Settlement", 0, 0),
        };

        var legend = MapGlyphs.Legend(drawn, true, false);

        Assert.Equal(new[] { MapGlyph.Location, MapGlyph.SettlementOwned, MapGlyph.Quest, MapGlyph.Waypoint }, legend.Select(e => e.Glyph));
        Assert.Equal(new[] { "LOCATION", "SETTLEMENT", "QUEST", "MARKER" }, legend.Select(e => e.Word));
        Assert.Equal(new[] { MapGlyph.Player }, MapGlyphs.Legend(System.Array.Empty<MapMarker>(), false, true).Select(e => e.Glyph));
        Assert.Empty(MapGlyphs.Legend(System.Array.Empty<MapMarker>(), false, false));
    }

    [Fact]
    public void Action_labels_are_plain_words_without_key_names()
    {
        var flow = new MapTravelFlow();
        flow.SetSources(new MapSource(Make(), "world"), new MapSource(Make(), "local"));

        Assert.Equal(new[] { "PLACE MARKER", "LOCAL MAP", "SHOW LEGEND" }, flow.Actions().Select(flow.LabelFor));
        flow.ToggleLegend();
        Assert.Equal("HIDE LEGEND", flow.LabelFor(MapAction.Legend));
        Assert.DoesNotContain(flow.Actions().Select(flow.LabelFor), label => label.StartsWith("R ") || label.StartsWith("L ") || label.StartsWith("ENTER"));
    }

    static double Measure(string text) => text.Length * 10.0;

    [Fact]
    public void Text_that_fits_is_left_alone()
    {
        Assert.Equal(new FittedText("Short", 1, false), TextFit.Fit("Short", 100, Measure));
        Assert.Equal(new FittedText(string.Empty, 1, false), TextFit.Fit(null, 100, Measure));
    }

    [Fact]
    public void Text_that_is_a_little_too_wide_shrinks_to_fit()
    {
        var fitted = TextFit.Fit("0123456789012", 100, Measure);

        Assert.Equal("0123456789012", fitted.Text);
        Assert.Equal(100.0 / 130.0, fitted.Scale, 9);
        Assert.False(fitted.Truncated);
    }

    [Fact]
    public void Text_that_would_shrink_below_the_minimum_is_cut_with_dots_at_the_minimum_scale()
    {
        var fitted = TextFit.Fit("ABCDEFGHIJKLMNOPQRST", 100, Measure);

        Assert.Equal("ABCDEFGHIJKLM...", fitted.Text);
        Assert.Equal(TextFit.MinScale, fitted.Scale, 9);
        Assert.True(fitted.Truncated);
        Assert.True(Measure(fitted.Text) * fitted.Scale <= 100);
    }

    [Fact]
    public void A_zero_width_gives_nothing_and_a_hopeless_width_gives_the_dots()
    {
        Assert.Equal(string.Empty, TextFit.Fit("Name", 0, Measure).Text);
        Assert.Equal("...", TextFit.Fit("Name", 1, Measure).Text);
    }
}

public class PipBoyMapTravelTests
{
    static readonly MapBounds World = new(0, 0, 1000, 1000);

    sealed class Rules : IMapTravelRules
    {
        public Func<MapMarker, TravelVerdict> Decide { get; set; } = _ => TravelVerdict.Yes;

        public TravelVerdict CanFastTravel(MapMarker marker) => Decide(marker);
    }

    sealed class Rig
    {
        public MapTravelFlow Flow = null!;
        public List<FastTravelRequest> Travels = new();
        public List<MapWaypoint?> Waypoints = new();
        public List<string> Sounds = new();
        public List<string> Instructions = new();
    }

    static MapModel WorldModel(bool undiscovered = false) => new(World, 500, 500, new[]
    {
        new MapMarker("far", "Far Town", "location", 800, 800, CanFastTravel: true),
        new MapMarker("blocked", "Blocked Camp", "location", 200, 800, CanFastTravel: false),
        new MapMarker("fog", "Hidden Ruin", "location", 500, 500, Discovered: false, CanFastTravel: true),
        new MapMarker("door", "Door", "door", 100, 100, CanFastTravel: true),
        new MapMarker("way", "Marker", "waypoint", 900, 100),
    }, 0.25, 8) { ShowUndiscovered = undiscovered };

    static MapModel LocalModel() => new(new MapBounds(0, 0, 100, 100), 100, 100, new[]
    {
        new MapMarker("loc1", "Cache", "location", 20, 30),
    }, 0.75, 2.0);

    static Rig Make(IMapTravelRules? rules = null, bool undiscovered = false, bool world = true, bool local = false, string? identity = null)
    {
        var rig = new Rig { Flow = new MapTravelFlow(rules) };
        rig.Flow.FastTravelRequested += rig.Travels.Add;
        rig.Flow.WaypointChanged += rig.Waypoints.Add;
        rig.Flow.SoundRequested += rig.Sounds.Add;
        rig.Flow.InstructionChanged += rig.Instructions.Add;
        rig.Flow.SetSources(world ? new MapSource(WorldModel(undiscovered), "world") : null,
                            local ? new MapSource(LocalModel(), "local") : null, identity);
        return rig;
    }

    [Fact]
    public void Travel_choice_yes_raises_exactly_one_request_and_a_second_choose_does_nothing()
    {
        var rig = Make();
        rig.Flow.Pick("far");

        rig.Flow.Accept();

        Assert.Equal("Travel to Far Town?", rig.Flow.Choice!.Prompt);
        Assert.Equal(new[] { "YES", "NO", "PLACE MARKER" }, rig.Flow.Choice.Options.Select(o => o.Label));
        Assert.True(rig.Flow.Handle(MenuInputAction.Accept));
        Assert.Equal(new[] { new FastTravelRequest("far", 800, 800) }, rig.Travels);
        Assert.Contains("Confirm", rig.Sounds);
        Assert.Null(rig.Flow.Choice);
        Assert.False(rig.Flow.Choose(0));
        Assert.Single(rig.Travels);
        Assert.Empty(rig.Waypoints);
    }

    [Fact]
    public void Travel_choice_no_and_back_do_not_travel_and_place_marker_sets_the_waypoint_at_the_marker()
    {
        var rig = Make();
        rig.Flow.Pick("far");

        rig.Flow.Accept();
        rig.Flow.Handle(MenuInputAction.Down);
        rig.Flow.Handle(MenuInputAction.Accept);
        Assert.Empty(rig.Travels);
        Assert.Contains("Cancel", rig.Sounds);

        rig.Flow.Accept();
        Assert.True(rig.Flow.Back());
        Assert.Empty(rig.Travels);
        Assert.Empty(rig.Waypoints);
        Assert.False(rig.Flow.Back());

        rig.Flow.Accept();
        rig.Flow.Handle(MenuInputAction.Down);
        rig.Flow.Handle(MenuInputAction.Down);
        rig.Flow.Handle(MenuInputAction.Down);
        rig.Flow.Handle(MenuInputAction.Accept);
        Assert.Empty(rig.Travels);
        Assert.Equal(new MapWaypoint("world", 800, 800), Assert.Single(rig.Waypoints));
        Assert.Equal(new MapWaypoint("world", 800, 800), rig.Flow.Waypoint);
    }

    [Fact]
    public void An_undiscovered_marker_offers_to_place_a_marker_instead_of_travelling()
    {
        var rig = Make(undiscovered: true);

        Assert.True(rig.Flow.Pick("fog"));
        rig.Flow.Accept();

        Assert.Equal(MapTravelFlow.UndiscoveredPrompt, rig.Flow.Choice!.Prompt);
        Assert.Equal(new[] { "YES", "NO" }, rig.Flow.Choice.Options.Select(o => o.Label));
        rig.Flow.Handle(MenuInputAction.Accept);
        Assert.Empty(rig.Travels);
        Assert.Equal(new MapWaypoint("world", 500, 500), rig.Flow.Waypoint);
    }

    [Fact]
    public void A_host_travel_rule_refusal_shows_only_its_reason_with_the_marker_question_and_never_travels()
    {
        var rules = new Rules { Decide = _ => TravelVerdict.No("Too heavy to travel") };
        var rig = Make(rules);
        rig.Flow.Pick("far");

        rig.Flow.Accept();

        Assert.Equal("Too heavy to travel. " + MapTravelFlow.PlaceMarkerQuestion, rig.Flow.Choice!.Prompt);
        Assert.Null(rig.Flow.Choice.Reason);
        rig.Flow.Handle(MenuInputAction.Down);
        rig.Flow.Handle(MenuInputAction.Accept);
        Assert.Empty(rig.Travels);
        Assert.Empty(rig.Waypoints);
        Assert.False(rig.Flow.VerdictFor(WorldModel().Marker("far")!).Allowed);
    }

    [Fact]
    public void Accept_on_empty_map_places_then_moves_or_removes_the_waypoint()
    {
        var rig = Make();

        rig.Flow.Accept((300.0, 400.0));
        Assert.Equal(new MapWaypoint("world", 300, 400), rig.Flow.Waypoint);
        Assert.Null(rig.Flow.Choice);

        rig.Flow.Accept((10.0, 20.0));
        Assert.Equal("Move the marker?", rig.Flow.Choice!.Prompt);
        Assert.Equal(new[] { "MOVE MARKER", "REMOVE MARKER", "CANCEL" }, rig.Flow.Choice.Options.Select(o => o.Label));
        rig.Flow.Choose(0);
        Assert.Equal(new MapWaypoint("world", 10, 20), rig.Flow.Waypoint);

        rig.Flow.Accept((70.0, 80.0));
        Assert.True(rig.Flow.Back());
        Assert.Equal(new MapWaypoint("world", 10, 20), rig.Flow.Waypoint);
        Assert.Equal(2, rig.Waypoints.Count);

        rig.Flow.Accept((70.0, 80.0));
        rig.Flow.Choose(1);
        Assert.Null(rig.Flow.Waypoint);
        Assert.Null(rig.Waypoints.Last());
    }

    [Fact]
    public void The_waypoint_door_and_non_travel_markers_fall_through_to_placing_at_the_cursor()
    {
        var rig = Make();

        rig.Flow.Pick("way");
        rig.Flow.Accept((50.0, 60.0));
        Assert.Equal(new MapWaypoint("world", 50, 60), rig.Flow.Waypoint);

        rig.Flow.SetWaypointExternal(null);
        rig.Flow.Pick("door");
        rig.Flow.Accept((11.0, 12.0));
        Assert.Null(rig.Flow.Choice);
        Assert.Equal(new MapWaypoint("world", 11, 12), rig.Flow.Waypoint);

        rig.Flow.SetWaypointExternal(null);
        rig.Flow.Pick("blocked");
        rig.Flow.Accept((13.0, 14.0));
        Assert.Empty(rig.Travels);
        Assert.Equal(new MapWaypoint("world", 13, 14), rig.Flow.Waypoint);
        Assert.True(MapMarkerKinds.IsNeverTravelTarget("QUEST_DOOR"));
        Assert.True(MapMarkerKinds.IsNeverTravelTarget("Player"));
    }

    [Fact]
    public void Local_view_never_fast_travels_and_only_places_markers_inside_its_bounds()
    {
        var rig = Make(world: false, local: true);
        rig.Flow.Map!.SelectMarker("loc1", false);

        rig.Flow.Accept((40.0, 50.0));
        Assert.Empty(rig.Travels);
        Assert.Equal(new MapWaypoint("local", 40, 50), rig.Flow.Waypoint);

        var outside = Make(world: false, local: true);
        outside.Flow.Accept((500.0, 500.0));
        Assert.Null(outside.Flow.Waypoint);
        Assert.Empty(outside.Waypoints);
    }

    [Fact]
    public void An_open_choice_blocks_selection_and_clamps_its_cursor()
    {
        var rig = Make();
        rig.Flow.Pick("far");
        rig.Flow.Accept();

        Assert.True(rig.Flow.IsModalOpen);
        Assert.False(rig.Flow.Pick("blocked"));
        rig.Flow.UpdateSelection(5, 5);
        Assert.Equal("far", rig.Flow.Map!.SelectedId);
        rig.Flow.Handle(MenuInputAction.Up);
        Assert.Equal(0, rig.Flow.ChoiceIndex);
        for (var i = 0; i < 6; i++) rig.Flow.Handle(MenuInputAction.Down);
        Assert.Equal(2, rig.Flow.ChoiceIndex);
        Assert.True(rig.Flow.Handle(MenuInputAction.Back));
        Assert.False(rig.Flow.IsModalOpen);
        Assert.Empty(rig.Travels);
    }

    [Fact]
    public void A_choice_that_became_stale_does_nothing_and_closes()
    {
        var rig = Make();
        rig.Flow.Pick("far");
        rig.Flow.Accept();

        rig.Flow.SetWaypointExternal(new MapWaypoint("world", 1, 1));

        Assert.False(rig.Flow.Choose(0));
        Assert.Null(rig.Flow.Choice);
        Assert.Empty(rig.Travels);
    }

    [Fact]
    public void Rebinding_or_replacing_the_source_closes_the_choice_without_choosing()
    {
        var rig = Make();
        rig.Flow.Pick("far");
        rig.Flow.Accept();
        rig.Flow.Rebind();
        Assert.Null(rig.Flow.Choice);
        Assert.Equal("far", rig.Flow.Map!.SelectedId);

        rig.Flow.Pick("far");
        rig.Flow.Accept();
        rig.Flow.SetSources(new MapSource(WorldModel(), "world"), null);
        Assert.Null(rig.Flow.Choice);
        Assert.Empty(rig.Travels);
        Assert.Empty(rig.Waypoints);
    }

    [Fact]
    public void Losing_the_selected_source_shows_the_unavailable_text_and_refuses_actions()
    {
        var rig = Make(local: true);
        rig.Flow.Pick("far");
        rig.Flow.Accept();

        rig.Flow.SetSources(null, new MapSource(LocalModel(), "local"));

        Assert.Null(rig.Flow.Choice);
        Assert.Equal("WORLD MAP UNAVAILABLE", rig.Flow.UnavailableText);
        Assert.False(rig.Flow.SourceAvailable);
        Assert.False(rig.Flow.ToggleLegend());
        rig.Flow.Accept((5.0, 5.0));
        Assert.Empty(rig.Travels);
        Assert.Empty(rig.Waypoints);
        Assert.Equal("R LOCAL MAP", rig.Flow.InstructionText());

        var views = new List<MapView>();
        rig.Flow.ViewChanged += views.Add;
        Assert.True(rig.Flow.Switch());
        Assert.Equal(new[] { MapView.Local }, views);
        Assert.Null(rig.Flow.UnavailableText);
    }

    [Fact]
    public void An_explicit_local_choice_survives_source_restoration_but_not_a_new_world_identity()
    {
        var rig = Make(local: true, identity: "W1");
        rig.Flow.Switch();
        Assert.Equal(MapView.Local, rig.Flow.View);

        rig.Flow.SetSources(new MapSource(WorldModel(), "world"), new MapSource(LocalModel(), "local"), "W1");
        Assert.Equal(MapView.Local, rig.Flow.View);

        rig.Flow.SetSources(new MapSource(WorldModel(), "world"), new MapSource(LocalModel(), "local"), "W2");
        Assert.Equal(MapView.World, rig.Flow.View);
    }

    [Fact]
    public void Focus_marker_switches_to_the_view_that_has_it_selects_it_and_zooms_to_the_middle()
    {
        var rig = Make(local: true);
        var views = new List<MapView>();
        rig.Flow.ViewChanged += views.Add;

        Assert.True(rig.Flow.FocusMarker("loc1"));

        Assert.Equal(MapView.Local, rig.Flow.View);
        Assert.Equal(new[] { MapView.Local }, views);
        Assert.Equal("loc1", rig.Flow.Map!.SelectedId);
        Assert.Equal(1.375, rig.Flow.Map.Zoom, 6);
        Assert.Equal(string.Empty, rig.Flow.Notice);
    }

    [Fact]
    public void Focusing_an_unknown_marker_changes_nothing_and_shows_the_notice_for_two_seconds()
    {
        var rig = Make(local: true);
        rig.Flow.Pick("far");

        Assert.False(rig.Flow.FocusMarker("nope"));
        Assert.Equal(MapView.World, rig.Flow.View);
        Assert.Equal("far", rig.Flow.Map!.SelectedId);
        Assert.Equal("MARKER NOT FOUND", rig.Flow.Notice);

        rig.Flow.Tick(1.9);
        Assert.Equal("MARKER NOT FOUND", rig.Flow.Notice);
        rig.Flow.Tick(0.2);
        Assert.Equal(string.Empty, rig.Flow.Notice);
        Assert.False(rig.Flow.FocusMarker("fog"));
    }

    [Fact]
    public void Instruction_text_lists_only_the_valid_actions_and_announces_changes()
    {
        var rig = Make(local: true);
        Assert.Equal("ENTER PLACE MARKER   R LOCAL MAP   L SHOW LEGEND", rig.Flow.InstructionText());

        rig.Flow.Pick("far");
        Assert.Equal("ENTER FAST TRAVEL   R LOCAL MAP   L SHOW LEGEND", rig.Flow.InstructionText());
        Assert.Contains("ENTER FAST TRAVEL   R LOCAL MAP   L SHOW LEGEND", rig.Instructions);

        rig.Flow.ToggleLegend();
        Assert.Equal("ENTER FAST TRAVEL   R LOCAL MAP   L HIDE LEGEND", rig.Flow.InstructionText(a => a == MapAction.Legend ? "L" : a == MapAction.SwitchView ? "R" : "ENTER"));

        rig.Flow.Pick("blocked");
        Assert.DoesNotContain(MapAction.FastTravel, rig.Flow.Actions());
        Assert.Contains(MapAction.PlaceMarker, rig.Flow.Actions());

        rig.Flow.Pick("far");
        rig.Flow.Accept();
        Assert.Equal(string.Empty, rig.Flow.InstructionText());
    }

    [Fact]
    public void Selection_follows_the_nearest_marker_within_fifty_pixels_and_rolls_over_once()
    {
        var rig = Make();

        rig.Flow.UpdateSelection(400, 400);
        Assert.Equal("far", rig.Flow.Map!.SelectedId);
        rig.Flow.UpdateSelection(405, 402);
        Assert.Equal(1, rig.Sounds.Count(s => s == "MapRollover"));

        rig.Flow.UpdateSelection(10, 300);
        Assert.Null(rig.Flow.Map.SelectedId);
    }
}

public class PipBoyMapModelTests
{
    static readonly MapBounds World = new(0, 0, 1000, 1000);

    static MapMarker[] Markers() => new[]
    {
        new MapMarker("m1", "Shelter 1", "shelter", 100, 100, CanFastTravel: true),
        new MapMarker("m2", "Corner Store", "shop", 900, 100),
        new MapMarker("m3", "Old Mill", "ruin", 500, 500, Discovered: false, CanFastTravel: true),
        new MapMarker("m4", "Water Tower", "landmark", 110, 100),
    };

    static MapModel Make() => new(World, 500, 500, Markers(), 0.25, 8);

    static string[] Ids(MapModel map) => map.VisibleMarkers.Select(m => m.Id).ToArray();

    [Fact]
    public void Starts_fitted_and_centred_and_screen_conversion_round_trips()
    {
        var map = Make();

        Assert.Equal(0.5, map.Zoom);
        Assert.Equal(500.0, map.CenterX);
        Assert.Equal(500.0, map.CenterY);
        Assert.Equal((250.0, 250.0), map.WorldToScreen(500, 500));
        Assert.Equal((0.0, 0.0), map.WorldToScreen(0, 0));
        Assert.Equal((500.0, 500.0), map.WorldToScreen(1000, 1000));

        var (wx, wy) = map.ScreenToWorld(125, 375);
        Assert.Equal(125.0, map.WorldToScreen(wx, wy).X, 6);
        Assert.Equal(375.0, map.WorldToScreen(wx, wy).Y, 6);
    }

    [Fact]
    public void Zoom_is_clamped_and_ignores_nonsense_factors()
    {
        var map = Make();

        map.ZoomBy(100);
        Assert.Equal(8.0, map.Zoom);
        map.ZoomBy(0.000001);
        Assert.Equal(0.25, map.Zoom);

        map.ZoomBy(0);
        map.ZoomBy(-3);
        map.ZoomBy(double.NaN);
        map.SetZoom(double.PositiveInfinity);
        Assert.Equal(0.25, map.Zoom);
    }

    [Fact]
    public void Zooming_around_an_anchor_keeps_the_world_point_under_it_fixed()
    {
        var map = Make();
        map.SetZoom(2);
        map.CenterOn(300, 300);
        var before = map.ScreenToWorld(100, 100);

        map.ZoomBy(2, 100, 100);

        Assert.Equal(4.0, map.Zoom);
        var after = map.ScreenToWorld(100, 100);
        Assert.Equal(before.X, after.X, 6);
        Assert.Equal(before.Y, after.Y, 6);
        Assert.Equal(262.5, map.CenterX, 6);
    }

    [Fact]
    public void Panning_is_clamped_so_the_view_never_leaves_the_world()
    {
        var map = Make();
        map.SetZoom(2);

        map.PanByWorld(-10000, 10000);

        Assert.Equal(125.0, map.CenterX);
        Assert.Equal(875.0, map.CenterY);
    }

    [Fact]
    public void Dragging_moves_the_map_with_the_pointer_so_the_centre_moves_the_other_way()
    {
        var map = Make();
        map.SetZoom(2);

        map.DragByScreen(100, -40);

        Assert.Equal(450.0, map.CenterX);
        Assert.Equal(520.0, map.CenterY);
    }

    [Fact]
    public void A_view_larger_than_the_world_stays_centred_on_that_axis()
    {
        var map = new MapModel(World, 500, 500, null, 0.05, 8);

        map.SetZoom(0.05);
        map.PanByWorld(300, 300);

        Assert.Equal(500.0, map.CenterX);
        Assert.Equal(500.0, map.CenterY);
    }

    [Fact]
    public void Resizing_the_viewport_reclamps_the_centre_and_ignores_empty_sizes()
    {
        var map = Make();
        map.SetZoom(2);
        map.PanByWorld(-10000, 0);
        Assert.Equal(125.0, map.CenterX);

        map.SetViewport(1000, 500);
        Assert.Equal(250.0, map.CenterX);

        map.SetViewport(0, 500);
        Assert.Equal(1000.0, map.ViewWidth);
    }

    [Fact]
    public void Invalid_construction_arguments_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapModel(new MapBounds(0, 0, 0, 10), 100, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapModel(World, 0, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapModel(World, 100, 100, null, 4, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapModel(World, 100, 100, null, 0, 2));
    }

    [Fact]
    public void Type_filter_discovery_and_text_search_decide_which_markers_are_visible()
    {
        var map = Make();

        Assert.Equal(new[] { "m1", "m2", "m4" }, Ids(map));
        Assert.Equal(new[] { "shelter", "shop", "ruin", "landmark" }, map.Types);

        map.SetTypeVisible("shop", false);
        Assert.False(map.IsTypeVisible("shop"));
        Assert.Equal(new[] { "m1", "m4" }, Ids(map));

        map.SetSearch("tower");
        Assert.Equal(new[] { "m4" }, Ids(map));

        map.SetSearch(null);
        map.SetTypeVisible("shop", true);
        map.Upsert(new MapMarker("m3", "Old Mill", "ruin", 500, 500));
        Assert.Equal(new[] { "m1", "m2", "m3", "m4" }, Ids(map));
    }

    [Fact]
    public void Nearest_picks_the_closest_visible_marker_and_breaks_ties_by_id()
    {
        var map = Make();

        Assert.Equal("m4", map.Nearest(108, 100)?.Id);
        Assert.Equal("m1", map.Nearest(105, 100)?.Id);
        Assert.Null(map.Nearest(500, 500, 10));

        map.SetTypeVisible("landmark", false);
        Assert.Equal("m1", map.Nearest(108, 100)?.Id);
    }

    [Fact]
    public void Nearest_to_screen_uses_pixels_not_world_units()
    {
        var map = Make();

        Assert.Equal("m4", map.NearestToScreen(55, 52, 10)?.Id);
        Assert.Null(map.NearestToScreen(300, 300, 5));
        Assert.Null(map.NearestToScreen(55, 52, 1));
    }

    [Fact]
    public void Selecting_a_marker_centres_the_view_and_reveals_a_hidden_type_but_not_undiscovered_markers()
    {
        var map = Make();
        map.SetZoom(2);
        map.SetTypeVisible("shelter", false);

        Assert.True(map.Select("m1"));

        Assert.True(map.IsTypeVisible("shelter"));
        Assert.Equal("m1", map.CurrentKey);
        Assert.Equal(125.0, map.CenterX);
        Assert.Equal(125.0, map.CenterY);
        Assert.False(map.Select("m3"));
        Assert.False(map.Select("nope"));
        Assert.Equal("m1", map.SelectedId);
    }

    [Fact]
    public void Picking_a_marker_without_centring_keeps_the_view_where_it_is()
    {
        var map = Make();
        map.SetZoom(2);
        map.CenterOn(600, 600);

        Assert.True(map.SelectMarker("m1", false));

        Assert.Equal("m1", map.SelectedId);
        Assert.Equal(600.0, map.CenterX);
        Assert.Equal("Shelter 1", map.Marker("m1")?.Name);
        Assert.Null(map.Marker("nope"));
    }

    [Fact]
    public void Cycling_walks_visible_markers_by_name_and_wraps_both_ways()
    {
        var map = Make();

        Assert.True(map.Cycle(1));
        Assert.Equal("m2", map.SelectedId);
        map.Cycle(1);
        Assert.Equal("m1", map.SelectedId);
        map.Cycle(1);
        Assert.Equal("m4", map.SelectedId);
        map.Cycle(1);
        Assert.Equal("m2", map.SelectedId);
        map.Cycle(-1);
        Assert.Equal("m4", map.SelectedId);

        foreach (var type in map.Types) map.SetTypeVisible(type, false);
        Assert.False(map.Cycle(1));
    }

    [Fact]
    public void Fast_travel_is_a_plain_request_only_for_discovered_travel_enabled_markers()
    {
        var map = Make();

        Assert.Null(map.RequestFastTravel());

        map.Select("m1");
        Assert.Equal(new FastTravelRequest("m1", 100, 100), map.RequestFastTravel());

        map.Select("m2");
        Assert.Null(map.RequestFastTravel());
        Assert.Equal(new FastTravelRequest("m1", 100, 100), map.RequestFastTravel("m1"));
        Assert.Null(map.RequestFastTravel("m3"));
        Assert.Null(map.RequestFastTravel("nope"));
    }

    [Fact]
    public void Player_marker_centres_the_view_only_once_a_position_is_known()
    {
        var map = Make();
        map.SetZoom(2);

        Assert.False(map.CenterOnPlayer());
        map.SetPlayer(300, 400);

        Assert.True(map.CenterOnPlayer());
        Assert.Equal(300.0, map.CenterX);
        Assert.Equal(400.0, map.CenterY);
    }

    [Fact]
    public void Global_search_lists_only_discovered_markers_and_removing_the_selection_clears_it()
    {
        var map = Make();

        var tower = Assert.Single(map.Search(ListSearch.Tokenize("tower")));
        Assert.Equal(new PipBoySearchHit(PipBoyTab.Map, "m4", "Water Tower", "landmark"), tower);
        Assert.Empty(map.Search(ListSearch.Tokenize("mill")));

        map.Select("m4");
        Assert.True(map.Remove("m4"));
        Assert.Null(map.SelectedId);
        Assert.False(map.Remove("m4"));
    }

    static FakeRecordReader WorldFeed(int worldFlags = 0)
    {
        var records = new FakeRecordReader();
        var world = records.Add("000800:W.esm", "WRLD");
        world.Scalars[WorldMapFeed.NwCellXPath] = "-2";
        world.Scalars[WorldMapFeed.NwCellYPath] = "3";
        world.Scalars[WorldMapFeed.SeCellXPath] = "5";
        world.Scalars[WorldMapFeed.SeCellYPath] = "-4";
        world.Scalars[WorldMapFeed.WorldFlagsPath] = worldFlags.ToString();
        Marker(records, world, "000810:W.esm", "Sanctuary", 100, 200, 3);
        Marker(records, world, "000811:W.esm", "Hidden Cave", 300, -400, 2);
        Marker(records, world, "000812:W.esm", "Lookout", 500, 600, 1);
        return records;
    }

    static void Marker(FakeRecordReader records, FakeRecord world, string id, string name, double x, double y, int flags, string? editorId = null)
    {
        var marker = records.Add(id, "REFR", editorId, name);
        marker.Scalars[WorldMapFeed.PositionXPath] = x.ToString(System.Globalization.CultureInfo.InvariantCulture);
        marker.Scalars[WorldMapFeed.PositionYPath] = y.ToString(System.Globalization.CultureInfo.InvariantCulture);
        marker.Scalars[WorldMapFeed.MarkerFlagsPath] = flags.ToString();
        world.MapMarkers.Add(id);
    }

    [Fact]
    public void World_map_bounds_come_from_the_cell_rectangle_with_y_negated()
    {
        var data = WorldMapFeed.Read(WorldFeed(), "000800:W.esm")!;

        Assert.Equal(new MapBounds(-2 * 4096, -4 * 4096, 6 * 4096, 4 * 4096), data.Bounds);
    }

    [Fact]
    public void A_world_that_cannot_fast_travel_clears_every_marker_travel_flag()
    {
        var data = WorldMapFeed.Read(WorldFeed(WorldMapFeed.CantFastTravelWorld), "000800:W.esm")!;

        Assert.All(data.Markers, m => Assert.False(m.CanFastTravel));
    }

    [Fact]
    public void A_worldspace_without_a_usable_cell_rectangle_gives_no_map()
    {
        var records = WorldFeed();

        Assert.Null(WorldMapFeed.Read(records, "009999:W.esm"));
        records.Records["000800:W.esm"].Scalars[WorldMapFeed.SeCellXPath] = "-9";
        Assert.Null(WorldMapFeed.Read(records, "000800:W.esm"));
        records.Records["000800:W.esm"].Scalars[WorldMapFeed.SeCellXPath] = "5";
        records.Records["000800:W.esm"].Scalars.Remove(WorldMapFeed.NwCellYPath);
        Assert.Null(WorldMapFeed.Read(records, "000800:W.esm"));
    }

    [Fact]
    public void Empty_world_gives_an_empty_map_and_unplaced_markers_are_dropped()
    {
        var records = WorldFeed();
        var world = records.Records["000800:W.esm"];
        world.MapMarkers.Clear();
        Assert.Empty(WorldMapFeed.Read(records, "000800:W.esm")!.Markers);

        Marker(records, world, "000821:W.esm", "No Position", 1, 1, 3);
        records.Records["000821:W.esm"].Scalars.Remove(WorldMapFeed.PositionYPath);

        Assert.Empty(WorldMapFeed.Read(records, "000800:W.esm")!.Markers);
    }

    [Fact]
    public void A_marker_without_a_resolvable_name_is_kept_under_a_fallback_name()
    {
        var records = WorldFeed();
        var world = records.Records["000800:W.esm"];
        world.MapMarkers.Clear();
        Marker(records, world, "000820:W.esm", "", 1, 1, 3);
        Marker(records, world, "000821:W.esm", "", 2, 2, 3, "UseLocationMarker");

        var names = WorldMapFeed.Read(records, "000800:W.esm")!.Markers.ToDictionary(m => m.Id, m => m.Name);

        Assert.Equal(WorldMapFeed.UnnamedMarker, names["000820:W.esm"]);
        Assert.Equal("UseLocationMarker", names["000821:W.esm"]);
    }

    [Theory]
    [InlineData(false, true, true, false, MapTravelRules.NoExecutorReason)]
    [InlineData(false, true, false, false, null)]
    [InlineData(true, true, true, true, null)]
    [InlineData(true, false, true, false, null)]
    [InlineData(true, true, false, false, null)]
    public void Travel_rules_allow_only_discovered_fast_travel_markers_and_only_with_an_executor(bool executor, bool discovered, bool canTravel, bool allowed, string? reason)
    {
        var verdict = new MapTravelRules(executor).CanFastTravel(new MapMarker("m", "M", "location", 0, 0, discovered, canTravel));

        Assert.Equal(allowed, verdict.Allowed);
        Assert.Equal(reason, verdict.Reason);
    }
}

public class PipBoyModelTests
{
    sealed class FakeSource : IPipBoyTabSource
    {
        readonly List<string> _keys;

        public FakeSource(PipBoyTab tab, params string[] keys)
        {
            Tab = tab;
            _keys = keys.ToList();
            CurrentKey = keys[0];
        }

        public PipBoyTab Tab { get; }

        public void Remove(string key) => _keys.Remove(key);

        public string? CurrentKey { get; set; }

        public bool Select(string key)
        {
            if (!_keys.Contains(key)) return false;
            CurrentKey = key;
            return true;
        }

        public IReadOnlyList<PipBoySearchHit> Search(IReadOnlyList<string> tokens) =>
            _keys.Where(k => ListSearch.Matches(k, tokens)).Select(k => new PipBoySearchHit(Tab, k, k, string.Empty)).ToArray();
    }

    static List<PipBoyEvent> Capture(PipBoyModel model)
    {
        var events = new List<PipBoyEvent>();
        model.Raised += events.Add;
        return events;
    }

    static PipBoyModel Searchable()
    {
        var model = new PipBoyModel();
        model.Register(new FakeSource(PipBoyTab.Inventory, "tonic", "rifle ammo"));
        model.Register(new FakeSource(PipBoyTab.Data, "find the rifle", "radio quest"));
        model.Register(new FakeSource(PipBoyTab.Map, "rifle shop"));
        model.Open();
        return model;
    }

    [Fact]
    public void Instant_transitions_pass_through_opening_then_open_and_closing_then_closed()
    {
        var model = new PipBoyModel();
        var events = Capture(model);

        Assert.True(model.Open());
        Assert.Equal(PipBoyPhase.Open, model.Phase);
        Assert.True(model.Close());
        Assert.Equal(PipBoyPhase.Closed, model.Phase);

        Assert.Equal(new PipBoyEvent[]
        {
            new PipBoyPhaseChanged(PipBoyPhase.Opening),
            new PipBoyPhaseChanged(PipBoyPhase.Open),
            new PipBoyPhaseChanged(PipBoyPhase.Closing),
            new PipBoyPhaseChanged(PipBoyPhase.Closed),
        }, events);
    }

    [Fact]
    public void A_model_with_no_listener_still_opens_and_closes()
    {
        var model = new PipBoyModel();

        Assert.True(model.Open());
        Assert.True(model.CycleTab(1));
        Assert.True(model.Close());
        Assert.Equal(PipBoyPhase.Closed, model.Phase);
    }

    [Fact]
    public void Timed_transitions_block_tab_changes_until_completed_and_can_be_reversed()
    {
        var model = new PipBoyModel { InstantTransitions = false };

        model.Open();
        Assert.Equal(PipBoyPhase.Opening, model.Phase);
        Assert.False(model.SelectTab(PipBoyTab.Map));
        Assert.False(model.CycleTab(1));
        Assert.False(model.Open());

        Assert.True(model.CompleteTransition());
        Assert.Equal(PipBoyPhase.Open, model.Phase);
        Assert.True(model.SelectTab(PipBoyTab.Map));

        model.Close();
        Assert.Equal(PipBoyPhase.Closing, model.Phase);
        Assert.True(model.Open());
        Assert.Equal(PipBoyPhase.Opening, model.Phase);
        model.CompleteTransition();
        Assert.Equal(PipBoyPhase.Open, model.Phase);
        Assert.False(model.CompleteTransition());
    }

    [Fact]
    public void Closing_an_open_menu_while_closed_or_closing_is_a_no_op_and_toggle_flips()
    {
        var model = new PipBoyModel();

        Assert.False(model.Close());
        Assert.True(model.Toggle());
        Assert.Equal(PipBoyPhase.Open, model.Phase);
        Assert.True(model.Toggle());
        Assert.Equal(PipBoyPhase.Closed, model.Phase);
    }

    [Fact]
    public void Cycling_visits_every_tab_in_order_and_wraps_both_ways()
    {
        var model = new PipBoyModel();
        model.Open();
        var seen = new List<PipBoyTab> { model.Tab };

        for (var i = 0; i < 5; i++)
        {
            model.CycleTab(1);
            seen.Add(model.Tab);
        }

        Assert.Equal(new[]
        {
            PipBoyTab.Stats, PipBoyTab.Inventory, PipBoyTab.Data, PipBoyTab.Map, PipBoyTab.Radio, PipBoyTab.Stats,
        }, seen);
        model.CycleTab(-1);
        Assert.Equal(PipBoyTab.Radio, model.Tab);
    }

    [Fact]
    public void Opening_straight_to_a_tab_is_silent_but_later_tab_changes_raise_an_event()
    {
        var model = new PipBoyModel();
        var events = Capture(model);

        model.Open(PipBoyTab.Map);
        Assert.Equal(PipBoyTab.Map, model.Tab);
        Assert.DoesNotContain(events, e => e is PipBoyTabChanged);

        model.SelectTab(PipBoyTab.Radio);
        Assert.Contains(new PipBoyTabChanged(PipBoyTab.Map, PipBoyTab.Radio), events);
        Assert.False(model.SelectTab(PipBoyTab.Radio));
    }

    [Fact]
    public void Cursor_of_each_tab_is_restored_when_the_tab_is_entered_again()
    {
        var model = new PipBoyModel();
        var inventory = new FakeSource(PipBoyTab.Inventory, "a", "b", "c");
        model.Register(inventory);
        model.Open(PipBoyTab.Inventory);
        inventory.Select("c");

        model.SelectTab(PipBoyTab.Map);
        inventory.CurrentKey = "a";
        model.SelectTab(PipBoyTab.Inventory);

        Assert.Equal("c", inventory.CurrentKey);
        Assert.Equal("c", model.RememberedKey(PipBoyTab.Inventory));
    }

    [Fact]
    public void Saved_state_restores_the_tab_and_every_cursor_into_a_fresh_model()
    {
        var first = new PipBoyModel();
        var firstInventory = new FakeSource(PipBoyTab.Inventory, "a", "b", "c");
        var firstData = new FakeSource(PipBoyTab.Data, "x", "y");
        first.Register(firstInventory);
        first.Register(firstData);
        first.Open(PipBoyTab.Data);
        firstInventory.Select("b");
        firstData.Select("y");
        var saved = first.ExportState();

        var second = new PipBoyModel();
        second.ImportState(saved);
        var inventory = new FakeSource(PipBoyTab.Inventory, "a", "b", "c");
        var data = new FakeSource(PipBoyTab.Data, "x", "y");
        second.Register(inventory);
        second.Register(data);

        Assert.Equal(PipBoyTab.Data, second.Tab);
        Assert.Equal("b", inventory.CurrentKey);
        Assert.Equal("y", data.CurrentKey);
    }

    [Fact]
    public void Importing_garbage_state_falls_back_instead_of_corrupting_the_model()
    {
        var model = new PipBoyModel();
        var source = new FakeSource(PipBoyTab.Inventory, "a", "b");
        model.Register(source);

        model.ImportState(new PipBoySavedState((PipBoyTab)99, new Dictionary<PipBoyTab, string>
        {
            [(PipBoyTab)42] = "zzz",
            [PipBoyTab.Inventory] = "missing",
            [PipBoyTab.Map] = string.Empty,
        }));

        Assert.Equal(PipBoyTab.Stats, model.Tab);
        Assert.Equal("a", source.CurrentKey);
        Assert.Null(model.RememberedKey(PipBoyTab.Map));
    }

    [Fact]
    public void Global_search_groups_hits_by_tab_in_tab_order_and_skips_tabs_without_hits()
    {
        var model = Searchable();

        model.Search("RIFLE");

        Assert.Equal(new[] { PipBoyTab.Inventory, PipBoyTab.Data, PipBoyTab.Map }, model.SearchGroups.Select(g => g.Tab));
        Assert.Equal(new[] { "rifle ammo", "find the rifle", "rifle shop" }, model.SearchHits.Select(h => h.Key));
    }

    [Fact]
    public void Jumping_to_a_hit_switches_tab_selects_the_item_and_stepping_wraps_through_hits()
    {
        var model = Searchable();
        model.Search("rifle");

        Assert.True(model.JumpToHit(2));
        Assert.Equal(PipBoyTab.Map, model.Tab);
        Assert.Equal("rifle shop", model.RememberedKey(PipBoyTab.Map));
        Assert.Equal(2, model.HitCursor);

        Assert.True(model.StepHit(1));
        Assert.Equal(PipBoyTab.Inventory, model.Tab);
        Assert.Equal("rifle ammo", model.RememberedKey(PipBoyTab.Inventory));

        Assert.True(model.StepHit(-1));
        Assert.Equal(PipBoyTab.Map, model.Tab);
    }

    [Fact]
    public void Stepping_skips_hits_whose_item_has_since_been_removed_and_fails_only_when_all_are_gone()
    {
        var model = new PipBoyModel();
        var inventory = new FakeSource(PipBoyTab.Inventory, "rifle ammo");
        var data = new FakeSource(PipBoyTab.Data, "find the rifle");
        var map = new FakeSource(PipBoyTab.Map, "rifle shop");
        model.Register(inventory);
        model.Register(data);
        model.Register(map);
        model.Open();
        model.Search("rifle");
        Assert.True(model.JumpToHit(0));

        data.Remove("find the rifle");

        Assert.True(model.StepHit(1));
        Assert.Equal(PipBoyTab.Map, model.Tab);
        Assert.Equal(2, model.HitCursor);
        Assert.True(model.StepHit(-1));
        Assert.Equal(PipBoyTab.Inventory, model.Tab);
        Assert.Equal(0, model.HitCursor);

        inventory.Remove("rifle ammo");
        map.Remove("rifle shop");
        Assert.False(model.StepHit(1));
    }

    [Fact]
    public void Jump_fails_without_changing_tab_when_the_menu_is_closed_or_the_key_is_gone()
    {
        var model = Searchable();
        model.Search("rifle");
        var stale = new PipBoySearchHit(PipBoyTab.Data, "deleted quest", "deleted quest", string.Empty);

        Assert.False(model.JumpTo(stale));
        Assert.Equal(PipBoyTab.Stats, model.Tab);

        model.Close();
        Assert.False(model.JumpToHit(0));
        Assert.Equal(PipBoyTab.Stats, model.Tab);
        Assert.False(model.JumpToHit(99));
    }

    [Fact]
    public void Search_caps_hits_per_tab_and_a_blank_query_clears_everything()
    {
        var model = new PipBoyModel { MaxHitsPerTab = 2 };
        model.Register(new FakeSource(PipBoyTab.Inventory, "gun 1", "gun 2", "gun 3"));
        model.Open();

        model.Search("gun");
        Assert.Equal(2, model.SearchHits.Count);

        model.Search("   ");
        Assert.Empty(model.SearchHits);
        Assert.Empty(model.SearchGroups);
        Assert.Equal(string.Empty, model.SearchQuery);
        Assert.False(model.StepHit(1));
    }
}

public class PipBoyOtherViewTests
{
    static Quest[] Quests() => new[]
    {
        new Quest("q1", "Find the Wanderer", "Main", "Search the old mill",
                  new[] { new QuestObjective("o1", "Reach the mill"), new QuestObjective("o2", "Talk to the guard") }, Recent: 1),
        new Quest("q2", "Clear the Cellar", "Side", "Rats everywhere",
                  new[] { new QuestObjective("a", "Kill the rats") }, Recent: 3),
        new Quest("q3", "Deliver the Parcel", "Side", "A simple errand",
                  new[] { new QuestObjective("d", "Visit the trader", Completed: true) }, Completed: true, Recent: 2),
        new Quest("q4", "Beacon", "Main", "Follow the light", new QuestObjective[0], Recent: 4),
    };

    static RadioModel Radio() => new(new[]
    {
        new RadioStation("s1", "Alpha FM", "Classical"),
        new RadioStation("s2", "Beta Radio", "Swing"),
    });

    [Fact]
    public void Data_tabs_switch_between_quest_status_filters_and_the_notes_page_and_announce_the_change()
    {
        var log = new QuestLogModel(Quests());
        var quests = new QuestListView(log);
        var notes = new NoteListView(log);
        var pageChanges = 0;
        quests.PageChanged += () => pageChanges++;
        notes.PageChanged += () => pageChanges++;

        Assert.Equal(new[] { "Active", "Completed", "All", "Notes" }, quests.Tabs);
        Assert.Equal(3, quests.RowCount);

        quests.SelectTab(1);
        Assert.Equal(1, quests.RowCount);

        quests.SelectTab(3);
        Assert.Equal(DataPage.Notes, log.Page);
        Assert.Equal(3, notes.TabIndex);

        notes.SelectTab(0);
        Assert.Equal(DataPage.Quests, log.Page);
        Assert.Equal(QuestStatusFilter.Active, log.StatusFilter);
        Assert.Equal(3, pageChanges);
    }

    [Fact]
    public void Accepting_or_starring_a_quest_tracks_it_and_the_hint_follows()
    {
        var log = new QuestLogModel(Quests());
        var view = new QuestListView(log);
        var events = new List<QuestEvent>();
        view.Command += events.Add;
        view.Select(1);

        Assert.True(view.Handle(MenuInputAction.Accept));
        Assert.True(view.RowIsFavourite(1));
        Assert.Contains(new MenuHint(MenuInputAction.Accept, "Stop tracking"), view.Hints);
        Assert.Equal("3 quests, tracking Clear the Cellar", view.Summary);

        Assert.True(view.ToggleFavouriteAt(1));
        Assert.False(view.RowIsFavourite(1));
        Assert.Equal(new[] { QuestEventKind.Track, QuestEventKind.Untrack }, events.Select(e => e.Kind));
    }

    [Fact]
    public void Completed_quests_are_viewable_but_cannot_be_tracked()
    {
        var log = new QuestLogModel(Quests());
        var view = new QuestListView(log);
        var events = new List<QuestEvent>();
        view.Command += events.Add;
        view.SelectTab(1);
        view.Select(0);

        Assert.True(view.Handle(MenuInputAction.Accept));
        Assert.Empty(events);
        Assert.Contains(new MenuHint(MenuInputAction.Accept, "View"), view.Hints);
        Assert.DoesNotContain(view.Hints, hint => hint.Action == MenuInputAction.Favourite);
    }

    [Fact]
    public void Quest_sort_keys_map_to_the_model_sort()
    {
        var log = new QuestLogModel(Quests());
        var view = new QuestListView(log);

        view.SortBy(1);

        Assert.Equal(QuestSort.Name, log.Sort);
        Assert.Equal(1, view.SortIndex);
        Assert.Equal("Beacon", view.RowText(0));
    }

    [Fact]
    public void Radio_accept_plays_then_stops_the_cursor_station_and_the_summary_tracks_it()
    {
        var radio = Radio();
        var view = new RadioListView(radio);
        var events = new List<RadioEvent>();
        view.Command += events.Add;
        Assert.Equal("Radio off", view.Summary);

        Assert.True(view.Handle(MenuInputAction.Accept));
        Assert.Equal("Alpha FM (playing)", view.RowText(0));
        Assert.Equal("Playing Alpha FM", view.Summary);

        radio.SetNowPlaying("Some Song");
        Assert.True(view.ToggleMute());
        Assert.Equal("Playing Alpha FM - Some Song (muted)", view.Summary);

        Assert.True(view.Handle(MenuInputAction.Accept));
        Assert.Equal("Radio off", view.Summary);
        Assert.Equal(new[] { RadioEventKind.Play, RadioEventKind.Mute, RadioEventKind.Stop }, events.Select(e => e.Kind));
    }

    [Fact]
    public void Radio_next_and_prev_buttons_change_station_and_report_it()
    {
        var radio = Radio();
        var view = new RadioListView(radio);

        Assert.True(view.Next());
        Assert.Equal("s1", radio.PlayingId);
        Assert.True(view.Next());
        Assert.Equal("s2", radio.PlayingId);
        Assert.True(view.Prev());
        Assert.Equal("s1", radio.PlayingId);
    }

    [Fact]
    public void Search_results_view_lists_hits_with_tab_names_and_accept_chooses_the_selected_hit()
    {
        var view = PipBoySearchView.Create();
        var chosen = new List<int>();
        view.Chosen += chosen.Add;
        var rifle = new PipBoySearchHit(PipBoyTab.Inventory, "a", "Rifle", "Weapons x1");
        view.SetHits(new[] { rifle, new PipBoySearchHit(PipBoyTab.Map, "b", "Rifle shop", "shop") });

        Assert.Equal("Items: Rifle", view.RowText(0));
        Assert.Equal("Map: Rifle shop", view.RowText(1));
        Assert.Equal("2 matches", view.Summary);

        view.Select(1);
        Assert.True(view.Handle(MenuInputAction.Accept));
        Assert.Equal(new[] { 1 }, chosen);

        view.SetHits(new[] { rifle });
        Assert.Equal(0, view.SelectedIndex);

        view.SetHits(Array.Empty<PipBoySearchHit>());
        Assert.Equal("No matches", view.Summary);
        Assert.False(view.Handle(MenuInputAction.Accept));
        Assert.Equal("Stats", PipBoyTabNames.Label(PipBoyTab.Stats));
    }
}

public class PipBoyQuantityTests
{
    static InventoryModel Model(int count, bool equipped = false) =>
        new(new[] { new InventoryItem("junk", "Scrap Metal", "Misc", 1, 2, Count: count, Equipped: equipped) });

    static (InventoryListView View, List<InventoryEvent> Events) View(int count)
    {
        var view = new InventoryListView(Model(count));
        var events = new List<InventoryEvent>();
        view.Command += events.Add;
        return (view, events);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void A_stack_of_five_or_fewer_drops_one_unit_at_once_without_a_selector(int count)
    {
        var model = Model(count);

        Assert.Equal(new InventoryEvent(InventoryEventKind.Drop, "junk", 1), model.BeginDrop());
        Assert.Null(model.Quantity);
    }

    [Fact]
    public void A_stack_above_five_opens_the_selector_at_the_maximum()
    {
        var model = Model(6);

        Assert.Null(model.BeginDrop());

        Assert.NotNull(model.Quantity);
        Assert.Equal(6, model.Quantity!.Max);
        Assert.Equal(6, model.Quantity.Value);
        Assert.Equal(model.Revision, model.Quantity.Revision);
    }

    [Theory]
    [InlineData(6, 1, 1)]
    [InlineData(19, 1, 4)]
    [InlineData(20, 1, 5)]
    [InlineData(40, 2, 10)]
    [InlineData(100, 5, 25)]
    public void Step_sizes_are_one_then_a_twentieth_then_a_quarter_of_the_stack_never_below_one(int stack, int medium, int coarse)
    {
        var selector = new QuantitySelector("junk", stack, 0);

        Assert.Equal(1, selector.StepSize(QuantityStep.Fine));
        Assert.Equal(medium, selector.StepSize(QuantityStep.Medium));
        Assert.Equal(coarse, selector.StepSize(QuantityStep.Coarse));
    }

    [Fact]
    public void Stepping_clamps_between_one_and_the_stack_and_reports_whether_it_moved()
    {
        var selector = new QuantitySelector("junk", 40, 0);

        Assert.False(selector.Step(1, QuantityStep.Fine));
        Assert.True(selector.Step(-1, QuantityStep.Coarse));
        Assert.Equal(30, selector.Value);
        Assert.True(selector.Step(-1, QuantityStep.Medium));
        Assert.Equal(28, selector.Value);
        Assert.True(selector.Step(1, QuantityStep.Coarse));
        Assert.Equal(38, selector.Value);
        Assert.True(selector.Step(1, QuantityStep.Coarse));
        Assert.Equal(40, selector.Value);
        for (var i = 0; i < 10; i++) selector.Step(-1, QuantityStep.Coarse);
        Assert.Equal(1, selector.Value);
        Assert.False(selector.Step(-1, QuantityStep.Fine));
    }

    [Fact]
    public void Confirming_requests_the_chosen_count_and_closes_the_selector()
    {
        var model = Model(40);
        model.BeginDrop();
        model.StepQuantity(-1, QuantityStep.Coarse);

        var drop = model.ConfirmDrop();

        Assert.Equal(new InventoryEvent(InventoryEventKind.Drop, "junk", 30), drop);
        Assert.Null(model.Quantity);
        Assert.Null(model.Message);
    }

    [Fact]
    public void Cancelling_leaves_the_inventory_and_revision_untouched()
    {
        var model = Model(40);
        var revision = model.Revision;
        model.BeginDrop();

        Assert.True(model.CancelDrop());

        Assert.Null(model.Quantity);
        Assert.Equal(revision, model.Revision);
        Assert.Equal(40, model.Items.Single().Count);
        Assert.False(model.CancelDrop());
    }

    [Fact]
    public void A_changed_inventory_blocks_the_drop_and_reports_it()
    {
        var model = Model(40);
        model.BeginDrop();
        model.SetCount("junk", 39);

        Assert.Null(model.ConfirmDrop());

        Assert.Equal(InventoryModel.ChangedMessage, model.Message);
        Assert.Null(model.Quantity);
        Assert.Equal(39, model.Items.Single().Count);
    }

    [Fact]
    public void The_selector_closes_when_its_item_disappears()
    {
        var model = Model(40);
        model.BeginDrop();

        model.SetCount("junk", 0);

        Assert.Null(model.Quantity);
        Assert.Null(model.ConfirmDrop());
    }

    [Fact]
    public void Every_inventory_mutation_advances_the_revision()
    {
        var model = Model(10);
        var start = model.Revision;

        model.SetCount("junk", 9);
        model.SetEquipped("junk", false);

        Assert.Equal(start + 2, model.Revision);
    }

    [Fact]
    public void Equipped_items_do_not_begin_a_drop()
    {
        var model = Model(40, equipped: true);

        Assert.Null(model.BeginDrop());
        Assert.Null(model.Quantity);
    }

    [Fact]
    public void The_view_routes_step_keys_to_the_selector_and_confirms_with_accept()
    {
        var (view, events) = View(40);
        Assert.True(view.BeginDrop());

        view.Handle(MenuInputAction.Left);
        Assert.Equal(39, view.Quantity!.Value);
        view.Handle(MenuInputAction.Down);
        Assert.Equal(37, view.Quantity.Value);
        view.Handle(MenuInputAction.PageDown);
        Assert.Equal(27, view.Quantity.Value);
        view.Handle(MenuInputAction.PageUp);
        Assert.Equal(37, view.Quantity.Value);
        view.Handle(MenuInputAction.TabNext);
        Assert.Equal(39, view.Quantity.Value);
        view.Handle(MenuInputAction.Right);
        Assert.Equal(40, view.Quantity.Value);
        view.Handle(MenuInputAction.TabPrev);
        Assert.Equal(38, view.Quantity.Value);
        view.Handle(MenuInputAction.Up);
        Assert.Equal(40, view.Quantity.Value);
        view.Handle(MenuInputAction.Left);

        Assert.True(view.Handle(MenuInputAction.Accept));

        Assert.Equal(new[] { new InventoryEvent(InventoryEventKind.Drop, "junk", 39) }, events);
        Assert.Null(view.Quantity);
    }

    [Fact]
    public void While_open_the_view_swallows_other_actions_and_offers_only_accept_and_cancel()
    {
        var (view, events) = View(40);
        view.BeginDrop();

        Assert.True(view.Handle(MenuInputAction.Sort));
        Assert.True(view.Handle(MenuInputAction.Favourite));
        Assert.Equal(new[] { new MenuHint(MenuInputAction.Accept, "Accept"), new MenuHint(MenuInputAction.Back, "Cancel") }, view.Hints);
        Assert.Empty(events);

        Assert.True(view.Handle(MenuInputAction.Back));
        Assert.Null(view.Quantity);
        Assert.Contains(new MenuHint(MenuInputAction.Back, "Back"), view.Hints);
    }

    [Fact]
    public void The_view_reports_a_stale_confirm_through_its_message()
    {
        var model = Model(40);
        var view = new InventoryListView(model);
        var events = new List<InventoryEvent>();
        view.Command += events.Add;
        view.BeginDrop();
        model.SetCount("junk", 38);

        Assert.False(view.ConfirmDrop());

        Assert.Empty(events);
        Assert.Equal(InventoryModel.ChangedMessage, view.Message);
    }

    [Fact]
    public void A_small_stack_drops_one_through_the_view()
    {
        var (view, events) = View(3);

        Assert.True(view.BeginDrop());

        Assert.Equal(new[] { new InventoryEvent(InventoryEventKind.Drop, "junk", 1) }, events);
        Assert.Null(view.Quantity);
    }
}

public class PipBoyQuestLogTests
{
    static Quest[] Quests() => new[]
    {
        new Quest("q1", "Find the Wanderer", "Main", "Search the old mill",
                  new[]
                  {
                      new QuestObjective("o1", "Reach the mill", Completed: true),
                      new QuestObjective("o2", "Talk to the guard"),
                      new QuestObjective("o3", "Bring some tea", Optional: true),
                  }, Recent: 1),
        new Quest("q2", "Clear the Cellar", "Side", "Rats everywhere",
                  new[] { new QuestObjective("a", "Kill the rats") }, Recent: 3),
        new Quest("q3", "Deliver the Parcel", "Side", "A simple errand",
                  new[] { new QuestObjective("d", "Visit the trader", Completed: true) }, Completed: true, Recent: 2),
        new Quest("q4", "Beacon", "Main", "Follow the light", new QuestObjective[0], Recent: 4),
    };

    static QuestLogModel Make() => new(Quests());

    static string[] Ids(QuestLogModel model) => model.Quests.Visible.Select(q => q.Id).ToArray();

    [Fact]
    public void Starts_with_active_quests_only_newest_first()
    {
        Assert.Equal(new[] { "q4", "q2", "q1" }, Ids(Make()));
    }

    [Fact]
    public void Status_filter_switches_between_active_completed_and_all()
    {
        var model = Make();

        model.SetStatusFilter(QuestStatusFilter.Completed);
        Assert.Equal(new[] { "q3" }, Ids(model));

        model.SetStatusFilter(QuestStatusFilter.All);
        Assert.Equal(new[] { "q4", "q2", "q3", "q1" }, Ids(model));
    }

    [Fact]
    public void Sort_by_name_and_group_and_group_filter_combine_with_the_status_filter()
    {
        var model = Make();
        model.SetStatusFilter(QuestStatusFilter.All);

        model.SetSort(QuestSort.Name);
        Assert.Equal(new[] { "q4", "q2", "q3", "q1" }, Ids(model));

        model.SetSort(QuestSort.Group);
        Assert.Equal(new[] { "q1", "q4", "q2", "q3" }, Ids(model));

        model.SetSort(QuestSort.Recent);
        model.Quests.SetCategory("Side");
        Assert.Equal(new[] { "q2", "q3" }, Ids(model));

        model.SetStatusFilter(QuestStatusFilter.Active);
        Assert.Equal(new[] { "q2" }, Ids(model));
    }

    [Fact]
    public void Tracking_toggles_one_quest_and_refuses_completed_quests_and_the_notes_page()
    {
        var model = Make();
        model.Select("quest:q2");

        Assert.Equal(new QuestEvent(QuestEventKind.Track, "q2"), model.TrackCurrent());
        Assert.Equal("q2", model.TrackedQuest?.Id);

        model.Select("quest:q1");
        Assert.Equal(new QuestEvent(QuestEventKind.Track, "q1"), model.TrackCurrent());
        Assert.Equal("q1", model.TrackedId);

        Assert.Equal(new QuestEvent(QuestEventKind.Untrack, "q1"), model.TrackCurrent());
        Assert.Null(model.TrackedId);

        model.Select("quest:q3");
        Assert.Null(model.TrackCurrent());

        model.SetPage(DataPage.Notes);
        Assert.Null(model.TrackCurrent());
    }

    [Fact]
    public void Notes_can_be_added_with_distinct_ids()
    {
        var model = Make();

        var first = model.AddNote("Safe code", "1234");
        var second = model.AddNote("Shopping", "tea");

        Assert.Equal("note-1", first.Id);
        Assert.Equal("note-2", second.Id);
        Assert.Equal(new[] { "note-1", "note-2" }, model.Notes.Visible.Select(n => n.Id));

        Assert.Equal("note-3", model.AddNote("Again", "z").Id);
    }

    [Fact]
    public void Search_text_filters_quests_and_notes_together()
    {
        var model = Make();
        model.AddNote("Safe code", "1234");

        model.SetSearch("rats");
        Assert.Equal(new[] { "q2" }, Ids(model));
        Assert.Empty(model.Notes.Visible);

        model.SetSearch("code");
        Assert.Empty(model.Quests.Visible);
        Assert.Single(model.Notes.Visible);
    }

    [Fact]
    public void Global_search_finds_quests_by_objective_text_and_marks_completed_ones_and_notes()
    {
        var model = Make();
        model.AddNote("Mill key", "under the mill stone");

        var mill = model.Search(ListSearch.Tokenize("mill"));
        Assert.Equal(new[] { "quest:q1", "note:note-1" }, mill.Select(h => h.Key));
        Assert.Equal("Main", mill[0].Detail);
        Assert.Equal("Note", mill[1].Detail);

        var trader = Assert.Single(model.Search(ListSearch.Tokenize("trader")));
        Assert.Equal(new PipBoySearchHit(PipBoyTab.Data, "quest:q3", "Deliver the Parcel", "Side (completed)"), trader);
    }

    [Fact]
    public void Selecting_a_hidden_quest_widens_the_filters_and_selecting_a_note_switches_page()
    {
        var model = Make();
        model.SetSearch("rats");

        Assert.True(model.Select("quest:q3"));
        Assert.Equal(DataPage.Quests, model.Page);
        Assert.Equal("quest:q3", model.CurrentKey);
        Assert.Equal(QuestStatusFilter.All, model.StatusFilter);

        model.AddNote("Mill key", "x");
        Assert.True(model.Select("note:note-1"));
        Assert.Equal(DataPage.Notes, model.Page);
        Assert.Equal("note:note-1", model.CurrentKey);

        Assert.False(model.Select("bogus"));
        Assert.False(model.Select("quest:none"));
        Assert.False(model.Select("note:none"));
    }
}

public class PipBoyRadioStateTests
{
    static RadioModel Make() => new(new[]
    {
        new RadioStation("s2", "Beta Radio", "Swing", Enabled: false),
        new RadioStation("s3", "Gamma Waves", "Talk", Frequency: 104.7),
        new RadioStation("s1", "alpha FM", "Classical", Frequency: 98),
    });

    [Fact]
    public void Rows_list_enabled_stations_by_name_then_disabled_ones()
    {
        var radio = Make();

        Assert.Equal(new[] { "s1", "s3", "s2" }, radio.View.Visible.Select(s => s.Id));
    }

    [Fact]
    public void A_playing_tape_gets_the_first_row_and_leaves_when_cleared()
    {
        var radio = Make();

        radio.SetTape(new RadioTape("t1", "Tape Title"));

        Assert.Equal(4, radio.View.Visible.Count);
        Assert.True(radio.IsTapeRow(radio.View.Visible[0]));
        Assert.Equal("Tape Title", radio.View.Visible[0].Name);
        Assert.Equal("s1", radio.CurrentKey);

        radio.SetTape(null);

        Assert.Equal(new[] { "s1", "s3", "s2" }, radio.View.Visible.Select(s => s.Id));
    }

    [Fact]
    public void A_disabled_station_is_refused_with_an_error_and_nothing_else_starts()
    {
        var radio = Make();

        Assert.Null(radio.Play("s2"));

        Assert.Equal(RadioModel.Unavailable, radio.Error);
        Assert.Null(radio.PlayingId);

        radio.Play("s1");
        Assert.Null(radio.Play("s2"));
        Assert.Equal("s1", radio.PlayingId);
        Assert.Equal(RadioModel.Unavailable, radio.Error);
    }

    [Fact]
    public void The_error_clears_on_the_next_successful_tune_or_stop()
    {
        var radio = Make();
        radio.Play("s2");

        Assert.Equal(new RadioEvent(RadioEventKind.Play, "s3"), radio.Play("s3"));
        Assert.Null(radio.Error);

        radio.Play("s2");
        Assert.Equal(RadioModel.Unavailable, radio.Error);
        radio.Stop();
        Assert.Null(radio.Error);
    }

    [Fact]
    public void Accepting_a_disabled_row_in_the_view_refuses_and_shows_the_error()
    {
        var radio = Make();
        var view = new RadioListView(radio);
        var events = new List<RadioEvent>();
        view.Command += events.Add;

        Assert.True(view.Select(2));
        Assert.False(view.Handle(MenuInputAction.Accept));

        Assert.Empty(events);
        Assert.Equal(RadioModel.Unavailable, radio.Error);
        Assert.Equal("Beta Radio (unavailable)", view.RowText(2));
        Assert.Equal("Radio off", view.Summary);
    }

    [Fact]
    public void Next_and_prev_skip_disabled_stations_and_wrap()
    {
        var radio = Make();

        Assert.Equal("s1", radio.Next()?.StationId);
        Assert.Equal("s3", radio.Next()?.StationId);
        Assert.Equal("s1", radio.Next()?.StationId);
        Assert.Equal("s3", radio.Prev()?.StationId);

        radio.Stop();
        Assert.Equal("s3", radio.Prev()?.StationId);
    }

    [Fact]
    public void Next_does_nothing_when_no_station_is_enabled()
    {
        var radio = new RadioModel(new[] { new RadioStation("s1", "Alpha FM", Enabled: false) });

        Assert.Null(radio.Next());
        Assert.Null(radio.Prev());
        Assert.Null(radio.PlayingId);
    }

    [Fact]
    public void Accepting_the_tape_row_requests_to_stop_the_tape_and_the_row_reads_stop_tape()
    {
        var radio = Make();
        var view = new RadioListView(radio);
        var events = new List<RadioEvent>();
        view.Command += events.Add;
        radio.SetTape(new RadioTape("t1", "Tape Title"));

        Assert.True(view.Select(0));
        Assert.Contains(new MenuHint(MenuInputAction.Accept, "Stop tape"), view.Hints);
        Assert.Equal("Tape Title (playing)", view.RowText(0));
        Assert.True(view.Handle(MenuInputAction.Accept));

        Assert.Equal(new[] { new RadioEvent(RadioEventKind.StopTape, null, "t1") }, events);
        Assert.Equal("t1", radio.Tape?.Id);
        Assert.Null(radio.PlayingId);
    }

    [Fact]
    public void Stopping_a_tape_with_none_playing_is_not_an_event()
    {
        var radio = Make();

        Assert.Null(radio.StopTape());
        Assert.False(new RadioListView(radio).StopTape());
    }

    [Fact]
    public void Now_playing_lines_cover_off_station_and_tape()
    {
        var radio = Make();
        Assert.Equal(new[] { "RADIO OFF" }, radio.NowPlayingLines);

        radio.Play("s1");
        Assert.Equal(new[] { "NOW PLAYING", "alpha FM", "FREQ 98.0" }, radio.NowPlayingLines);

        radio.SetProgress(new RadioProgress(2, 5, 75));
        radio.SetNowPlaying("Some Song");
        Assert.Equal(new[] { "NOW PLAYING", "alpha FM", "FREQ 98.0", "TRACK 2 / 5", "Some Song", "01:15" }, radio.NowPlayingLines);

        radio.SetTape(new RadioTape("t1", "Tape Title", 2, 4));
        radio.SetProgress(new RadioProgress(0, 0, 5));
        Assert.Equal(new[] { "HOLOTAPE", "Tape Title", "PART 2 / 4", "00:05" }, radio.NowPlayingLines);

        radio.SetTape(null);
        Assert.Equal("NOW PLAYING", radio.NowPlayingLines[0]);
    }

    [Fact]
    public void Progress_resets_when_the_station_changes_or_stops()
    {
        var radio = Make();
        radio.Play("s1");
        radio.SetProgress(new RadioProgress(1, 3, 10));

        radio.Next();
        Assert.Null(radio.Progress);

        radio.SetProgress(new RadioProgress(1, 3, 10));
        radio.Stop();
        Assert.Null(radio.Progress);
    }

    [Fact]
    public void Frequency_is_shown_with_one_decimal_and_skipped_when_unknown()
    {
        var radio = Make();

        radio.Play("s3");
        Assert.Equal("FREQ 104.7", radio.NowPlayingLines[2]);

        var bare = new RadioModel(new[] { new RadioStation("x", "Alpha FM") });
        bare.Play("x");
        Assert.Equal(new[] { "NOW PLAYING", "Alpha FM" }, bare.NowPlayingLines);
    }

    [Fact]
    public void Moving_the_cursor_clears_the_unavailable_error_but_staying_put_keeps_it()
    {
        var radio = Make();
        var view = new RadioListView(radio);
        var disabled = radio.View.Visible.ToList().FindIndex(s => s.Id == "s2");
        view.Select(disabled);
        view.Handle(MenuInputAction.Accept);
        Assert.Equal(RadioModel.Unavailable, radio.Error);

        view.Select(disabled);
        view.Refresh();
        Assert.Equal(RadioModel.Unavailable, radio.Error);

        view.Select(0);
        Assert.Null(radio.Error);
    }

    [Fact]
    public void Moving_with_the_keyboard_clears_the_error_too()
    {
        var radio = Make();
        var view = new RadioListView(radio);
        view.Select(radio.View.Visible.ToList().FindIndex(s => s.Id == "s2"));
        view.Handle(MenuInputAction.Accept);
        Assert.Equal(RadioModel.Unavailable, radio.Error);

        view.Handle(MenuInputAction.Up);

        Assert.Null(radio.Error);
    }
}

public class PipBoyRadioTests
{
    static RadioModel Make() => new(new[]
    {
        new RadioStation("s1", "Alpha FM", "Classical"),
        new RadioStation("s2", "Beta Radio", "Swing"),
        new RadioStation("s3", "Gamma Waves", "Talk"),
    });

    [Fact]
    public void Next_and_prev_step_through_stations_starting_from_either_end_and_wrapping()
    {
        var radio = Make();

        Assert.Equal(new RadioEvent(RadioEventKind.Play, "s1"), radio.Next());
        Assert.Equal("s2", radio.Next()?.StationId);
        Assert.Equal("s3", radio.Next()?.StationId);
        Assert.Equal("s1", radio.Next()?.StationId);
        Assert.Equal("s3", radio.Prev()?.StationId);
        Assert.Equal("s3", radio.PlayingId);

        radio.Stop();
        Assert.Equal("s3", radio.Prev()?.StationId);
    }

    [Fact]
    public void Playing_the_same_or_an_unknown_station_is_not_an_event()
    {
        var radio = Make();
        radio.Play("s2");

        Assert.Null(radio.Play("s2"));
        Assert.Null(radio.Play("nope"));
        Assert.Equal("Beta Radio", radio.Playing?.Name);
    }

    [Fact]
    public void Stop_reports_the_station_it_stopped_and_is_silent_when_nothing_plays()
    {
        var radio = Make();

        Assert.Null(radio.Stop());
        radio.Play("s1");

        Assert.Equal(new RadioEvent(RadioEventKind.Stop, "s1"), radio.Stop());
        Assert.Null(radio.Playing);
        Assert.Equal("s1", radio.Next()?.StationId);
    }

    [Fact]
    public void Muting_survives_station_changes_and_controls_audibility()
    {
        var radio = Make();
        radio.Play("s1");

        Assert.Equal(new RadioEvent(RadioEventKind.Mute, "s1"), radio.ToggleMute());
        Assert.True(radio.Muted);

        radio.Next();
        Assert.True(radio.Muted);
        Assert.Equal("s2", radio.PlayingId);

        Assert.Equal(new RadioEvent(RadioEventKind.Unmute, "s2"), radio.ToggleMute());
        Assert.False(radio.Muted);
        Assert.Null(radio.SetMuted(false));
    }

    [Fact]
    public void Now_playing_text_belongs_to_the_current_station_and_clears_on_change_or_stop()
    {
        var radio = Make();

        radio.SetNowPlaying("ignored");
        Assert.Null(radio.NowPlayingText);

        radio.Play("s1");
        radio.SetNowPlaying("Some Song");
        Assert.Equal("Some Song", radio.NowPlayingText);

        radio.Next();
        Assert.Null(radio.NowPlayingText);

        radio.SetNowPlaying("Another");
        radio.Stop();
        Assert.Null(radio.NowPlayingText);
    }

    [Fact]
    public void Activating_the_cursor_station_plays_it_and_activating_the_playing_one_stops_it()
    {
        var radio = Make();

        Assert.Equal(new RadioEvent(RadioEventKind.Play, "s1"), radio.PlayCurrent());
        Assert.Equal(new RadioEvent(RadioEventKind.Stop, "s1"), radio.PlayCurrent());

        radio.PlayCurrent();
        radio.View.Move(CursorMove.Down);
        Assert.Equal(new RadioEvent(RadioEventKind.Play, "s2"), radio.PlayCurrent());
        Assert.Equal("s2", radio.PlayingId);
    }

    [Fact]
    public void The_station_cursor_wraps_and_is_independent_of_what_is_playing()
    {
        var radio = Make();
        radio.Play("s2");

        radio.View.Move(CursorMove.Up);

        Assert.Equal("s3", radio.CurrentKey);
        Assert.Equal("s2", radio.PlayingId);
    }

    [Fact]
    public void Removing_the_playing_station_stops_playback_and_replacing_one_updates_its_name()
    {
        var radio = Make();
        radio.Play("s2");

        radio.Upsert(new RadioStation("s2", "Beta Radio 2", "Swing"));
        Assert.Equal("Beta Radio 2", radio.Playing?.Name);

        Assert.True(radio.Remove("s2"));
        Assert.Null(radio.PlayingId);
        Assert.Equal(new[] { "s1", "s3" }, radio.View.Visible.Select(s => s.Id));
        Assert.False(radio.Remove("s2"));
    }

    [Fact]
    public void Search_and_select_support_global_search_jumps_even_through_a_text_filter()
    {
        var radio = Make();

        var hit = Assert.Single(radio.Search(ListSearch.Tokenize("swing")));
        Assert.Equal(new PipBoySearchHit(PipBoyTab.Radio, "s2", "Beta Radio", "Swing"), hit);

        radio.SetSearch("alpha");
        Assert.True(radio.Select("s3"));
        Assert.Equal("s3", radio.CurrentKey);
        Assert.Equal(3, radio.View.Visible.Count);
        Assert.False(radio.Select("nope"));
    }

    static FakeRecordReader Feed()
    {
        var records = new FakeRecordReader();
        records.Add("0001:Q.esm", "QUST").Aliases.AddRange(new[]
        {
            new AliasDisplay("0010:Q.esm", "0020:Q.esm"),
            new AliasDisplay("0011:Q.esm", "0021:Q.esm"),
            new AliasDisplay(null, "0022:Q.esm"),
            new AliasDisplay("0012:Q.esm", "0023:Q.esm"),
        });
        records.Add("0002:Q.esm", "QUST").Aliases.AddRange(new[]
        {
            new AliasDisplay("0010:Q.esm", "0024:Q.esm"),
            new AliasDisplay("0013:Q.esm", "0021:Q.esm"),
        });
        records.Add("0010:Q.esm", "REFR").Scalars[RadioStations.FrequencyPath] = "98";
        records.Add("0011:Q.esm", "REFR").Scalars[RadioStations.FrequencyPath] = "91.5";
        records.Add("0012:Q.esm", "REFR");
        records.Add("0013:Q.esm", "REFR").Scalars[RadioStations.FrequencyPath] = "86.1";
        records.Add("0020:Q.esm", "MESG", name: "Diamond City Radio");
        records.Add("0021:Q.esm", "MESG", name: "Distress Signal");
        records.Add("0022:Q.esm", "MESG", name: "No Reference");
        records.Add("0023:Q.esm", "MESG", name: "Dad");
        records.Add("0024:Q.esm", "MESG", name: "Second Name");
        return records;
    }

    [Fact]
    public void Stations_are_the_aliases_that_force_a_transmitter_with_a_frequency_and_a_named_message()
    {
        var stations = RadioStations.Build(Feed(), new[] { "0001:Q.esm" });

        Assert.Equal(new[] { "Diamond City Radio", "Distress Signal" }, stations.Select(s => s.Name));
        Assert.Equal(new[] { 98.0, 91.5 }, stations.Select(s => s.Frequency!.Value));
        Assert.Equal(new[] { "0010:Q.esm", "0011:Q.esm" }, stations.Select(s => s.Id));
    }

    [Fact]
    public void The_first_quest_naming_a_transmitter_wins_and_equal_names_stay_separate_rows()
    {
        var stations = RadioStations.Build(Feed(), new[] { "0001:Q.esm", "0002:Q.esm" });

        Assert.Equal(new[] { "0010:Q.esm", "0011:Q.esm", "0013:Q.esm" }, stations.Select(s => s.Id));
        Assert.Equal("Diamond City Radio", stations[0].Name);
        Assert.Equal(2, stations.Count(s => s.Name == "Distress Signal"));
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("not a number")]
    [InlineData("")]
    [InlineData(null)]
    public void A_transmitter_without_a_readable_frequency_is_not_listed(string? frequency)
    {
        var records = Feed();
        records.Records["0010:Q.esm"].Scalars.Remove(RadioStations.FrequencyPath);
        if (frequency is not null) records.Records["0010:Q.esm"].Scalars[RadioStations.FrequencyPath] = frequency;

        Assert.DoesNotContain(RadioStations.Build(records, new[] { "0001:Q.esm" }), s => s.Id == "0010:Q.esm");
    }

    [Fact]
    public void A_quest_that_is_not_in_the_data_or_a_message_without_text_gives_no_station()
    {
        var records = Feed();
        records.Add("0003:Q.esm", "QUST").Aliases.Add(new AliasDisplay("0014:Q.esm", "0025:Q.esm"));
        records.Add("0014:Q.esm", "REFR").Scalars[RadioStations.FrequencyPath] = "90";
        records.Add("0025:Q.esm", "MESG");

        Assert.Empty(RadioStations.Build(records, new[] { "9999:Q.esm" }));
        Assert.Empty(RadioStations.Build(records, new[] { "0003:Q.esm" }));
    }

    [Fact]
    public void A_built_station_shows_its_name_and_frequency_in_the_now_playing_lines()
    {
        var radio = new RadioModel(RadioStations.Build(Feed(), new[] { "0001:Q.esm" }));

        radio.Play("0010:Q.esm");

        Assert.Equal(new[] { "NOW PLAYING", "Diamond City Radio", "FREQ 98.0" }, radio.NowPlayingLines);
    }
}

public class PipBoyStatusTests
{
    sealed class FakeStatus : IPlayerStatusSource
    {
        public string? PlayerName { get; set; } = "Sample Survivor";

        public double? Health { get; set; } = 40;

        public double? MaxHealth { get; set; } = 100;

        public double? PendingHealthGain { get; set; }

        public double? Radiation { get; set; }

        public IReadOnlyList<DamageTotal>? DamageTotals { get; set; }

        public IReadOnlyList<DamageTotal>? ResistTotals { get; set; }

        public AidSupply? Stimpak { get; set; }

        public AidSupply? RadAway { get; set; }

        public List<EffectSource> EffectList { get; } = new();

        public List<SpecialEntry> SpecialList { get; } = new();

        public List<OwnedPerk> PerkList { get; } = new();

        public Dictionary<LimbKind, LimbCondition> Limbs { get; } = new();

        public bool ReadOnly { get; set; }

        public IReadOnlyList<EffectSource> Effects => EffectList;

        public IReadOnlyList<SpecialEntry> Special => SpecialList;

        public IReadOnlyList<OwnedPerk> Perks => PerkList;

        public LimbCondition? Limb(LimbKind limb) => Limbs.GetValueOrDefault(limb);
    }

    static FakeStatus WithSpecial()
    {
        var source = new FakeStatus();
        source.SpecialList.Add(new SpecialEntry("s", "Strength", 6, 1, "Strength text"));
        source.SpecialList.Add(new SpecialEntry("p", "Perception", 5.5, -2, "Perception text"));
        source.SpecialList.Add(new SpecialEntry("e", "Endurance", 4));
        return source;
    }

    static FakeStatus WithPerks()
    {
        var source = new FakeStatus();
        source.PerkList.Add(new OwnedPerk("z", "Zeta", 1, new[] { "z1" }));
        source.PerkList.Add(new OwnedPerk("a", "Alpha", 2, new[] { "a1", "a2", "a3" }));
        source.PerkList.Add(new OwnedPerk("b", "beta", 1, new[] { "b1", "b2" }));
        return source;
    }

    [Fact]
    public void Sub_tab_clamps_without_wrap_and_resets_selection_rank_and_effect_panel()
    {
        var source = WithPerks();
        source.EffectList.Add(new EffectSource(1, "Chem", new[] { new EffectLine("Speed", 1) }));
        var model = new PlayerStatusModel(source);
        Assert.True(model.ToggleEffects());

        model.SetSubTab(-5);
        Assert.Equal(StatusSubTab.Status, model.SubTab);
        Assert.True(model.EffectsShown);

        model.SetSubTab(9);
        Assert.Equal(StatusSubTab.Perks, model.SubTab);
        Assert.False(model.EffectsShown);
        Assert.Equal("Alpha (2)", model.View.Current!.Label);

        Assert.True(model.NextRank());
        model.View.SelectVisible(1);
        model.SetSubTab(StatusSubTab.Special);
        model.SetSubTab(StatusSubTab.Perks);
        Assert.Equal(0, model.View.CursorIndex);
        Assert.Equal(2, model.ViewedRank);
    }

    [Fact]
    public void Condition_hides_missing_limbs_and_marks_crippled_ones()
    {
        var source = new FakeStatus { Health = -3, MaxHealth = 100 };
        source.Limbs[LimbKind.Head] = new LimbCondition(0.75);
        source.Limbs[LimbKind.LeftLeg] = new LimbCondition(0, true);
        source.Limbs[LimbKind.RightLeg] = new LimbCondition(0);
        var model = new PlayerStatusModel(source);

        var rows = model.Condition;

        Assert.Equal(new[] { "Head", "Left leg", "Right leg", "Torso" }, rows.Select(row => row.Label));
        Assert.Equal("75%", rows[0].Text);
        Assert.Equal("CRIPPLED", rows[1].Text);
        Assert.True(rows[1].Crippled);
        Assert.Equal("0%", rows[2].Text);
        Assert.False(rows[2].Crippled);
        Assert.Equal("0/100", rows[3].Text);
    }

    [Fact]
    public void Torso_shows_a_lighter_pending_segment_only_while_a_gain_is_pending_and_never_past_the_maximum()
    {
        var source = new FakeStatus { Health = 40, MaxHealth = 100 };
        var model = new PlayerStatusModel(source);
        var torso = model.Condition.Single();
        Assert.Equal("40/100", torso.Text);
        Assert.Equal(0.4, torso.Fraction, 6);
        Assert.Equal(0.4, torso.PendingFraction, 6);

        source.PendingHealthGain = 30;
        Assert.Equal(0.7, model.Condition.Single().PendingFraction, 6);

        source.PendingHealthGain = 500;
        Assert.Equal(1.0, model.Condition.Single().PendingFraction, 6);

        source.Health = null;
        Assert.Empty(model.Condition);
    }

    [Fact]
    public void Radiation_row_appears_only_above_zero()
    {
        var source = new FakeStatus { Radiation = 0 };
        var model = new PlayerStatusModel(source);
        Assert.Null(model.RadiationFraction);
        Assert.DoesNotContain(model.View.Visible, row => row.Key == "radiation");

        source.Radiation = 0.25;
        model.Refresh();
        Assert.Equal(0.25, model.RadiationFraction!.Value);
        Assert.Contains(model.View.Visible, row => row is { Key: "radiation", Value: "25%" });
    }

    [Fact]
    public void Damage_and_resist_lines_omit_zero_kinds_and_fall_back_to_physical_zero()
    {
        var source = new FakeStatus
        {
            DamageTotals = new[] { new DamageTotal("ballistic", 12.5), new DamageTotal("energy", 0), new DamageTotal("fire", 3) },
            ResistTotals = new[] { new DamageTotal("ballistic", 0), new DamageTotal("energy", 0) },
        };
        var model = new PlayerStatusModel(source);

        Assert.Equal("BALLISTIC 12.5  FIRE 3", model.DamageLine);
        Assert.Equal("PHYSICAL 0", model.ResistLine);

        source.DamageTotals = null;
        source.ResistTotals = null;
        Assert.Null(model.DamageLine);
        Assert.Null(model.ResistLine);
    }

    [Fact]
    public void Aid_actions_need_a_positive_count_and_a_player_who_can_act()
    {
        var source = new FakeStatus { Stimpak = new AidSupply("Stimpak", 2), RadAway = new AidSupply("RadAway", 0) };
        var model = new PlayerStatusModel(source);
        var requested = new List<AidKind>();
        model.AidRequested += requested.Add;

        Assert.Equal(new[] { "USE STIMPAK (2)", "USE RADAWAY (0)" }, model.Aid.Select(action => action.Label));
        Assert.Equal(new[] { true, false }, model.Aid.Select(action => action.Enabled));

        Assert.True(model.RequestAid(AidKind.Stimpak));
        Assert.False(model.RequestAid(AidKind.RadAway));
        Assert.Equal(new[] { AidKind.Stimpak }, requested);

        source.ReadOnly = true;
        Assert.False(model.RequestAid(AidKind.Stimpak));
        Assert.All(model.Aid, action => Assert.False(action.Enabled));
        Assert.Single(requested);
    }

    [Fact]
    public void Aid_row_accept_requests_aid_through_the_list_view()
    {
        var source = new FakeStatus { Stimpak = new AidSupply("Stimpak", 1) };
        var model = new PlayerStatusModel(source);
        var view = new StatusListView(model);
        var requested = new List<AidKind>();
        model.AidRequested += requested.Add;

        var index = model.View.Visible.ToList().FindIndex(row => row.Key == "aid:stimpak");
        Assert.True(view.Activate(index));

        Assert.Equal(new[] { AidKind.Stimpak }, requested);
        Assert.Equal("Use", view.Hints.First(hint => hint.Action == MenuInputAction.Accept).Label);
    }

    [Fact]
    public void Effects_merge_by_name_group_ascending_and_format_values()
    {
        var source = new FakeStatus();
        source.EffectList.Add(new EffectSource(2, "Late", new[] { new EffectLine("Glowing", 0, CustomDescription: true) }));
        source.EffectList.Add(new EffectSource(1, "Chem", new[]
        {
            new EffectLine("Strength", 1),
            new EffectLine("Strength", 2.256, Duration: 30),
            new EffectLine("Speed", 10, true),
            new EffectLine("Slow", -4.5),
        }));
        var model = new PlayerStatusModel(source);

        var groups = model.EffectView;

        Assert.Equal(new[] { 1, 2 }, groups.Select(group => group.Group));
        Assert.Equal("CHEM", groups[0].Entries[0].Source);
        Assert.Equal(new[] { "STRENGTH +3.26", "SPEED +10%", "SLOW -4.5" }, groups[0].Entries[0].Lines);
        Assert.Equal(new[] { "GLOWING" }, groups[1].Entries[0].Lines);
        Assert.Equal(new[] { "CHEM:", "STRENGTH +3.26", "SPEED +10%", "SLOW -4.5", "LATE:", "GLOWING" }, model.EffectLines);
    }

    [Fact]
    public void Effect_toggle_needs_effects_and_the_panel_closes_when_they_vanish()
    {
        var source = new FakeStatus();
        var model = new PlayerStatusModel(source);
        Assert.False(model.HasEffects);
        Assert.False(model.ToggleEffects());

        source.EffectList.Add(new EffectSource(1, "Chem", new[] { new EffectLine("Speed", 1) }));
        model.Refresh();
        Assert.True(model.ToggleEffects());
        Assert.True(model.EffectsShown);
        Assert.True(model.Back());
        Assert.False(model.EffectsShown);
        Assert.False(model.Back());

        Assert.True(model.ToggleEffects());
        source.EffectList.Clear();
        model.Refresh();
        Assert.False(model.EffectsShown);
        Assert.False(model.Back());
    }

    [Fact]
    public void Effect_scroll_is_clamped_at_both_ends_and_only_moves_while_the_panel_is_shown()
    {
        var source = new FakeStatus();
        source.EffectList.Add(new EffectSource(1, "Chem", Enumerable.Range(0, 19).Select(i => new EffectLine("Line" + i, 1)).ToArray()));
        var model = new PlayerStatusModel(source) { EffectViewRows = 5 };
        Assert.False(model.ScrollEffects(1));

        model.ToggleEffects();
        Assert.Equal(20, model.EffectLines.Count);
        Assert.True(model.ScrollEffects(100));
        Assert.Equal(15, model.EffectScroll);
        Assert.False(model.ScrollEffects(1));
        Assert.True(model.ScrollEffects(-100));
        Assert.Equal(0, model.EffectScroll);
        Assert.False(model.ScrollEffects(-1));
    }

    [Fact]
    public void Special_rows_keep_source_order_and_mark_modifiers()
    {
        var model = new PlayerStatusModel(WithSpecial());
        model.SetSubTab(StatusSubTab.Special);

        Assert.Equal(new[] { "Strength", "Perception", "Endurance" }, model.View.Visible.Select(row => row.Label));
        Assert.Equal(new[] { "+6", "-5.5", "4" }, model.View.Visible.Select(row => row.Value));
        Assert.Equal("Strength text", model.SelectedDescription);

        model.View.Move(OpenCommonwealth.Services.Ui.Lists.CursorMove.Down);
        Assert.Equal("Perception text", model.SelectedDescription);
        model.View.Move(OpenCommonwealth.Services.Ui.Lists.CursorMove.Down);
        model.View.Move(OpenCommonwealth.Services.Ui.Lists.CursorMove.Down);
        Assert.Equal("Endurance", model.View.Current!.Label);
    }

    [Fact]
    public void Perks_sort_ordinally_and_show_rank_only_above_one()
    {
        var model = new PlayerStatusModel(WithPerks());
        model.SetSubTab(StatusSubTab.Perks);

        Assert.Equal(new[] { "Alpha (2)", "Zeta", "beta" }, model.View.Visible.Select(row => row.Label));
        Assert.Equal(string.Empty, model.EmptyMessage);
    }

    [Fact]
    public void Perk_rank_preview_is_bounded_marks_unowned_ranks_and_resets_with_the_selection()
    {
        var model = new PlayerStatusModel(WithPerks());
        model.SetSubTab(StatusSubTab.Perks);

        Assert.Equal(2, model.ViewedRank);
        Assert.Equal("RANK 2 / 3", model.RankLine);
        Assert.Equal("a2", model.SelectedDescription);
        Assert.True(model.CanPrevRank);
        Assert.True(model.CanNextRank);

        Assert.True(model.NextRank());
        Assert.Equal("RANK 3 / 3 (not owned)", model.RankLine);
        Assert.Equal("a3", model.SelectedDescription);
        Assert.False(model.CanNextRank);
        Assert.False(model.NextRank());

        Assert.True(model.PrevRank());
        Assert.True(model.PrevRank());
        Assert.Equal(1, model.ViewedRank);
        Assert.False(model.CanPrevRank);
        Assert.False(model.PrevRank());
        Assert.Equal("RANK 1 / 3", model.RankLine);

        model.View.SelectVisible(1);
        Assert.Equal(string.Empty, model.RankLine);
        Assert.False(model.CanPrevRank);
        Assert.False(model.CanNextRank);
        model.View.SelectVisible(0);
        Assert.Equal(2, model.ViewedRank);
    }

    [Fact]
    public void Perk_list_without_perks_shows_the_empty_message_and_no_rank_actions()
    {
        var model = new PlayerStatusModel(new FakeStatus());
        model.SetSubTab(StatusSubTab.Perks);

        Assert.Equal("NO PERKS", model.EmptyMessage);
        Assert.Null(model.SelectedPerk);
        Assert.False(model.CanNextRank);
        Assert.False(model.PrevRank());
    }

    [Fact]
    public void Refresh_keeps_the_selected_row_by_key_and_resets_the_viewed_rank()
    {
        var source = WithPerks();
        var model = new PlayerStatusModel(source);
        model.SetSubTab(StatusSubTab.Perks);
        model.View.SelectVisible(2);
        Assert.Equal("beta", model.SelectedPerk!.Name);
        model.NextRank();

        source.PerkList.Add(new OwnedPerk("c", "Aardvark", 1, new[] { "c1" }));
        model.Refresh();

        Assert.Equal("beta", model.SelectedPerk!.Name);
        Assert.Equal(1, model.ViewedRank);
    }

    [Fact]
    public void Select_by_key_switches_sub_tab_and_a_missing_key_changes_nothing()
    {
        var source = WithPerks();
        source.SpecialList.Add(new SpecialEntry("s", "Strength", 6));
        var model = new PlayerStatusModel(source);

        Assert.True(model.Select("perk:b"));
        Assert.Equal(StatusSubTab.Perks, model.SubTab);
        Assert.Equal("perk:b", model.CurrentKey);

        Assert.False(model.Select("special:missing"));
        Assert.Equal(StatusSubTab.Perks, model.SubTab);
        Assert.Equal("perk:b", model.CurrentKey);

        Assert.True(model.Select("special:s"));
        Assert.Equal(StatusSubTab.Special, model.SubTab);
    }

    [Fact]
    public void Search_finds_special_attributes_and_perks_by_text_and_pip_boy_jumps_to_them()
    {
        var source = WithPerks();
        source.SpecialList.Add(new SpecialEntry("s", "Strength", 6, 0, "Lifts heavy loads"));
        var model = new PlayerStatusModel(source);
        var pipBoy = new PipBoyModel { InstantTransitions = true };
        pipBoy.Register(model);
        pipBoy.Open(PipBoyTab.Inventory);

        pipBoy.Search("heavy");
        Assert.Equal(new[] { "special:s" }, pipBoy.SearchHits.Select(hit => hit.Key));

        Assert.True(pipBoy.JumpToHit(0));
        Assert.Equal(PipBoyTab.Stats, pipBoy.Tab);
        Assert.Equal(StatusSubTab.Special, model.SubTab);

        pipBoy.Search("a3");
        Assert.Equal(new[] { "perk:a" }, pipBoy.SearchHits.Select(hit => hit.Key));
    }

    [Fact]
    public void List_view_tabs_follow_the_sub_tab_and_hints_offer_rank_and_effect_actions()
    {
        var source = WithPerks();
        source.EffectList.Add(new EffectSource(1, "Chem", new[] { new EffectLine("Speed", 1) }));
        var model = new PlayerStatusModel(source);
        var view = new StatusListView(model);

        Assert.Equal(new[] { "STATUS", "SPECIAL", "PERKS" }, view.Tabs);
        Assert.Contains(view.Hints, hint => hint is { Action: MenuInputAction.Favourite, Label: "Show effects" });

        view.SelectTab(2);
        Assert.Equal(2, view.TabIndex);
        Assert.Contains(view.Hints, hint => hint is { Action: MenuInputAction.Favourite, Label: "Next rank" });
        Assert.Contains(view.Hints, hint => hint is { Action: MenuInputAction.Compare, Label: "Previous rank" });

        Assert.True(view.Handle(MenuInputAction.Favourite));
        Assert.Equal(3, model.ViewedRank);
        Assert.DoesNotContain(view.Hints, hint => hint.Action == MenuInputAction.Favourite);
        Assert.True(view.PrevRank());
        Assert.Equal(2, model.ViewedRank);
    }

    [Fact]
    public void Disposing_the_list_view_stops_it_following_the_model()
    {
        var model = new PlayerStatusModel(new FakeStatus());
        var view = new StatusListView(model);
        var raised = 0;
        view.Changed += () => raised++;

        model.Refresh();
        Assert.Equal(1, raised);

        view.Dispose();
        model.Refresh();

        Assert.Equal(1, raised);
    }
}

public class PipBoyStatusWiringTests
{
    [Fact]
    public void The_sample_status_feeds_every_footer_tab()
    {
        var status = new SamplePlayerStatus();

        Assert.Equal(new[] { "HP  62/100", "LEVEL 7", "AP  70/90" }, PipBoyFooter.Segments(PipBoyTab.Stats, status));
        Assert.Equal(new[] { "64/100", "215" }, PipBoyFooter.Segments(PipBoyTab.Inventory, status));
        Assert.Equal(new[] { "3.14.2026", "3:09 PM" }, PipBoyFooter.Segments(PipBoyTab.Data, status));
        Assert.Equal(new[] { "3.14.2026", "3:09 PM", "Town B" }, PipBoyFooter.Segments(PipBoyTab.Map, status));
        Assert.Empty(PipBoyFooter.Segments(PipBoyTab.Radio, status));
    }

    [Fact]
    public void The_status_tab_model_built_from_the_sample_is_the_stats_source_with_rows()
    {
        var model = GallerySamples.NewStatus(new SamplePlayerStatus());

        Assert.Equal(PipBoyTab.Stats, model.Tab);
        Assert.Equal("Character A", model.Heading);
        Assert.Equal("limb:head", model.CurrentKey);
        Assert.Equal(new[] { "STATUS", "SPECIAL", "PERKS" }, model.SubTabLabels);

        model.SetSubTab(StatusSubTab.Perks);

        Assert.Equal(string.Empty, model.EmptyMessage);
        Assert.Equal("perk:perk_a", model.CurrentKey);
    }
}

public class PipBoyTabPlanTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Samples_plan_has_every_tab_whatever_data_exists(bool hasInventory, bool hasQuestLog)
    {
        var tabs = PipBoyTabPlan.Tabs(true, hasInventory, hasQuestLog);

        Assert.Equal(new[] { PipBoyTab.Stats, PipBoyTab.Inventory, PipBoyTab.Data, PipBoyTab.Map, PipBoyTab.Radio }, tabs);
        Assert.Equal(PipBoyTab.Stats, PipBoyTabPlan.Start(tabs));
    }

    [Fact]
    public void Without_samples_and_without_data_there_are_no_tabs_and_no_start()
    {
        var tabs = PipBoyTabPlan.Tabs(false, false, false);

        Assert.Empty(tabs);
        Assert.Null(PipBoyTabPlan.Start(tabs));
    }

    [Fact]
    public void Header_lists_only_built_tabs_in_tab_order()
    {
        Assert.Equal(new[] { PipBoyTab.Inventory, PipBoyTab.Data }, PipBoyTabPlan.Header(new[] { PipBoyTab.Data, PipBoyTab.Inventory }));
        Assert.Equal(new[] { PipBoyTab.Inventory }, PipBoyTabPlan.Header(new[] { PipBoyTab.Inventory, PipBoyTab.Inventory }));
        Assert.Empty(PipBoyTabPlan.Header(System.Array.Empty<PipBoyTab>()));
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    public void Header_of_a_plan_is_the_plan_with_nothing_greyed_in(bool samples, bool hasInventory, bool hasQuestLog)
    {
        var plan = PipBoyTabPlan.Tabs(samples, hasInventory, hasQuestLog);

        Assert.Equal(plan.OrderBy(tab => tab), PipBoyTabPlan.Header(plan));
    }
}
}
