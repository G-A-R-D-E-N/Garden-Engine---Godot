using Xunit;
using LibGit2Sharp;
using System.Diagnostics;
using System.ComponentModel;
using System.Net;
using System.Text;

namespace OpenCommonwealth.Launcher.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gl-test-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(Path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.WriteLine("couldn't remove test folder " + Path + ": " + ex.Message); }
    }
}

public class EngineInstallerTests
{
    [Fact]
    public void OccupiedFolderGetsNestedDestinationAndKeepsUserFiles()
    {
        using var t = new TempDir();
        File.WriteAllText(System.IO.Path.Combine(t.Path, "mine.txt"), "keep");
        string? dest = EngineInstaller.ResolveDestination(t.Path, out string? err);
        Assert.Null(err);
        Assert.Equal(System.IO.Path.Combine(t.Path, "GardenGodot"), dest);
        Assert.Equal("keep", File.ReadAllText(System.IO.Path.Combine(t.Path, "mine.txt")));
    }

    [Fact]
    public void UnownedNestedFolderIsRefused()
    {
        using var t = new TempDir();
        string nested = System.IO.Path.Combine(t.Path, "GardenGodot");
        Directory.CreateDirectory(nested);
        File.WriteAllText(System.IO.Path.Combine(nested, "user.dat"), "keep");
        File.WriteAllText(System.IO.Path.Combine(t.Path, "other.txt"), "keep");
        Assert.Null(EngineInstaller.ResolveDestination(t.Path, out string? err));
        Assert.NotNull(err);
        Assert.True(File.Exists(System.IO.Path.Combine(nested, "user.dat")));
    }

    [Fact]
    public void SwapNeverTouchesPreexistingStagingOrPreviousFolders()
    {
        using var t = new TempDir();
        string dest = System.IO.Path.Combine(t.Path, "engine");
        Directory.CreateDirectory(dest);
        File.WriteAllText(System.IO.Path.Combine(dest, EngineInstaller.ReleaseMarker), "old");
        File.WriteAllText(System.IO.Path.Combine(dest, "old.bin"), "old");
        foreach (string kind in new[] { ".staging", ".previous" })
        {
            Directory.CreateDirectory(dest + kind);
            File.WriteAllText(System.IO.Path.Combine(dest + kind, "user.txt"), "keep");
        }

        string staging = EngineInstaller.UniqueSibling(dest, "staging");
        Directory.CreateDirectory(staging);
        File.WriteAllText(System.IO.Path.Combine(staging, "new.bin"), "new");
        File.WriteAllText(System.IO.Path.Combine(staging, EngineInstaller.ReleaseMarker), "new");

        Assert.Null(EngineInstaller.Swap(staging, dest));
        Assert.True(File.Exists(System.IO.Path.Combine(dest, "new.bin")));
        Assert.False(File.Exists(System.IO.Path.Combine(dest, "old.bin")));
        Assert.Equal("keep", File.ReadAllText(System.IO.Path.Combine(dest + ".staging", "user.txt")));
        Assert.Equal("keep", File.ReadAllText(System.IO.Path.Combine(dest + ".previous", "user.txt")));
        Assert.Empty(Directory.GetDirectories(t.Path, "engine.*-*"));
    }

    [Fact]
    public void SwapRefusesAnUnownedDestination()
    {
        using var t = new TempDir();
        string dest = System.IO.Path.Combine(t.Path, "engine");
        Directory.CreateDirectory(dest);
        File.WriteAllText(System.IO.Path.Combine(dest, "user.txt"), "keep");
        string staging = EngineInstaller.UniqueSibling(dest, "staging");
        Directory.CreateDirectory(staging);

        Assert.NotNull(EngineInstaller.Swap(staging, dest));
        Assert.Equal("keep", File.ReadAllText(System.IO.Path.Combine(dest, "user.txt")));
        Assert.True(Directory.Exists(staging));
    }

    [Fact]
    public void UniqueSiblingNeverReusesAnExistingPath()
    {
        using var t = new TempDir();
        string dest = System.IO.Path.Combine(t.Path, "engine");
        string a = EngineInstaller.UniqueSibling(dest, "staging");
        Directory.CreateDirectory(a);
        Assert.NotEqual(a, EngineInstaller.UniqueSibling(dest, "staging"));
    }
}

public class EngineSetupTests
{
    [Fact]
    public void CancelledChoiceOpensNoDialogAndDownloadsNothing()
    {
        var r = EngineSetup.FromChoice(0, "def", () => throw new InvalidOperationException(), () => throw new InvalidOperationException());
        Assert.Equal(EngineStep.Cancelled, r.Step);
    }

    [Fact]
    public void CancellingTheFolderPickerCancelsSetup()
    {
        Assert.Equal(EngineStep.Cancelled, EngineSetup.FromChoice(2, "def", () => null, () => null).Step);
    }

    [Fact]
    public void CancellingTheExecutablePickerCancelsSetup()
    {
        Assert.Equal(EngineStep.Cancelled, EngineSetup.FromChoice(3, "def", () => null, () => null).Step);
    }

    [Fact]
    public void ChosenPathsAreUsed()
    {
        var exe = EngineSetup.FromChoice(3, "def", () => "g.exe", () => null);
        Assert.Equal(EngineStep.UseExisting, exe.Step);
        Assert.Equal("g.exe", exe.Path);
        var dir = EngineSetup.FromChoice(2, "def", () => null, () => "dir");
        Assert.Equal(EngineStep.Download, dir.Step);
        Assert.Equal("dir", dir.Path);
        var def = EngineSetup.FromChoice(1, "def", () => null, () => null);
        Assert.Equal(EngineStep.Download, def.Step);
        Assert.Equal("def", def.Path);
    }
}

[Collection("GitServiceStatics")]
public class CredentialTests
{
    [Fact]
    public void GhTokenIsUsedWhenGitCredentialLookupFails()
    {
        var r = GitService.CredentialFrom(() => null, () => "tok");
        Assert.NotNull(r);
        Assert.Equal("x-access-token", r!.Value.user);
        Assert.Equal("tok", r.Value.secret);
    }

    [Fact]
    public void GitCredentialWinsWhenPresent()
    {
        var r = GitService.CredentialFrom(() => ("me", "pw"), () => "tok");
        Assert.NotNull(r);
        Assert.Equal("me", r!.Value.user);
        Assert.Equal("pw", r.Value.secret);
    }

    [Fact]
    public void RefreshedTokenIsUsedForGitInsteadOfTheStaleStoredOne()
    {
        var r = GitService.Verified("fresh");
        Assert.NotNull(r);
        Assert.Equal("x-access-token", r!.Value.user);
        Assert.Equal("fresh", r.Value.secret);
    }

