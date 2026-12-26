using Xunit;

namespace OpenCommonwealth.Launcher.Tests;

public sealed class RadicleBuilderAndLaunchFlowTests
{
    [Fact]
    public void Build_PrebuiltDownloadFails_ReturnsFalseWithoutInvokingCmake()
    {
        using var t = new TempDir();
        string radicleDir = Path.Combine(t.Path, "native", "radicle");
        Directory.CreateDirectory(radicleDir);
        File.WriteAllText(
            Path.Combine(radicleDir, "CMakeLists.txt"),
            "set(RADICLE_COMMIT bc2bfc90812c00ed812ea886ddd2cf30aad87e5d)\n");

        int cmakeFinderCalls = 0;
        int processCalls = 0;
        var logs = new List<string>();

        bool ok = RadicleBuilder.Build(
            t.Path,
            logs.Add,
            findCmake: () => { cmakeFinderCalls++; return "cmake"; },
            runProcess: (_, _, _, _) => { processCalls++; return 0; },
            tryDownloadPrebuilt: (_, _) => false);

        Assert.False(ok);
        Assert.Equal(0, cmakeFinderCalls);
        Assert.Equal(0, processCalls);
        Assert.Contains(logs, l => l.Contains("G-A-R-D-E-N/GardenTools", StringComparison.Ordinal));
        Assert.Contains(logs, l => l.Contains("radicle-bc2bfc9081", StringComparison.Ordinal));
    }

    [Fact]
    public void Build_PrebuiltDownloadSucceeds_ReturnsTrueWithoutInvokingCmake()
    {
        using var t = new TempDir();
        int processCalls = 0;

        bool ok = RadicleBuilder.Build(
            t.Path,
            _ => { },
            findCmake: () => "cmake",
            runProcess: (_, _, _, _) => { processCalls++; return 0; },
            tryDownloadPrebuilt: (_, _) => true);

        Assert.True(ok);
        Assert.Equal(0, processCalls);
    }

