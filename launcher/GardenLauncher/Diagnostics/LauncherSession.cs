using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCommonwealth.Launcher;

internal sealed record LauncherSessionPayload
{
    [JsonPropertyName("pid")] public int Pid { get; init; }
    [JsonPropertyName("nonce")] public string Nonce { get; init; } = "";
    [JsonPropertyName("startedUtc")] public string StartedUtc { get; init; } = "";
    [JsonPropertyName("branch")] public string Branch { get; init; } = "unknown";
    [JsonPropertyName("headSha")] public string HeadSha { get; init; } = "unknown";
    [JsonPropertyName("remoteMainSha")] public string RemoteMainSha { get; init; } = "unknown";
    [JsonPropertyName("behindMain")] public int BehindMain { get; init; }
    [JsonPropertyName("dirty")] public bool Dirty { get; init; }
    [JsonPropertyName("offline")] public bool Offline { get; init; }
}

internal sealed record LauncherSessionValidation(bool IsValid, string Reason, LauncherSessionPayload? Payload = null);

internal static class LauncherSession
{
    public const string PidEnvVar = "GARDEN_LAUNCHER_PID";
    public const string SessionEnvVar = "GARDEN_LAUNCHER_SESSION";
    public const string NonceEnvVar = "GARDEN_LAUNCHER_NONCE";
    public const string UngatedEnvVar = "GARDEN_UNGATED_RUN";
    private const string SessionsSubdir = "sessions";
    private static readonly TimeSpan StartupGraceWindow = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SessionRetention = TimeSpan.FromHours(24);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static string DefaultSessionDir => LauncherPaths.DataRoot;

    internal static LauncherSessionPayload CreateAndApply(
        ProcessStartInfo psi,
        RepoSyncSnapshot? sync = null,
        string? sessionDir = null,
        int? pidOverride = null,
        DateTimeOffset? startedUtcOverride = null)
    {
        string dir = string.IsNullOrWhiteSpace(sessionDir) ? DefaultSessionDir : sessionDir;
        string sessionsDir = Path.Combine(dir, SessionsSubdir);
        Directory.CreateDirectory(sessionsDir);

        int pid = pidOverride ?? Environment.ProcessId;
        string nonce = GenerateNonce();
        DateTimeOffset started = startedUtcOverride ?? DateTimeOffset.UtcNow;

        PruneStaleSessions(sessionsDir, started);

        var payload = new LauncherSessionPayload
        {
            Pid = pid,
            Nonce = nonce,
            StartedUtc = started.ToString("O"),
            Branch = sync?.Branch ?? "unknown",
            HeadSha = sync?.HeadSha ?? "unknown",
            RemoteMainSha = sync?.RemoteMainSha ?? "unknown",
            BehindMain = sync?.BehindMain ?? 0,
            Dirty = sync?.Dirty ?? false,
            Offline = sync?.Offline ?? false,
        };

        string sessionPath = Path.Combine(sessionsDir, $"session-{pid}-{nonce}.json");
        WriteAtomic(sessionPath, JsonSerializer.Serialize(payload, JsonOptions));

        psi.Environment[PidEnvVar] = pid.ToString();
        psi.Environment[SessionEnvVar] = sessionPath;
        psi.Environment[NonceEnvVar] = nonce;
        psi.Environment.Remove(UngatedEnvVar);
        return payload;
    }

    internal static LauncherSessionValidation Validate(
        Func<string, string?> getEnv,
        Func<int, bool>? isProcessAlive = null,
        DateTimeOffset? nowUtc = null)
    {
        string? pidRaw = getEnv(PidEnvVar);
        string? sessionPath = getEnv(SessionEnvVar);
        string? nonce = getEnv(NonceEnvVar);

        if (string.IsNullOrWhiteSpace(pidRaw) || string.IsNullOrWhiteSpace(sessionPath) || string.IsNullOrWhiteSpace(nonce))
            return new LauncherSessionValidation(false, "Missing launcher session environment variables.");

        if (!int.TryParse(pidRaw, out int envPid) || envPid <= 0)
            return new LauncherSessionValidation(false, "Invalid launcher PID.");

        if (!File.Exists(sessionPath))
            return new LauncherSessionValidation(false, "Launcher session file not found.");

        LauncherSessionPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<LauncherSessionPayload>(File.ReadAllText(sessionPath), JsonOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new LauncherSessionValidation(false, $"Could not read launcher session file: {ex.Message}");
        }

        if (payload is null || payload.Pid != envPid || !string.Equals(payload.Nonce, nonce, StringComparison.Ordinal))
            return new LauncherSessionValidation(false, "Launcher session PID or nonce mismatch.");

        Func<int, bool> aliveCheck = isProcessAlive ?? DefaultIsProcessAlive;
        if (!aliveCheck(envPid) && !IsWithinStartupWindow(payload.StartedUtc, nowUtc ?? DateTimeOffset.UtcNow))
            return new LauncherSessionValidation(false, $"Launcher process {envPid} is no longer running.");

        return new LauncherSessionValidation(true, "Valid launcher session.", payload);
    }

    private static void PruneStaleSessions(string sessionsDir, DateTimeOffset nowUtc, Func<int, bool>? isProcessAlive = null)
    {
        DateTime cutoffUtc = (nowUtc - SessionRetention).UtcDateTime;
        Func<int, bool> aliveCheck = isProcessAlive ?? DefaultIsProcessAlive;
        try
        {
            foreach (string file in Directory.EnumerateFiles(sessionsDir, "session-*.json"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) >= cutoffUtc) continue;
                    if (TryExtractSessionPid(Path.GetFileName(file), out int ownerPid) && aliveCheck(ownerPid)) continue;
                    File.Delete(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Trace.WriteLine($"GardenLauncher: stale session prune skipped for {file}: {ex.Message}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine($"GardenLauncher: stale session directory scan skipped: {ex.Message}");
        }
    }

    private static bool TryExtractSessionPid(string fileName, out int pid)
    {
        pid = 0;
        string[] parts = fileName.Split('-');
        return parts.Length >= 3 && int.TryParse(parts[1], out pid) && pid > 0;
    }

    private static bool IsWithinStartupWindow(string startedUtc, DateTimeOffset nowUtc)
    {
        if (!DateTimeOffset.TryParse(startedUtc, out var started))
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

    private static string GenerateNonce() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    private static void WriteAtomic(string path, string content)
    {
        string tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }
}