    [Fact]
    public void NoVerifiedTokenMeansStoredCredentialsAreUsed()
    {
        Assert.Null(GitService.Verified(null));
        Assert.Null(GitService.Verified(""));
    }

    [Fact]
    public void NoCredentialWhenBothSourcesAreEmpty()
    {
        Assert.Null(GitService.CredentialFrom(() => null, () => null));
    }
}

[Collection("GitServiceStatics")]
public class GitServiceTests
{
    static readonly Signature Sig = new("t", "t@example.com", DateTimeOffset.Now);

    static (string origin, string work) MakeRepos(string root)
    {
        string origin = Path.Combine(root, "origin");
        string work = Path.Combine(root, "work");
        Repository.Init(origin);
        using (var o = new Repository(origin))
        {
            File.WriteAllText(Path.Combine(origin, "a.txt"), "1");
            Commands.Stage(o, "a.txt");
            o.Commit("one", Sig, Sig);
            if (o.Head.FriendlyName != "main") o.Branches.Rename(o.Head, "main");
        }
        Repository.Clone(origin, work, new CloneOptions { BranchName = "main" });
        using (var o = new Repository(origin))
        {
            File.WriteAllText(Path.Combine(origin, "b.txt"), "2");
            Commands.Stage(o, "b.txt");
            o.Commit("two", Sig, Sig);
        }
        return (origin, work);
    }

    static void PlantUserMetadata(string work)
    {
        using var r = new Repository(work);
        r.Refs.Add("refs/fetched/mine", r.Head.Tip.Id);
        r.Network.Remotes.Add("_ocw_srccheck", "https://example.com/keep.git");
    }

    static void AssertUserMetadataIntact(string work)
    {
        using var r = new Repository(work);
        Assert.NotNull(r.Refs["refs/fetched/mine"]);
        Assert.Equal("https://example.com/keep.git", r.Network.Remotes["_ocw_srccheck"]?.Url);
        Assert.DoesNotContain(r.Refs, x => x.CanonicalName.StartsWith("refs/garden-launcher/", StringComparison.Ordinal));
        Assert.DoesNotContain(r.Network.Remotes, x => x.Name.StartsWith("_gl_srccheck_", StringComparison.Ordinal));
    }

    [Fact]
    public void SourceCheckLeavesExistingRefsAndRemotesAlone()
    {
        using var t = new TempDir();
        var (origin, work) = MakeRepos(t.Path);
        PlantUserMetadata(work);

        var s = new GitService(work, origin).CheckSource();

        Assert.Equal(GitService.RemoteReachability.Ok, s.Reach);
        Assert.Equal(1, s.Behind);
        AssertUserMetadataIntact(work);
    }

    [Fact]
    public void PullLeavesExistingRefsAndRemotesAlone()
    {
        using var t = new TempDir();
        var (origin, work) = MakeRepos(t.Path);
        PlantUserMetadata(work);

        string? err = new GitService(work, origin).Pull(out int pulled, out _, out _);

        Assert.Null(err);
        Assert.Equal(1, pulled);
        Assert.True(File.Exists(Path.Combine(work, "b.txt")));
        AssertUserMetadataIntact(work);
    }

    [Fact]
    public void PullKeepsUncommittedWork()
    {
        using var t = new TempDir();
        var (origin, work) = MakeRepos(t.Path);
        File.WriteAllText(Path.Combine(work, "a.txt"), "edited");
        File.WriteAllText(Path.Combine(work, "untracked.txt"), "mine");

        string? err = new GitService(work, origin).Pull(out _, out string? note, out bool attention);

        Assert.Null(err);
        Assert.False(attention, note);
        Assert.Equal("edited", File.ReadAllText(Path.Combine(work, "a.txt")));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(work, "untracked.txt")));
        Assert.True(File.Exists(Path.Combine(work, "b.txt")));
    }
}

// Shares the launched-process list with KillLaunchedGodotProcesses tests; do not run in parallel.
[Collection("TrackedGodotProcesses")]
public class LauncherChecksTests
{
    [Fact]
    public void InvalidUrlReturnsFalseWithReason()
    {
        Assert.False(LauncherProcess.TryOpenUrl("not a url", out string? error));
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.False(LauncherProcess.TryOpenUrl("file:///C:/Windows/win.ini", out string? fileError));
        Assert.False(string.IsNullOrWhiteSpace(fileError));
    }

    [Fact]
    public void SdkRequiresKnownMatchingVersions()
    {
        Assert.True(LauncherChecks.SdkMatches("4.4", "4.4"));
        Assert.False(LauncherChecks.SdkMatches("4.3", "4.4"));
        Assert.False(LauncherChecks.SdkMatches(null, null));
    }

    [Fact]
    public void FalloutInstallRequiresBothFiles()
    {
        using var t = new TempDir();
        Directory.CreateDirectory(Path.Combine(t.Path, "Data"));
        File.WriteAllText(Path.Combine(t.Path, "Fallout4.exe"), "");
        Assert.False(Fallout4Locator.IsValidInstall(t.Path));
        File.WriteAllText(Path.Combine(t.Path, "Data", "Fallout4.esm"), "");
        Assert.True(Fallout4Locator.IsValidInstall(t.Path));
        File.Delete(Path.Combine(t.Path, "Fallout4.exe"));
        Assert.False(Fallout4Locator.IsValidInstall(t.Path));
    }

