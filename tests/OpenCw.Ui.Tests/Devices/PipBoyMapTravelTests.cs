using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests
{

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

    static FastTravelSettings Settings(
        bool disableInCombat = false,
        bool disableWhenOverencumbered = false,
        bool survivalDisables = false,
        float walkSpeed = 100f,
        float timeScale = 1f) => new(
            new FastTravelSpeed(1f, walkSpeed, timeScale),
            new FastTravelLimits(100f, null),
            new FastTravelRestrictions(disableInCombat, disableWhenOverencumbered, survivalDisables, false));

    static FastTravelContext Context() => new(true, true, true, false, false, false, false, 0);

    static MapMarker TravelMarker(bool discovered = true, bool canTravel = true, double x = 0, double y = 0) =>
        new("m", "M", "location", x, y, discovered, canTravel);

    [Fact]
    public void Gmst_rules_measure_distance_to_each_marker_from_the_live_player_position()
    {
        var rules = new GmstMapTravelRules(Settings(), _ => Context() with { DistanceUnits = double.NaN, PlayerX = 0, PlayerY = 0 });
        Assert.True(rules.CanFastTravel(TravelMarker(x: 3, y: 4)).Allowed);
        var far = rules.CanFastTravel(TravelMarker(x: 300, y: 400));
        Assert.False(far.Allowed);
        Assert.Equal(GmstMapTravelRules.TooFarReason, far.Reason);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Gmst_rules_refuse_undiscovered_or_non_travellable_markers_without_a_reason(bool discovered, bool canTravel)
    {
        var rules = new GmstMapTravelRules(Settings(), _ => Context());
        var verdict = rules.CanFastTravel(TravelMarker(discovered, canTravel));
        Assert.False(verdict.Allowed);
        Assert.Null(verdict.Reason);
    }

    [Fact]
    public void Gmst_rules_refuse_without_an_executor_or_a_live_context()
    {
        var noExecutor = new GmstMapTravelRules(Settings(), _ => Context(), executorAvailable: false);
        Assert.Equal(MapTravelRules.NoExecutorReason, noExecutor.CanFastTravel(TravelMarker()).Reason);
        var noContext = new GmstMapTravelRules(Settings(), _ => (FastTravelContext?)null);
        Assert.Equal(MapTravelRules.NoExecutorReason, noContext.CanFastTravel(TravelMarker()).Reason);
    }

    [Fact]
    public void Gmst_rules_refuse_disabled_fast_travel()
    {
        var rules = new GmstMapTravelRules(Settings(), _ => Context() with { Enabled = false });
        Assert.Equal(GmstMapTravelRules.NotEnabledReason, rules.CanFastTravel(TravelMarker()).Reason);
    }

    [Fact]
    public void Gmst_rules_refuse_interior_combat_and_overencumberance_when_gated()
    {
        Assert.Equal(GmstMapTravelRules.CellReason,
            new GmstMapTravelRules(Settings(), _ => Context() with { CellForbids = true }).CanFastTravel(TravelMarker()).Reason);
        Assert.Equal(GmstMapTravelRules.CombatReason,
            new GmstMapTravelRules(Settings(disableInCombat: true), _ => Context() with { InCombat = true }).CanFastTravel(TravelMarker()).Reason);
        Assert.Equal(GmstMapTravelRules.EncumberedReason,
            new GmstMapTravelRules(Settings(disableWhenOverencumbered: true), _ => Context() with { Overencumbered = true }).CanFastTravel(TravelMarker()).Reason);
    }

    [Fact]
    public void Gmst_rules_allow_combat_and_overencumberance_when_not_gated()
    {
        var rules = new GmstMapTravelRules(Settings(), _ => Context() with { InCombat = true, Overencumbered = true });
        Assert.True(rules.CanFastTravel(TravelMarker()).Allowed);
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, true)]
    public void Survival_gate_needs_the_setting_and_the_survival_context(bool setting, bool contextSurvival, bool allowed)
    {
        var rules = new GmstMapTravelRules(Settings(survivalDisables: setting), _ => Context() with { Survival = contextSurvival });
        var verdict = rules.CanFastTravel(TravelMarker());
        Assert.Equal(allowed, verdict.Allowed);
        Assert.Equal(allowed ? null : GmstMapTravelRules.SurvivalReason, verdict.Reason);
    }

    [Fact]
    public void Gmst_rules_refuse_a_context_that_cannot_travel()
    {
        Assert.False(new GmstMapTravelRules(Settings(), _ => Context() with { CanFastTravel = false }).CanFastTravel(TravelMarker()).Allowed);
        Assert.False(new GmstMapTravelRules(Settings(), _ => Context() with { Discovered = false }).CanFastTravel(TravelMarker()).Allowed);
    }

    [Fact]
    public void HoursFor_uses_the_radicle_time_scale_instead_of_a_hardcoded_divisor()
    {
        var settings = Settings(walkSpeed: 100f, timeScale: 20f);
        Assert.Equal(20.0, settings.HoursFor(360000), 9);
        Assert.Equal(1.0, Settings(walkSpeed: 100f, timeScale: 1f).HoursFor(360000), 9);
        Assert.Equal(0.2, Settings(walkSpeed: 100f, timeScale: 20f).HoursFor(3600), 9);
        Assert.Equal(0.0, Settings(walkSpeed: 0f).HoursFor(100));
        Assert.Equal(0.0, settings.HoursFor(0));
        Assert.Equal(0.0, settings.HoursFor(double.NaN));
    }

    [Fact]
    public void Read_reads_float_gmsts_time_scale_and_walk_speed()
    {
        var reader = new FakeRecordReader();
        reader.Add("1:a.esm", "GMST", FastTravelSettings.SpeedMultiplierSetting).Scalars[GmstSettings.FloatPath] = "2.5";
        reader.Add("2:a.esm", "GMST", FastTravelSettings.MaxDistanceSetting).Scalars[GmstSettings.FloatPath] = "123.5";
        reader.Add("3:a.esm", "GMST", FastTravelSettings.MaxDistanceInCombatSetting).Scalars[GmstSettings.IntegerPath] = "42";
        reader.Add("4:a.esm", "GMST", FastTravelSettings.DisableInCombatSetting).Scalars[GmstSettings.IntegerPath] = "1";
        reader.Add("5:a.esm", "GMST", FastTravelSettings.DisableWhenOverencumberedSetting).Scalars[GmstSettings.IntegerPath] = "0";
        reader.Add("6:a.esm", "GMST", FastTravelSettings.SurvivalSetting).Scalars[GmstSettings.IntegerPath] = "1";
        reader.Add("7:a.esm", "GLOB", FastTravelSettings.TimeScaleSetting).Scalars[FastTravelSettings.GlobalValuePath] = "20";
        var speeds = new MovementTypeSpeeds(new MovementRow(80f, 1, 1), new MovementRow(0, 0, 0), new MovementRow(0, 0, 0), new MovementRow(0, 0, 0));
        var read = FastTravelSettings.Read(reader, () => speeds);
        Assert.Equal(2.5f, read.SpeedMultiplier);
        Assert.Equal(123.5f, read.MaxDistanceUnits);
        Assert.Equal(42, read.MaxDistanceInCombatSeconds);
        Assert.True(read.DisableInCombat);
        Assert.False(read.DisableWhenOverencumbered);
        Assert.True(read.SurvivalDisablesFastTravel);
        Assert.Equal(80f, read.WalkSpeedUnitsPerSecond);
        Assert.Equal(20f, read.TimeScale);
    }

    [Fact]
    public void Read_falls_back_when_the_time_scale_global_is_missing_or_unparsable()
    {
        Assert.Equal(1f, FastTravelSettings.Read(new FakeRecordReader()).TimeScale);
        var reader = new FakeRecordReader();
        reader.Add("7:a.esm", "GLOB", FastTravelSettings.TimeScaleSetting).Scalars[FastTravelSettings.GlobalValuePath] = "not a number";
        Assert.Equal(1f, FastTravelSettings.Read(reader).TimeScale);
    }

    [Fact]
    public void Read_keeps_fallback_speed_when_the_multiplier_is_invalid_but_keeps_walk_and_time_scale()
    {
        var reader = new FakeRecordReader();
        reader.Add("1:a.esm", "GMST", FastTravelSettings.SpeedMultiplierSetting).Scalars[GmstSettings.FloatPath] = "-2";
        reader.Add("7:a.esm", "GLOB", FastTravelSettings.TimeScaleSetting).Scalars[FastTravelSettings.GlobalValuePath] = "30";
        var speeds = new MovementTypeSpeeds(new MovementRow(55f, 1, 1), new MovementRow(0, 0, 0), new MovementRow(0, 0, 0), new MovementRow(0, 0, 0));
        var read = FastTravelSettings.Read(reader, () => speeds);
        Assert.Equal(1f, read.SpeedMultiplier);
        Assert.Equal(55f, read.WalkSpeedUnitsPerSecond);
        Assert.Equal(30f, read.TimeScale);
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
}
