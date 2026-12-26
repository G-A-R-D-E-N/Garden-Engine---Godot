using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCommonwealth;

public sealed record LauncherSyncInfo(
    string Branch,
    string HeadSha,
    string RemoteMainSha,
    int BehindMain,
    bool Dirty,
    bool Offline)
{
    public static LauncherSyncInfo? Current { get; internal set; }

    public string ShortHead =>
        string.IsNullOrWhiteSpace(HeadSha) ? "unknown" : HeadSha[..Math.Min(7, HeadSha.Length)];

    public string FormatLogLine()
    {
        string baseLine = $"[Sync] branch={Branch} head={ShortHead} behind_main={BehindMain} dirty={Dirty.ToString().ToLowerInvariant()} offline={Offline.ToString().ToLowerInvariant()}";
        return Offline ? baseLine + " [OFFLINE — SYNC UNVERIFIED]" : baseLine;
    }
}

public sealed record BootGateDecision(
    bool Allowed,
    bool Exempt,
    string Reason,
    LauncherSyncInfo? SyncInfo = null);

public static class LauncherBootGatePolicy
{
    public const string PidEnvVar = "GARDEN_LAUNCHER_PID";
    public const string SessionEnvVar = "GARDEN_LAUNCHER_SESSION";
    public const string NonceEnvVar = "GARDEN_LAUNCHER_NONCE";
    public const string UngatedEnvVar = "GARDEN_UNGATED_RUN";
    public const int DirectLaunchExitCode = 42;
    public const int MaxFeatureBranchBehind = 5;
    private static readonly TimeSpan StartupGraceWindow = TimeSpan.FromSeconds(15);

    private static readonly JsonSerializerOptions SessionJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private sealed class SessionFileModel
    {
        [JsonPropertyName("pid")] public int Pid { get; init; }
        [JsonPropertyName("nonce")] public string? Nonce { get; init; }
        [JsonPropertyName("startedUtc")] public string? StartedUtc { get; init; }
        [JsonPropertyName("branch")] public string? Branch { get; init; }
        [JsonPropertyName("headSha")] public string? HeadSha { get; init; }
        [JsonPropertyName("remoteMainSha")] public string? RemoteMainSha { get; init; }
        [JsonPropertyName("behindMain")] public int BehindMain { get; init; }
        [JsonPropertyName("dirty")] public bool Dirty { get; init; }
        [JsonPropertyName("offline")] public bool Offline { get; init; }
    }

    public static BootGateDecision Validate(
        Func<string, string?> getEnv,
        bool isEditorHint,
        string? displayDriverName,
        Func<int, bool>? isProcessAlive = null,
        DateTimeOffset? nowUtc = null)
    {
        if (isEditorHint)
            return new BootGateDecision(Allowed: true, Exempt: true, Reason: "Godot Editor mode is exempt.");

        if (string.Equals(displayDriverName, "headless", StringComparison.OrdinalIgnoreCase))
            return new BootGateDecision(Allowed: true, Exempt: true, Reason: "Headless mode is exempt.");

        if (getEnv(UngatedEnvVar) == "1")
            return new BootGateDecision(Allowed: true, Exempt: true, Reason: "Packaged build or CI run is exempt.");

        string? pidRaw = getEnv(PidEnvVar);
        string? sessionPath = getEnv(SessionEnvVar);
        string? nonce = getEnv(NonceEnvVar);

        if (string.IsNullOrWhiteSpace(pidRaw) || string.IsNullOrWhiteSpace(sessionPath) || string.IsNullOrWhiteSpace(nonce))
            return new BootGateDecision(Allowed: false, Exempt: false, Reason: "No Garden Dev Launcher session detected.");

        if (!int.TryParse(pidRaw, out int envPid) || envPid <= 0)
            return new BootGateDecision(Allowed: false, Exempt: false, Reason: "Invalid launcher PID in environment.");

        if (!TryReadSessionFile(sessionPath, out var payload, out string readError))
            return new BootGateDecision(Allowed: false, Exempt: false, Reason: readError);

        if (payload!.Pid != envPid || !string.Equals(payload.Nonce, nonce, StringComparison.Ordinal))
            return new BootGateDecision(Allowed: false, Exempt: false, Reason: "Launcher session PID or nonce does not match.");

        Func<int, bool> aliveCheck = isProcessAlive ?? DefaultIsProcessAlive;
        DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
        if (!aliveCheck(envPid) && !IsWithinStartupWindow(payload.StartedUtc, now))
            return new BootGateDecision(Allowed: false, Exempt: false, Reason: $"Launcher process {envPid} is not running.");

        var syncInfo = new LauncherSyncInfo(
            Branch: string.IsNullOrWhiteSpace(payload.Branch) ? "unknown" : payload.Branch,
            HeadSha: string.IsNullOrWhiteSpace(payload.HeadSha) ? "unknown" : payload.HeadSha,
            RemoteMainSha: string.IsNullOrWhiteSpace(payload.RemoteMainSha) ? "unknown" : payload.RemoteMainSha,
            BehindMain: payload.BehindMain,
            Dirty: payload.Dirty,
            Offline: payload.Offline);

        if (!syncInfo.Offline && TryGetSyncPolicyViolation(syncInfo, out string syncReason))
            return new BootGateDecision(Allowed: false, Exempt: false, Reason: syncReason, SyncInfo: syncInfo);

        return new BootGateDecision(Allowed: true, Exempt: false, Reason: "Verified launcher session.", SyncInfo: syncInfo);
    }

    private static bool TryGetSyncPolicyViolation(LauncherSyncInfo info, out string reason)
    {
        if (string.Equals(info.Branch, "main", StringComparison.Ordinal) && info.BehindMain > 0)
        {
            reason = $"Checkout on main is {info.BehindMain} commit(s) behind origin/main. Sync via Garden Dev Launcher before playing.";
            return true;
        }
        if (!string.Equals(info.Branch, "main", StringComparison.Ordinal)
            && !string.Equals(info.Branch, "unknown", StringComparison.Ordinal)
            && !string.Equals(info.Branch, "release", StringComparison.Ordinal)
            && info.BehindMain > MaxFeatureBranchBehind)
        {
            reason = $"Branch '{info.Branch}' is {info.BehindMain} commits behind origin/main (limit {MaxFeatureBranchBehind}). Sync via Garden Dev Launcher before playing.";
            return true;
        }
        reason = "";
        return false;
    }

    private static bool TryReadSessionFile(string sessionPath, out SessionFileModel? payload, out string error)
    {
        payload = null;
        if (!File.Exists(sessionPath))
        {
            error = "Launcher session file is missing.";
            return false;
        }
        try
        {
            payload = JsonSerializer.Deserialize<SessionFileModel>(File.ReadAllText(sessionPath), SessionJsonOptions);
            if (payload is null)
            {
                error = "Launcher session file was empty.";
                return false;
            }
            error = "";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            error = $"Could not parse launcher session file: {ex.Message}";
            return false;
        }
    }

    private static bool IsWithinStartupWindow(string? startedUtc, DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(startedUtc) || !DateTimeOffset.TryParse(startedUtc, out var started))
            return false;
        TimeSpan age = nowUtc - started;
        return age >= TimeSpan.Zero && age <= StartupGraceWindow;
    }

    private static bool DefaultIsProcessAlive(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            return !proc.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
