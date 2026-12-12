using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class ConverterRecordReadsTests
{
    private const string Stat = "000100:Test.esm";
    private const string Door = "000200:Test.esm";
    private const string Missing = "000300:Test.esm";

    private static FakeRecordReader Reader()
    {
        var reader = new FakeRecordReader();
        reader.Add(Stat, "STAT", "Rock01");
        reader.Add(Door, "DOOR", "VaultDoor01");
        return reader;
    }

    [Fact]
    public void ModelPathPrefersTheRecordScalarAndSkipsTheNativeDecode()
    {
        var reader = Reader();
        reader.Records[Stat].Scalars["STAT\\Model"] = @"meshes\rock01.nif";
        var nativeCalled = false;

        var model = ConverterRecordReads.ModelPath(reader, Stat, () =>
        {
            nativeCalled = true;
            return @"meshes\other.nif";
        });

        Assert.Equal(@"meshes\rock01.nif", model);
        Assert.False(nativeCalled);
    }

    [Fact]
    public void ModelPathFallsBackToTheNativeDecodeWithoutAScalar()
    {
        var reader = Reader();

        Assert.Equal(@"meshes\door.nif", ConverterRecordReads.ModelPath(reader, Door, () => @"meshes\door.nif"));
        Assert.Equal(@"meshes\fallback.nif", ConverterRecordReads.ModelPath(reader, Missing, () => @"meshes\fallback.nif"));
        Assert.Null(ConverterRecordReads.ModelPath(reader, Missing, () => null));
    }

    [Fact]
    public void SignatureOrPrefersTheReaderAndKeepsTheNativeSignatureAsFallback()
    {
        var reader = Reader();

        Assert.Equal("STAT", ConverterRecordReads.SignatureOr(reader, Stat, () => "XXXX"));
        Assert.Equal("DOOR", ConverterRecordReads.SignatureOr(reader, Missing, () => "DOOR"));
    }

    [Fact]
    public void StaticLodMeshesAreAddedOnlyForStatics()
    {
        var reader = Reader();
        var statSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var doorSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lodCalls = 0;
        IEnumerable<string> Lod(string id)
        {
            lodCalls++;
            return new[] { @"lod\rock01_lod.nif", " ", @"lod\rock02_lod.nif" };
        }

        ConverterRecordReads.AddStaticLodMeshes(reader, Stat, statSet, Lod);
        ConverterRecordReads.AddStaticLodMeshes(reader, Door, doorSet, Lod);
        ConverterRecordReads.AddStaticLodMeshes(reader, Missing, doorSet, Lod);

        Assert.Equal(new[] { @"lod\rock01_lod.nif", @"lod\rock02_lod.nif" }, statSet.OrderBy(p => p));
        Assert.Empty(doorSet);
        Assert.Equal(1, lodCalls);
    }
}
