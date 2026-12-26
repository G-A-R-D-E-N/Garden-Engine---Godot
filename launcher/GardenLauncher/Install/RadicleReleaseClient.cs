using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace OpenCommonwealth.Launcher;

internal static class RadicleReleaseClient
{
    internal const string ReleasesRepo = "G-A-R-D-E-N/GardenTools";
    internal const string FallbackReleasesRepo = "G-A-R-D-E-N/Garden-Engine";
    private const string GitHubApiBase = "https://api.github.com";

    // Constraint: every tag form is tried in ReleasesRepo before the fallback repo, and only "release not found" moves on.
    internal static bool TryFetchReleaseArchive(
        IReadOnlyList<string> tags,
        string assetName,
        string destinationZip,
        RadiclePrebuiltOptions? options,
        out string resolvedTag,
        out string? error)
    {
        resolvedTag = tags[0];
        error = "release not found";
        foreach (string repo in new[] { ReleasesRepo, FallbackReleasesRepo })
        {
            foreach (string tag in tags)
            {
                if (TryFetchFromRepo(repo, tag, assetName, destinationZip, options, out error))
                {
                    resolvedTag = tag;
                    return true;
                }
                if (!string.Equals(error, "release not found", StringComparison.Ordinal))
                    return false;
            }
        }
        return false;
    }

    private static bool TryFetchFromRepo(
        string repo,
        string tag,
        string assetName,
        string destinationZip,
        RadiclePrebuiltOptions? options,
        out string? error)
    {
        error = null;
        string? token = ResolveToken(options);
        using var http = CreateHttpClient(options?.HttpHandler);

        string releaseUrl = $"{GitHubApiBase}/repos/{repo}/releases/tags/{Uri.EscapeDataString(tag)}";
        using var releaseResponse = SendWithFallback(http, releaseUrl, token, "application/vnd.github+json", HttpCompletionOption.ResponseContentRead);
        if (releaseResponse.StatusCode == HttpStatusCode.NotFound)
        {
            error = "release not found";
            return false;
        }
        if (!releaseResponse.IsSuccessStatusCode)
        {
            error = $"GitHub returned {(int)releaseResponse.StatusCode}";
            return false;
        }

        string jsonText = releaseResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        if (!TryParseReleaseAssets(jsonText, assetName, out string? assetUrl, out string? shaUrl))
        {
            error = $"asset {assetName} not found in release {tag}";
            return false;
        }
        if (shaUrl is null)
        {
            error = $"release {tag} has no {assetName}.sha256";
            return false;
        }

        if (!DownloadFile(http, assetUrl!, token, destinationZip, out error))
            return false;

        return VerifySha256(http, shaUrl, token, destinationZip, out error);
    }

    internal static string? ResolveToken(RadiclePrebuiltOptions? options) =>
        options?.GetAuthToken is not null ? options.GetAuthToken() : GitService.Token();

    private static bool TryParseReleaseAssets(
        string jsonText,
        string assetName,
        out string? assetUrl,
        out string? shaUrl)
    {
        assetUrl = null;
        shaUrl = null;

        using var doc = JsonDocument.Parse(jsonText);
        JsonElement root = doc.RootElement;
        if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
            return false;
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return false;

        string shaName = assetName + ".sha256";
        foreach (JsonElement item in assets.EnumerateArray())
        {
            string? name = item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            if (string.IsNullOrEmpty(name)) continue;

            string? url = SelectAssetUrl(item);
            if (string.IsNullOrEmpty(url)) continue;

            if (string.Equals(name, assetName, StringComparison.OrdinalIgnoreCase))
                assetUrl = url;
            else if (string.Equals(name, shaName, StringComparison.OrdinalIgnoreCase))
                shaUrl = url;
        }

        return assetUrl is not null;
    }

    private static string? SelectAssetUrl(JsonElement asset)
    {
        if (asset.TryGetProperty("url", out var apiUrl) && apiUrl.ValueKind == JsonValueKind.String)
        {
            string? value = apiUrl.GetString();
            if (!string.IsNullOrEmpty(value)) return value;
        }
        if (asset.TryGetProperty("browser_download_url", out var browserUrl) && browserUrl.ValueKind == JsonValueKind.String)
            return browserUrl.GetString();
        return null;
    }

    private static bool DownloadFile(
        HttpClient http,
        string url,
        string? token,
        string destination,
        out string? error)
    {
        error = null;
        string accept = IsGitHubApiAssetUrl(url) ? "application/octet-stream" : "*/*";
        using var response = SendWithFallback(http, url, token, accept, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode)
        {
            error = $"download returned {(int)response.StatusCode}";
            return false;
        }

        using var source = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult();
        using var file = File.Create(destination);
        source.CopyTo(file);
        return true;
    }

    private static bool VerifySha256(
        HttpClient http,
        string shaUrl,
        string? token,
        string filePath,
        out string? error)
    {
        error = null;
        string accept = IsGitHubApiAssetUrl(shaUrl) ? "application/octet-stream" : "*/*";
        using var response = SendWithFallback(http, shaUrl, token, accept, HttpCompletionOption.ResponseContentRead);
        if (!response.IsSuccessStatusCode)
        {
            error = $"checksum download returned {(int)response.StatusCode}";
            return false;
        }

        string text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult().TrimStart('\uFEFF');
        string expected = text.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        if (expected.Length == 0)
        {
            error = "empty .sha256 checksum";
            return false;
        }

        using var stream = File.OpenRead(filePath);
        string actual = Convert.ToHexString(SHA256.HashData(stream));
        if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
        {
            error = "SHA-256 checksum mismatch";
            return false;
        }

        return true;
    }

    private static HttpClient CreateHttpClient(HttpMessageHandler? handler)
    {
        var http = handler is null
            ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            : new HttpClient(handler, disposeHandler: false);
        http.Timeout = TimeSpan.FromMinutes(5);
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GardenDevLauncher", "1"));
        return http;
    }

    private static HttpResponseMessage SendWithFallback(
        HttpClient http,
        string url,
        string? token,
        string accept,
        HttpCompletionOption completion)
    {
        var response = FollowRedirects(http, url, token, accept, completion);
        if (token is not null && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            response.Dispose();
            response = FollowRedirects(http, url, null, accept, completion);
        }
        return response;
    }

    private static HttpResponseMessage FollowRedirects(
        HttpClient http,
        string url,
        string? token,
        string accept,
        HttpCompletionOption completion)
    {
        var target = new Uri(url);
        for (int hop = 0; ; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, target);
            bool isGitHubHost = target.Scheme == Uri.UriSchemeHttps &&
                (string.Equals(target.Host, "api.github.com", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(target.Host, "github.com", StringComparison.OrdinalIgnoreCase));
            if (isGitHubHost)
            {
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
                if (token is not null)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            var response = http.SendAsync(request, completion).GetAwaiter().GetResult();
            if (hop >= 5 || response.Headers.Location is null || !IsRedirect(response.StatusCode))
                return response;

            target = response.Headers.Location.IsAbsoluteUri
                ? response.Headers.Location
                : new Uri(target, response.Headers.Location);
            response.Dispose();
        }
    }

    private static bool IsGitHubApiAssetUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
        string.Equals(uri.Host, "api.github.com", StringComparison.OrdinalIgnoreCase);

    private static bool IsRedirect(HttpStatusCode code) =>
        code is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
             or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;
}
