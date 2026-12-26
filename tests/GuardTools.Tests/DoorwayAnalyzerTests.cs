using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using RadicleDoorway;
using Xunit;

namespace GuardTools.Tests;

public class DoorwayAnalyzerTests
{
    private const string Plain = "/repo/opencw/Services/Gameplay/Thing.cs";

    private const string Stubs = """
        namespace Radicle.Interop
        {
            public static class Ba2Archive { public static object Open(string path) => path; }
            public static class RadicleEnvironment { public static object Load(string path) => path; }
            public class Subrecord { public string Signature { get; set; } = ""; public byte[] Bytes { get; set; } = new byte[0]; }
            public readonly struct FormKey { public FormKey(string plugin, uint local) { } }
        }
        namespace RadicleTools
        {
            public static class Wav { public static object TryOpen(string path) => path; }
        }
        namespace Game
        {
            public static class GameLoader { public static string[] DataRoots { get; } = new string[0]; }
        }
        """;

    private static async Task<string[]> Ids(string path, string members)
    {
        string code = "using System; using System.IO; using Radicle.Interop; using Game;\nclass C {\n" + members + "\n}";
        var trees = new[] { CSharpSyntaxTree.ParseText(Stubs, path: "/repo/opencw/Stubs.cs"), CSharpSyntaxTree.ParseText(code, path: path) };
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(file => (MetadataReference)MetadataReference.CreateFromFile(file)).ToList();
        var compilation = CSharpCompilation.Create("Snippet", trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        var found = await compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new RadicleDoorwayAnalyzer())).GetAnalyzerDiagnosticsAsync();
        return found.Select(diagnostic => diagnostic.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public async Task Ba2OpenOutsideTheWrapperFires()
    {
        Assert.Equal(new[] { "GRD001" }, await Ids(Plain, "void M() { Ba2Archive.Open(\"a.ba2\"); }"));
    }

    [Fact]
    public async Task Ba2OpenInTheWrapperIsAllowed()
    {
        Assert.Empty(await Ids("/repo/opencw/Services/Assets/AssetLibrary/Ba2ExtractorService.cs", "void M() { Ba2Archive.Open(\"a.ba2\"); }"));
    }

    [Fact]
    public async Task RadicleEnvironmentLoadOutsideTheLoaderFires()
    {
        Assert.Equal(new[] { "GRD002" }, await Ids(Plain, "void M() { RadicleEnvironment.Load(\"x\"); }"));
    }

    [Fact]
    public async Task RadicleEnvironmentLoadInTheLoaderIsAllowed()
    {
        Assert.Empty(await Ids("/repo/opencw/Services/Assets/Records/GameLoader.cs", "void M() { RadicleEnvironment.Load(\"x\"); }"));
    }

    [Fact]
    public async Task NativeRadicleImportFires()
    {
        Assert.Equal(new[] { "GRD003" }, await Ids(Plain, "[System.Runtime.InteropServices.DllImport(\"radicle\")] static extern int Native();"));
        Assert.Equal(new[] { "GRD003" }, await Ids(Plain, "string Name = \"radicle.dll\";"));
    }

    [Fact]
    public async Task NativeRadicleImportInTheResolverIsAllowed()
    {
        Assert.Empty(await Ids("/repo/opencw/Services/Assets/Records/RadicleNativePath.cs", "[System.Runtime.InteropServices.DllImport(\"radicle\")] static extern int Native();"));
    }

    [Fact]
    public async Task RawReadFromTheGameDataRootsFires()
    {
        Assert.Equal(new[] { "GRD004" }, await Ids(Plain, "byte[] M() => File.ReadAllBytes(Path.Combine(GameLoader.DataRoots[0], \"x\"));"));
    }

    [Fact]
    public async Task RawReadOfAGameFileNameFires()
    {
        Assert.Equal(new[] { "GRD004" }, await Ids(Plain, "byte[] M() => File.ReadAllBytes(\"meshes/a.nif\");"));
    }

    [Fact]
    public async Task AnOpenHelperFedAPathFromTheDataRootsFires()
    {
        const string members = """
            static class Wav { public static object TryOpen(string path) => null; }
            object M()
            {
                foreach (var root in GameLoader.DataRoots)
                {
                    var candidate = Path.Combine(root, "a.wav");
                    var source = Wav.TryOpen(candidate);
                    if (source != null) return source;
                }
                return null;
            }
            """;
        Assert.Equal(new[] { "GRD004" }, await Ids(Plain, members));
    }

    [Fact]
    public async Task RawReadInAFileWithGameMagicFires()
    {
        const string members = "bool Riff(ReadOnlySpan<byte> head) => head.SequenceEqual(\"RIFF\"u8);\nFileStream Open(string path) => new FileStream(path, FileMode.Open);";
        Assert.Equal(new[] { "GRD004", "GRD005" }, await Ids(Plain, members));
    }

    [Fact]
    public async Task RawReadOfAnUnrelatedFileDoesNotFire()
    {
        Assert.Empty(await Ids(Plain, "string[] M(string settingsPath) => File.ReadAllLines(settingsPath);"));
    }

    [Fact]
    public async Task HandWrittenMagicFires()
    {
        Assert.Equal(new[] { "GRD005" }, await Ids(Plain, "bool M(string tag) => tag == \"BTDX\";"));
        Assert.Equal(new[] { "GRD005" }, await Ids(Plain, "bool M(uint tag) => tag == 0x46464952;"));
    }

    [Fact]
    public async Task MagicInsideRadicleInteropIsAllowed()
    {
        Assert.Empty(await Ids("/repo/Radicle/bindings/csharp/Radicle.Interop/Header.cs", "bool M(string tag) => tag == \"BTDX\";"));
        Assert.Empty(await Ids(Plain, "bool M(string tag) => tag == \"hello\";"));
    }

    [Fact]
    public async Task SubrecordBytesDecodedByHandFire()
    {
        Assert.Equal(new[] { "GRD006" }, await Ids(Plain, "uint M(Subrecord sub) => BitConverter.ToUInt32(sub.Bytes);"));
        Assert.Equal(new[] { "GRD006" }, await Ids(Plain,
            "uint M(Subrecord sub) { var bytes = sub.Bytes; return System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes); }"));
    }

    [Fact]
    public async Task SubrecordBytesReadAsTextDoNotFire()
    {
        Assert.Empty(await Ids(Plain, "string M(Subrecord sub) => System.Text.Encoding.UTF8.GetString(sub.Bytes);"));
    }

    [Fact]
    public async Task HardCodedFormIdsFire()
    {
        Assert.Equal(new[] { "GRD007" }, await Ids(Plain, "FormKey M() => new FormKey(\"Fallout4.esm\", 0x14);"));
        Assert.Equal(new[] { "GRD007" }, await Ids(Plain, "class Rec { public uint FormId; }\nbool M(Rec rec) => rec.FormId == 0x14;"));
        Assert.Equal(new[] { "GRD007" }, await Ids(Plain, "string Key = \"000014:Fallout4.esm\";"));
    }

    [Fact]
    public async Task FormKeysBuiltFromRecordValuesDoNotFire()
    {
        Assert.Empty(await Ids(Plain, "FormKey M(string plugin, uint local) => new FormKey(plugin, local);"));
    }

    [Fact]
    public async Task SubrecordSignatureComparedByHandFires()
    {
        Assert.Equal(new[] { "GRD008" }, await Ids(Plain, "bool M(Subrecord sub) => sub.Signature == \"CTDA\";"));
    }

    [Fact]
    public async Task SubrecordSignatureComparedWithAVariableDoesNotFire()
    {
        Assert.Empty(await Ids(Plain, "bool M(Subrecord sub, string wanted) => sub.Signature == wanted;"));
    }

    [Fact]
    public async Task ThreeByteSwfMagicFires()
    {
        Assert.Equal(new[] { "GRD005" }, await Ids(Plain, "static readonly byte[] Swf = { 70, 87, 83 };"));
    }

    [Fact]
    public async Task ARawReadWithNamedArgumentsOutOfOrderStillFires()
    {
        Assert.Equal(new[] { "GRD004" }, await Ids(Plain, "object M() => File.ReadAllBytesAsync(cancellationToken: default, path: \"meshes/a.nif\");"));
    }

    [Fact]
    public async Task SubrecordBytesBoundByARecursivePatternFire()
    {
        Assert.Equal(new[] { "GRD006" }, await Ids(Plain, "uint M(Subrecord sub) => sub is { Bytes: { Length: 4 } data } ? BitConverter.ToUInt32(data) : 0;"));
    }

    [Fact]
    public async Task SignatureInAPropertyPatternFires()
    {
        Assert.Equal(new[] { "GRD008" }, await Ids(Plain, "bool M(Subrecord sub) => sub is { Signature: \"CTDA\" };"));
    }

    [Fact]
    public async Task SignatureInASwitchExpressionArmFires()
    {
        Assert.Equal(new[] { "GRD008" }, await Ids(Plain, "int M(Subrecord sub) => sub.Signature switch { \"CTDA\" => 1, _ => 0 };"));
    }

    [Fact]
    public async Task SignatureInACombinedPatternFires()
    {
        Assert.Equal(new[] { "GRD008" }, await Ids(Plain, "bool M(Subrecord sub) => sub.Signature is \"CTDA\" or \"CTDT\";"));
    }

    [Fact]
    public async Task AGameFileNameKeptInALocalStillFires()
    {
        Assert.Equal(new[] { "GRD004" }, await Ids(Plain, "byte[] M() { var file = \"meshes/a.nif\"; return File.ReadAllBytes(file); }"));
    }

    [Fact]
    public async Task SubrecordLengthMetadataDoesNotFire()
    {
        Assert.Empty(await Ids(Plain, "uint M(Subrecord sub, byte[] other) => BitConverter.ToUInt32(other, sub.Bytes.Length);"));
        Assert.Empty(await Ids(Plain, "uint M(Subrecord sub, byte[] other) { int count = sub.Bytes.Length; return BitConverter.ToUInt32(other, count); }"));
    }

    [Fact]
    public async Task SubrecordBytesBoundByAPatternOnTheValueFire()
    {
        Assert.Equal(new[] { "GRD006" }, await Ids(Plain, "uint M(Subrecord sub) => sub.Bytes is byte[] data ? BitConverter.ToUInt32(data) : 0;"));
        Assert.Equal(new[] { "GRD006" }, await Ids(Plain, "uint M(Subrecord sub) => sub.Bytes switch { { Length: >= 4 } data => BitConverter.ToUInt32(data), _ => 0u };"));
    }

    [Fact]
    public async Task OwnFormatFileNamesAreNoLongerExempt()
    {
        Assert.Equal(new[] { "GRD004" }, await Ids("/repo/opencw/OpenCw.World/Hlod/HlodCache.cs", "byte[] ReadNifCache(string file) => File.ReadAllBytes(file);"));
    }
    [Fact]
    public async Task FormIdPatternsFireLikeEquality()
    {
        const string rec = "class Rec { public uint FormId { get; set; } }\n";
        Assert.Equal(new[] { "GRD007" }, await Ids(Plain, rec + "bool M(Rec r) => r.FormId is 0x14 or 0x15;"));
        Assert.Equal(new[] { "GRD007" }, await Ids(Plain, rec + "int M(Rec r) => r.FormId switch { 0x14 => 1, _ => 0 };"));
        Assert.Equal(new[] { "GRD007" }, await Ids(Plain, rec + "bool M(Rec r) => r is { FormId: 0x14 };"));
        Assert.Equal(new[] { "GRD007" }, await Ids(Plain, rec + "int M(Rec r) { switch (r.FormId) { case 0x14: return 1; default: return 0; } }"));
        Assert.Empty(await Ids(Plain, rec + "bool M(Rec r) => r.FormId is 0;"));
    }

    [Fact]
    public async Task CompoundAssignmentCarriesAGameRoot()
    {
        Assert.Equal(new[] { "GRD004" }, await Ids(Plain, "byte[] M() { string p = \"\"; p += GameLoader.DataRoots[0]; return File.ReadAllBytes(p); }"));
    }

    [Fact]
    public async Task WriteOnlyOpensDoNotFire()
    {
        Assert.Empty(await Ids(Plain, "void WriteDds(string path) { using var s = new FileStream(path, FileMode.Create, FileAccess.Write); }"));
        Assert.Empty(await Ids(Plain, "void WriteDds(string path) { using var s = File.Open(path, FileMode.Create, FileAccess.Write); }"));
        Assert.Equal(new[] { "GRD004" }, await Ids(Plain, "void ReadDds(string path) { using var s = new FileStream(path, FileMode.Open, FileAccess.Read); }"));
    }

    [Fact]
    public async Task AByteArrayMagicMarksTheFileAsAFormatReader()
    {
        Assert.Equal(new[] { "GRD004", "GRD005" }, await Ids(Plain, "static readonly byte[] Header = { 82, 73, 70, 70 };\nbyte[] M(string path) => File.ReadAllBytes(path);"));
    }

    [Fact]
    public async Task OnlyTheSourceBufferCountsForSubrecordDecoding()
    {
        Assert.Empty(await Ids(Plain, "uint M(Subrecord sub, byte[] other) => BitConverter.ToUInt32(other, sub.Bytes.GetLength(0));"));
        Assert.Empty(await Ids(Plain, "MemoryStream M(Subrecord sub) => new MemoryStream(sub.Bytes.GetLength(0));"));
        Assert.Equal(new[] { "GRD006" }, await Ids(Plain, "uint M(Subrecord sub) => BitConverter.ToUInt32(sub.Bytes, 0);"));
    }

    [Fact]
    public async Task CastByteArrayMagicFires()
    {
        Assert.Equal(new[] { "GRD005" }, await Ids(Plain, "static readonly byte[] Header = { (byte)82, ((byte)73), (byte)'F', (byte)70 };"));
        Assert.Equal(new[] { "GRD004", "GRD005" }, await Ids(Plain, "static readonly byte[] Header = { (byte)82, (byte)73, (byte)70, (byte)70 };\nbyte[] M(string path) => File.ReadAllBytes(path);"));
    }

    [Fact]
    public async Task TupleAssignmentCarriesProvenanceToItsOwnTarget()
    {
        Assert.Equal(new[] { "GRD004" }, await Ids(Plain, "byte[] M() { string p = \"\"; (p, _) = (GameLoader.DataRoots[0], 0); return File.ReadAllBytes(p); }"));
        Assert.Equal(new[] { "GRD004" }, await Ids(Plain, "byte[] M() { var (p, n) = (GameLoader.DataRoots[0], 0); return File.ReadAllBytes(p); }"));
        Assert.Empty(await Ids(Plain, "byte[] M(string other) { string p = \"\"; string q = \"\"; (p, q) = (other, GameLoader.DataRoots[0]); return File.ReadAllBytes(p); }"));
        Assert.Equal(new[] { "GRD006" }, await Ids(Plain, "uint M(Subrecord sub) { byte[] b; int n; (b, n) = (sub.Bytes, 0); return BitConverter.ToUInt32(b); }"));
    }

    [Fact]
    public async Task ReadLinesAsyncFromTheGameDataRootsFires()
    {
        Assert.Equal(new[] { "GRD004" }, await Ids(Plain, "object M() => File.ReadLinesAsync(Path.Combine(GameLoader.DataRoots[0], \"x\"));"));
    }

    [Fact]
    public async Task AnOpenHelperFedAGameFileNameFires()
    {
        const string helper = "static class Wav { public static object TryOpen(string path) => null; }\n";
        Assert.Equal(new[] { "GRD004" }, await Ids(Plain, helper + "object M() => Wav.TryOpen(\"a.wav\");"));
        Assert.Empty(await Ids(Plain, helper + "object M() => Wav.TryOpen(\"settings.json\");"));
        Assert.Equal(new[] { "GRD004" }, await Ids(Plain, "object M() => RadicleTools.Wav.TryOpen(\"a.wav\");"));
    }

    [Fact]
    public async Task WideCheckedAndUserCastMagicBytes()
    {
        Assert.Equal(new[] { "GRD005" }, await Ids(Plain, "static readonly byte[] Header = { (byte)82u, (byte)73L, checked((byte)70), unchecked((byte)70) };"));
        const string odd = "struct Odd { public static explicit operator Odd(int v) => default; public static implicit operator byte(Odd o) => 0; }\n";
        Assert.Empty(await Ids(Plain, odd + "static readonly byte[] Header = { (Odd)82, (Odd)73, (Odd)70, (Odd)70 };"));
    }

    [Fact]
    public async Task ImplicitAndOptionsWriteOnlyOpensDoNotFire()
    {
        Assert.Empty(await Ids(Plain, "void WriteDds(string path) { using var s = new FileStream(path, FileMode.Append); }"));
        Assert.Empty(await Ids(Plain, "void WriteDds(string path) { using var s = File.Open(path, FileMode.Append); }"));
        Assert.Empty(await Ids(Plain, "void WriteDds(string path) { using var s = new FileStream(path, new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write }); }"));
        Assert.Empty(await Ids(Plain, "void WriteDds(string path) { using var s = File.Open(path, new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write }); }"));
        Assert.Equal(new[] { "GRD004" }, await Ids(Plain, "void ReadDds(string path) { using var s = new FileStream(path, FileMode.Open); }"));
        Assert.Equal(new[] { "GRD004" }, await Ids(Plain, "void ReadDds(string path) { using var s = new FileStream(path, new FileStreamOptions { Access = FileAccess.Read }); }"));
    }
}
