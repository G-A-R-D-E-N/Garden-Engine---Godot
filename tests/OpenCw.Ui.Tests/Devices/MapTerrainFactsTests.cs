namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.PipBoy;
using Xunit;

public class MapTerrainFactsTests
{
    private const string WorldId = "000100:Test.esm";

    private const string CellId = "000200:Test.esm";

    private const string StatId = "000300:Test.esm";

    [Fact]
    public void Default_heights_read_from_the_worldspace_and_fall_back_per_field()
    {
        var records = new FakeRecordReader();
        var world = records.Add(WorldId, "WRLD", "Commonwealth");
        world.Scalars[MapTerrainFacts.DefaultLandHeightPath] = "-100.5";
        world.Scalars[MapTerrainFacts.DefaultWaterHeightPath] = "42";
        Assert.Equal((-100.5f, 42f), MapTerrainFacts.DefaultHeights(records, WorldId, -2048f, -2048f));

        world.Scalars[MapTerrainFacts.DefaultWaterHeightPath] = "not-a-number";
        Assert.Equal((-100.5f, -2048f), MapTerrainFacts.DefaultHeights(records, WorldId, -2048f, -2048f));

        records.Records.Remove(WorldId);
        Assert.Equal((-2048f, -2048f), MapTerrainFacts.DefaultHeights(records, WorldId, -2048f, -2048f));
    }

    [Fact]
    public void Worldspace_editor_id_requires_the_worl_record()
    {
        var records = new FakeRecordReader();
        records.Add(WorldId, "WRLD", "Commonwealth");
        records.Add(CellId, "CELL", "WorldCell");
        Assert.Equal("Commonwealth", MapTerrainFacts.WorldspaceEditorId(records, WorldId));
        Assert.Null(MapTerrainFacts.WorldspaceEditorId(records, CellId));
        Assert.Null(MapTerrainFacts.WorldspaceEditorId(records, "000999:Test.esm"));
    }

    [Fact]
    public void Cell_grid_needs_both_coordinates()
    {
        var records = new FakeRecordReader();
        var cell = records.Add(CellId, "CELL");
        Assert.Null(MapTerrainFacts.CellGrid(records, CellId));

        cell.Scalars[MapTerrainFacts.CellGridXPath] = "-3";
        Assert.Null(MapTerrainFacts.CellGrid(records, CellId));

        cell.Scalars[MapTerrainFacts.CellGridYPath] = "7";
        Assert.Equal((-3, 7), MapTerrainFacts.CellGrid(records, CellId));

        cell.Scalars[MapTerrainFacts.CellGridYPath] = "1.5";
        Assert.Null(MapTerrainFacts.CellGrid(records, CellId));
    }

    [Fact]
    public void Cell_water_level_prefers_reader_scalars_and_honours_the_dry_flag()
    {
        var records = new FakeRecordReader();
        var cell = records.Add(CellId, "CELL");
        cell.Scalars[MapTerrainFacts.CellFlagsPath] = "2";
        cell.Scalars[MapTerrainFacts.CellWaterHeightPath] = "15.5";
        Assert.Equal(15.5f, MapTerrainFacts.CellWaterLevel(records, CellId, 0, -99f, -2048f, -1e9f));

        cell.Scalars[MapTerrainFacts.CellFlagsPath] = "0";
        Assert.Equal(-1e9f, MapTerrainFacts.CellWaterLevel(records, CellId, 2, 15.5f, -2048f, -1e9f));
    }

    [Fact]
    public void Cell_water_level_falls_back_to_the_typed_decode_and_the_world_default()
    {
        var records = new FakeRecordReader();
        records.Add(CellId, "CELL");
        Assert.Equal(33f, MapTerrainFacts.CellWaterLevel(records, CellId, 2, 33f, -2048f, -1e9f));
        Assert.Equal(-2048f, MapTerrainFacts.CellWaterLevel(records, CellId, 2, null, -2048f, -1e9f));
        Assert.Equal(-2048f, MapTerrainFacts.CellWaterLevel(records, CellId, 2, 1e30f, -2048f, -1e9f));
        Assert.Equal(-1e9f, MapTerrainFacts.CellWaterLevel(records, CellId, null, 33f, -2048f, -1e9f));

        var cell = records.Records[CellId];
        cell.Scalars[MapTerrainFacts.CellFlagsPath] = "bogus";
        cell.Scalars[MapTerrainFacts.CellWaterHeightPath] = "12.25";
        Assert.Equal(12.25f, MapTerrainFacts.CellWaterLevel(records, CellId, 2, 33f, -2048f, -1e9f));
    }

    [Fact]
    public void Model_path_uses_the_record_signature_field()
    {
        var records = new FakeRecordReader();
        var stat = records.Add(StatId, "STAT");
        stat.Scalars["STAT\\Model"] = @"landscape\roads\Road01.nif";
        Assert.Equal(@"landscape\roads\Road01.nif", MapTerrainFacts.ModelPath(records, StatId));

        stat.Scalars["STAT\\Model"] = "";
        Assert.Null(MapTerrainFacts.ModelPath(records, StatId));
        Assert.Null(MapTerrainFacts.ModelPath(records, "000999:Test.esm"));
    }
}
}
