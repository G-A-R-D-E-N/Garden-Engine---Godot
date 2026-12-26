using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCommonwealth.Launcher;

internal sealed record SyncHeartbeatPayload
{
    [JsonPropertyName("github_user")] public string GithubUser { get; init; } = "";
    [JsonPropertyName("branch")] public string Branch { get; init; } = "";
    [JsonPropertyName("head_sha")] public string HeadSha { get; init; } = "";
    [JsonPropertyName("remote_main_sha")] public string RemoteMainSha { get; init; } = "";
    [JsonPropertyName("behind_main")] public int BehindMain { get; init; }
    [JsonPropertyName("ahead_main")] public int AheadMain { get; init; }
    [JsonPropertyName("dirty")] public bool Dirty { get; init; }
    [JsonPropertyName("offline")] public bool Offline { get; init; }
    [JsonPropertyName("action")] public string Action { get; init; } = "";
    [JsonPropertyName("timestamp")] public string Timestamp { get; init; } = "";
}

internal static class SyncHeartbeat
{
    public const string HubUrlEnvVar = "GARDEN_SYNC_HUB_URL";
    public const string HubTokenEnvVar = "GARDEN_SYNC_HUB_TOKEN";
    private const string HeartbeatPath = "/api/dev-sync/heartbeat";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(3);
    private static readonly HttpClient SharedClient = new() { Timeout = RequestTimeout };

    internal static void SendFireAndForget(string repoRoot, RepoSyncSnapshot? snapshot, string action)
    {
        if (snapshot is null || !snapshot.IsRepo) return;
        _ = Task.Run(() => SendAsync(repoRoot, snapshot, action));
    }

    internal static async Task<bool> SendAsync(
        string repoRoot,
        RepoSyncSnapshot snapshot,
        string action,
        string? hubUrlOverride = null,
        HttpMessageHandler? handler = null,
        CancellationToken cancellation = default,
        string? hubTokenOverride = null)
    {
        string? baseUrl = hubUrlOverride ?? Environment.GetEnvironmentVariable(HubUrlEnvVar);
        if (string.IsNullOrWhiteSpace(baseUrl))
            return false;

        string endpoint = BuildEndpoint(baseUrl);
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
        {
            Trace.WriteLine("GardenLauncher: sync heartbeat skipped (invalid hub URL).");
            return false;
        }

        string? token = hubTokenOverride ?? Environment.GetEnvironmentVariable(HubTokenEnvVar);
        bool hasToken = !string.IsNullOrWhiteSpace(token);
        if (hasToken && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            Trace.WriteLine("GardenLauncher: sync heartbeat refused — HTTPS is required when sending an auth token.");
            return false;
        }

        var payload = BuildPayload(repoRoot, snapshot, action);

        try
        {
            using var ownedClient = handler is not null ? new HttpClient(handler) { Timeout = RequestTimeout } : null;
            HttpClient client = ownedClient ?? SharedClient;
            using var req = new HttpRequestMessage(HttpMethod.Post, uri)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
            };

            if (hasToken)
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token!.Trim());

            using var resp = await client.SendAsync(req, cancellation).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or UriFormatException)
        {
            Trace.WriteLine($"GardenLauncher: sync heartbeat skipped ({ex.GetType().Name}): {ex.Message}");
            return false;
        }
    }

    internal static SyncHeartbeatPayload BuildPayload(string repoRoot, RepoSyncSnapshot snapshot, string action) =>
        new()
        {
            GithubUser = RepoSyncGate.ResolveUserSlug(repoRoot),
            Branch = snapshot.Branch,
            HeadSha = snapshot.HeadSha,
            RemoteMainSha = snapshot.RemoteMainSha,
            BehindMain = snapshot.BehindMain,
            AheadMain = snapshot.AheadMain,
            Dirty = snapshot.Dirty,
            Offline = snapshot.Offline,
            Action = action,
            Timestamp = DateTimeOffset.UtcNow.ToString("O"),
        };

    private static string BuildEndpoint(string baseUrl)
    {
        string trimmed = baseUrl.Trim().TrimEnd('/');
        return trimmed.EndsWith(HeartbeatPath, StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : trimmed + HeartbeatPath;
    }
}
