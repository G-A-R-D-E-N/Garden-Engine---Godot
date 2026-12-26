using System.Diagnostics;
using Xunit;

namespace OpenCommonwealth.Launcher.Tests;

public sealed class LauncherEnforcementAndSyncTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "garden-sync-tests-" + Guid.NewGuid().ToString("N"));

    public LauncherEnforcementAndSyncTests() => Directory.CreateDirectory(_tempRoot);

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace.WriteLine($"Test temp cleanup skipped: {ex.Message}"); }
    }

    [Fact]
    public void LauncherSession_CreateAndValidate_SucceedsWithLivePid()
    {
        string sessionDir = Path.Combine(_tempRoot, "session-ok");
        var psi = new ProcessStartInfo("godot");
        var sync = new RepoSyncSnapshot { Branch = "main", HeadSha = "abcdef123456", RemoteMainSha = "abcdef123456", IsMainBranch = true };

        var payload = LauncherSession.CreateAndApply(psi, sync, sessionDir);
        var check = LauncherSession.Validate(k => psi.Environment.TryGetValue(k, out var v) ? v : null, _ => true);

        Assert.True(check.IsValid);
        Assert.NotNull(check.Payload);
        Assert.Equal(payload.Nonce, check.Payload!.Nonce);
        Assert.Equal("main", check.Payload.Branch);
        Assert.True(File.Exists(psi.Environment[LauncherSession.SessionEnvVar]));
    }

    [Fact]
    public void LauncherSession_ConcurrentLaunches_UseDistinctSessionFiles()
    {
        string sessionDir = Path.Combine(_tempRoot, "session-concurrent");
        var editorPsi = new ProcessStartInfo("godot");
        var playPsi = new ProcessStartInfo("godot");

        LauncherSession.CreateAndApply(editorPsi, null, sessionDir);
        LauncherSession.CreateAndApply(playPsi, null, sessionDir);

        Assert.NotEqual(editorPsi.Environment[LauncherSession.SessionEnvVar], playPsi.Environment[LauncherSession.SessionEnvVar]);
        Assert.True(LauncherSession.Validate(k => editorPsi.Environment.TryGetValue(k, out var v) ? v : null, _ => true).IsValid);
        Assert.True(LauncherSession.Validate(k => playPsi.Environment.TryGetValue(k, out var v) ? v : null, _ => true).IsValid);
    }

    [Fact]
    public void LauncherSession_Validate_RefusesMissingEnv()
    {
        var check = LauncherSession.Validate(_ => null, _ => true);
        Assert.False(check.IsValid);
    }

    [Fact]
    public void LauncherSession_Validate_RefusesBadNonce()
    {
        string sessionDir = Path.Combine(_tempRoot, "session-nonce");
        var psi = new ProcessStartInfo("godot");
        LauncherSession.CreateAndApply(psi, null, sessionDir);
        psi.Environment[LauncherSession.NonceEnvVar] = "wrong-nonce";

        var check = LauncherSession.Validate(k => psi.Environment.TryGetValue(k, out var v) ? v : null, _ => true);
        Assert.False(check.IsValid);
    }

    [Fact]
    public void LauncherSession_Validate_RefusesDeadPidPastGraceWindow()
    {
        string sessionDir = Path.Combine(_tempRoot, "session-dead");
        var psi = new ProcessStartInfo("godot");
        var oldStart = DateTimeOffset.UtcNow.AddMinutes(-5);
        LauncherSession.CreateAndApply(psi, null, sessionDir, pidOverride: 999999, startedUtcOverride: oldStart);

        var check = LauncherSession.Validate(
            k => psi.Environment.TryGetValue(k, out var v) ? v : null,
            isProcessAlive: _ => false,
            nowUtc: DateTimeOffset.UtcNow);
        Assert.False(check.IsValid);
    }

    [Fact]
    public void BuildStartInfos_StampLauncherSessionEnvironment()
    {
        string sessionDir = Path.Combine(_tempRoot, "session-psi");
        var sync = new RepoSyncSnapshot { Branch = "main", HeadSha = "1234567", RemoteMainSha = "1234567", IsMainBranch = true };

        var inherited = new System.Diagnostics.ProcessStartInfo("godot.exe");
        inherited.Environment[LauncherSession.UngatedEnvVar] = "1";
        LauncherSession.CreateAndApply(inherited, sync, sessionDir);
        Assert.False(inherited.Environment.ContainsKey(LauncherSession.UngatedEnvVar));

        var gamePsi = LauncherChecks.BuildGameStartInfo("godot.exe", _tempRoot, captureOutput: true, sync: sync, sessionDir: sessionDir);
        var convPsi = GameCacheIntegrity.BuildConvertStartInfo(new ConvertStartRequest
        {
            Godot = "godot.exe", ProjectDir = _tempRoot, Fallout4Dir = _tempRoot, CacheDir = Path.Combine(_tempRoot, "gc"), Sync = sync, SessionDir = sessionDir,
            ResolveGardenConvert = _ => Path.Combine(_tempRoot, "bin", GameCacheIntegrity.GardenConvertExeName),
            SupportsStagesMode = _ => true,
        });

        Assert.True(gamePsi.Environment.ContainsKey(LauncherSession.PidEnvVar));
        Assert.True(gamePsi.Environment.ContainsKey(LauncherSession.SessionEnvVar));
        Assert.True(gamePsi.Environment.ContainsKey(LauncherSession.NonceEnvVar));
        Assert.True(convPsi.Environment.ContainsKey(LauncherSession.NonceEnvVar));
    }

    [Fact]
    public void RepoSyncGate_MainBehindClean_BlocksThenFastForwards()
    {
        var (remote, local) = CreateRemoteAndClone("main-ff");
        AddCommitOnRemote(remote, "upstream.txt", "from upstream", "upstream commit");

        var before = RepoSyncGate.Inspect(local, fetchRemote: true);
        var decision = RepoSyncGate.Evaluate(before);
        Assert.Equal(SyncGateOutcome.BlockMainFastForward, decision.Outcome);
        Assert.False(decision.CanPlay);

        var result = RepoSyncGate.SyncSafe(local, userSlug: "tester");
        Assert.True(result.Success, result.Message);
        Assert.NotNull(result.BackupRef);
        Assert.Equal(0, result.After.BehindMain);
        Assert.True(File.Exists(Path.Combine(local, "upstream.txt")));
        Assert.True(RepoSyncGate.Evaluate(result.After).CanPlay);
    }

    [Fact]
    public void RepoSyncGate_MainBehindWithDirtyFile_PreservesWorkOnWipBranchAndSyncsMain()
    {
        var (remote, local) = CreateRemoteAndClone("main-dirty");
        AddCommitOnRemote(remote, "upstream.txt", "upstream v2", "upstream commit");

        string dirtyPath = Path.Combine(local, "my_notes.txt");
        File.WriteAllText(dirtyPath, "precious local work");

        var before = RepoSyncGate.Inspect(local, fetchRemote: true);
        Assert.Equal(SyncGateOutcome.BlockMainPreserveLocal, RepoSyncGate.Evaluate(before).Outcome);

        var result = RepoSyncGate.SyncSafe(local, userSlug: "tester");
        Assert.True(result.Success, result.Message);
        Assert.NotNull(result.WipBranch);
        Assert.NotNull(result.BackupRef);
        Assert.Equal("main", result.After.Branch);
        Assert.Equal(0, result.After.BehindMain);
        Assert.True(File.Exists(Path.Combine(local, "upstream.txt")));

        string preserved = Git(local, "show", $"{result.WipBranch}:my_notes.txt");
        Assert.Equal("precious local work", preserved.Trim());
    }

    [Fact]
    public void RepoSyncGate_MainBehindWithLocalCommit_PreservesCommitOnWipBranchAndSyncsMain()
    {
        var (remote, local) = CreateRemoteAndClone("main-ahead");
        AddCommitOnRemote(remote, "upstream.txt", "upstream commit", "upstream");

        File.WriteAllText(Path.Combine(local, "local_feature.txt"), "committed locally on main");
        Git(local, "add", "local_feature.txt");
        Git(local, "commit", "-m", "local main commit");

        var before = RepoSyncGate.Inspect(local, fetchRemote: true);
        Assert.Equal(SyncGateOutcome.BlockMainPreserveLocal, RepoSyncGate.Evaluate(before).Outcome);

        var result = RepoSyncGate.SyncSafe(local, userSlug: "tester");
        Assert.True(result.Success, result.Message);
        Assert.NotNull(result.WipBranch);
        Assert.Equal("main", result.After.Branch);
        Assert.Equal(0, result.After.BehindMain);
        Assert.Equal(0, result.After.AheadMain);

        string preserved = Git(local, "show", $"{result.WipBranch}:local_feature.txt");
        Assert.Equal("committed locally on main", preserved.Trim());
    }

    [Fact]
    public void RepoSyncGate_FeatureBranchBehindOverThreshold_BlocksThenMergesSafelyWithBackupRef()
    {
        var (remote, local) = CreateRemoteAndClone("feat-merge");
        Git(local, "checkout", "-b", "feat/my-work");
        File.WriteAllText(Path.Combine(local, "feat.txt"), "feature change");

        for (int i = 1; i <= 6; i++)
            AddCommitOnRemote(remote, $"up_{i}.txt", $"commit {i}", $"upstream {i}");

        var before = RepoSyncGate.Inspect(local, fetchRemote: true);
        Assert.Equal(6, before.BehindMain);
        Assert.Equal(SyncGateOutcome.BlockFeatureMerge, RepoSyncGate.Evaluate(before).Outcome);

        var result = RepoSyncGate.SyncSafe(local, userSlug: "tester");
        Assert.True(result.Success, result.Message);
        Assert.NotNull(result.BackupRef);
        Assert.Equal("feat/my-work", result.After.Branch);
        Assert.Equal(0, result.After.BehindMain);
        Assert.True(File.Exists(Path.Combine(local, "feat.txt")));
        Assert.True(File.Exists(Path.Combine(local, "up_6.txt")));
        Assert.False(string.IsNullOrWhiteSpace(Git(local, "rev-parse", "--verify", result.BackupRef!)));
    }

    [Fact]
    public void RepoSyncGate_FeatureBranchMergeConflict_AbortsCleanlyWithZeroDataLoss()
    {
        var (remote, local) = CreateRemoteAndClone("feat-conflict");
        Git(local, "checkout", "-b", "feat/conflict");
        File.WriteAllText(Path.Combine(local, "README.md"), "local conflicting content\n");
        Git(local, "add", "README.md");
        Git(local, "commit", "-m", "local edit");

        for (int i = 1; i <= 6; i++)
            AddCommitOnRemote(remote, "README.md", $"remote edit {i}\n", $"upstream {i}");

        var result = RepoSyncGate.SyncSafe(local, userSlug: "tester");
        Assert.False(result.Success);
        Assert.NotNull(result.BackupRef);
        Assert.Contains("aborted", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("local conflicting content", Git(local, "show", "HEAD:README.md").Trim());
        Assert.Equal("", Git(local, "status", "--porcelain").Trim());
        Assert.False(File.Exists(Path.Combine(local, ".git", "MERGE_HEAD")));
    }

    [Fact]
    public void RepoSyncGate_OfflineRemote_AllowsLaunchWithOfflineFlag()
    {
        var (_, local) = CreateRemoteAndClone("offline");
        Git(local, "remote", "set-url", "origin", Path.Combine(_tempRoot, "missing-remote.git"));

        var snap = RepoSyncGate.Inspect(local, fetchRemote: true);
        var decision = RepoSyncGate.Evaluate(snap);

        Assert.True(snap.Offline);
        Assert.Equal(SyncGateOutcome.AllowOffline, decision.Outcome);
        Assert.True(decision.CanPlay);
    }

    [Fact]
    public void RepoSyncGate_IgnoredFileCollisionOnUpstream_RefusesSyncAndPreservesLocalBytes()
    {
        var (remote, local) = CreateRemoteAndClone("ignored-collision");
        File.WriteAllText(Path.Combine(local, ".gitignore"), "settings.user\n");
        Git(local, "add", ".gitignore");
        Git(local, "commit", "-m", "ignore settings.user");
        Git(local, "push", "origin", "main");

        File.WriteAllText(Path.Combine(local, "settings.user"), "local user secret");
        AddCommitOnRemote(remote, "settings.user", "upstream overwrite", "track settings.user");

        var result = RepoSyncGate.SyncSafe(local, userSlug: "tester");
        Assert.False(result.Success);
        Assert.Contains("settings.user", result.Message, StringComparison.OrdinalIgnoreCase);
        using var reader = File.OpenText(Path.Combine(local, "settings.user"));
        Assert.Equal("local user secret", reader.ReadToEnd().Trim());
    }

    [Fact]
    public void RepoSyncGate_StagedProtectedPath_RefusesSyncAndLeavesFileUntouched()
    {
        var (remote, local) = CreateRemoteAndClone("staged-protected");
        AddCommitOnRemote(remote, "upstream.txt", "upstream change", "upstream");

        string cacheDir = Path.Combine(local, "GameCache");
        Directory.CreateDirectory(cacheDir);
        string cacheFile = Path.Combine(cacheDir, "x.bin");
        File.WriteAllText(cacheFile, "cache bytes");
        Git(local, "add", "-f", "GameCache/x.bin");

        var result = RepoSyncGate.SyncSafe(local, userSlug: "tester");
        Assert.False(result.Success);
        Assert.Contains("GameCache", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(cacheFile));
    }

    [Fact]
    public void RepoSyncGate_DirtyCSharpOnMain_FlagsCSharpChangedEvenIfUpstreamOnlyChangedDocs()
    {
        var (remote, local) = CreateRemoteAndClone("dirty-cs");
        AddCommitOnRemote(remote, "README.md", "docs update\n", "docs only");

        File.WriteAllText(Path.Combine(local, "Sample.cs"), "public class Sample {}");

        var result = RepoSyncGate.SyncSafe(local, userSlug: "tester");
        Assert.True(result.Success, result.Message);
        Assert.True(result.CSharpChanged);
    }

    [Fact]
    public async Task SyncHeartbeat_NoOpWithoutUrlAndRefusesHttpWithToken()
    {
        var snap = new RepoSyncSnapshot { Branch = "main", HeadSha = "1234567", RemoteMainSha = "1234567", IsMainBranch = true };
        Assert.False(await SyncHeartbeat.SendAsync(_tempRoot, snap, "open", hubUrlOverride: ""));

        using var failingHandler = new FailingHttpHandler();
        Assert.False(await SyncHeartbeat.SendAsync(_tempRoot, snap, "play", hubUrlOverride: "http://127.0.0.1:9", handler: failingHandler));
        Assert.False(await SyncHeartbeat.SendAsync(_tempRoot, snap, "play", hubUrlOverride: "http://example.com", handler: failingHandler, hubTokenOverride: "secret-token"));
    }

    private (string Remote, string Local) CreateRemoteAndClone(string name)
    {
        string baseDir = Path.Combine(_tempRoot, name);
        string remote = Path.Combine(baseDir, "remote.git");
        string seed = Path.Combine(baseDir, "seed");
        string local = Path.Combine(baseDir, "local");
        Directory.CreateDirectory(remote);
        Directory.CreateDirectory(seed);

        Git(remote, "init", "--bare");
        Git(seed, "init", "-b", "main");
        ConfigureIdentity(seed);
        File.WriteAllText(Path.Combine(seed, "README.md"), "initial\n");
        Git(seed, "add", "README.md");
        Git(seed, "commit", "-m", "initial commit");
        Git(seed, "remote", "add", "origin", remote);
        Git(seed, "push", "-u", "origin", "main");
        Git(remote, "symbolic-ref", "HEAD", "refs/heads/main");

        Git(baseDir, "clone", remote, local);
        ConfigureIdentity(local);
        return (remote, local);
    }

    private void AddCommitOnRemote(string remote, string fileName, string content, string message)
    {
        string tmp = Path.Combine(_tempRoot, "push-" + Guid.NewGuid().ToString("N")[..8]);
        Git(_tempRoot, "clone", remote, tmp);
        ConfigureIdentity(tmp);
        File.WriteAllText(Path.Combine(tmp, fileName), content);
        Git(tmp, "add", "-f", fileName);
        Git(tmp, "commit", "-m", message);
        Git(tmp, "push", "origin", "main");
    }

    private static void ConfigureIdentity(string repo)
    {
        Git(repo, "config", "user.name", "Test Dev");
        Git(repo, "config", "user.email", "test@example.local");
    }

    private static string Git(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in args) psi.ArgumentList.Add(arg);
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("git failed to start");
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed ({proc.ExitCode}): {stderr}");
        return stdout;
    }

    private sealed class FailingHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Simulated offline hub");
    }
}