    [Fact]
    public void PrebuiltRejectsMissingOrInvalidBinary()
    {
        using var t = new TempDir();
        string root = t.Path, radicle = Path.Combine(root, "native", "radicle"), bin = Path.Combine(radicle, "bin");
        Directory.CreateDirectory(bin);
        Directory.CreateDirectory(Path.Combine(root, "OpenCw.Papyrus"));
        File.WriteAllText(Path.Combine(root, "OpenCw.Papyrus", "RadiclePin.cs"), "const int AbiVersion = 42;");
        File.WriteAllText(Path.Combine(bin, "Radicle.props"), "props");
        var lines = new List<string>();
        Assert.False(LauncherChecks.ValidRadicle(root, radicle, lines.Add));
        Assert.Contains("is missing", Assert.Single(lines));
        string library = Path.Combine(bin, OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so");
        File.WriteAllText(library, "not a native library");
        lines.Clear();
        Assert.False(LauncherChecks.ValidRadicle(root, radicle, lines.Add));
        Assert.Contains("cannot be loaded", Assert.Single(lines));
    }

    [Fact]
    public void PinAndAbiComparison()
    {
        Assert.Equal(700633u, LauncherChecks.PinnedAbi("public const int AbiVersion = 700633;"));
        Assert.Equal(3u, LauncherChecks.PinnedAbi("const uint AbiVersion=3;"));
        Assert.Null(LauncherChecks.PinnedAbi("no pin here"));
        Assert.True(LauncherChecks.AbiMatches(5, 5));
        Assert.False(LauncherChecks.AbiMatches(5, 6));
        Assert.False(LauncherChecks.AbiMatches(null, null));
        Assert.False(LauncherChecks.AbiMatches(5, null));
    }

    [Fact]
    public void UnparsablePinIsRejectedWithReason()
    {
        using var t = new TempDir();
        Directory.CreateDirectory(Path.Combine(t.Path, "OpenCw.Papyrus"));
        File.WriteAllText(Path.Combine(t.Path, "OpenCw.Papyrus", "RadiclePin.cs"), "nothing");
        var lines = new List<string>();
        Assert.False(LauncherChecks.ValidRadicle(t.Path, Path.Combine(t.Path, "native", "radicle"), lines.Add));
        Assert.Contains("AbiVersion", Assert.Single(lines));
    }

    [Fact]
    public void ImmediateNonzeroExitFails()
    {
        var info = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", "/c exit 7")
            : new ProcessStartInfo("/bin/sh", "-c \"exit 7\"");
        info.UseShellExecute = false;
        Assert.Contains("code 7", Assert.Throws<InvalidOperationException>(() => LauncherChecks.StartEditor(info)).Message);
    }

    [Fact]
    public void PrebuiltAcceptsMatchingNativeAbi()
    {
        using var t = new TempDir();
        RequireStubRadicleTree(t, 701, 701, out string root, out string radicle);
        Assert.True(LauncherChecks.ValidRadicle(root, radicle));
    }

    [Fact]
    public void PrebuiltRejectsNativeAbiMismatch()
    {
        using var t = new TempDir();
        RequireStubRadicleTree(t, 701, 702, out string root, out string radicle);
        var lines = new List<string>();
        Assert.False(LauncherChecks.ValidRadicle(root, radicle, lines.Add));
        Assert.Contains("702", Assert.Single(lines));
        Assert.Contains("701", Assert.Single(lines));
    }

    [Fact]
    public void EnsureConvertedGdIgnoreProtectsExistingDirectoriesAndIsIdempotent()
    {
        using var t = new TempDir();
        string opencw = Path.Combine(t.Path, "opencw");
        Directory.CreateDirectory(opencw);
        File.WriteAllText(Path.Combine(opencw, "project.godot"), "");
        string converted = Path.Combine(opencw, "Converted");
        string assetsConverted = Path.Combine(opencw, "assets", "converted");
        string cache = Path.Combine(opencw, "cache");
        string screenshots = Path.Combine(opencw, "user_screenshots");
        Directory.CreateDirectory(converted);
        Directory.CreateDirectory(assetsConverted);
        Directory.CreateDirectory(cache);
        Directory.CreateDirectory(screenshots);

        int first = LauncherChecks.EnsureConvertedGdIgnore(t.Path);
        Assert.Equal(4, first);
        Assert.True(File.Exists(Path.Combine(converted, ".gdignore")));
        Assert.True(File.Exists(Path.Combine(assetsConverted, ".gdignore")));
        Assert.True(File.Exists(Path.Combine(cache, ".gdignore")));
        Assert.True(File.Exists(Path.Combine(screenshots, ".gdignore")));

        DateTime markerStamp = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        string existingMarker = Path.Combine(converted, ".gdignore");
        File.SetLastWriteTimeUtc(existingMarker, markerStamp);

        int second = LauncherChecks.EnsureConvertedGdIgnore(opencw);
        Assert.Equal(0, second);
        Assert.Equal(markerStamp, File.GetLastWriteTimeUtc(existingMarker));
    }

    [Fact]
    public void EnsureConvertedGdIgnoreDoesNotCreateMissingDirectories()
    {
        using var t = new TempDir();
        File.WriteAllText(Path.Combine(t.Path, "project.godot"), "");

        Assert.Equal(0, LauncherChecks.EnsureConvertedGdIgnore(t.Path));
        Assert.False(Directory.Exists(Path.Combine(t.Path, "Converted")));
        Assert.False(Directory.Exists(Path.Combine(t.Path, "cache")));
        Assert.False(Directory.Exists(Path.Combine(t.Path, "user_screenshots")));
        Assert.False(Directory.Exists(Path.Combine(t.Path, "assets")));
    }

    static void RequireStubRadicleTree(TempDir t, uint pinAbi, uint libAbi, out string root, out string radicle)
    {
        root = t.Path;
        radicle = Path.Combine(root, "native", "radicle");
        string bin = Path.Combine(radicle, "bin");
        Directory.CreateDirectory(bin);
        Directory.CreateDirectory(Path.Combine(root, "OpenCw.Papyrus"));
        File.WriteAllText(Path.Combine(root, "OpenCw.Papyrus", "RadiclePin.cs"), $"public const int AbiVersion = {pinAbi};");
        File.WriteAllText(Path.Combine(bin, "Radicle.props"), "props");
        string library = Path.Combine(bin, OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so");
        Assert.True(RadicleStubCompiler.TryCompile(library, libAbi),
            "This test requires a working cl, clang, or gcc to compile a Radicle ABI stub.");
    }
}

public sealed class OnboardingStoreTests
{
    static string TempFile() => Path.Combine(Path.GetTempPath(), "ge-onboard-" + Guid.NewGuid().ToString("N"), "onboarding.json");

    [Fact]
    public void LoadReturnsDefaultsWhenFileDoesNotExist()
    {
        string file = TempFile();
        try
        {
            var state = OnboardingStore.Load(file);
            Assert.Equal(5, state.Steps.Count);
            Assert.All(state.Steps, s => Assert.False(s.Done));
            Assert.Equal(2, state.Goals.Count);
        }
        finally
        {
            string? dir = Path.GetDirectoryName(file);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SaveAndLoadPreserveCheckedStepsAndCustomGoals()
    {
        string file = TempFile();
        try
        {
            var state = OnboardingStore.CreateDefault();
            OnboardingStore.ToggleStep(state, "clone", true);
            OnboardingStore.ToggleStep(state, "setup", true);
            OnboardingStore.AddGoal(state, "GARDEN-137: CellLightSet");
            string addedId = state.Goals.Last().Id;
            OnboardingStore.ToggleGoal(state, addedId, true);

            Assert.Null(OnboardingStore.Save(state, file));

            var reloaded = OnboardingStore.Load(file);
            Assert.True(reloaded.Steps.Single(s => s.Id == "clone").Done);
            Assert.True(reloaded.Steps.Single(s => s.Id == "setup").Done);
            Assert.False(reloaded.Steps.Single(s => s.Id == "pick-task").Done);

            var custom = reloaded.Goals.Single(g => g.Id == addedId);
            Assert.Equal("GARDEN-137: CellLightSet", custom.Title);
            Assert.True(custom.Done);

            OnboardingStore.ClearCompletedGoals(reloaded);
            Assert.DoesNotContain(reloaded.Goals, g => g.Done);
        }
        finally
        {
            string? dir = Path.GetDirectoryName(file);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void AddGoalIgnoresBlankTitlesAndLoadSurvivesCorruptJson()
    {
        string file = TempFile();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "{ not valid json");
            var recovered = OnboardingStore.Load(file);
            Assert.Equal(5, recovered.Steps.Count);
            Assert.True(recovered.LoadFailed);
            Assert.NotNull(OnboardingStore.Save(recovered, file));

            int before = recovered.Goals.Count;
            OnboardingStore.AddGoal(recovered, "   ");
            Assert.Equal(before, recovered.Goals.Count);
        }
        finally
        {
            string? dir = Path.GetDirectoryName(file);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}

internal static class RadicleStubCompiler
{
    internal static bool TryCompile(string outputLibrary, uint abi)
    {
        string work = Path.GetDirectoryName(outputLibrary)!;
        string sourceName = "radicle_abi_stub.c";
        File.WriteAllText(Path.Combine(work, sourceName), Source(abi));
        string libName = Path.GetFileName(outputLibrary);
        foreach (var (file, args) in Commands(work, libName, sourceName))
        {
            if (Run(file, args, work) == 0 && File.Exists(outputLibrary))
                return true;
        }
        return false;
    }

    static string Source(uint abi) => OperatingSystem.IsWindows()
        ? $"__declspec(dllexport) unsigned int radicle_abi_version(void) {{ return {abi}; }}\n"
        : $"unsigned int radicle_abi_version(void) __attribute__((visibility(\"default\")));\n"
          + $"unsigned int radicle_abi_version(void) {{ return {abi}; }}\n";

    static IEnumerable<(string File, string Args)> Commands(string work, string libName, string sourceName)
    {
        if (OperatingSystem.IsWindows())
        {
            string? vs = VsInstall();
            if (vs is not null)
            {
                string vcvars = Path.Combine(vs, "VC", "Auxiliary", "Build", "vcvars64.bat");
                if (File.Exists(vcvars))
                    yield return ("cmd.exe", $"/c \"\"{vcvars}\" >nul && cl /nologo /LD /Fe:{libName} {sourceName}\"");
            }
            foreach (string exe in new[] { "clang", "gcc" })
                yield return (exe, $"-shared -o {libName} {sourceName}");
        }
        else
        {
            foreach (string exe in new[] { "gcc", "clang" })
                yield return (exe, $"-shared -fPIC -o {libName} {sourceName}");
        }
    }

    static string? VsInstall()
    {
        string vswhere = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (!File.Exists(vswhere)) return null;
        using var p = Process.Start(new ProcessStartInfo(vswhere,
            "-latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath")
        { RedirectStandardOutput = true, UseShellExecute = false })!;
        string path = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        return p.ExitCode == 0 && Directory.Exists(path) ? path : null;
    }

    static int Run(string file, string args, string work)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = work,
            });
            if (p is null) return 1;
            p.WaitForExit(60_000);
            return p.ExitCode;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException) { return 1; }
    }
}

[CollectionDefinition("GitServiceStatics", DisableParallelization = true)]
public class GitServiceStaticsCollection { }

[Collection("GitServiceStatics")]
public class VerifyToGitTests : IDisposable
{
    sealed class FakeGitHub : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            string? auth = req.Headers.Authorization?.Parameter;
            string path = req.RequestUri!.AbsolutePath;
            if (auth != "fresh") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            if (path == "/user")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"login\":\"dev\"}") });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }
    }

    public VerifyToGitTests() => GitService.ResetTokenCache();
    public void Dispose() => GitService.ResetTokenCache();

    static UsernamePasswordCredentials Creds(GitService g) =>
        Assert.IsType<UsernamePasswordCredentials>(
            g.Credentials("https://github.com/x/y.git", "", SupportedCredentialTypes.UsernamePassword));

    [Fact]
    public void StaleStoredTokenIsReplacedByTheGhTokenForGitCallbacks()
    {
        var (state, _) = GitService.VerifyOrg(() => "stale", () => "fresh", new FakeGitHub());

        Assert.Equal(GitService.OrgState.Member, state);
        using var t = new TempDir();
        var c = Creds(new GitService(t.Path, "https://github.com/x/y.git"));
        Assert.Equal("fresh", c.Password);
        Assert.Equal("x-access-token", c.Username);
    }
}

