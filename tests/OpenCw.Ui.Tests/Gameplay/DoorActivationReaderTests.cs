using OpenCommonwealth.Services.Interaction;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests
{

public sealed class DoorActivationReaderTests
{
    private const string DoorKey = "000100:Fallout4.esm";

    private const string ActivatorKey = "000200:Fallout4.esm";

    private const string DoorPlugin = "Doors.esp";

    private static FakeRecordReader DoorReader()
    {
        var reader = new FakeRecordReader();
        reader.Add(DoorKey, DoorBase.RecordSignature);
        return reader;
    }

    private static DoorBase? ReadDoor(string signature, Action<PluginFile, FormKey> author)
    {
        using var file = PluginFile.Create(DoorPlugin);
        var key = file.CreateRawRecord(signature, 131);
        author(file, key);
        var directory = Directory.CreateTempSubdirectory("door-read-");
        try
        {
            var path = Path.Combine(directory.FullName, DoorPlugin);
            file.Write(path);
            using var env = RadicleEnvironment.Load(new[] { path });
            return DoorBase.Read(env, null!, env.Winner(key)!.Value);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void Door_reads_cleaned_texts_destinations_and_flags_from_the_record()
    {
        var door = ReadDoor(DoorBase.RecordSignature, (file, key) =>
        {
            file.SetSubrecordBytes(key, "FNAM", new[] { DoorSwingPlan.SlidingFlag });
            file.SetSubrecordBytes(key, "ONAM", "  Pull\0"u8);
            file.SetSubrecordBytes(key, "CNAM", "Push\0"u8);
            file.SetSubrecordBytes(key, "TNAM", BitConverter.GetBytes(0x900u));
            file.SetSubrecordBytes(key, "TNAM", BitConverter.GetBytes(0x901u), 1);
        });

        Assert.NotNull(door);
        Assert.Equal("Pull", door.OpenText);
        Assert.Equal("Push", door.CloseText);
        Assert.Equal(new[] { "000900:" + DoorPlugin, "000901:" + DoorPlugin }, door.RandomDestinations);
        Assert.Equal(DoorSwingPlan.SlidingFlag, door.Flags);
    }

    [Fact]
    public void Door_missing_fields_read_as_null_empty_and_zero()
    {
        var door = ReadDoor(DoorBase.RecordSignature, (_, _) => { });

        Assert.NotNull(door);
        Assert.Null(door.OpenText);
        Assert.Null(door.CloseText);
        Assert.Empty(door.RandomDestinations);
        Assert.Equal(0, door.Flags);
    }

    [Fact]
    public void Door_wrong_signature_and_undecodable_record_read_as_null()
    {
        Assert.Null(ReadDoor("ACTI", (_, _) => { }));
        Assert.Null(ReadDoor(DoorBase.RecordSignature, (file, key) => file.SetSubrecordBytes(key, "TNAM", new byte[] { 1, 2 })));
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

        Assert.Null(ActivationTexts.Read(reader, string.Empty));
        Assert.Null(ActivationTexts.Read(null!, ActivatorKey));
    }
}
}
