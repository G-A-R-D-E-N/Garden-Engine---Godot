namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Xunit;

public sealed class RadicleDoorwayReferenceTests
{
    private const string Refr = "000001:Test.esp";

    private const string Base = "000002:Test.esp";

    private static FakeRecordReader Records()
    {
        var reader = new FakeRecordReader();
        reader.Add(Refr, "REFR", name: "Placed");
        var baseRecord = reader.Add(Base, "NPC_", name: "Settler One");
        baseRecord.Scripts.AddRange(["WorkshopNPCScript", "CompanionActorScript"]);
        baseRecord.Scalars["REFR\\Base"] = Base;
        reader.Records[Refr].Links["NAME"] = [Base];
        return reader;
    }

    [Fact]
    public void Reference_names_read_the_base_display_name_through_the_reader()
    {
        var names = new RadicleReferenceNames(Records());
        Assert.Equal("Settler One", names.Name(Refr));
    }

    [Fact]
    public void Reference_names_return_null_for_missing_and_empty_names()
    {
        var reader = Records();
        reader.Add("000003:Test.esp", "REFR", name: "Placed");
        Assert.Null(new RadicleReferenceNames(reader).Name("000003:Test.esp"));
        reader.Add(Base, "NPC_", name: "");
        Assert.Null(new RadicleReferenceNames(reader).Name(Refr));
        Assert.Null(new RadicleReferenceNames(reader).Name("000009:Test.esp"));
    }

    [Fact]
    public void Base_scripts_read_through_the_reader_and_form_key_overload()
    {
        var reader = Records();
        Assert.Equal(new[] { "WorkshopNPCScript", "CompanionActorScript" }, RadicleBaseScripts.Names(reader, Base));
        Assert.Equal(new[] { "WorkshopNPCScript", "CompanionActorScript" }, RadicleBaseScripts.Names(reader, FakeRecordReader.Key(Base)));
        Assert.Empty(RadicleBaseScripts.Names(reader, "000009:Test.esp"));
    }

    [Fact]
    public void Doorway_readers_reject_a_null_reader()
    {
        Assert.Throws<ArgumentNullException>(() => new RadicleReferenceNames((IRecordReader)null!));
        Assert.Throws<ArgumentNullException>(() => RadicleBaseScripts.Names((IRecordReader)null!, Base));
    }

    [Fact]
    public void Reference_names_from_a_source_are_read_through_the_doorway_reader()
    {
        var source = new ThrowingSource();
        var names = new RadicleReferenceNames(source);
        Assert.Equal(0, source.Reads);
        Assert.Null(names.Name("not a key"));
        Assert.Equal(0, source.Reads);
        Assert.Null(names.Name(Refr));
        Assert.Equal(1, source.Reads);
    }

    private sealed class ThrowingSource : IRecordSource
    {
        public int Reads { get; private set; }

        public RadicleEnvironment Environment
        {
            get
            {
                Reads++;
                throw new InvalidOperationException("the environment is unavailable");
            }
        }

        public StringTables Strings => throw new InvalidOperationException("the strings are unavailable");
    }
}
}
