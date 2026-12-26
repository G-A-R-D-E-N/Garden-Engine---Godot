using OpenCommonwealth.Launcher;
using Xunit;

namespace OpenCommonwealth.Launcher.Tests;

public sealed class CSharpBuildFreshnessTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"garden-csharp-fresh-{Guid.NewGuid():N}");
    private readonly DateTime _built = new(2026, 12, 19, 6, 50, 0, DateTimeKind.Utc);

    public CSharpBuildFreshnessTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".godot", "mono", "temp", "bin", "Debug"));
        Directory.CreateDirectory(Path.Combine(_root, "OpenCw.Core"));
        File.WriteAllText(Path.Combine(_root, "project.godot"), "");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    private void Write(string relative, DateTime utc)
    {
        string path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        File.SetLastWriteTimeUtc(path, utc);
    }

    [Fact]
    public void StaleOnlyWhenASourceIsNewerThanTheBuiltAssembly()
    {
        Assert.True(CSharpBuildFreshness.IsStale(_root));

        Write(Path.Combine(".godot", "mono", "temp", "bin", "Debug", "OpenCommonwealth.dll"), _built);
        Write(Path.Combine("OpenCw.Core", "Old.cs"), _built.AddHours(-1));
        Write(Path.Combine("native", "Gen.cs"), _built.AddHours(1));
        Write(Path.Combine("tools", "Probe.cs"), _built.AddHours(1));
        Write(Path.Combine("OpenCw.Core", "obj", "Gen.cs"), _built.AddHours(1));
        Assert.True(CSharpBuildFreshness.IsStale(_root));
        CSharpBuildFreshness.RecordBuilt(_root);
        Assert.False(CSharpBuildFreshness.IsStale(_root));

        Write(Path.Combine("OpenCw.Core", "New.cs"), _built.AddHours(1));
        Assert.True(CSharpBuildFreshness.IsStale(_root));
    }

    [Fact]
    public void HasRadiclePropsLooksInTheProjectNativeBin()
    {
        Assert.False(CSharpBuildFreshness.HasRadicleProps(_root));
        Write(Path.Combine("native", "radicle", "bin", "Radicle.props"), _built);
        Assert.False(CSharpBuildFreshness.HasRadicleProps(_root));
        Write(Path.Combine("native", "radicle", "bin", OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so"), _built);
        Assert.True(CSharpBuildFreshness.HasRadicleProps(_root));
    }

    [Fact]
    public void DeletingOrAddingAnOlderSourceIsStale()
    {
        Write(Path.Combine(".godot", "mono", "temp", "bin", "Debug", "OpenCommonwealth.dll"), _built);
        Write(Path.Combine("OpenCw.Core", "Keep.cs"), _built.AddHours(-1));
        Write(Path.Combine("OpenCw.Core", "Gone.cs"), _built.AddHours(-1));
        CSharpBuildFreshness.RecordBuilt(_root);
        Assert.False(CSharpBuildFreshness.IsStale(_root));

        File.Delete(Path.Combine(_root, "OpenCw.Core", "Gone.cs"));
        Assert.True(CSharpBuildFreshness.IsStale(_root));

        CSharpBuildFreshness.RecordBuilt(_root);
        Write(Path.Combine("OpenCw.Core", "Moved.cs"), _built.AddHours(-1));
        Assert.True(CSharpBuildFreshness.IsStale(_root));
    }

    [Fact]
    public void ChangingOnlyTheCaseOfASourceNameIsStale()
    {
        Write(Path.Combine(".godot", "mono", "temp", "bin", "Debug", "OpenCommonwealth.dll"), _built);
        Write(Path.Combine("OpenCw.Core", "Foo.cs"), _built.AddHours(-1));
        CSharpBuildFreshness.RecordBuilt(_root);
        File.Move(Path.Combine(_root, "OpenCw.Core", "Foo.cs"), Path.Combine(_root, "OpenCw.Core", "foo.cs"));
        Assert.True(CSharpBuildFreshness.IsStale(_root));
    }

    [Fact]
    public void DeletingOneOfTwoCaseDistinctSourcesIsStale()
    {
        Write(Path.Combine(".godot", "mono", "temp", "bin", "Debug", "OpenCommonwealth.dll"), _built);
        Write(Path.Combine("OpenCw.Core", "Foo.cs"), _built.AddHours(-1));
        Write(Path.Combine("OpenCw.Core", "foo.cs"), _built.AddHours(-2));
        if (File.GetLastWriteTimeUtc(Path.Combine(_root, "OpenCw.Core", "Foo.cs")) != _built.AddHours(-1))
            return; // case-insensitive filesystem: two such files cannot exist
        CSharpBuildFreshness.RecordBuilt(_root);
        Assert.False(CSharpBuildFreshness.IsStale(_root));
        File.Delete(Path.Combine(_root, "OpenCw.Core", "foo.cs"));
        Assert.True(CSharpBuildFreshness.IsStale(_root));
    }

    [Fact]
    public async Task AfterRadiclePrepRebuildsOnlyWhenNeededAndRecordsOnlyOnSuccess()
    {
        int calls = 0;
        Func<string, int> ok = _ => { calls++; return 0; };
        Func<string, int> fail = _ => { calls++; return 1; };
        string manifest = Path.Combine(_root, ".godot", "mono", "temp", "bin", "Debug", "OpenCommonwealth.sources.txt");

        Assert.Equal(0, await GameCacheLaunchFlow.RebuildCSharpAfterPrepAsync(true, _root, ok));
        Assert.Equal(0, calls);
        File.Delete(manifest);

        Assert.Equal(1, await GameCacheLaunchFlow.RebuildCSharpAfterPrepAsync(false, _root, fail));
        Assert.Equal(1, calls);
        Assert.False(File.Exists(manifest));

        Assert.Equal(0, await GameCacheLaunchFlow.RebuildCSharpAfterPrepAsync(false, _root, ok));
        Assert.Equal(2, calls);
        Assert.True(File.Exists(manifest));

        Write(Path.Combine(".godot", "mono", "temp", "bin", "Debug", "OpenCommonwealth.dll"), DateTime.UtcNow);
        CSharpBuildFreshness.RecordBuilt(_root);
        Assert.Equal(0, await GameCacheLaunchFlow.RebuildCSharpAfterPrepAsync(false, _root, ok));
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("Services", "Assets", "Converter", "NifConversion.cs")]
    [InlineData("scripts", "Scenes", "Y.cs")]
    [InlineData("OpenCw.Ui", "PipBoy", "Data", "Z.cs")]
    [InlineData("OpenCw.World", "tools", "W.cs")]
    public void SourceUnderCommonFolderNamesStillCounts(params string[] parts)
    {
        Write(Path.Combine(".godot", "mono", "temp", "bin", "Debug", "OpenCommonwealth.dll"), _built);
        CSharpBuildFreshness.RecordBuilt(_root);
        Assert.False(CSharpBuildFreshness.IsStale(_root));
        Write(Path.Combine(parts), _built.AddHours(1));
        Assert.True(CSharpBuildFreshness.IsStale(_root));
    }
}