public class EngineReleasesTests
{
    sealed class FakeReleasesApi : HttpMessageHandler
    {
        readonly Dictionary<string, (HttpStatusCode Status, string Body)> _routes;
        public List<string> RequestedPaths { get; } = new();

        public FakeReleasesApi(Dictionary<string, (HttpStatusCode Status, string Body)> routes) => _routes = routes;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            string path = req.RequestUri!.AbsolutePath;
            RequestedPaths.Add(path);
            if (_routes.TryGetValue(path, out var reply))
                return Task.FromResult(new HttpResponseMessage(reply.Status) { Content = new StringContent(reply.Body) });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") });
        }
    }

    static string ReleaseJson(string tag, string sdk, bool draft = false) =>
        $$"""{"tag_name":"{{tag}}","draft":{{(draft ? "true" : "false")}},"body":"Built by CI. .NET packages: {{sdk}}.","assets":[{"name":"godot-4.8.0-dev-double-mono-win64.zip","browser_download_url":"https://example.test/{{tag}}.zip"}]}""";

    [Fact]
    public void ResolvePicksPinnedTagWhenLatestIsNewer()
    {
        string pinned = ReleaseJson("engine-4.8.0-dev-be737f17d3", "4.8.0-dev-double.107");
        string latest = ReleaseJson("engine-4.8.0-dev-f8a4201324", "4.8.0-dev-double.234");
        using var api = new FakeReleasesApi(new Dictionary<string, (HttpStatusCode, string)>
        {
            ["/repos/G-A-R-D-E-N/godot/releases/latest"] = (HttpStatusCode.OK, latest),
            ["/repos/G-A-R-D-E-N/godot/releases/tags/engine-4.8.0-dev-be737f17d3"] = (HttpStatusCode.OK, pinned),
        });

        var release = EngineReleases.Resolve(
            EngineReleases.Project,
            "engine-4.8.0-dev-be737f17d3",
            "4.8.0-dev-double.107",
            out string? error,
            api);

        Assert.Null(error);
        Assert.NotNull(release);
        Assert.Equal("engine-4.8.0-dev-be737f17d3", release!.Tag);
        Assert.Equal("4.8.0-dev-double.107", release.SdkVersion);
        Assert.DoesNotContain("/repos/G-A-R-D-E-N/godot/releases/latest", api.RequestedPaths);
    }

    [Fact]
    public void ResolveFindsMatchingSdkInReleasesListWhenTagIsMissingOrStale()
    {
        string stale = ReleaseJson("engine-4.8.0-dev-aac4045503", "4.8.0-dev-double.96");
        string latest = ReleaseJson("engine-4.8.0-dev-f8a4201324", "4.8.0-dev-double.234");
        string draftMatch = ReleaseJson("engine-4.8.0-dev-draft00000", "4.8.0-dev-double.107", draft: true);
        string pinnedMatch = ReleaseJson("engine-4.8.0-dev-be737f17d3", "4.8.0-dev-double.107");
        string list = $"[{latest},{draftMatch},{pinnedMatch},{stale}]";

        using var api = new FakeReleasesApi(new Dictionary<string, (HttpStatusCode, string)>
        {
            ["/repos/G-A-R-D-E-N/godot/releases/tags/engine-4.8.0-dev-aac4045503"] = (HttpStatusCode.OK, stale),
            ["/repos/G-A-R-D-E-N/godot/releases"] = (HttpStatusCode.OK, list),
        });

        var fromStaleTag = EngineReleases.Resolve(
            EngineReleases.Project,
            "engine-4.8.0-dev-aac4045503",
            "4.8.0-dev-double.107",
            out string? err1,
            api);
        Assert.Null(err1);
        Assert.NotNull(fromStaleTag);
        Assert.Equal("engine-4.8.0-dev-be737f17d3", fromStaleTag!.Tag);

        var fromSdkOnly = EngineReleases.Resolve(
            EngineReleases.Project,
            null,
            "4.8.0-dev-double.107",
            out string? err2,
            api);
        Assert.Null(err2);
        Assert.NotNull(fromSdkOnly);
        Assert.Equal("engine-4.8.0-dev-be737f17d3", fromSdkOnly!.Tag);
    }

    [Fact]
    public void ResolveFailsClearlyWhenNoReleaseMatchesPinnedSdk()
    {
        string latest = ReleaseJson("engine-4.8.0-dev-f8a4201324", "4.8.0-dev-double.234");
        using var api = new FakeReleasesApi(new Dictionary<string, (HttpStatusCode, string)>
        {
            ["/repos/G-A-R-D-E-N/godot/releases"] = (HttpStatusCode.OK, $"[{latest}]"),
        });

        var release = EngineReleases.Resolve(
            EngineReleases.Project,
            null,
            "4.8.0-dev-double.999",
            out string? error,
            api);

        Assert.Null(release);
        Assert.NotNull(error);
        Assert.Contains("4.8.0-dev-double.999", error);
        Assert.Contains("4.8.0-dev-double.234", error);
    }

    [Fact]
    public void ResolveFallsBackToLatestWhenCheckoutHasNoPins()
    {
        string latest = ReleaseJson("engine-4.8.0-dev-f8a4201324", "4.8.0-dev-double.234");
        using var api = new FakeReleasesApi(new Dictionary<string, (HttpStatusCode, string)>
        {
            ["/repos/G-A-R-D-E-N/godot/releases/latest"] = (HttpStatusCode.OK, latest),
        });

        var release = EngineReleases.Resolve(EngineReleases.Project, null, null, out string? error, api);

        Assert.Null(error);
        Assert.NotNull(release);
        Assert.Equal("engine-4.8.0-dev-f8a4201324", release!.Tag);
    }

    [Fact]
    public void PinnedReleaseAndSdkAreReadFromCheckout()
    {
        using var t = new TempDir();
        File.WriteAllText(Path.Combine(t.Path, "OpenCommonwealth.csproj"), "<Project Sdk=\"Godot.NET.Sdk/4.8.0-dev-double.107\"></Project>");
        string feed = Path.Combine(t.Path, "nuget", "godot-double-precision");
        Directory.CreateDirectory(feed);
        File.WriteAllText(Path.Combine(feed, "ENGINE_RELEASE"), "engine-4.8.0-dev-be737f17d3\n");

        Assert.Equal("4.8.0-dev-double.107", EngineReleases.PinnedSdkVersion(t.Path));
        Assert.Equal("engine-4.8.0-dev-be737f17d3", EngineReleases.PinnedReleaseTag(t.Path));
    }

    [Fact]
    public void PinnedSdkIgnoresEditorRewriteOfCsproj()
    {
        using var t = new TempDir();
        string project = Path.Combine(t.Path, "opencw");
        Directory.CreateDirectory(project);
        string csproj = Path.Combine(project, "OpenCommonwealth.csproj");
        File.WriteAllText(csproj, "<Project Sdk=\"Godot.NET.Sdk/4.8.0-dev-double.107\"></Project>");
        Repository.Init(t.Path);
        using (var repo = new Repository(t.Path))
        {
            var signature = new Signature("Test", "test@example.invalid", DateTimeOffset.UtcNow);
            Commands.Stage(repo, "opencw/OpenCommonwealth.csproj");
            repo.Commit("pin", signature, signature);
        }

        File.WriteAllText(csproj, "<Project Sdk=\"Godot.NET.Sdk/4.8.0-dev-double.243\"></Project>");

        Assert.Equal("4.8.0-dev-double.107", EngineReleases.PinnedSdkVersion(project + Path.DirectorySeparatorChar));
        Assert.Equal("4.8.0-dev-double.243", EngineReleases.WorkingTreeSdkVersion(project + Path.DirectorySeparatorChar));

        File.Delete(csproj);

        Assert.Equal("4.8.0-dev-double.107", EngineReleases.PinnedSdkVersion(project));
        Assert.Null(EngineReleases.WorkingTreeSdkVersion(project));
    }

    [Theory]
    [InlineData("<!-- note --><Project Sdk='Godot.NET.Sdk/4.8.0-dev-double.243'></Project>", "4.8.0-dev-double.243")]
    [InlineData("\uFEFF<Project Sdk=\" Godot.NET.Sdk/4.8.0-dev-double.107 \"></Project>", "4.8.0-dev-double.107")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\"></Project>", null)]
    [InlineData("<Project Sdk=\"Godot.NET.Sdk/\"></Project>", null)]
    [InlineData("<Project Sdk=\"Godot.NET.Sdk/4.8.0-dev-double.107\">", null)]
    public void WorkingTreeSdkIsReadAsXml(string csproj, string? expected)
    {
        using var t = new TempDir();
        File.WriteAllText(Path.Combine(t.Path, "OpenCommonwealth.csproj"), csproj);

        Assert.Equal(expected, EngineReleases.WorkingTreeSdkVersion(t.Path));
    }
}

