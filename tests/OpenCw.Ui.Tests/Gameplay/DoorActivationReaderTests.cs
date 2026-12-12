using OpenCommonwealth.Services.Interaction;
using Xunit;

namespace OpenCw.Ui.Tests
{

public sealed class DoorActivationReaderTests
{
    private const string DoorKey = "000100:Fallout4.esm";

    private const string ActivatorKey = "000200:Fallout4.esm";

    private static FakeRecordReader DoorReader()
    {
        var reader = new FakeRecordReader();
        var door = reader.Add(DoorKey, DoorBase.RecordSignature);
        door.Scalars[DoorBase.OpenTextPath] = "  Pull\0";
        door.Scalars[DoorBase.CloseTextPath] = "Push";
        door.Scalars[DoorBase.FlagsPath] = "16";
        door.Links[DoorBase.RandomDestinationsPath] = ["00002A:Fallout4.esm", "1000005:Mod.esp"];
        return reader;
    }

    [Fact]
    public void Door_reads_cleaned_texts_destinations_and_flags_through_the_reader()
    {
        var door = DoorBase.Read(DoorReader(), DoorKey);

        Assert.NotNull(door);
        Assert.Equal("Pull", door.OpenText);
        Assert.Equal("Push", door.CloseText);
        Assert.Equal(new[] { "00002A:Fallout4.esm", "1000005:Mod.esp" }, door.RandomDestinations);
        Assert.Equal(DoorSwingPlan.SlidingFlag, door.Flags);
    }

    [Fact]
    public void Door_blank_texts_are_null_and_missing_rows_read_as_empty_and_zero()
    {
        var reader = new FakeRecordReader();
        var doorRow = reader.Add(DoorKey, DoorBase.RecordSignature);
        doorRow.Scalars[DoorBase.OpenTextPath] = "  ";
        doorRow.Scalars[DoorBase.CloseTextPath] = "\0";

        var door = DoorBase.Read(reader, DoorKey);

        Assert.NotNull(door);
        Assert.Null(door.OpenText);
        Assert.Null(door.CloseText);
        Assert.Empty(door.RandomDestinations);
        Assert.Equal(0, door.Flags);
    }

    [Fact]
    public void Door_wrong_signature_missing_key_and_failing_reader_read_as_null()
    {
        var reader = DoorReader();
        reader.Add(ActivatorKey, ActivationTexts.RecordSignature);

        Assert.Null(DoorBase.Read(reader, ActivatorKey));
        Assert.Null(DoorBase.Read(reader, "000999:Fallout4.esm"));
        reader.Failing.Add(DoorKey);
        Assert.Null(DoorBase.Read(reader, DoorKey));
    }

    [Fact]
    public void Activation_text_reads_the_cleaned_activator_text_through_the_reader()
    {
        var reader = new FakeRecordReader();
        var activator = reader.Add(ActivatorKey, ActivationTexts.RecordSignature);
        activator.Scalars[ActivationTexts.TextPath] = "  Pull the lever\0";

        Assert.Equal("Pull the lever", ActivationTexts.Read(reader, ActivatorKey));
    }

    [Fact]
    public void Activation_wrong_signature_missing_text_and_missing_key_read_as_null()
    {
        var reader = DoorReader();
        var activator = reader.Add(ActivatorKey, ActivationTexts.RecordSignature);

        Assert.Null(ActivationTexts.Read(reader, DoorKey));
        Assert.Null(ActivationTexts.Read(reader, ActivatorKey));
        Assert.Null(ActivationTexts.Read(reader, "000999:Fallout4.esm"));
        activator.Scalars[ActivationTexts.TextPath] = " \0";
        Assert.Null(ActivationTexts.Read(reader, ActivatorKey));
    }

    [Fact]
    public void Empty_key_and_null_reader_read_as_null()
    {
        var reader = DoorReader();

        Assert.Null(DoorBase.Read(reader, string.Empty));
        Assert.Null(ActivationTexts.Read(reader, string.Empty));
        Assert.Null(DoorBase.Read(null!, DoorKey));
        Assert.Null(ActivationTexts.Read(null!, ActivatorKey));
    }
}
}
