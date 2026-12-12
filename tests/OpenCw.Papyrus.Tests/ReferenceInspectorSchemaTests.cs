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
    }
}
}
