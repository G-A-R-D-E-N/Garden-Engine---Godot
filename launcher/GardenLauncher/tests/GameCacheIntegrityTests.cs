using OpenCommonwealth.Launcher;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Tests.Gpak;
using Xunit;

namespace OpenCommonwealth.Launcher.Tests;

public sealed class GameCacheIntegrityTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"garden-cache-test-{Guid.NewGuid():N}");

    public GameCacheIntegrityTests() => Directory.CreateDirectory(_tempRoot);

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    private string CreateValidCache(string? fo4Dir = null, string worldspaceName = "Commonwealth")
    {
        string cacheDir = Path.Combine(_tempRoot, "GameCache");
        string worldspaceDir = Path.Combine(cacheDir, "garden", "cache", "worldspaces", worldspaceName);
        Directory.CreateDirectory(worldspaceDir);
        File.WriteAllText(Path.Combine(worldspaceDir, "worldspace.json"), "{}");
        File.WriteAllText(Path.Combine(worldspaceDir, "cell_0_0.tscn"), "[gd_scene]");
        string startDir = Path.Combine(cacheDir, "garden", "cache", "worldspaces", GameCacheIntegrity.NewGameWorldspace());
        Directory.CreateDirectory(startDir);
        File.WriteAllText(Path.Combine(startDir, "worldspace.json"), "{}");
        string dataFolder = fo4Dir is null ? Path.Combine(_tempRoot, "Fallout4", "Data") : Path.Combine(fo4Dir, "Data");
        string manifest = System.Text.Json.JsonSerializer.Serialize(new { DataFolder = dataFolder, ScriptCount = 1 });
        RawGpakTestWriter.Write(ScriptPackPath(cacheDir), new[]
        {
            ("scripts/manifest.json", System.Text.Encoding.UTF8.GetBytes(manifest)),
            ("scripts/a.pex", new byte[] { 0xFA, 0x57, 0xC0, 0xDE }),
        });
        File.WriteAllText(MeshMarkerPath(cacheDir), GpakCacheDiscovery.MeshFormatVersion + "-suffix");
        return cacheDir;
    }

    private static string MeshMarkerPath(string cacheDir) => Path.Combine(cacheDir, "garden", "cache", ".convert_format");

    [Theory]
    [InlineData("59-suffix", false)]
    [InlineData("60", false)]
    [InlineData(null, false)]
    [InlineData("63", true)]
    public void CheckNeedsMeshesFromACurrentConverter(string? marker, bool ready)
    {
        string cacheDir = CreateValidCache();
        if (marker is null) File.Delete(MeshMarkerPath(cacheDir));
        else File.WriteAllText(MeshMarkerPath(cacheDir), marker);

        Assert.Equal(ready, GameCacheIntegrity.Check(cacheDir).IsReady);
    }

    [Theory]
    [InlineData("const int MeshFormatVersion = 62;", true)]
    [InlineData("class BeforeTheVersionConstant;", true)]
    [InlineData("const int MeshFormatVersion = 63;", false)]
    [InlineData(null, false)]
    public void ConverterOlderThanTheLauncherIsOutOfDate(string? source, bool outOfDate)
    {
        string projectDir = Path.Combine(_tempRoot, "project");
        string dir = Path.Combine(projectDir, "OpenCw.Pipeline", "GameDataConversion");
        Directory.CreateDirectory(dir);
        if (source is not null) File.WriteAllText(Path.Combine(dir, "GpakCacheDiscovery.cs"), source);

        Assert.Equal(outOfDate, GameCacheIntegrity.ConverterIsOutOfDate(projectDir));
    }

    [Theory]
    [InlineData("launcher", "99999", true)]
    [InlineData("override", "99999", false)]
    [InlineData("launcher", "1", false)]
    public void OnlyTheBundledConverterIsHeldBackByNewerGameCode(string converterDir, string declared, bool behind)
    {
        string projectDir = Path.Combine(_tempRoot, "project");
        string dir = Path.Combine(projectDir, "OpenCw.Pipeline", "GameDataConversion");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "GpakCacheDiscovery.cs"), $"const int MeshFormatVersion = {declared};");
        string converter = Path.Combine(_tempRoot, converterDir, GameCacheIntegrity.GardenConvertExeName);

        Assert.Equal(behind, GameCacheIntegrity.BundledConverterIsBehind(converter, projectDir, Path.Combine(_tempRoot, "launcher")));
    }

    [Fact]
    public void ThisCheckoutsConverterIsCurrent()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "opencw", "project.godot"))) dir = dir.Parent;

        Assert.NotNull(dir);
        Assert.False(GameCacheIntegrity.ConverterIsOutOfDate(Path.Combine(dir.FullName, "opencw")));
    }

    private static string ScriptPackPath(string cacheDir) => Path.Combine(cacheDir, "garden", "cache", "garden_scripts.gpak");

    [Fact]
    public void CheckPassesWhenWorldspaceAndScriptCacheAreComplete()
    {
        string fo4 = Path.Combine(_tempRoot, "Fallout4");
        string cacheDir = CreateValidCache(fo4);

        var result = GameCacheIntegrity.Check(cacheDir, fo4);

        Assert.True(result.Writable);
        Assert.True(result.IsReady);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public void CheckReportsMissingWorldspaceAndScriptPack()
    {
        string emptyCache = Path.Combine(_tempRoot, "EmptyCache");
        var missing = GameCacheIntegrity.Check(emptyCache);
        Assert.True(missing.Writable);
        Assert.False(missing.IsReady);
        Assert.Contains(missing.Issues, issue => issue.Contains("worldspace", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(missing.Issues, issue => issue.Contains("Missing garden/cache/garden_scripts.gpak", StringComparison.Ordinal));
    }

    [Fact]
    public void CheckIgnoresLeftoverLooseScriptCacheFolders()
    {
        string cacheDir = CreateValidCache();
        Directory.CreateDirectory(Path.Combine(cacheDir, "script-cache", "incoming"));
        File.WriteAllText(Path.Combine(cacheDir, "script-cache", "swap.marker"), "pending");

        var result = GameCacheIntegrity.Check(cacheDir);

        Assert.True(result.IsReady);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public void CheckFlagsManifestDataFolderMismatch()
    {
        string fo4A = Path.Combine(_tempRoot, "Fallout4A");
        string fo4B = Path.Combine(_tempRoot, "Fallout4B");
        string cacheDir = CreateValidCache(fo4A);

        var result = GameCacheIntegrity.Check(cacheDir, fo4B);

        Assert.False(result.IsReady);
        Assert.Contains(result.Issues, issue => issue.Contains("DataFolder", StringComparison.Ordinal));
    }

    [Fact]
    public void CheckFlagsCorruptScriptPack()
    {
        string cacheDir = CreateValidCache();
        string pack = ScriptPackPath(cacheDir);
        byte[] bytes = File.ReadAllBytes(pack);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(pack, bytes);

        var result = GameCacheIntegrity.Check(cacheDir);

        Assert.False(result.IsReady);
        Assert.Contains(result.Issues, issue => issue.Contains("garden_scripts.gpak", StringComparison.Ordinal));
    }

    [Fact]
    public void CheckFlagsScriptPackWithoutManifest()
    {
        string cacheDir = CreateValidCache();
        RawGpakTestWriter.Write(ScriptPackPath(cacheDir), new[] { ("scripts/a.pex", new byte[] { 1 }) });

        var result = GameCacheIntegrity.Check(cacheDir);

        Assert.False(result.IsReady);
        Assert.Contains(result.Issues, issue => issue.Contains("scripts/manifest.json", StringComparison.Ordinal));
    }

    [Fact]
    public void LaunchAndConvertStartInfoRouteCacheEnv()
    {
        string cacheDir = Path.Combine(_tempRoot, "MyGameCache");
        string projectDir = Path.Combine(_tempRoot, "opencw");
        string fo4Dir = Path.Combine(_tempRoot, "Fallout4");
        string godotDir = Path.Combine(_tempRoot, "engine");
        string godotExe = Path.Combine(godotDir, "godot.exe");

        var playPsi = LauncherChecks.BuildGameStartInfo(godotExe, projectDir, captureOutput: true, masterDebug: false, gameCacheDir: cacheDir);
        Assert.Equal(godotDir, playPsi.WorkingDirectory);
        Assert.DoesNotContain("--user-data-dir", playPsi.ArgumentList);
        Assert.Equal(Path.GetFullPath(cacheDir), playPsi.Environment[GameCacheIntegrity.GameCacheEnvVar]);

        var convertPsi = GameCacheIntegrity.BuildConvertStartInfo(new ConvertStartRequest
        {
            Godot = godotExe, ProjectDir = projectDir, Fallout4Dir = fo4Dir, CacheDir = cacheDir,
            ResolveGardenConvert = _ => Path.Combine(_tempRoot, "bin", GameCacheIntegrity.GardenConvertExeName),
            SupportsStagesMode = _ => true,
        });

        Assert.Equal(Path.Combine(_tempRoot, "bin"), convertPsi.WorkingDirectory);
        Assert.DoesNotContain("--headless", convertPsi.ArgumentList);
        Assert.DoesNotContain("--user-data-dir", convertPsi.ArgumentList);
        Assert.Contains("--out", convertPsi.ArgumentList);
        Assert.Contains(Path.Combine(Path.GetFullPath(cacheDir), "garden", "cache"), convertPsi.ArgumentList);
        Assert.Equal(Path.GetFullPath(cacheDir), convertPsi.Environment[GameCacheIntegrity.GameCacheEnvVar]);
        Assert.Equal(Path.Combine(fo4Dir, "Data"), convertPsi.Environment[GameCacheIntegrity.DataEnv]);
    }

    [Fact]
    public void BuildConvertStartInfoPrefersGardenConvertWhenStagesModeSupported()
    {
        string cacheDir = Path.Combine(_tempRoot, "MyGameCache");
        string projectDir = Path.Combine(_tempRoot, "opencw");
        string fo4Dir = Path.Combine(_tempRoot, "Fallout4");
        string godotExe = Path.Combine(_tempRoot, "engine", "godot.exe");
        string convertDir = Path.Combine(_tempRoot, "tools", "GardenConvert", "bin", "Release", "net10.0");
        string convertExe = Path.Combine(convertDir, GameCacheIntegrity.GardenConvertExeName);
        string mo2Dir = Path.Combine(_tempRoot, "MO2");
        string dataDir = Path.Combine(fo4Dir, "Data");
        string outDir = Path.Combine(Path.GetFullPath(cacheDir), "garden", "cache");

        var defaultPsi = GameCacheIntegrity.BuildConvertStartInfo(new ConvertStartRequest
        {
            Godot = godotExe,
            ProjectDir = projectDir,
            Fallout4Dir = fo4Dir,
            CacheDir = cacheDir,
            ResolveGardenConvert = _ => convertExe,
            SupportsStagesMode = path => string.Equals(path, convertExe, StringComparison.Ordinal),
        });

        Assert.Equal(convertExe, defaultPsi.FileName);
        Assert.Equal(convertDir, defaultPsi.WorkingDirectory);
        Assert.DoesNotContain("--headless", defaultPsi.ArgumentList);
        Assert.DoesNotContain("--scene", defaultPsi.ArgumentList);
        Assert.DoesNotContain("--path", defaultPsi.ArgumentList);
        Assert.Equal<string>(
            new[] { "--stages", "all", "--data-folder", dataDir, "--out", outDir, "--godot-exe", godotExe, "--project-path", projectDir },
            defaultPsi.ArgumentList);
        Assert.Equal(Path.GetFullPath(cacheDir), defaultPsi.Environment[GameCacheIntegrity.GameCacheEnvVar]);
        Assert.Equal(dataDir, defaultPsi.Environment[GameCacheIntegrity.DataEnv]);

        var mo2Psi = GameCacheIntegrity.BuildConvertStartInfo(new ConvertStartRequest
        {
            Godot = godotExe,
            ProjectDir = projectDir,
            Fallout4Dir = fo4Dir,
            CacheDir = cacheDir,
            Stages = "grass,quests",
            Mo2Path = mo2Dir,
            Profile = "Default",
            ResolveGardenConvert = _ => convertExe,
            SupportsStagesMode = _ => true,
        });

        Assert.Equal(convertExe, mo2Psi.FileName);
        Assert.Equal<string>(
            new[] { "--stages", "grass,quests", "--data-folder", dataDir, "--out", outDir, "--mo2", mo2Dir, "--profile", "Default", "--godot-exe", godotExe, "--project-path", projectDir },
            mo2Psi.ArgumentList);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BuildConvertStartInfoRefusesWithoutAWorkingGardenConvert(bool found)
    {
        var request = new ConvertStartRequest
        {
            Godot = "godot.exe", ProjectDir = _tempRoot, Fallout4Dir = _tempRoot, CacheDir = Path.Combine(_tempRoot, "gc"),
            ResolveGardenConvert = _ => found ? Path.Combine(_tempRoot, GameCacheIntegrity.GardenConvertExeName) : null,
            SupportsStagesMode = _ => false,
        };

        Assert.Throws<InvalidOperationException>(() => GameCacheIntegrity.BuildConvertStartInfo(request));
    }

    [Fact]
    public void BuildConvertStartInfoReportsACancelledProbeAsCancelled()
    {
        var request = new ConvertStartRequest
        {
            Godot = "godot.exe", ProjectDir = _tempRoot, Fallout4Dir = _tempRoot, CacheDir = Path.Combine(_tempRoot, "gc"),
            ResolveGardenConvert = _ => Path.Combine(_tempRoot, GameCacheIntegrity.GardenConvertExeName),
            SupportsStagesMode = _ => false,
            Cancel = new CancellationToken(canceled: true),
        };

        Assert.Throws<OperationCanceledException>(() => GameCacheIntegrity.BuildConvertStartInfo(request));
    }

    [Fact]
    public void TryResolveGardenConvertExeChecksEnvThenSearchDirsAndRequiresExistingFile()
    {
        string exeName = GameCacheIntegrity.GardenConvertExeName;
        string envPath = Path.Combine(_tempRoot, "override", exeName);
        string missingEnvPath = Path.Combine(_tempRoot, "missing", exeName);
        string dirA = Path.Combine(_tempRoot, "dirA");
        string dirB = Path.Combine(_tempRoot, "dirB");
        string dirBExe = Path.Combine(dirB, exeName);
        string repoRoot = Path.Combine(_tempRoot, "repo");
        string opencwDir = Path.Combine(repoRoot, "opencw");
        string releaseExe = Path.Combine(repoRoot, "tools", "GardenConvert", "bin", "Release", "net10.0", exeName);
        string debugExe = Path.Combine(repoRoot, "tools", "GardenConvert", "bin", "Debug", "net10.0", exeName);

        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { envPath, dirBExe, releaseExe, debugExe };

        Assert.Equal(envPath, GameCacheIntegrity.TryResolveGardenConvertExe(
            envOverride: envPath,
            fileExists: existing.Contains,
            searchDirs: [dirA, dirB]));

        Assert.Equal(dirBExe, GameCacheIntegrity.TryResolveGardenConvertExe(
            envOverride: missingEnvPath,
            fileExists: existing.Contains,
            searchDirs: [dirA, dirB]));

        Assert.Null(GameCacheIntegrity.TryResolveGardenConvertExe(
            envOverride: missingEnvPath,
            fileExists: existing.Contains,
            searchDirs: [dirA]));

        Assert.Equal(releaseExe, GameCacheIntegrity.TryResolveGardenConvertExe(
            projectDir: opencwDir,
            envOverride: "",
            fileExists: existing.Contains));
    }

    [Fact]
    public void ProgressParserExtractsStagePlansAndProgressLines()
    {
        var plan = GameCacheProgressParser.TryParsePlan("[convert_all] scripts: Run (missing script-cache)");
        Assert.NotNull(plan);
        Assert.Equal("scripts", plan!.StageKey);
        Assert.Equal("Run", plan.Action);
        Assert.Equal("missing script-cache", plan.Reason);

        var progress = GameCacheProgressParser.TryParseProgress("[convert_all] 42% scripts (1,240 MB) Compiling quests");
        Assert.NotNull(progress);
        Assert.Equal(42, progress!.Percent);
        Assert.Equal("scripts", progress.Command);
        Assert.Equal("1,240 MB", progress.MemoryText);
        Assert.Equal("Compiling quests", progress.Detail);

        var multiWord = GameCacheProgressParser.TryParseProgress("[convert_all] 0% Meshes + textures [0.4%] (551 MB) Status: 300/75550 done");
        Assert.NotNull(multiWord);
        Assert.Equal(0, multiWord!.Percent);
        Assert.Equal("Meshes + textures", multiWord.Command);
        Assert.Equal(0.4, multiWord.StagePercent);
        Assert.Equal("551 MB", multiWord.MemoryText);
        Assert.Equal("Status: 300/75550 done", multiWord.Detail);
        Assert.Equal("Meshes & Textures", GameCacheProgressParser.FriendlyStageName("meshes"));
        Assert.Equal("Included", GameCacheProgressParser.ClassifyStageBadge(new("scripts", "Skip", "built by the Meshes + textures stage")).Label);
        Assert.Equal("Optional", GameCacheProgressParser.ClassifyStageBadge(new("lodnifs", "Skip", "no missing LOD NIF list")).Label);
        Assert.Equal("Up to date", GameCacheProgressParser.ClassifyStageBadge(new("hkx", "Skip", "already current")).Label);
        Assert.Equal("Queued", GameCacheProgressParser.ClassifyStageBadge(new("meshes", "Run", "resumes")).Label);
        Assert.Equal("Blocked", GameCacheProgressParser.ClassifyStageBadge(new("cells", "Blocked", "missing data")).Label);

        Assert.Null(GameCacheProgressParser.TryParsePlan("unrelated line"));
        Assert.Null(GameCacheProgressParser.TryParseProgress("[convert_all] Completed: ok"));

        Assert.Equal("Audio (.gfuz)", GameCacheProgressParser.FriendlyStageName("audio"));
        Assert.Equal("BA2 Animations", GameCacheProgressParser.FriendlyStageName("ba2"));
        Assert.Equal("meshes", GameCacheProgressParser.TryParseStageDone("[convert_all] meshes: Done"));
        Assert.Equal("audio", GameCacheProgressParser.TryParseStageDone("[convert_all] audio: Done (ok)"));
        Assert.Null(GameCacheProgressParser.TryParseStageDone("[convert_all] meshes: Run (resumes)"));
        Assert.Null(GameCacheProgressParser.TryParsePlan("[convert_all] meshes: Done"));

        string[] stageKeys = ["meshes", "hkx", "ba2", "audio", "rigs", "cells", "worldspace", "lodnifs", "hair"];
        Assert.Equal("rigs", GameCacheProgressParser.MatchStageKey("Player rigs (all 5)", stageKeys));
        Assert.Equal("rigs", GameCacheProgressParser.MatchStageKey("Player rig (male)", stageKeys));
        Assert.Equal("audio", GameCacheProgressParser.MatchStageKey("Audio (.gfuz)", stageKeys));
        Assert.Equal("lodnifs", GameCacheProgressParser.MatchStageKey("Missing LOD NIFs", stageKeys));
    }

    private static void WriteMinimalValidGpak(string path, bool finalized = true, ulong entryCount = 5)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = new byte[128];
        var header = bytes.AsSpan(0, 64);
        var footer = bytes.AsSpan(64, 64);

        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(header[0..4], OpenCommonwealth.Services.GameDataConversion.GpakArchiveInspector.HeaderMagic);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(header[4..6], OpenCommonwealth.Services.GameDataConversion.GpakArchiveInspector.FormatVersionV1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(header[6..8], OpenCommonwealth.Services.GameDataConversion.GpakArchiveInspector.HeaderSize);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(header[8..12], finalized ? OpenCommonwealth.Services.GameDataConversion.GpakArchiveInspector.HeaderFlagFinalized : 0u);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(header[16..24], 64);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(header[24..32], 64);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(header[40..48], entryCount);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(header[60..64], OpenCommonwealth.Services.GameDataConversion.GpakArchiveInspector.ComputeCrc32(header[..60]));

        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(footer[0..8], 64);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(footer[8..16], 64);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(footer[16..24], 64);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(footer[32..40], 64);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(footer[52..56], OpenCommonwealth.Services.GameDataConversion.GpakArchiveInspector.FormatVersionV1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(footer[56..60], OpenCommonwealth.Services.GameDataConversion.GpakArchiveInspector.FooterMagic);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(footer[60..64], OpenCommonwealth.Services.GameDataConversion.GpakArchiveInspector.ComputeCrc32(footer[..60]));

        File.WriteAllBytes(path, bytes);
    }

    [Fact]
    public void CheckAcceptsValidGpakArchivesAndFlagsCorruptGpak()
    {
        string fo4 = Path.Combine(_tempRoot, "Fallout4Gpak");
        string cacheDir = CreateValidCache(fo4);
        string audioPack = Path.Combine(cacheDir, "garden", "cache", "audio_base.gpak");
        WriteMinimalValidGpak(audioPack);

        var ok = GameCacheIntegrity.Check(cacheDir, fo4);
        Assert.True(ok.IsReady);
        Assert.Empty(ok.Issues);

        WriteMinimalValidGpak(audioPack, finalized: false);
        var corrupt = GameCacheIntegrity.Check(cacheDir, fo4);
        Assert.False(corrupt.IsReady);
        Assert.Contains(corrupt.Issues, issue => issue.Contains("audio_base.gpak", StringComparison.Ordinal));
    }

    [Fact]
    public void CheckAcceptsValidWorldGpakWithoutLooseWorldspacesFolder()
    {
        string fo4 = Path.Combine(_tempRoot, "Fallout4WorldGpak");
        string cacheDir = CreateValidCache(fo4);
        Directory.Delete(Path.Combine(cacheDir, "garden", "cache", "worldspaces"), recursive: true);
        string packs = Path.Combine(cacheDir, "garden", "cache", "packs");
        WriteMinimalValidGpak(Path.Combine(packs, "world_commonwealth.gpak"));

        var withoutStart = GameCacheIntegrity.Check(cacheDir, fo4);
        Assert.False(withoutStart.IsReady);
        Assert.Contains(withoutStart.Issues, issue => issue.Contains(GameCacheIntegrity.NewGameWorldspace(), StringComparison.Ordinal));

        WriteMinimalValidGpak(Path.Combine(packs, $"world_{GameCacheIntegrity.NewGameWorldspace().ToLowerInvariant()}.gpak"));
        var result = GameCacheIntegrity.Check(cacheDir, fo4);
        Assert.True(result.IsReady);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public void GiveGodotDotnetPreservesValidInheritedDotnetRoot()
    {
        string customRoot = Path.Combine(_tempRoot, "custom-dotnet");
        Directory.CreateDirectory(customRoot);
        string exeName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        File.WriteAllText(Path.Combine(customRoot, exeName), "");

        var psi = new System.Diagnostics.ProcessStartInfo("godot.exe") { UseShellExecute = false };
        psi.Environment["DOTNET_ROOT"] = customRoot;
        var logs = new List<string>();

        LauncherProcess.GiveGodotDotnet(psi, logs.Add);

        Assert.Equal(customRoot, psi.Environment["DOTNET_ROOT"]);
        Assert.Contains(customRoot, psi.Environment["PATH"]!.Split(Path.PathSeparator));
        Assert.Contains(logs, line => line.Contains("inherited", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void HasNet10RuntimeMatchesOnlyMajorTen()
    {
        string net8Root = Path.Combine(_tempRoot, "dotnet8");
        string net10Root = Path.Combine(_tempRoot, "dotnet10");
        Directory.CreateDirectory(Path.Combine(net8Root, "shared", "Microsoft.NETCore.App", "8.0.0"));
        Directory.CreateDirectory(Path.Combine(net10Root, "shared", "Microsoft.NETCore.App", "10.0.0"));

        Assert.False(LauncherProcess.HasNet10Runtime(net8Root));
        Assert.True(LauncherProcess.HasNet10Runtime(net10Root));
    }
}
