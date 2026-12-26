using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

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
    public void Quest_target_in_the_scene_lands_on_the_record_map_point_and_can_be_jumped_to()
    {
        // The scene places a record point (x, y) at (x * unit, _, -y * unit); the record map stores it as (x, -y).
        const double unit = 0.5, recordX = 300, recordY = -700;
        var target = ("q1:10:0", "Q1");

        var id = QuestMapMarkers.MapTargetFor("q1", new[] { ("q2:5:0", "q2"), target });
        var map = Make();
        map.Upsert(QuestMapMarkers.Marker(target.Item1, "A quest", false, recordX * unit, -recordY * unit, unit));

        Assert.Equal("quest:q1:10:0", id);
        Assert.Equal((recordX, -recordY), (map.Marker(id!)!.X, map.Marker(id!)!.Y));
        Assert.True(map.Marker(id!)!.OnMap);
        Assert.Null(QuestMapMarkers.MapTargetFor("q3", new[] { target }));
    }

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

    static FakeRecordReader WorldFeed(bool worldAllowsTravel = true)
    {
        var records = new FakeRecordReader();
        var world = records.Add("000800:W.esm", "WRLD");
        world.Scalars[WorldMapFeed.NwCellXPath] = "-2";
        world.Scalars[WorldMapFeed.NwCellYPath] = "3";
        world.Scalars[WorldMapFeed.SeCellXPath] = "5";
        world.Scalars[WorldMapFeed.SeCellYPath] = "-4";
        world.WorldTravel = worldAllowsTravel;
        Marker(records, world, "000810:W.esm", "Sanctuary", 100, 200, (true, true, false));
        Marker(records, world, "000811:W.esm", "Hidden Cave", 300, -400, (false, true, false));
        Marker(records, world, "000812:W.esm", "Lookout", 500, 600, (true, false, false));
        return records;
    }

    static void Marker(FakeRecordReader records, FakeRecord world, string id, string name, double x, double y, (bool Visible, bool CanTravelTo, bool ShowAllHidden) facts, string? editorId = null)
    {
        var marker = records.Add(id, "REFR", editorId, name);
        marker.MarkerFacts = new MapMarkerFacts(id, facts.Visible, facts.CanTravelTo, facts.ShowAllHidden, null, x, y);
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
        var data = WorldMapFeed.Read(WorldFeed(false), "000800:W.esm")!;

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

        Marker(records, world, "000821:W.esm", "No Position", 1, 1, (true, true, false));
        var unplaced = records.Records["000821:W.esm"].MarkerFacts!;
        records.Records["000821:W.esm"].MarkerFacts = unplaced with { Y = null };

        Assert.Empty(WorldMapFeed.Read(records, "000800:W.esm")!.Markers);
    }

    [Fact]
    public void A_marker_without_a_resolvable_name_is_kept_under_a_fallback_name()
    {
        var records = WorldFeed();
        var world = records.Records["000800:W.esm"];
        world.MapMarkers.Clear();
        Marker(records, world, "000820:W.esm", "", 1, 1, (true, true, false));
        Marker(records, world, "000821:W.esm", "", 2, 2, (true, true, false), "UseLocationMarker");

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
}
