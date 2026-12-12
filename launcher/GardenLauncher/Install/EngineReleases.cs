using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Net.Http.Headers;
using System.Net;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Platform.Storage;
using System.ComponentModel;
using System.IO.Compression;
using System.Runtime.Versioning;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace OpenCommonwealth.Launcher;

internal static class EngineReleases
{
    const string Api = "https://api.github.com";

    public const string Project = "G-A-R-D-E-N/godot";

    internal sealed record Release(string Tag, IReadOnlyDictionary<string, string> Assets, string? SdkVersion = null);

    public static string? PinnedReleaseTag(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) return null;
        string? tag = LauncherProcess.ReadFirstLine(Path.Combine(root, "nuget", "godot-double-precision", "ENGINE_RELEASE"));
        return string.IsNullOrWhiteSpace(tag) ? null : tag;
    }

    public static string? CommittedReleaseTag(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) return null;
        string? committed = CommittedText(root, Path.Combine(root, "nuget", "godot-double-precision", "ENGINE_RELEASE"));
        if (committed is null) return null;
        string first = committed.Split('\n', 2)[0].Trim();
        return first.Length > 0 ? first : null;
    }

    public static string? PinnedSdkVersion(string root) => CsprojSdkVersion(root, committed: true);

    public static string? WorkingTreeSdkVersion(string root) => CsprojSdkVersion(root, committed: false);

    static string? CsprojSdkVersion(string root, bool committed)
    {
        if (string.IsNullOrWhiteSpace(root)) return null;
        try
        {
            string csproj = Path.Combine(root, "OpenCommonwealth.csproj");
            string text = (committed ? CommittedText(root, csproj) : null) ?? File.ReadAllText(csproj);
            const string prefix = "Godot.NET.Sdk/";
            string? sdk = System.Xml.Linq.XDocument.Parse(text.TrimStart('\uFEFF')).Root?.Attribute("Sdk")?.Value.Trim();
            return sdk is not null && sdk.Length > prefix.Length && sdk.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? sdk[prefix.Length..] : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException) { return null; }
    }

    static string? CommittedText(string root, string file)
    {
        try
        {
            string? gitDir = LibGit2Sharp.Repository.Discover(root);
            if (gitDir is null) return null;
            using var repo = new LibGit2Sharp.Repository(gitDir);
            if (repo.Info.WorkingDirectory is null) return null;
            string rel = Path.GetRelativePath(repo.Info.WorkingDirectory, file).Replace('\\', '/');
            return (repo.Head.Tip?[rel]?.Target as LibGit2Sharp.Blob)?.GetContentText();
        }
        catch (LibGit2Sharp.LibGit2SharpException) { return null; }
    }

    internal static string? ParseSdkVersion(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        Match m = Regex.Match(body, @"\.NET\s+packages:\s*([^\s,;)\]]+)", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        string version = m.Groups[1].Value.TrimEnd('.');
        return version.Length > 0 ? version : null;
    }

    public static Release? Latest(string project, out string? error, HttpMessageHandler? handler = null, CancellationToken ct = default)
    {
        error = null;
        try
        {
            using var http = Client(handler);
            using var response = Get(http, $"{Api}/repos/{project}/releases/latest", HttpCompletionOption.ResponseContentRead, handler is null, ct);
            if (response.StatusCode == HttpStatusCode.NotFound) { error = "no engine release published yet"; return null; }
            if (!response.IsSuccessStatusCode) { error = Describe(response.StatusCode); return null; }

            using var json = JsonDocument.Parse(response.Content.ReadAsStringAsync(ct).GetAwaiter().GetResult());
            var release = ParseRelease(json.RootElement, out bool isDraft);
            if (isDraft || release is null) { error = "the latest release has no assets"; return null; }
            return release;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            error = "github didn't answer in time";
            return null;
        }
        catch (Exception ex) { error = ex.Message; return null; }
    }

    static readonly object CacheLock = new();
    static (DateTime ExpiresAt, Release? Release, string? Error)? _cache;

    internal static void ResetLatestCache() { lock (CacheLock) _cache = null; }

    public static Release? LatestCached(out string? error, TimeSpan? ttl = null, TimeSpan? timeout = null, HttpMessageHandler? handler = null)
    {
        TimeSpan effectiveTtl = ttl ?? TimeSpan.FromMinutes(10);
        lock (CacheLock)
        {
            if (_cache is { } c && DateTime.UtcNow < c.ExpiresAt)
            {
                error = c.Error;
                return c.Release;
            }
        }
        TimeSpan limit = timeout ?? TimeSpan.FromSeconds(6);
        using var cts = new CancellationTokenSource(limit);
        Release? release = Latest(Project, out string? failure, handler, cts.Token);
        TimeSpan retryTtl = effectiveTtl < TimeSpan.FromMinutes(1) ? effectiveTtl : TimeSpan.FromMinutes(1);
        lock (CacheLock) _cache = (DateTime.UtcNow + (failure is null ? effectiveTtl : retryTtl), release, failure);
        error = failure;
        return release;
    }

    static int? SdkBuild(string sdk, out string prefix)
    {
        int dot = sdk.LastIndexOf('.');
        prefix = dot > 0 ? sdk[..dot] : sdk;
        return dot > 0 && int.TryParse(sdk[(dot + 1)..], out int build) ? build : null;
    }

    static (Version? Ver, string Suffix, int? Build) ParseSdk(string sdk)
    {
        int? build = SdkBuild(sdk, out string prefix);
        int dash = prefix.IndexOf('-');
        string verPart = dash >= 0 ? prefix[..dash] : prefix;
        string suffix = dash >= 0 ? prefix[dash..] : "";
        return (Version.TryParse(verPart, out var ver) ? ver : null, suffix, build);
    }

    internal static int? CompareSdk(string candidate, string current)
    {
        var a = ParseSdk(candidate);
        var b = ParseSdk(current);
        if (a.Ver is null || b.Ver is null) return null;
        int cmp = a.Ver.CompareTo(b.Ver);
        if (cmp != 0) return cmp;
        if (!Eq(a.Suffix, b.Suffix))
        {
            if (a.Suffix.Length == 0) return 1;
            if (b.Suffix.Length == 0) return -1;
            return string.Compare(a.Suffix, b.Suffix, StringComparison.OrdinalIgnoreCase);
        }
        if (a.Build is not null && b.Build is not null) return a.Build.Value.CompareTo(b.Build.Value);
        if (a.Build is null && b.Build is null) return 0;
        return null;
    }

    internal static bool IsNewerSdk(string candidate, string current) => CompareSdk(candidate, current) > 0;

    internal static bool IsDowngrade(string candidate, string current) => CompareSdk(candidate, current) < 0;

    internal static bool IsNewer(string? installedTag, string? installedSdk, Release latest)
    {
        if (installedSdk is not null && latest.SdkVersion is not null && !Eq(installedSdk, latest.SdkVersion))
            return IsNewerSdk(latest.SdkVersion, installedSdk);
        return installedTag is not null && !Eq(installedTag, latest.Tag);
    }

    public static Release? Resolve(string project, string? pinnedTag, string? pinnedSdk, out string? error, HttpMessageHandler? handler = null)
    {
        pinnedTag = string.IsNullOrWhiteSpace(pinnedTag) ? null : pinnedTag.Trim();
        pinnedSdk = string.IsNullOrWhiteSpace(pinnedSdk) ? null : pinnedSdk.Trim();
        if (pinnedTag is null && pinnedSdk is null)
            return Latest(project, out error, handler);

        error = null;
        try
        {
            using var http = Client(handler);
            bool useToken = handler is null;
            string? tagFailure = null;

            if (pinnedTag is not null)
            {
                string tagUrl = $"{Api}/repos/{project}/releases/tags/{Uri.EscapeDataString(pinnedTag)}";
                using var tagResponse = Get(http, tagUrl, HttpCompletionOption.ResponseContentRead, useToken);
                if (tagResponse.IsSuccessStatusCode)
                {
                    using var json = JsonDocument.Parse(tagResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                    var tagged = ParseRelease(json.RootElement, out bool isDraft);
                    if (!isDraft && tagged is not null)
                    {
                        if (pinnedSdk is null || tagged.SdkVersion is null || Eq(tagged.SdkVersion, pinnedSdk))
                            return tagged;
                        tagFailure = $"pinned release {pinnedTag} has .NET SDK {tagged.SdkVersion}, checkout pins {pinnedSdk}";
                    }
                    else
                    {
                        tagFailure = $"pinned release {pinnedTag} has no downloadable assets";
                    }
                }
                else if (tagResponse.StatusCode == HttpStatusCode.NotFound)
                {
                    tagFailure = $"pinned release {pinnedTag} was not found on github";
                }
                else
                {
                    error = Describe(tagResponse.StatusCode);
                    return null;
                }
            }

            if (pinnedSdk is null)
            {
                error = tagFailure ?? $"pinned release {pinnedTag} was not found on github";
                return null;
            }

            using var listResponse = Get(http, $"{Api}/repos/{project}/releases?per_page=100", HttpCompletionOption.ResponseContentRead, useToken);
            if (listResponse.StatusCode == HttpStatusCode.NotFound) { error = "no engine release published yet"; return null; }
            if (!listResponse.IsSuccessStatusCode) { error = Describe(listResponse.StatusCode); return null; }

            using var listJson = JsonDocument.Parse(listResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            if (listJson.RootElement.ValueKind != JsonValueKind.Array)
            {
                error = "unexpected releases response from github";
                return null;
            }

            Release? newestSeen = null;
            foreach (var item in listJson.RootElement.EnumerateArray())
            {
                var candidate = ParseRelease(item, out bool isDraft);
                if (isDraft || candidate is null) continue;
                newestSeen ??= candidate;
                if (candidate.SdkVersion is not null && Eq(candidate.SdkVersion, pinnedSdk))
                    return candidate;
            }

            if (newestSeen is not null && newestSeen.SdkVersion is not null)
                error = $"no published release matches pinned .NET SDK {pinnedSdk} (latest is {newestSeen.Tag} with {newestSeen.SdkVersion})";
            else if (tagFailure is not null)
                error = $"{tagFailure}, and no published release matched pinned .NET SDK {pinnedSdk}";
            else
                error = $"no published release matches pinned .NET SDK {pinnedSdk}";
            return null;
        }
        catch (Exception ex) { error = ex.Message; return null; }
    }

    static Release? ParseRelease(JsonElement element, out bool isDraft)
    {
        isDraft = element.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True;
        string tag = element.TryGetProperty("tag_name", out var t) && t.ValueKind == JsonValueKind.String
            ? t.GetString() ?? ""
            : "";
        string? body = element.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String
            ? b.GetString()
            : null;
        var assets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (element.TryGetProperty("assets", out var a) && a.ValueKind == JsonValueKind.Array)
            foreach (var asset in a.EnumerateArray())
            {
                string? name = asset.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                string? href = asset.TryGetProperty("browser_download_url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
                if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(href)) assets[name] = href;
            }
        if (tag.Length == 0 || assets.Count == 0) return null;
        return new Release(tag, assets, ParseSdkVersion(body));
    }

    public static string? Download(Release release, string asset, string destination)
    {
        if (!release.Assets.TryGetValue(asset, out string? url))
            return $"release {release.Tag} has no {asset} - the CI job for this platform may not have run.";

        try
        {
            using var http = Client();
            string tmp = destination + ".part";
            using (var response = Get(http, url, HttpCompletionOption.ResponseHeadersRead))
            {
                if (!response.IsSuccessStatusCode) return Describe(response.StatusCode);
                using var source = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult();
                using var file = File.Create(tmp);
                source.CopyTo(file);
            }

            if (!release.Assets.TryGetValue(asset + ".sha256", out string? sumUrl))
            {
                File.Delete(tmp);
                return $"release {release.Tag} has no {asset}.sha256, so the download can't be verified.";
            }
            {
                using var sumResponse = Get(http, sumUrl, HttpCompletionOption.ResponseContentRead);
                if (!sumResponse.IsSuccessStatusCode) { File.Delete(tmp); return "couldn't read " + asset + ".sha256: " + Describe(sumResponse.StatusCode); }
                string want = sumResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult().TrimStart('\uFEFF').Split(' ', '\t', '\n', '\r')[0];
                string got;
                using (var stream = File.OpenRead(tmp)) got = Convert.ToHexString(SHA256.HashData(stream));
                if (!string.Equals(want, got, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(tmp);
                    return $"{asset} does not match its .sha256 - download it again.";
                }
            }
            File.Move(tmp, destination, overwrite: true);
            return null;
        }
        catch (Exception ex)
        {
            try { File.Delete(destination + ".part"); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return $"{ex.Message} (the partial download {destination}.part couldn't be removed: {cleanup.Message})"; }
            return ex.Message;
        }
    }

    static HttpClient Client(HttpMessageHandler? handler = null)
    {
        var http = handler is null
            ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            : new HttpClient(handler, disposeHandler: false);
        http.Timeout = TimeSpan.FromMinutes(30);
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GardenDevLauncher", "1"));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return http;
    }

    static HttpResponseMessage Get(HttpClient http, string url, HttpCompletionOption completion, bool useToken = true, CancellationToken ct = default)
    {
        string? token = useToken ? GitService.Token() : null;
        var response = Follow(http, url, token, completion, ct);
        if (token is not null && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            response.Dispose();
            response = Follow(http, url, null, completion, ct);
        }
        return response;
    }

    static HttpResponseMessage Follow(HttpClient http, string url, string? token, HttpCompletionOption completion, CancellationToken ct = default)
    {
        var target = new Uri(url);
        for (int hop = 0; ; hop++)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, target);
            if (token is not null && target.Scheme == Uri.UriSchemeHttps && (Eq(target.Host, "api.github.com") || Eq(target.Host, "github.com")))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var response = http.SendAsync(request, completion, ct).GetAwaiter().GetResult();

            if (hop >= 5 || response.Headers.Location is null || !IsRedirect(response.StatusCode)) return response;
            target = response.Headers.Location.IsAbsoluteUri ? response.Headers.Location : new Uri(target, response.Headers.Location);
            response.Dispose();
        }
    }

    static bool IsRedirect(HttpStatusCode code) =>
        code is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
             or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static string Describe(HttpStatusCode code) => code switch
    {
        HttpStatusCode.Forbidden => "github refused the request (rate limit, or the stored sign-in is not allowed)",
        HttpStatusCode.NotFound => "not found on github",
        _ => $"github returned {(int)code} {code}",
    };
}