[CollectionDefinition("EngineReleaseCache", DisableParallelization = true)]
public class EngineReleaseCacheCollection { }

[Collection("EngineReleaseCache")]
public class EngineUpdaterTests : IDisposable
{
    const string OldSdk = "4.8.0-dev-double.107";
    const string NewSdk = "4.8.0-dev-double.303";
    const string OldTag = "engine-4.8.0-dev-be737f17d3";
    const string NewTag = "engine-4.8.0-dev-f8d641c610";

    sealed class CountingApi : HttpMessageHandler
    {
        readonly Func<HttpResponseMessage> _reply;
        readonly TimeSpan _delay;
        public int Calls;
        int _cancelled;
        public bool Cancelled => Volatile.Read(ref _cancelled) != 0;
        public CountingApi(Func<HttpResponseMessage> reply, TimeSpan? delay = null) { _reply = reply; _delay = delay ?? TimeSpan.Zero; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            try { if (_delay > TimeSpan.Zero) await Task.Delay(_delay, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { Volatile.Write(ref _cancelled, 1); throw; }
            return _reply();
        }
    }

    public EngineUpdaterTests() => EngineReleases.ResetLatestCache();
    public void Dispose() => EngineReleases.ResetLatestCache();

    static HttpResponseMessage Json(string tag, string sdk) => new(HttpStatusCode.OK)
    {
        Content = new StringContent($$"""{"tag_name":"{{tag}}","draft":false,"body":".NET packages: {{sdk}}.","assets":[{"name":"godot-4.8.0-dev-double-mono-win64.zip","browser_download_url":"https://example.test/a.zip"}]}"""),
    };

    static EngineReleases.Release Release(string tag, string? sdk) =>
        new(tag, new Dictionary<string, string> { ["a.zip"] = "https://example.test/a.zip" }, sdk);

    [Fact]
    public void LatestIsDetectedWhenInstalledEngineIsOlder()
    {
        var api = new CountingApi(() => Json(NewTag, NewSdk));
        var latest = EngineReleases.LatestCached(out string? error, handler: api);
        Assert.Null(error);
        Assert.Equal(NewTag, latest!.Tag);
        Assert.True(EngineReleases.IsNewer(OldTag, OldSdk, latest) && EngineReleases.IsNewer(null, OldSdk, latest));
        Assert.False(EngineReleases.IsNewer(NewTag, NewSdk, latest) || EngineReleases.IsNewer(null, "4.8.0-dev-double.310", latest));
    }

    [Fact]
    public void SameSdkWithDifferentTagIsAnUpdateButUnknownTagIsNot()
    {
        var latest = Release(NewTag, NewSdk);
        Assert.True(EngineReleases.IsNewer(OldTag, NewSdk, latest) && EngineReleases.IsNewer(OldTag, null, Release(NewTag, null)));
        Assert.False(EngineReleases.IsNewer(null, NewSdk, latest) || EngineReleases.IsNewer(null, null, latest));
    }

    [Fact]
    public void LatestCheckIsCachedSoItIsNotRepeatedPerCheck()
    {
        var api = new CountingApi(() => Json(NewTag, NewSdk));
        EngineReleases.LatestCached(out _, handler: api);
        EngineReleases.LatestCached(out _, handler: api);
        Assert.Equal(1, api.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public void ApiErrorsFallBackToNoLatestWithoutThrowing(HttpStatusCode status)
    {
        var api = new CountingApi(() => new HttpResponseMessage(status) { Content = new StringContent("{}") });
        var latest = EngineReleases.LatestCached(out string? error, handler: api);

        Assert.Null(latest);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void UnreachableGithubFallsBackAndTheFailureIsCached()
    {
        var api = new CountingApi(() => throw new HttpRequestException("offline"));
        Assert.Null(EngineReleases.LatestCached(out string? error, handler: api));
        Assert.Contains("offline", error);
        Assert.Null(EngineReleases.LatestCached(out _, handler: api));
        Assert.Equal(1, api.Calls);
    }

    [Fact]
    public void ShortTtlExpiresCachedFailurePromptly()
    {
        int calls = 0;
        var api = new CountingApi(() => Interlocked.Increment(ref calls) == 1 ? throw new HttpRequestException("offline") : Json(NewTag, NewSdk));
        Assert.Null(EngineReleases.LatestCached(out _, ttl: TimeSpan.FromMilliseconds(20), handler: api));
        Thread.Sleep(50);
        var recovered = EngineReleases.LatestCached(out string? error, ttl: TimeSpan.FromMilliseconds(20), handler: api);
        Assert.Null(error);
        Assert.NotNull(recovered);
        Assert.Equal(2, api.Calls);
    }

    [Fact]
    public void SlowGithubIsAbandonedAfterTheTimeout()
    {
        var api = new CountingApi(() => Json(NewTag, NewSdk), TimeSpan.FromSeconds(3));
        var started = DateTime.UtcNow;
        Assert.Null(EngineReleases.LatestCached(out string? error, timeout: TimeSpan.FromMilliseconds(150), handler: api));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
        Assert.True(api.Cancelled);
        Assert.Contains("in time", error);
    }

    sealed record Layout(string Root, string Exe, string Nuget);

    static string WriteMockEngine(string dir, string tag, string sdk, bool hasEditor = true)
    {
        string tools = Path.Combine(dir, "GodotSharp", "Tools", "nupkgs");
        Directory.CreateDirectory(tools);
        foreach (string id in new[] { "Godot.NET.Sdk", "Godot.SourceGenerators", "GodotSharp", "GodotSharpEditor" })
            if (hasEditor || id != "GodotSharpEditor") File.WriteAllText(Path.Combine(tools, $"{id}.{sdk}.nupkg"), "new-" + id);
        File.WriteAllText(Path.Combine(dir, EngineInstaller.ReleaseMarker), tag + "\n");
        return Path.Combine(dir, "godot.exe");
    }

    static Layout MakeCheckout(TempDir t, bool engineHasNew = true)
    {
        string root = Path.Combine(t.Path, "opencw");
        string nuget = Path.Combine(root, "nuget", "godot-double-precision");
        Directory.CreateDirectory(nuget);
        File.WriteAllText(Path.Combine(root, "OpenCommonwealth.csproj"), $"﻿<Project Sdk=\"Godot.NET.Sdk/{OldSdk}\"><PropertyGroup/></Project>");
        File.WriteAllText(Path.Combine(nuget, "ENGINE_RELEASE"), OldTag + "\n");
        foreach (string id in new[] { "Godot.NET.Sdk", "Godot.SourceGenerators", "GodotSharp", "GodotSharpEditor" })
            File.WriteAllText(Path.Combine(nuget, $"{id}.{OldSdk}.nupkg"), "old");
        File.WriteAllText(Path.Combine(nuget, "Other.1.0.nupkg"), "keep");
        return new Layout(root + Path.DirectorySeparatorChar, WriteMockEngine(Path.Combine(t.Path, "engine"), NewTag, NewSdk, engineHasNew), nuget);
    }

    [Fact]
    public void SyncAddsNewNupkgsKeepsOldOnesWritesPinAndUpdatesCsproj()
    {
        using var t = new TempDir();
        var l = MakeCheckout(t);
        var log = new List<string>();

        Assert.Null(EngineInstaller.SyncCheckoutNugetAndPin(l.Root, l.Exe, NewTag, NewSdk, log.Add));

        foreach (string id in new[] { "Godot.NET.Sdk", "Godot.SourceGenerators", "GodotSharp", "GodotSharpEditor" })
        {
            Assert.True(File.Exists(Path.Combine(l.Nuget, $"{id}.{OldSdk}.nupkg")));
            Assert.Equal("new-" + id, Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(l.Nuget, $"{id}.{NewSdk}.nupkg"))));
        }
        Assert.True(File.Exists(Path.Combine(l.Nuget, "Other.1.0.nupkg")));
        Assert.Equal(NewTag, EngineReleases.PinnedReleaseTag(l.Root));
        Assert.Equal(NewSdk, EngineReleases.WorkingTreeSdkVersion(l.Root));
        byte[] csproj = File.ReadAllBytes(Path.Combine(l.Root, "OpenCommonwealth.csproj"));
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, csproj[..3]);
        Assert.Contains(log, m => m.Contains("synced"));
        Assert.Equal(NewTag + "\n", Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(l.Nuget, "ENGINE_RELEASE"))));
    }

