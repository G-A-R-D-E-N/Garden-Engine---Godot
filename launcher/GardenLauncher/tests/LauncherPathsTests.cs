using System.Diagnostics;
using OpenCommonwealth.Launcher;
using Xunit;

namespace OpenCommonwealth.Launcher.Tests;

public sealed class LauncherPathsTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"garden-launcher-paths-{Guid.NewGuid():N}");

    public LauncherPathsTests() => Directory.CreateDirectory(_tempRoot);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, true);
        }
        catch { }
    }

    [Fact]
    public void DefaultPathsRootInsideExeDirLauncherDataAndGameCache()
    {
        string? prevEnv = Environment.GetEnvironmentVariable(LauncherPaths.DataDirEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(LauncherPaths.DataDirEnvVar, null);
            using var _ = LauncherPaths.OverrideDataRootForTests(null);

            string expectedExeDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory.Trim()));
            string expectedDataRoot = Path.Combine(expectedExeDir, "LauncherData");

            Assert.Equal(expectedExeDir, LauncherPaths.ExeDir);
            Assert.Equal(expectedDataRoot, LauncherPaths.DataRoot);
            Assert.Equal(Path.Combine(expectedDataRoot, "settings.json"), LauncherPaths.SettingsFile);
            Assert.Equal(Path.Combine(expectedDataRoot, "onboarding.json"), LauncherPaths.OnboardingFile);
            Assert.Equal(Path.Combine(expectedDataRoot, "graph-cache"), LauncherPaths.GraphCacheDir);
            Assert.Equal(Path.Combine(expectedDataRoot, "logs"), LauncherPaths.LogsDir);
            Assert.Equal(Path.Combine(expectedDataRoot, "godot-user"), LauncherPaths.GodotUserRoot);
            string expectedGodotDirName = OperatingSystem.IsLinux() ? "godot" : "Godot";
            Assert.Equal(Path.Combine(expectedDataRoot, "godot-user", expectedGodotDirName), LauncherPaths.GodotDataDir);
            Assert.Equal(Path.Combine(expectedExeDir, "GameCache"), LauncherPaths.DefaultGameCachePath);

            Assert.Equal(LauncherPaths.SettingsFile, LauncherSettings.Path);
            Assert.Equal(LauncherPaths.DefaultGameCachePath, LauncherSettings.DefaultGameCachePath);
            Assert.Equal(LauncherPaths.OnboardingFile, OnboardingStore.DefaultPath);
            Assert.Equal(LauncherPaths.GraphCacheDir, GraphCache.DefaultDirectory);
            Assert.Equal(LauncherPaths.GodotDataDir, LauncherDiagnostics.GodotDataDir());
        }
        finally
        {
            Environment.SetEnvironmentVariable(LauncherPaths.DataDirEnvVar, prevEnv);
        }
    }

    [Fact]
    public void ApplyGodotUserEnvironmentRedirectsGodotWithoutClobberingLocalAppData()
    {
        string customRoot = Path.Combine(_tempRoot, "LauncherData");
        using var _ = LauncherPaths.OverrideDataRootForTests(customRoot);

        var psi = new ProcessStartInfo("godot") { UseShellExecute = false };
        string? originalLocalAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");

        LauncherPaths.ApplyGodotUserEnvironment(psi);

        string expectedGodotUserRoot = Path.Combine(customRoot, "godot-user");
        string expectedGodotDirName = OperatingSystem.IsLinux() ? "godot" : "Godot";
        string expectedLogsDir = Path.Combine(expectedGodotUserRoot, expectedGodotDirName, "app_userdata", "OpenCommonwealth", "logs");

        Assert.True(Directory.Exists(customRoot));
        Assert.True(Directory.Exists(Path.Combine(customRoot, "logs")));
        Assert.True(Directory.Exists(expectedLogsDir));

        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(expectedGodotUserRoot, psi.Environment["APPDATA"]);
            if (originalLocalAppData is not null)
            {
                Assert.True(psi.Environment.TryGetValue("LOCALAPPDATA", out string? actualLocal));
                Assert.Equal(originalLocalAppData, actualLocal);
                Assert.NotEqual(expectedGodotUserRoot, actualLocal);
            }
        }
        else
        {
            Assert.Equal(expectedGodotUserRoot, psi.Environment["XDG_DATA_HOME"]);
            Assert.Equal(expectedGodotUserRoot, psi.Environment["XDG_CONFIG_HOME"]);
        }
    }

    [Fact]
    public void BuildConvertStartInfoAndStartGameCapturedApplyPortableGodotEnvironment()
    {
        string customRoot = Path.Combine(_tempRoot, "LauncherData");
        string projectDir = Path.Combine(_tempRoot, "opencw");
        string fo4Dir = Path.Combine(_tempRoot, "Fallout4");
        string cacheDir = Path.Combine(_tempRoot, "GameCache");
        Directory.CreateDirectory(projectDir);

        using var _ = LauncherPaths.OverrideDataRootForTests(customRoot);
        string expectedGodotUserRoot = Path.Combine(customRoot, "godot-user");

        var convertPsi = GameCacheIntegrity.BuildConvertStartInfo(new ConvertStartRequest
        {
            Godot = "godot.exe", ProjectDir = projectDir, Fallout4Dir = fo4Dir, CacheDir = cacheDir,
            ResolveGardenConvert = _ => Path.Combine(_tempRoot, "bin", GameCacheIntegrity.GardenConvertExeName),
            SupportsStagesMode = _ => true,
        });
        Assert.DoesNotContain("--user-data-dir", convertPsi.ArgumentList);
        AssertPortableGodotEnv(convertPsi, expectedGodotUserRoot);

        using var process = LauncherChecks.StartGameCaptured("dotnet", projectDir, (_, _) => { }, gameCacheDir: cacheDir);
        try
        {
            Assert.DoesNotContain("--user-data-dir", process.StartInfo.ArgumentList);
            AssertPortableGodotEnv(process.StartInfo, expectedGodotUserRoot);
            if (!process.WaitForExit(5000))
                process.Kill(entireProcessTree: true);
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch { }
        }
    }

    [Fact]
    public void FindLatestGodotLogReadsPortableGodotLogsDir()
    {
        string customRoot = Path.Combine(_tempRoot, "LauncherData");
        using var _ = LauncherPaths.OverrideDataRootForTests(customRoot);

        LauncherPaths.EnsureReady();
        string logFile = Path.Combine(LauncherPaths.GodotLogsDir, "godot.log");
        File.WriteAllText(logFile, "portable log line");

        Assert.Equal(logFile, LauncherDiagnostics.FindLatestGodotLog());
    }

    [Fact]
    public void LegacySettingsImportCopiesOnceWithoutDeletingOrOverwriting()
    {
        string legacyDir = Path.Combine(_tempRoot, "legacy-appdata", "OpenCommonwealth");
        string portableDir = Path.Combine(_tempRoot, "portable-data");
        Directory.CreateDirectory(legacyDir);

        string legacyFile = Path.Combine(legacyDir, "settings.json");
        string portableFile = Path.Combine(portableDir, "settings.json");
        string legacyJson = "{\"Fallout4Path\":\"C:\\\\Games\\\\Fallout4\",\"GameCachePath\":\"D:\\\\GameCache\"}";
        File.WriteAllText(legacyFile, legacyJson);

        bool imported = LauncherSettings.EnsureImported(portableFile, [legacyFile]);

        Assert.True(imported);
        Assert.True(File.Exists(legacyFile));
        Assert.True(File.Exists(portableFile));

        using (LauncherPaths.OverrideDataRootForTests(portableDir))
        {
            Assert.Equal(@"C:\Games\Fallout4", LauncherSettings.Get("Fallout4Path"));
            Assert.Equal(@"D:\GameCache", LauncherSettings.GetGameCachePath());

            Assert.Null(LauncherSettings.SetFallout4Path(@"E:\CustomFallout4"));

            bool secondImport = LauncherSettings.EnsureImported(portableFile, [legacyFile]);

            Assert.False(secondImport);
            Assert.Equal(@"E:\CustomFallout4", LauncherSettings.Get("Fallout4Path"));
        }

        using (LauncherPaths.OverrideDataRootForTests(legacyDir))
        {
            Assert.Equal(@"C:\Games\Fallout4", LauncherSettings.Get("Fallout4Path"));
        }
    }

    [Fact]
    public void LegacyOnboardingImportCopiesOnceWithoutDeletingOrOverwriting()
    {
        string legacyDir = Path.Combine(_tempRoot, "legacy-appdata", "GardenEngine");
        string portableDir = Path.Combine(_tempRoot, "portable-data");
        Directory.CreateDirectory(legacyDir);

        string legacyFile = Path.Combine(legacyDir, "onboarding.json");
        string portableFile = Path.Combine(portableDir, "onboarding.json");
        var legacyState = OnboardingStore.CreateDefault();
        OnboardingStore.ToggleStep(legacyState, "clone", true);
        Assert.Null(OnboardingStore.Save(legacyState, legacyFile));

        bool imported = OnboardingStore.EnsureImported(portableFile, [legacyFile]);

        Assert.True(imported);
        Assert.True(File.Exists(legacyFile));
        Assert.True(File.Exists(portableFile));
        var loaded = OnboardingStore.Load(portableFile);
        Assert.Contains(loaded.Steps, s => s.Id == "clone" && s.Done);

        OnboardingStore.ToggleStep(loaded, "setup", true);
        Assert.Null(OnboardingStore.Save(loaded, portableFile));

        bool secondImport = OnboardingStore.EnsureImported(portableFile, [legacyFile]);

        Assert.False(secondImport);
        var reloaded = OnboardingStore.Load(portableFile);
        Assert.Contains(reloaded.Steps, s => s.Id == "setup" && s.Done);
        Assert.True(File.Exists(legacyFile));
    }

    private static void AssertPortableGodotEnv(ProcessStartInfo psi, string expectedGodotUserRoot)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(expectedGodotUserRoot, psi.Environment["APPDATA"]);
        }
        else
        {
            Assert.Equal(expectedGodotUserRoot, psi.Environment["XDG_DATA_HOME"]);
            Assert.Equal(expectedGodotUserRoot, psi.Environment["XDG_CONFIG_HOME"]);
        }
    }
}