    [Fact]
    public void TouchNativeLibraryTimestamp_RefreshesTimestampSoFreshnessCheckPasses()
    {
        using var t = new TempDir();
        string radicleDir = Path.Combine(t.Path, "native", "radicle");
        string binDir = Path.Combine(radicleDir, "bin");
        string srcDir = Path.Combine(radicleDir, "src", "Radicle", "include", "fo4");
        Directory.CreateDirectory(binDir);
        Directory.CreateDirectory(srcDir);

        string libPath = Path.Combine(binDir, OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so");
        string headerPath = Path.Combine(srcDir, "c_api.h");
        File.WriteAllText(libPath, "stub");
        File.WriteAllText(headerPath, "#define RADICLE_ABI_MAJOR 7u\n#define RADICLE_ABI_MINOR 694u\n");

        DateTime baseUtc = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(libPath, baseUtc.AddMinutes(-10));
        File.SetLastWriteTimeUtc(headerPath, baseUtc.AddMinutes(-1));

        Assert.False(RadicleRuntimeCheck.CheckNativeFreshness(t.Path).IsFresh);

        RadicleBuilder.TouchNativeLibraryTimestamp(radicleDir, _ => { });

        Assert.True(RadicleRuntimeCheck.CheckNativeFreshness(t.Path).IsFresh);
    }

    [Fact]
    public async Task EnsureRadicleReadyAsync_WhenNeedsRadicleRebuild_BuildsRadicleAndThenRebuildsInteropIfNeeded()
    {
        var checkResults = new Queue<RadicleAbiCheckResult>(
        [
            new RadicleAbiCheckResult(RadicleAbiStatus.CanAutoRebuild, "Interop expects 7.694, library is 7.695."),
            new RadicleAbiCheckResult(RadicleAbiStatus.Ok, "Radicle ABI verified: 7.695."),
        ]);
        var initial = new RadicleAbiCheckResult(RadicleAbiStatus.NeedsRadicleRebuild, "Native radicle.dll is older than engine.cpp.");
        int buildRadicleCalls = 0;
        int rebuildInteropCalls = 0;
        var logs = new List<string>();
        var statuses = new List<string>();

        var result = await GameCacheLaunchFlow.EnsureRadicleReadyAsync(
            "C:\\fake\\opencw",
            initial,
            logs.Add,
            _ => { },
            statuses.Add,
            options: new RadicleLaunchPrepOptions
            {
                CheckRadicle = _ => checkResults.Dequeue(),
                BuildRadicle = (_, log) =>
                {
                    buildRadicleCalls++;
                    log("Radicle built.");
                    return true;
                },
                RebuildInterop = (_, log) =>
                {
                    rebuildInteropCalls++;
                    log("OpenCommonwealth built.");
                    return 0;
                },
            });

        Assert.True(result.Ready);
        Assert.True(result.RebuiltRadicle);
        Assert.True(result.RebuiltInterop);
        Assert.Equal(1, buildRadicleCalls);
        Assert.Equal(1, rebuildInteropCalls);
        Assert.Contains(statuses, s => s.Contains("Building Radicle", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(statuses, s => s.Contains("Rebuilding C# interop", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task EnsureRadicleReadyAsync_WhenNeedsRadicleRebuild_AndAfterNativeBuildIsOk_SkipsInteropRebuild()
    {
        var initial = new RadicleAbiCheckResult(RadicleAbiStatus.NeedsRadicleRebuild, "Native radicle.dll is missing.");
        int buildRadicleCalls = 0;
        int rebuildInteropCalls = 0;

        var result = await GameCacheLaunchFlow.EnsureRadicleReadyAsync(
            "C:\\fake\\opencw",
            initial,
            _ => { },
            _ => { },
            _ => { },
            options: new RadicleLaunchPrepOptions
            {
                CheckRadicle = _ => new RadicleAbiCheckResult(RadicleAbiStatus.Ok, "Radicle ABI verified."),
                BuildRadicle = (_, _) => { buildRadicleCalls++; return true; },
                RebuildInterop = (_, _) => { rebuildInteropCalls++; return 0; },
            });

        Assert.True(result.Ready);
        Assert.True(result.RebuiltRadicle);
        Assert.False(result.RebuiltInterop);
        Assert.Equal(1, buildRadicleCalls);
        Assert.Equal(0, rebuildInteropCalls);
    }

    [Fact]
    public async Task EnsureRadicleReadyAsync_WhenRadicleBuildFails_ReturnsNotReadyAndDoesNotRebuildInterop()
    {
        var initial = new RadicleAbiCheckResult(RadicleAbiStatus.NeedsRadicleRebuild, "Native radicle.dll is missing.");
        int rebuildInteropCalls = 0;

        var result = await GameCacheLaunchFlow.EnsureRadicleReadyAsync(
            "C:\\fake\\opencw",
            initial,
            _ => { },
            _ => { },
            _ => { },
            options: new RadicleLaunchPrepOptions
            {
                CheckRadicle = _ => initial,
                BuildRadicle = (_, _) => false,
                RebuildInterop = (_, _) => { rebuildInteropCalls++; return 0; },
            });

        Assert.False(result.Ready);
        Assert.True(result.RebuiltRadicle);
        Assert.False(result.RebuiltInterop);
        Assert.Equal(0, rebuildInteropCalls);
        Assert.Contains("Automatic Radicle build failed", result.Message);
    }

    [Fact]
    public async Task EnsureRadicleReadyAsync_WhenEnvOverrideBlocks_DoesNotInvokeBuildRadicle()
    {
        var initial = new RadicleAbiCheckResult(
            RadicleAbiStatus.NeedsRadicleRebuild,
            "RADICLE_NATIVE_PATH ABI mismatch.",
            IsEnvOverride: true);
        int buildRadicleCalls = 0;

        var result = await GameCacheLaunchFlow.EnsureRadicleReadyAsync(
            "C:\\fake\\opencw",
            initial,
            _ => { },
            _ => { },
            _ => { },
            options: new RadicleLaunchPrepOptions
            {
                CheckRadicle = _ => initial,
                BuildRadicle = (_, _) => { buildRadicleCalls++; return true; },
                RebuildInterop = (_, _) => 0,
            });

        Assert.False(result.Ready);
        Assert.False(result.RebuiltRadicle);
        Assert.Equal(0, buildRadicleCalls);
    }

    [Fact]
    public async Task EnsureRadicleReadyAsync_WhenAlreadyOk_DoesNotRebuildAnything()
    {
        var initial = new RadicleAbiCheckResult(RadicleAbiStatus.Ok, "Radicle ABI verified.");
        int buildRadicleCalls = 0;
        int rebuildInteropCalls = 0;

        var result = await GameCacheLaunchFlow.EnsureRadicleReadyAsync(
            "C:\\fake\\opencw",
            initial,
            _ => { },
            _ => { },
            _ => { },
            options: new RadicleLaunchPrepOptions
            {
                CheckRadicle = _ => initial,
                BuildRadicle = (_, _) => { buildRadicleCalls++; return true; },
                RebuildInterop = (_, _) => { rebuildInteropCalls++; return 0; },
            });

        Assert.True(result.Ready);
        Assert.False(result.RebuiltRadicle);
        Assert.False(result.RebuiltInterop);
        Assert.Equal(0, buildRadicleCalls);
        Assert.Equal(0, rebuildInteropCalls);
    }

    [Fact]
    public void RunChecksInParallel_RunsAllFiveChecksConcurrentlyAndWaitsForCompletion()
    {
        using var allStarted = new CountdownEvent(5);
        int completed = 0;

        Action MakeCheck() => () =>
        {
            allStarted.Signal();
            Assert.True(allStarted.Wait(TimeSpan.FromSeconds(5)), "All 5 startup checks should run concurrently.");
            Interlocked.Increment(ref completed);
        };

        MainWindow.RunChecksInParallel(
            MakeCheck(),
            MakeCheck(),
            MakeCheck(),
            MakeCheck(),
            MakeCheck());

        Assert.Equal(5, completed);
    }
}
