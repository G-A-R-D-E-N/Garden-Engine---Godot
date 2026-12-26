using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace OpenCommonwealth.Launcher.Tests;

public sealed class RadicleRuntimeCheckTests : IDisposable
{
    private readonly string? _nativeOverride = Environment.GetEnvironmentVariable("RADICLE_NATIVE_PATH");

    public RadicleRuntimeCheckTests() => Environment.SetEnvironmentVariable("RADICLE_NATIVE_PATH", null);

    public void Dispose() => Environment.SetEnvironmentVariable("RADICLE_NATIVE_PATH", _nativeOverride);

    [Fact]
    public void Evaluate_MatchingMajorAndNewerOrEqualMinor_ReturnsOk()
    {
        var result = RadicleRuntimeCheck.Evaluate(
            new RadicleAbiVersion(7, 694),
            new RadicleAbiVersion(7, 689),
            new RadicleAbiVersion(7, 689));

        Assert.Equal(RadicleAbiStatus.Ok, result.Status);
        Assert.Contains("7.694", result.Message);
        Assert.Contains("7.689", result.Message);
    }

    [Fact]
    public void Evaluate_OlderDllMinor_ReturnsCanAutoRebuild_WhenSourceHeaderIsCompatible()
    {
        var result = RadicleRuntimeCheck.Evaluate(
            new RadicleAbiVersion(7, 694),
            new RadicleAbiVersion(7, 695),
            new RadicleAbiVersion(7, 689));

        Assert.Equal(RadicleAbiStatus.CanAutoRebuild, result.Status);
        Assert.Contains("7.694", result.Message);
        Assert.Contains("7.695", result.Message);
        Assert.Contains("7.689", result.Message);
    }

    [Fact]
    public void Evaluate_OlderDllMinor_ReturnsNeedsRadicleRebuild_WhenSourceHeaderAlsoRequiresNewerDll()
    {
        var result = RadicleRuntimeCheck.Evaluate(
            new RadicleAbiVersion(7, 694),
            new RadicleAbiVersion(7, 695),
            new RadicleAbiVersion(7, 695));

        Assert.Equal(RadicleAbiStatus.NeedsRadicleRebuild, result.Status);
        Assert.Contains("7.694", result.Message);
        Assert.Contains("7.695", result.Message);
    }

    [Fact]
    public void Evaluate_MajorMismatch_ReturnsNeedsRadicleRebuild()
    {
        var result = RadicleRuntimeCheck.Evaluate(
            new RadicleAbiVersion(6, 695),
            new RadicleAbiVersion(7, 695),
            new RadicleAbiVersion(7, 695));

        Assert.Equal(RadicleAbiStatus.NeedsRadicleRebuild, result.Status);
        Assert.Contains("6.695", result.Message);
        Assert.Contains("7.695", result.Message);
    }