    [Fact]
    public void SyncWithoutSdkVersionReadsItFromTheEngine()
    {
        using var t = new TempDir();
        var l = MakeCheckout(t);

        Assert.Null(EngineInstaller.SyncCheckoutNugetAndPin(l.Root, l.Exe, NewTag, null, _ => { }));
        Assert.Equal(NewSdk, EngineReleases.WorkingTreeSdkVersion(l.Root));
    }

    [Fact]
    public void SyncChangesNothingWhenTheEngineLacksAPackage()
    {
        using var t = new TempDir();
        var l = MakeCheckout(t, engineHasNew: false);

        string? error = EngineInstaller.SyncCheckoutNugetAndPin(l.Root, l.Exe, NewTag, NewSdk, _ => { });

        Assert.Contains("GodotSharpEditor", error);
        Assert.Equal(OldSdk, EngineReleases.WorkingTreeSdkVersion(l.Root));
        Assert.Equal(OldTag, EngineReleases.PinnedReleaseTag(l.Root));
        foreach (string id in new[] { "Godot.NET.Sdk", "Godot.SourceGenerators", "GodotSharp", "GodotSharpEditor" })
            Assert.False(File.Exists(Path.Combine(l.Nuget, $"{id}.{NewSdk}.nupkg")));
        Assert.True(File.Exists(Path.Combine(l.Nuget, $"GodotSharp.{OldSdk}.nupkg")));
    }

