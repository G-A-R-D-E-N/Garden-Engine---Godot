namespace OpenCw.Papyrus.Tests
{
using System.Linq;
using Radicle.Interop;
using Xunit;

public class ReferenceInspectorSchemaTests
{
    [Theory]
    [InlineData("REFR", "REFR\\HealthPercent")]
    [InlineData("REFR", "REFR\\HeadTrackingWeight")]
    [InlineData("REFR", "REFR\\AlphaCutoff")]
    [InlineData("REFR", "REFR\\AlphaBase")]
    [InlineData("REFR", "REFR\\LockLevel")]
    [InlineData("REFR", "REFR\\LockFlags")]
    [InlineData("CELL", "CELL\\Flags")]
    [InlineData("CELL", "CELL\\LandFlags")]
    public void Every_field_path_the_reference_inspector_reads_is_in_the_schema(string signature, string path)
    {
        Assert.Contains(RecordFieldSchemaEx.For(signature), entry => entry.Path == path);
    }

    [Fact]
    public void Lock_level_names_and_the_leveled_flag_resolve_from_the_schema()
    {
        Assert.NotEmpty(RecordFieldSchemaEx.Values("REFR", "REFR\\LockLevel") ?? []);
        Assert.NotNull(RecordFieldSchemaEx.ValueOf("REFR", "REFR\\LockFlags", "Leveled Lock"));
        Assert.NotEmpty(RecordFieldSchemaEx.Values("CELL", "CELL\\Flags") ?? []);
        Assert.NotNull(RecordFieldSchemaEx.ValueOf("CELL", "CELL\\Flags", "Hidden from Interior Cell List"));
        Assert.NotNull(RecordFieldSchemaEx.ValueOf("CELL", "CELL\\Flags", "Show Sky"));
    }

    [Fact]
    public void Map_marker_flags_and_world_fast_travel_gate_resolve_from_the_schema()
    {
        Assert.Contains(RecordFieldSchemaEx.Values("REFR", "REFR\\MapFlags") ?? [], row => row.Name.Contains("Visible", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(RecordFieldSchemaEx.Values("REFR", "REFR\\MapFlags") ?? [], row => row.Name.Contains("Travel", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(RecordFieldSchemaEx.Values("REFR", "REFR\\MapFlags") ?? [], row => row.Name.Contains("Hidden", System.StringComparison.OrdinalIgnoreCase));
        Assert.NotEmpty(RecordFieldSchemaEx.Values("WRLD", "WRLD\\Flags") ?? []);
        Assert.Contains(RecordFieldSchemaEx.Values("WRLD", "WRLD\\Flags") ?? [], row => row.Name.Contains("Fast Travel", System.StringComparison.OrdinalIgnoreCase));
    }
}
}
