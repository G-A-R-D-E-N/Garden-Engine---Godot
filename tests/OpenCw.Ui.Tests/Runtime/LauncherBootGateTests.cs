using System.Text.Json;
using OpenCommonwealth;
using Xunit;

namespace OpenCw.Ui.Tests.Runtime;

public sealed class LauncherBootGateTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "boot-gate-tests-" + Guid.NewGuid().ToString("N"));

    public LauncherBootGateTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.WriteLine($"Test temp cleanup skipped: {ex.Message}"); }
    }

    [Fact]
    public void Autoloads_LoadTheThrowawayScriptBeforeTheGate()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "opencw", "project.godot"))) dir = dir.Parent;
        Assert.NotNull(dir);

        var autoloads = File.ReadLines(Path.Combine(dir.FullName, "opencw", "project.godot"))
            .SkipWhile(line => line != "[autoload]").Skip(1).Where(line => line.Length > 0).Take(2).ToArray();

        Assert.Equal(
            [
                "FirstScriptSlot=\"*res://scripts/Runtime/FirstScriptSlot.cs\"",
                "LauncherBootGate=\"*res://scripts/Runtime/LauncherBootGate.cs\"",
            ],
            autoloads);
    }

    [Fact]
    public void UngatedRun_WithoutSession_IsExempt()
    {
        var decision = LauncherBootGatePolicy.Validate(
            k => k == LauncherBootGatePolicy.UngatedEnvVar ? "1" : null,
            isEditorHint: false,
            displayDriverName: "windows");

        Assert.True(decision.Allowed);
        Assert.True(decision.Exempt);
    }

    [Fact]
    public void DirectLaunch_MissingEnv_IsRefused()
    {
        var decision = LauncherBootGatePolicy.Validate(
            _ => null,
            isEditorHint: false,
            displayDriverName: "windows");

        Assert.False(decision.Allowed);
        Assert.False(decision.Exempt);
    }

    [Fact]
    public void ValidLauncherSession_IsAllowedAndPopulatesSyncInfo()
    {
        string sessionPath = WriteSessionFile(pid: 4321, nonce: "abc123def456", startedUtc: DateTimeOffset.UtcNow, branch: "main", headSha: "ea5f707bcb1234");
        var env = BuildEnv("4321", sessionPath, "abc123def456");

        var decision = LauncherBootGatePolicy.Validate(
            k => env.GetValueOrDefault(k),
            isEditorHint: false,
            displayDriverName: "windows",
            isProcessAlive: pid => pid == 4321);

        Assert.True(decision.Allowed);
        Assert.False(decision.Exempt);
        Assert.NotNull(decision.SyncInfo);
        Assert.Equal("main", decision.SyncInfo!.Branch);
        Assert.Equal("[Sync] branch=main head=ea5f707 behind_main=0 dirty=false offline=false", decision.SyncInfo.FormatLogLine());
    }

    [Fact]
    public void BadNonce_IsRefused()
    {
        string sessionPath = WriteSessionFile(pid: 4321, nonce: "expected-nonce", startedUtc: DateTimeOffset.UtcNow);
        var env = BuildEnv("4321", sessionPath, "tampered-nonce");

        var decision = LauncherBootGatePolicy.Validate(
            k => env.GetValueOrDefault(k),
            isEditorHint: false,
            displayDriverName: "windows",
            isProcessAlive: _ => true);

        Assert.False(decision.Allowed);
        Assert.Contains("nonce", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DeadPid_OutsideGraceWindow_IsRefused()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string sessionPath = WriteSessionFile(pid: 9876, nonce: "valid-nonce", startedUtc: now.AddMinutes(-2));
        var env = BuildEnv("9876", sessionPath, "valid-nonce");

        var decision = LauncherBootGatePolicy.Validate(
            k => env.GetValueOrDefault(k),
            isEditorHint: false,
            displayDriverName: "windows",
            isProcessAlive: _ => false,
            nowUtc: now);

        Assert.False(decision.Allowed);
        Assert.Contains("not running", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HeadlessMode_IsExempt()
    {
        var decision = LauncherBootGatePolicy.Validate(
            _ => null,
            isEditorHint: false,
            displayDriverName: "headless");

        Assert.True(decision.Allowed);
        Assert.True(decision.Exempt);
    }

    [Fact]
    public void EditorMode_IsExempt()
    {
        var decision = LauncherBootGatePolicy.Validate(
            _ => null,
            isEditorHint: true,
            displayDriverName: "windows");

        Assert.True(decision.Allowed);
        Assert.True(decision.Exempt);
    }

    [Fact]
    public void OnlineMainBehindOrigin_IsRefusedForEditorF5()
    {
        string sessionPath = WriteSessionFile(pid: 4321, nonce: "valid-nonce", startedUtc: DateTimeOffset.UtcNow, branch: "main", behindMain: 2, offline: false);
        var env = BuildEnv("4321", sessionPath, "valid-nonce");

        var decision = LauncherBootGatePolicy.Validate(
            k => env.GetValueOrDefault(k),
            isEditorHint: false,
            displayDriverName: "windows",
            isProcessAlive: _ => true);

        Assert.False(decision.Allowed);
        Assert.Contains("behind origin/main", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OnlineFeatureBranchBehindOverLimit_IsRefused()
    {
        string sessionPath = WriteSessionFile(pid: 4321, nonce: "valid-nonce", startedUtc: DateTimeOffset.UtcNow, branch: "feat/demo", behindMain: 6, offline: false);
        var env = BuildEnv("4321", sessionPath, "valid-nonce");

        var decision = LauncherBootGatePolicy.Validate(
            k => env.GetValueOrDefault(k),
            isEditorHint: false,
            displayDriverName: "windows",
            isProcessAlive: _ => true);

        Assert.False(decision.Allowed);
        Assert.Contains("behind origin/main", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OfflineBehindMain_IsAllowedWithOfflineSyncInfo()
    {
        string sessionPath = WriteSessionFile(pid: 4321, nonce: "valid-nonce", startedUtc: DateTimeOffset.UtcNow, branch: "main", behindMain: 3, offline: true);
        var env = BuildEnv("4321", sessionPath, "valid-nonce");

        var decision = LauncherBootGatePolicy.Validate(
            k => env.GetValueOrDefault(k),
            isEditorHint: false,
            displayDriverName: "windows",
            isProcessAlive: _ => true);

        Assert.True(decision.Allowed);
        Assert.NotNull(decision.SyncInfo);
        Assert.True(decision.SyncInfo!.Offline);
    }

    private string WriteSessionFile(
        int pid,
        string nonce,
        DateTimeOffset startedUtc,
        string branch = "main",
        string headSha = "1234567890",
        int behindMain = 0,
        bool offline = false)
    {
        string path = Path.Combine(_tempDir, $"session-{Guid.NewGuid():N}.json");
        var payload = new
        {
            pid,
            nonce,
            startedUtc = startedUtc.ToString("O"),
            branch,
            headSha,
            remoteMainSha = headSha,
            behindMain,
            dirty = false,
            offline,
        };
        File.WriteAllText(path, JsonSerializer.Serialize(payload));
        return path;
    }

    private static Dictionary<string, string?> BuildEnv(string pid, string sessionPath, string nonce) =>
        new()
        {
            [LauncherBootGatePolicy.PidEnvVar] = pid,
            [LauncherBootGatePolicy.SessionEnvVar] = sessionPath,
            [LauncherBootGatePolicy.NonceEnvVar] = nonce,
        };
}