    [Fact]
    public void SyncRollsBackNupkgsAndCsprojWhenPinWriteFails()
    {
        using var t = new TempDir();
        var l = MakeCheckout(t);
        string csprojPath = Path.Combine(l.Root, "OpenCommonwealth.csproj"), releasePath = Path.Combine(l.Nuget, "ENGINE_RELEASE");
        byte[] originalCsproj = File.ReadAllBytes(csprojPath), originalRelease = File.ReadAllBytes(releasePath);
        string[] ids = { "Godot.NET.Sdk", "Godot.SourceGenerators", "GodotSharp", "GodotSharpEditor" };
        var originalOldNupkgs = ids.ToDictionary(id => id, id => File.ReadAllBytes(Path.Combine(l.Nuget, $"{id}.{OldSdk}.nupkg")));
        string blockedNupkg = Path.Combine(l.Nuget, $"GodotSharpEditor.{NewSdk}.nupkg");
        Directory.CreateDirectory(blockedNupkg);

        Assert.False(string.IsNullOrEmpty(EngineInstaller.SyncCheckoutNugetAndPin(l.Root, l.Exe, NewTag, NewSdk, _ => { })));
        Assert.Equal(OldSdk, EngineReleases.WorkingTreeSdkVersion(l.Root));
        Assert.Equal(originalCsproj, File.ReadAllBytes(csprojPath));
        Assert.Equal(originalRelease, File.ReadAllBytes(releasePath));
        Assert.True(Directory.Exists(blockedNupkg) && !File.Exists(blockedNupkg));
        foreach (string id in ids)
        {
            if (id != "GodotSharpEditor") Assert.False(File.Exists(Path.Combine(l.Nuget, $"{id}.{NewSdk}.nupkg")));
            Assert.Equal(originalOldNupkgs[id], File.ReadAllBytes(Path.Combine(l.Nuget, $"{id}.{OldSdk}.nupkg")));
        }
        Assert.Empty(Directory.EnumerateFiles(l.Nuget, "*.tmp"));
        Assert.Empty(Directory.EnumerateFiles(l.Nuget, "*.bak"));
        Assert.Empty(Directory.EnumerateFiles(l.Root, "*.tmp"));
        Assert.Empty(Directory.EnumerateFiles(l.Root, "*.bak"));

        string pinTarget = Path.Combine(t.Path, "pin"), pinBak = pinTarget + ".bak", blockedTarget = Path.Combine(t.Path, "blocked"), blockedBak = blockedTarget + ".bak";
        File.WriteAllText(pinTarget, NewTag); File.WriteAllText(pinBak, OldTag);
        Directory.CreateDirectory(blockedTarget); File.WriteAllText(blockedBak, "orig");
        Assert.NotNull(EngineInstaller.RollbackSync(new() { (pinTarget, pinBak), (blockedTarget, blockedBak) }));
        Assert.Equal(OldTag, Encoding.UTF8.GetString(File.ReadAllBytes(pinTarget)));
        Assert.False(File.Exists(pinBak));
        Assert.Equal("orig", Encoding.UTF8.GetString(File.ReadAllBytes(blockedBak)));
    }