    [Fact]
    public void Check_MissingRadicleDll_ReturnsNeedsRadicleRebuild()
    {
        using var t = new TempDir();
        string binDir = Path.Combine(t.Path, "native", "radicle", "bin");
        Directory.CreateDirectory(binDir);
        File.WriteAllText(Path.Combine(binDir, "Radicle.props"), "<Project><PropertyGroup><RadicleSourceDir>src</RadicleSourceDir></PropertyGroup></Project>");

        var result = RadicleRuntimeCheck.Check(t.Path);

        Assert.Equal(RadicleAbiStatus.NeedsRadicleRebuild, result.Status);
        Assert.Contains("missing", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Check_MissingRadicleProps_ReturnsNeedsRadicleRebuild()
    {
        using var t = new TempDir();

        var result = RadicleRuntimeCheck.Check(t.Path);

        Assert.Equal(RadicleAbiStatus.NeedsRadicleRebuild, result.Status);
        Assert.Contains("Radicle.props", result.Message);
    }

    [Fact]
    public void TryParseHeaderAbi_ParsesMajorAndMinorWithOrWithoutUnsignedSuffix()
    {
        const string header = """
            #define RADICLE_ABI_MAJOR 7u
            #define RADICLE_ABI_MINOR 689
            #define RADICLE_ABI_VERSION (RADICLE_ABI_MAJOR * 100000u + RADICLE_ABI_MINOR)
            """;

        Assert.True(RadicleRuntimeCheck.TryParseHeaderAbi(header, out var abi));
        Assert.Equal(new RadicleAbiVersion(7, 689), abi);
        Assert.Equal(700689u, abi.Packed);
    }

    [Fact]
    public void Check_EndToEnd_ReadsInteropDllWithoutLockingAndDetectsOkAndMismatch()
    {
        using var t = new TempDir();
        SetupRadicleTree(t.Path, dllAbi: 700694u, interopMajor: 7u, interopMinor: 689u, headerMajor: 7u, headerMinor: 689u, out string interopDllPath, out string headerPath);

        var okResult = RadicleRuntimeCheck.Check(t.Path);
        Assert.Equal(RadicleAbiStatus.Ok, okResult.Status);
        Assert.Equal(new RadicleAbiVersion(7, 694), okResult.LibraryAbi);
        Assert.Equal(new RadicleAbiVersion(7, 689), okResult.InteropAbi);

        // Overwrite Radicle.Interop.dll immediately to prove PEReader did not lock the file.
        CompileInteropStubDll(interopDllPath, major: 7u, minor: 695u);

        var autoRebuild = RadicleRuntimeCheck.Check(t.Path);
        Assert.Equal(RadicleAbiStatus.CanAutoRebuild, autoRebuild.Status);
        Assert.Contains("7.694", autoRebuild.Message);
        Assert.Contains("7.695", autoRebuild.Message);

        // Update c_api.h to 7.695 so rebuilding interop alone cannot satisfy the older 7.694 DLL.
        WriteHeader(headerPath, major: 7u, minor: 695u);

        var needsRadicle = RadicleRuntimeCheck.Check(t.Path);
        Assert.Equal(RadicleAbiStatus.NeedsRadicleRebuild, needsRadicle.Status);
        Assert.Contains("7.694", needsRadicle.Message);
        Assert.Contains("7.695", needsRadicle.Message);
    }

    [Fact]
    public void Check_FallsBackToRadiclePin_WhenInteropDllNotBuiltYet()
    {
        using var t = new TempDir();
        string binDir = Path.Combine(t.Path, "native", "radicle", "bin");
        Directory.CreateDirectory(binDir);
        string srcDir = Path.Combine(t.Path, "native", "radicle", "src");
        string headerPath = Path.Combine(srcDir, "Radicle", "include", "fo4", "c_api.h");
        WriteHeader(headerPath, major: 7u, minor: 689u);
        File.WriteAllText(
            Path.Combine(binDir, "Radicle.props"),
            $"<Project><PropertyGroup><RadicleSourceDir>{srcDir}</RadicleSourceDir></PropertyGroup></Project>");

        string libPath = Path.Combine(binDir, OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so");
        Assert.True(RadicleStubCompiler.TryCompile(libPath, 700694u),
            "This test requires a working cl, clang, or gcc to compile a Radicle ABI stub.");

        string pinDir = Path.Combine(t.Path, "OpenCw.Papyrus");
        Directory.CreateDirectory(pinDir);
        File.WriteAllText(Path.Combine(pinDir, "RadiclePin.cs"), "public const int AbiVersion = 700689;");

        var result = RadicleRuntimeCheck.Check(t.Path);
        Assert.Equal(RadicleAbiStatus.Ok, result.Status);
        Assert.Equal(new RadicleAbiVersion(7, 694), result.LibraryAbi);
        Assert.Equal(new RadicleAbiVersion(7, 689), result.InteropAbi);
    }

    [Fact]
    public void Check_DetectsStaleStagedRuntimeLibraryBesideInteropDll()
    {
        using var t = new TempDir();
        SetupRadicleTree(t.Path, dllAbi: 700694u, interopMajor: 7u, interopMinor: 694u, headerMajor: 7u, headerMinor: 694u, out string interopDllPath, out _);

        string libName = OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so";
        string stagedLibPath = Path.Combine(Path.GetDirectoryName(interopDllPath)!, libName);
        Assert.True(RadicleStubCompiler.TryCompile(stagedLibPath, 700689u),
            "This test requires a working cl, clang, or gcc to compile a Radicle ABI stub.");

        // Project-bin native (7.694) and interop (7.694) match, but the runtime-selected staged copy is stale (7.689).
        var staleResult = RadicleRuntimeCheck.Check(t.Path);
        Assert.Equal(RadicleAbiStatus.CanAutoRebuild, staleResult.Status);
        Assert.Equal(new RadicleAbiVersion(7, 689), staleResult.LibraryAbi);
        Assert.Equal(new RadicleAbiVersion(7, 694), staleResult.InteropAbi);
        Assert.Contains("7.689", staleResult.Message);
        Assert.Contains("7.694", staleResult.Message);

        // Once the staged copy is updated to 7.694, the check passes.
        Assert.True(RadicleStubCompiler.TryCompile(stagedLibPath, 700694u));
        var refreshedResult = RadicleRuntimeCheck.Check(t.Path);
        Assert.Equal(RadicleAbiStatus.Ok, refreshedResult.Status);
        Assert.Equal(new RadicleAbiVersion(7, 694), refreshedResult.LibraryAbi);
    }

    [Fact]
    public void CheckNativeFreshness_MissingDll_ReturnsNotFresh()
    {
        using var t = new TempDir();
        var freshness = RadicleRuntimeCheck.CheckNativeFreshness(t.Path);
        Assert.False(freshness.IsFresh);
        Assert.Contains("missing", freshness.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CheckNativeFreshness_SourceNewerThanDll_ReturnsNotFresh_AndCheckNeedsRebuild()
    {
        using var t = new TempDir();
        SetupRadicleTree(t.Path, dllAbi: 700694u, interopMajor: 7u, interopMinor: 694u, headerMajor: 7u, headerMinor: 694u, out _, out _);

        string libPath = Path.Combine(t.Path, "native", "radicle", "bin", OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so");
        string cppPath = Path.Combine(t.Path, "native", "radicle", "src", "Radicle", "src", "engine.cpp");
        Directory.CreateDirectory(Path.GetDirectoryName(cppPath)!);
        File.WriteAllText(cppPath, "// updated native source\n");

        DateTime baseUtc = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(libPath, baseUtc.AddMinutes(-5));
        File.SetLastWriteTimeUtc(cppPath, baseUtc);

        var freshness = RadicleRuntimeCheck.CheckNativeFreshness(t.Path);
        Assert.False(freshness.IsFresh);
        Assert.Equal(cppPath, freshness.NewerSourcePath);

        var check = RadicleRuntimeCheck.Check(t.Path);
        Assert.Equal(RadicleAbiStatus.NeedsRadicleRebuild, check.Status);
        Assert.Contains("engine.cpp", check.Message);
    }

    [Fact]
    public void CheckNativeFreshness_CMakeListsNewerThanDll_ReturnsNotFresh()
    {
        using var t = new TempDir();
        SetupRadicleTree(t.Path, dllAbi: 700694u, interopMajor: 7u, interopMinor: 694u, headerMajor: 7u, headerMinor: 694u, out _, out _);

        string libPath = Path.Combine(t.Path, "native", "radicle", "bin", OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so");
        string cmakeListsPath = Path.Combine(t.Path, "native", "radicle", "CMakeLists.txt");
        File.WriteAllText(cmakeListsPath, "set(RADICLE_COMMIT deadbeef)\n");

        DateTime baseUtc = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(libPath, baseUtc.AddMinutes(-5));
        File.SetLastWriteTimeUtc(cmakeListsPath, baseUtc);

        var freshness = RadicleRuntimeCheck.CheckNativeFreshness(t.Path);
        Assert.False(freshness.IsFresh);
        Assert.Equal(cmakeListsPath, freshness.NewerSourcePath);
    }

    [Fact]
    public void CheckNativeFreshness_MatchingCommitStamp_ReturnsFreshEvenWhenCMakeListsNewer()
    {
        using var t = new TempDir();
        SetupRadicleTree(t.Path, dllAbi: 700694u, interopMajor: 7u, interopMinor: 694u, headerMajor: 7u, headerMinor: 694u, out _, out string headerPath);

        const string pinned = "a15900bc289fed9ee80f4e319e4dccb5843a3f56";
        string radicleDir = Path.Combine(t.Path, "native", "radicle");
        string libPath = Path.Combine(radicleDir, "bin", OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so");
        string cmakeListsPath = Path.Combine(radicleDir, "CMakeLists.txt");
        File.WriteAllText(cmakeListsPath, $"set(RADICLE_COMMIT {pinned})\n");
        RadiclePrebuiltDownloader.WriteCommitStamp(radicleDir, pinned);

        DateTime baseUtc = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(headerPath, baseUtc.AddMinutes(-10));
        File.SetLastWriteTimeUtc(libPath, baseUtc.AddMinutes(-5));
        File.SetLastWriteTimeUtc(cmakeListsPath, baseUtc);

        var freshness = RadicleRuntimeCheck.CheckNativeFreshness(t.Path);
        Assert.True(freshness.IsFresh);
    }

    [Fact]
    public void CheckNativeFreshness_MismatchedCommitStamp_WhenStampNewerOrEqualToDll_ReturnsNotFresh()
    {
        using var t = new TempDir();
        SetupRadicleTree(t.Path, dllAbi: 700694u, interopMajor: 7u, interopMinor: 694u, headerMajor: 7u, headerMinor: 694u, out _, out string headerPath);

        string radicleDir = Path.Combine(t.Path, "native", "radicle");
        string libPath = Path.Combine(radicleDir, "bin", OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so");
        string cmakeListsPath = Path.Combine(radicleDir, "CMakeLists.txt");
        File.WriteAllText(cmakeListsPath, "set(RADICLE_COMMIT b26011cd390afe0ff91f5f420f5eddc6954b4a67)\n");
        RadiclePrebuiltDownloader.WriteCommitStamp(radicleDir, "a15900bc289fed9ee80f4e319e4dccb5843a3f56");

        DateTime baseUtc = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(headerPath, baseUtc.AddMinutes(-10));
        File.SetLastWriteTimeUtc(cmakeListsPath, baseUtc.AddMinutes(-10));
        File.SetLastWriteTimeUtc(libPath, baseUtc.AddMinutes(-5));

        var freshness = RadicleRuntimeCheck.CheckNativeFreshness(t.Path);
        Assert.False(freshness.IsFresh);
        Assert.Contains("commit stamp", freshness.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CheckNativeFreshness_MismatchedCommitStamp_WhenDllNewerThanStamp_ReturnsFresh()
    {
        using var t = new TempDir();
        SetupRadicleTree(t.Path, dllAbi: 700694u, interopMajor: 7u, interopMinor: 694u, headerMajor: 7u, headerMinor: 694u, out _, out string headerPath);

        string radicleDir = Path.Combine(t.Path, "native", "radicle");
        string libPath = Path.Combine(radicleDir, "bin", OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so");
        string cmakeListsPath = Path.Combine(radicleDir, "CMakeLists.txt");
        File.WriteAllText(cmakeListsPath, "set(RADICLE_COMMIT b26011cd390afe0ff91f5f420f5eddc6954b4a67)\n");
        RadiclePrebuiltDownloader.WriteCommitStamp(radicleDir, "a15900bc289fed9ee80f4e319e4dccb5843a3f56");

        DateTime baseUtc = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(headerPath, baseUtc.AddMinutes(-10));
        File.SetLastWriteTimeUtc(cmakeListsPath, baseUtc.AddMinutes(-10));
        File.SetLastWriteTimeUtc(libPath, baseUtc.AddMinutes(1));

        var freshness = RadicleRuntimeCheck.CheckNativeFreshness(t.Path);
        Assert.True(freshness.IsFresh);
    }

    [Fact]
    public void CheckNativeFreshness_MatchingSrcGitHeadWithoutStamp_ReturnsFreshEvenWhenCMakeListsNewer()
    {
        using var t = new TempDir();
        SetupRadicleTree(t.Path, dllAbi: 700694u, interopMajor: 7u, interopMinor: 694u, headerMajor: 7u, headerMinor: 694u, out _, out string headerPath);

        string radicleDir = Path.Combine(t.Path, "native", "radicle");
        string srcDir = Path.Combine(radicleDir, "src");
        string libPath = Path.Combine(radicleDir, "bin", OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so");
        string cmakeListsPath = Path.Combine(radicleDir, "CMakeLists.txt");

        LibGit2Sharp.Repository.Init(srcDir);
        string headSha;
        using (var repo = new LibGit2Sharp.Repository(srcDir))
        {
            string readme = Path.Combine(srcDir, "README.md");
            File.WriteAllText(readme, "radicle\n");
            LibGit2Sharp.Commands.Stage(repo, "README.md");
            var sig = new LibGit2Sharp.Signature("Test", "test@example.com", DateTimeOffset.UtcNow);
            headSha = repo.Commit("init", sig, sig, new LibGit2Sharp.CommitOptions()).Sha;
        }

        File.WriteAllText(cmakeListsPath, $"set(RADICLE_COMMIT {headSha})\n");

        DateTime baseUtc = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(headerPath, baseUtc.AddMinutes(-10));
        File.SetLastWriteTimeUtc(libPath, baseUtc.AddMinutes(-5));
        File.SetLastWriteTimeUtc(cmakeListsPath, baseUtc);

        var freshness = RadicleRuntimeCheck.CheckNativeFreshness(t.Path);
        Assert.True(freshness.IsFresh);
    }

    [Fact]
    public void CheckNativeFreshness_DllNewerThanAllSources_ReturnsFresh()
    {
        using var t = new TempDir();
        SetupRadicleTree(t.Path, dllAbi: 700694u, interopMajor: 7u, interopMinor: 694u, headerMajor: 7u, headerMinor: 694u, out _, out string headerPath);

        string libPath = Path.Combine(t.Path, "native", "radicle", "bin", OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so");
        string cppPath = Path.Combine(t.Path, "native", "radicle", "src", "Radicle", "src", "engine.cpp");
        Directory.CreateDirectory(Path.GetDirectoryName(cppPath)!);
        File.WriteAllText(cppPath, "// older native source\n");

        DateTime baseUtc = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(headerPath, baseUtc.AddMinutes(-10));
        File.SetLastWriteTimeUtc(cppPath, baseUtc.AddMinutes(-10));
        File.SetLastWriteTimeUtc(libPath, baseUtc);

        var freshness = RadicleRuntimeCheck.CheckNativeFreshness(t.Path);
        Assert.True(freshness.IsFresh);

        var check = RadicleRuntimeCheck.Check(t.Path);
        Assert.Equal(RadicleAbiStatus.Ok, check.Status);
    }

    [Fact]
    public void Check_StagedRuntimeDllOlderThanProjectBinDll_ReturnsCanAutoRebuild()
    {
        using var t = new TempDir();
        SetupRadicleTree(t.Path, dllAbi: 700694u, interopMajor: 7u, interopMinor: 694u, headerMajor: 7u, headerMinor: 694u, out string interopDllPath, out string headerPath);

        string libName = OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so";
        string projectBinPath = Path.Combine(t.Path, "native", "radicle", "bin", libName);
        string stagedLibPath = Path.Combine(Path.GetDirectoryName(interopDllPath)!, libName);
        Assert.True(RadicleStubCompiler.TryCompile(stagedLibPath, 700694u));

        DateTime baseUtc = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(headerPath, baseUtc.AddMinutes(-10));
        File.SetLastWriteTimeUtc(stagedLibPath, baseUtc.AddMinutes(-5));
        File.SetLastWriteTimeUtc(projectBinPath, baseUtc);

        var result = RadicleRuntimeCheck.Check(t.Path);
        Assert.Equal(RadicleAbiStatus.CanAutoRebuild, result.Status);
        Assert.Contains("older than", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static void SetupRadicleTree(
        string projectDir,
        uint dllAbi,
        uint interopMajor,
        uint interopMinor,
        uint headerMajor,
        uint headerMinor,
        out string interopDllPath,
        out string headerPath)
    {
        string binDir = Path.Combine(projectDir, "native", "radicle", "bin");
        Directory.CreateDirectory(binDir);
        string srcDir = Path.Combine(projectDir, "native", "radicle", "src");
        headerPath = Path.Combine(srcDir, "Radicle", "include", "fo4", "c_api.h");
        WriteHeader(headerPath, headerMajor, headerMinor);
        File.WriteAllText(
            Path.Combine(binDir, "Radicle.props"),
            $"<Project><PropertyGroup><RadicleSourceDir>{srcDir}</RadicleSourceDir></PropertyGroup></Project>");

        string libPath = Path.Combine(binDir, OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so");
        Assert.True(RadicleStubCompiler.TryCompile(libPath, dllAbi),
            "This test requires a working cl, clang, or gcc to compile a Radicle ABI stub.");

        interopDllPath = Path.Combine(projectDir, ".godot", "mono", "temp", "bin", "Debug", "Radicle.Interop.dll");
        CompileInteropStubDll(interopDllPath, interopMajor, interopMinor);
    }

    private static void WriteHeader(string headerPath, uint major, uint minor)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(headerPath)!);
        File.WriteAllText(headerPath, $"#define RADICLE_ABI_MAJOR {major}u\n#define RADICLE_ABI_MINOR {minor}u\n");
    }

    private static void CompileInteropStubDll(string outputPath, uint major, uint minor)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        string code = $$"""
            namespace Radicle.Interop.Native;
            public static class RadicleNative
            {
                public const uint CompiledAbiMajor = {{major}}u;
                public const uint CompiledAbiMinor = {{minor}}u;
            }
            """;
        var syntaxTree = CSharpSyntaxTree.ParseText(code);
        var compilation = CSharpCompilation.Create(
            "Radicle.Interop",
            [syntaxTree],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var emitResult = compilation.Emit(outputPath);
        Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));
    }
}
