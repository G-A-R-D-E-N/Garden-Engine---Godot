namespace OpenCw.Ui.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Gallery;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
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
        spot.MarkerFacts = new MapMarkerFacts("spot", true, true, false, null, 1000, 3000);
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

    [Fact]
    public void The_map_page_is_planned_for_the_map_tab_so_a_missing_map_source_does_not_drop_the_art()
    {
        var plan = PipboyPages.Plan(PipBoyTab.Map, StatusSubTab.Status, DataPage.Quests);
        Assert.NotNull(plan);
        Assert.Equal(PipboyMapArt.Movie, plan!.Movie);
        Assert.True(PipboyPages.Usable(plan, path => PipboyMapArt.Required.Contains(path)));
    }

    [Fact]
    public void A_missing_map_source_is_worded_through_the_map_page_not_a_drawn_label()
    {
        var flow = new MapTravelFlow(null);
        var localBindings = PipboyMapArt.Unavailable(flow.UnavailableText ?? string.Empty);
        Assert.Equal("LOCAL MAP UNAVAILABLE", localBindings.Text[PipboyMapArt.SelectionName]);
        Assert.Contains(PipboyMapArt.Selection, localBindings.Show);
        Assert.Empty(localBindings.Sprites);

        flow.SetSources(null, null);
        var worldBindings = PipboyMapArt.Unavailable(flow.UnavailableText ?? string.Empty);
        Assert.Equal("WORLD MAP UNAVAILABLE", worldBindings.Text[PipboyMapArt.SelectionName]);
        Assert.Contains(PipboyMapArt.Selection, worldBindings.Show);
        Assert.Empty(worldBindings.Sprites);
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
        Assert.Equal(PipboyMapArt.Symbols.Count * 2 + 4, templates.Count);
        Assert.Contains(templates, t => t.Name == PipboyMapArt.QuestSymbol && t.Symbol == "QuestMarker" && t.Frame == 0);
        Assert.Contains(templates, t => t.Name == PipboyMapArt.QuestDoorSymbol && t.Symbol == "QuestMarkerDoor" && t.Frame == 0);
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

    private static FakeRecordReader World(bool worldAllowsTravel = true)
    {
        var records = new FakeRecordReader();
        var world = records.Add("world", "WRLD");
        world.Scalars[WorldMapFeed.NwCellXPath] = "-2";
        world.Scalars[WorldMapFeed.NwCellYPath] = "3";
        world.Scalars[WorldMapFeed.SeCellXPath] = "1";
        world.Scalars[WorldMapFeed.SeCellYPath] = "-1";
        world.WorldTravel = worldAllowsTravel;
        void Marker(string id, string? editorId, string? name, string? x, string? y, (bool Visible, bool CanTravelTo, bool ShowAllHidden)? flags, string? icon)
        {
            var record = records.Add(id, "REFR", editorId, name);
            if (flags is { } known) record.MarkerFacts = new MapMarkerFacts(id, known.Visible, known.CanTravelTo, known.ShowAllHidden, null, x is null ? null : double.Parse(x, System.Globalization.CultureInfo.InvariantCulture), y is null ? null : double.Parse(y, System.Globalization.CultureInfo.InvariantCulture));
            else if (x is not null && y is not null) record.MarkerFacts = new MapMarkerFacts(id, false, false, false, null, double.Parse(x, System.Globalization.CultureInfo.InvariantCulture), double.Parse(y, System.Globalization.CultureInfo.InvariantCulture));
            if (icon is not null) record.Scalars[WorldMapFeed.MarkerIconPath] = icon;
            world.MapMarkers.Add(id);
        }
        Marker("both", "VaultMarkerRef", "Vault 111", "100", "200.5", (true, true, false), "15");
        Marker("seen", null, "Old Farm", "-4000", "8000", (true, false, false), "99");
        Marker("travel", "HiddenRef", null, "500", "600", (false, true, true), null);
        Marker("bare", null, null, "0", "0", null, "26");
        Marker("lost", null, "No place", null, "5", (true, true, false), "1");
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
        var closed = WorldMapFeed.Read(World(false), "world")!.Markers;
        Assert.All(closed, m => Assert.False(m.CanFastTravel));
        Assert.Equal([true, false, true, false], closed.Select(m => m.CanTravelTo));
        Assert.Equal([true, false, true, false], WorldMapFeed.Read(World(true), "world")!.Markers.Select(m => m.CanFastTravel));
        Assert.Null(WorldMapFeed.Read(World(), "elsewhere"));
        var flat = World();
        flat.Records["world"].Scalars[WorldMapFeed.SeCellXPath] = "-3";
        Assert.Null(WorldMapFeed.Read(flat, "world"));
    }

    [Fact]
    public void World_map_read_reflects_session_discovered_state_so_discovered_markers_can_travel()
    {
        var data = WorldMapFeed.Read(World(), "world", id => id is "both" or "travel")!;
        Assert.Equal([true, false, true, false], data.Markers.Select(m => m.Discovered));
        var both = data.Markers.Single(m => m.Id == "both");
        Assert.True(new MapTravelRules(true).CanFastTravel(both).Allowed);
        var undiscovered = WorldMapFeed.Read(World(), "world")!.Markers.Single(m => m.Id == "both");
        Assert.False(undiscovered.Discovered);
        Assert.False(new MapTravelRules(true).CanFastTravel(undiscovered).Allowed);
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
    public void A_Show_All_Hidden_marker_stays_off_the_map_list_when_it_is_visible_and_discovered()
    {
        var data = WorldMapFeed.Read(World(), "world", id => id == "travel")!;
        var map = data.NewModel();
        var hidden = map.Marker("travel")!;
        Assert.True(hidden.Visible);
        Assert.True(hidden.Discovered);
        Assert.True(hidden.ShowAllHidden);
        Assert.True(hidden.OnMap);
        Assert.False(hidden.OnMapList);
        Assert.DoesNotContain(map.VisibleMarkers, m => m.Id == "travel");
        Assert.DoesNotContain(map.Search([]), hit => hit.Key == "travel");
        Assert.Contains(map.VisibleMarkers, m => m.Id == "both");
        Assert.True((hidden with { ShowAllHidden = false }).OnMapList);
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
    public void Quest_markers_route_to_quest_symbols_and_clamp_offscreen_to_the_visible_edge()
    {
        var markers = new[]
        {
            QuestMapMarkers.Marker("obj1", "Find Shaun", false, 500, -500, 1),
            QuestMapMarkers.Marker("door1", "Exit Vault", true, 900000, 0, 1),
        };
        var map = new MapModel(new MapBounds(-4096, -4096, 4096, 4096), 800, 400, markers, 0.05, 0.25);

        var b = PipboyMapArt.Page(map, MapView.World, 100, 50, 0.5);

        Assert.Equal([PipboyMapArt.QuestSymbol, PipboyMapArt.QuestDoorSymbol], b.Sprites.Select(s => s.Template));
        var clamped = MapCamera.ClampToEdge(map.WorldToScreen(900000, 0).X, map.WorldToScreen(900000, 0).Y, map.ViewWidth, map.ViewHeight);
        var door = b.Sprites[1];
        Assert.Equal(100 + clamped.X * 0.5, door.X, 9);
        Assert.Equal(50 + clamped.Y * 0.5 - PipboyMapArt.MarkerHolderY, door.Y, 9);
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