    [Fact]
    public void SyncAndLatestRefuseDowngradesIncludingCrossPrefixVersions()
    {
        using var t = new TempDir();
        var l = MakeCheckout(t);
        Assert.Null(EngineInstaller.SyncCheckoutNugetAndPin(l.Root, l.Exe, NewTag, NewSdk, _ => { }));
        string oldExe = WriteMockEngine(Path.Combine(t.Path, "old-engine"), "engine-4.7-old", "4.7.0-dev-double.999");
        string customExe = WriteMockEngine(Path.Combine(t.Path, "custom-engine"), "engine-custom", "custom-sdk");
        Assert.Contains("downgrade", EngineInstaller.SyncCheckoutNugetAndPin(l.Root, oldExe, "engine-4.7-old", "4.7.0-dev-double.999", _ => { }));
        Assert.Contains("downgrade", EngineInstaller.SyncCheckoutNugetAndPin(l.Root, oldExe, "engine-4.7-old", null, _ => { }));
        Assert.NotNull(EngineInstaller.SyncCheckoutNugetAndPin(l.Root, l.Exe, "engine-4.7-old", "4.7.0-dev-double.999", _ => { }));
        Assert.NotNull(EngineInstaller.SyncCheckoutNugetAndPin(l.Root, customExe, "engine-custom", "custom-sdk", _ => { }));
        Assert.Equal(NewSdk, EngineReleases.WorkingTreeSdkVersion(l.Root));
        Assert.Equal(NewTag, EngineReleases.PinnedReleaseTag(l.Root));
        Assert.False(File.Exists(Path.Combine(l.Nuget, "Godot.NET.Sdk.4.7.0-dev-double.999.nupkg")));

        string dir = WriteMockEngine(Path.Combine(t.Path, "engine-out"), NewTag, NewSdk);
        dir = Path.GetDirectoryName(dir)!;
        File.WriteAllText(Path.Combine(dir, "godot.exe"), "keep-exe");
        var log = new List<string>();
        Assert.Null(EngineInstaller.DownloadLatest(l.Root, Path.Combine(t.Path, "engine.cfg"), ref dir, log.Add, Release("engine-4.7-old", "4.7.0-dev-double.999")));
        Assert.Contains(log, m => m.Contains("downgrade"));
        Assert.Null(EngineInstaller.DownloadLatest(l.Root, Path.Combine(t.Path, "engine.cfg"), ref dir, log.Add, Release("engine-custom", "custom-sdk")));
        Assert.Equal("keep-exe", Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dir, "godot.exe"))));
        Assert.Equal(NewTag + "\n", Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dir, EngineInstaller.ReleaseMarker))));
        Assert.Equal(NewSdk, EngineReleases.WorkingTreeSdkVersion(l.Root));
        Assert.False(EngineInstaller.ValidateStagedSdk(Path.GetDirectoryName(oldExe)!, "engine-4.7-old", NewSdk, log.Add));
        Assert.True(EngineInstaller.ValidateStagedSdk(Path.GetDirectoryName(l.Exe)!, NewTag, OldSdk, log.Add));
        const string crashTok = "0123456789abcdef0123456789abcdef";
        File.WriteAllText(Path.Combine(l.Nuget, $"ENGINE_RELEASE.{crashTok}.bak"), OldTag + "\n");
        File.WriteAllText(Path.Combine(l.Nuget, $"ENGINE_RELEASE.{crashTok}.tmp"), "stale");
        Assert.Null(EngineInstaller.SyncCheckoutNugetAndPin(l.Root, l.Exe, NewTag, NewSdk, _ => { }));
        Assert.Empty(Directory.EnumerateFiles(l.Nuget, "*.tmp"));
        Assert.Empty(Directory.EnumerateFiles(l.Nuget, "*.bak"));

        Assert.Equal(EngineInstaller.SyncState.Downgrade, EngineInstaller.CheckoutSyncState(l.Root, l.Exe, "4.9.0-dev-double.1", NewSdk));
        Assert.Equal(EngineInstaller.SyncState.Downgrade, EngineInstaller.CheckoutSyncState(l.Root, l.Exe, "custom-sdk", NewSdk));
        Assert.Equal(EngineInstaller.SyncState.NotSynced, EngineInstaller.CheckoutSyncState(l.Root, l.Exe, NewSdk.ToUpperInvariant(), NewSdk));
        Assert.True(EngineReleases.IsDowngrade("4.7.0-dev-double.999", "4.8.0-dev-double.100") && EngineReleases.IsNewerSdk("4.9.0-dev-double.1", "4.8.0-dev-double.999"));
        Assert.True(EngineReleases.IsNewerSdk("4.8.0-rc-double.108", "4.8.0-dev-double.108") && !EngineReleases.IsDowngrade("4.8.0-rc-double.108", "4.8.0-dev-double.108"));
        Assert.True(EngineReleases.IsDowngrade("4.8.0-dev-double.108", "4.8.0-rc-double.108") && !EngineReleases.IsNewerSdk("4.8.0-dev-double.108", "4.8.0-rc-double.108"));
        Assert.False(EngineReleases.IsNewerSdk("4.8.0-dev-double.108", "4.8.0-dev-single.108"));
        Assert.False(EngineReleases.IsNewerSdk("custom-sdk", NewSdk) || EngineReleases.IsDowngrade("custom-sdk", NewSdk));
    }

    [Fact]
    public void SyncedCheckoutIsRecognisedBeforeItIsCommitted()
    {
        using var t = new TempDir();
        var l = MakeCheckout(t);
        Assert.Null(EngineInstaller.SyncCheckoutNugetAndPin(l.Root, l.Exe, NewTag, NewSdk, _ => { }));
        Assert.Equal(EngineInstaller.SyncState.Synced, EngineInstaller.CheckoutSyncState(l.Root, l.Exe, OldSdk, NewSdk));
    }

    [Fact]
    public void SyncStateCatchesDowngradesMissingPackagesAndForeignEditors()
    {
        using var t = new TempDir();
        var l = MakeCheckout(t);
        Assert.Null(EngineInstaller.SyncCheckoutNugetAndPin(l.Root, l.Exe, NewTag, NewSdk, _ => { }));
        Assert.Equal(EngineInstaller.SyncState.Downgrade, EngineInstaller.CheckoutSyncState(l.Root, l.Exe, "4.8.0-dev-double.400", NewSdk));
        File.Delete(Path.Combine(l.Nuget, $"GodotSharpEditor.{NewSdk}.nupkg"));
        Assert.Equal(EngineInstaller.SyncState.MissingPackages, EngineInstaller.CheckoutSyncState(l.Root, l.Exe, OldSdk, NewSdk));
        File.WriteAllText(Path.Combine(l.Nuget, "ENGINE_RELEASE"), OldTag);
        Assert.Equal(EngineInstaller.SyncState.NotSynced, EngineInstaller.CheckoutSyncState(l.Root, l.Exe, OldSdk, NewSdk));
        Assert.Equal(EngineInstaller.SyncState.NotSynced, EngineInstaller.CheckoutSyncState(l.Root, l.Exe, OldSdk, null));
        Assert.Equal(EngineInstaller.SyncState.NotSynced, EngineInstaller.CheckoutSyncState(l.Root, l.Exe, OldSdk, OldSdk));
    }
}
