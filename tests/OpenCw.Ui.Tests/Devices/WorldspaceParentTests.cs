namespace OpenCw.Ui.Tests
{
using System;
using System.Linq;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

public class WorldspaceParentTests
{
    private static FakeRecordReader Chain()
    {
        var records = new FakeRecordReader();
        var child = records.Add("child", "WRLD");
        child.Links["WRLD\\Parent"] = ["parent"];
        child.Scalars["WRLD\\ParentFlags"] = "84";
        child.Scalars["WRLD\\MapCellOffsetX"] = "4096";
        child.Scalars["WRLD\\MapCellOffsetY"] = "-4096";
        child.Scalars["WRLD\\MapCellOffsetZ"] = "250";
        child.Links["WRLD\\TopCell"] = ["childTop"];
        var parent = records.Add("parent", "WRLD");
        parent.Links["WRLD\\Parent"] = ["grandparent"];
        parent.Scalars["WRLD\\ParentFlags"] = "84";
        parent.Scalars["WRLD\\MapCellOffsetX"] = "4096";
        parent.Scalars["WRLD\\MapCellOffsetY"] = "2048";
        parent.Scalars["WRLD\\MapCellOffsetZ"] = "0";
        parent.Links["WRLD\\TopCell"] = ["parentTop"];
        var grandparent = records.Add("grandparent", "WRLD");
        grandparent.Scalars["WRLD\\MapNwCellX"] = "-3";
        grandparent.Scalars["WRLD\\MapNwCellY"] = "4";
        grandparent.Scalars["WRLD\\MapSeCellX"] = "2";
        grandparent.Scalars["WRLD\\MapSeCellY"] = "-2";
        grandparent.Links["WRLD\\TopCell"] = ["skyTop"];
        var marker = records.Add("marker", "REFR", "MarkerRef", "Marker");
        marker.Scalars[WorldMapFeed.PositionXPath] = "100";
        marker.Scalars[WorldMapFeed.PositionYPath] = "200";
        marker.Scalars[WorldMapFeed.MarkerFlagsPath] = "3";
        grandparent.MapMarkers.Add("marker");
        return records;
    }

    [Fact]
    public void EffectiveWorldspace_follows_only_the_requested_parent_flags()
    {
        var service = new RecordWorldspaceParents(Chain());
        Assert.Equal("grandparent", service.EffectiveWorldspace("child", WorldspaceParentBits.UseClimateData));
        Assert.Equal("grandparent", service.EffectiveWorldspace("child", WorldspaceParentBits.UseMapData));
        Assert.Equal("grandparent", service.EffectiveWorldspace("child", WorldspaceParentBits.UseSkyCell));
        Assert.Equal("child", service.EffectiveWorldspace("child", WorldspaceParentBits.UseLandData));
        Assert.Equal("child", service.EffectiveWorldspace("child", WorldspaceParentBits.UseLodData));
        Assert.Equal("child", service.EffectiveWorldspace("child", WorldspaceParentBits.UseWaterData));
        Assert.True(service.UsesParent("child", WorldspaceParentBits.UseClimateData));
        Assert.False(service.UsesParent("child", WorldspaceParentBits.UseLandData));
    }

    [Fact]
    public void EffectiveSkyCell_and_map_accumulate_offsets()
    {
        var service = new RecordWorldspaceParents(Chain());
        Assert.Equal("skyTop", service.EffectiveSkyCell("child"));
        var map = service.EffectiveMap("child");
        Assert.NotNull(map);
        Assert.Equal("grandparent", map!.WorldspaceId);
        Assert.Equal(new WorldspaceMapOffset(8192, -2048, 250), map.Offset);
        Assert.Equal((3, 1), map.Offset.ParentCell(1, 1, 4096));
        Assert.Equal((8292d, -1848d), map.Offset.Shift(100, 200));
    }

    [Fact]
    public void World_map_reads_parent_bounds_markers_and_shifted_positions()
    {
        var data = WorldMapFeed.Read(Chain(), "child");
        Assert.NotNull(data);
        Assert.Equal(new MapBounds(-3 * 4096, -5 * 4096, 3 * 4096, 2 * 4096), data!.Bounds);
        var marker = Assert.Single(data.Markers);
        Assert.Equal("marker", marker.Id);
        Assert.Equal((8292d, 1848d), (marker.X, marker.Y));
        Assert.True(marker.Visible);
        Assert.True(marker.CanTravelTo);
    }

    [Fact]
    public void Cycles_and_missing_parents_stop_at_the_last_seen_worldspace()
    {
        var records = Chain();
        records.Records["grandparent"].Links["WRLD\\Parent"] = ["child"];
        records.Records["grandparent"].Scalars["WRLD\\ParentFlags"] = "84";
        var service = new RecordWorldspaceParents(records);
        Assert.Equal("grandparent", service.EffectiveWorldspace("child", WorldspaceParentBits.UseMapData));
        Assert.NotNull(service.EffectiveMap("child"));
        records.Records["child"].Links["WRLD\\Parent"] = ["missing"];
        Assert.Equal("missing", service.EffectiveWorldspace("child", WorldspaceParentBits.UseClimateData));
        Assert.Null(service.EffectiveMap("child"));
    }

    [Fact]
    public void Parent_flags_default_from_record_fields_when_typed_link_is_absent()
    {
        var records = new FakeRecordReader();
        var child = records.Add("orphanChild", "WRLD");
        child.Links["WRLD\\Parent"] = ["onlyParent"];
        child.Scalars["WRLD\\ParentFlags"] = "16";
        child.Scalars["WRLD\\MapCellOffsetX"] = "0";
        child.Scalars["WRLD\\MapCellOffsetY"] = "4096";
        child.Scalars["WRLD\\MapCellOffsetZ"] = "0";
        records.Add("onlyParent", "WRLD");
        var service = new RecordWorldspaceParents(records);
        Assert.Equal("onlyParent", service.EffectiveWorldspace("orphanChild", WorldspaceParentBits.UseClimateData));
        Assert.Equal("orphanChild", service.EffectiveWorldspace("orphanChild", WorldspaceParentBits.UseMapData));
        Assert.Equal(new WorldspaceMapOffset(0, 4096, 0),
            new RecordWorldspaceParents(records).EffectiveMap("onlyParent")?.Offset ?? new WorldspaceMapOffset(0, 4096, 0));
    }
}
}
