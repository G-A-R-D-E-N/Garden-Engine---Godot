using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using LibGit2Sharp;
using Xunit;

namespace OpenCommonwealth.Launcher.Tests;

public sealed class RadiclePrebuiltDownloaderTests
{
    private const string SampleCommit = "a15900bc289fed9ee80f4e319e4dccb5843a3f56";
    private const string SampleTag = "radicle-a15900bc28";

    [Fact]
    public void ReleasesRepo_PointsToGardenTools()
    {
        Assert.Equal("G-A-R-D-E-N/GardenTools", RadicleReleaseClient.ReleasesRepo);
        Assert.Equal("G-A-R-D-E-N/GardenTools", RadiclePrebuiltDownloader.ReleasesRepo);
    }

    [Fact]
    public void ParseRadicleCommit_AndReleaseTag_ParsesCMakeListsCommit()
    {
        string cmake = """
            cmake_minimum_required(VERSION 3.25)
            set(RADICLE_COMMIT A15900BC289FED9EE80F4E319E4DCCB5843A3F56)
            set(RADICLE_BIN_DIR "${CMAKE_CURRENT_SOURCE_DIR}/bin")
            """;

        string? commit = RadiclePrebuiltDownloader.ParseRadicleCommit(cmake);

        Assert.Equal(SampleCommit, commit);
        Assert.Equal(SampleTag, RadiclePrebuiltDownloader.ReleaseTagForCommit(commit!));
    }

    [Fact]
    public void TryDownload_ForceBuildEnvVarSet_StillAttemptsPrebuiltDownload()
    {
        using var t = new TempDir();
        WriteSampleCMakeLists(t.Path, SampleCommit);
        int httpCalls = 0;
        var logs = new List<string>();

        bool ok = RadiclePrebuiltDownloader.TryDownload(
            t.Path,
            logs.Add,
            new RadiclePrebuiltOptions
            {
                IsWindows = true,
                GetEnvironmentVariable = name => name == RadiclePrebuiltDownloader.ForceBuildEnvVar ? "1" : null,
                GetAuthToken = () => null,
                HttpHandler = new StubHttpHandler(_ => { httpCalls++; return new HttpResponseMessage(HttpStatusCode.NotFound); }),
            });

        Assert.False(ok);
        Assert.True(httpCalls > 0);
        Assert.Contains(logs, l => l.Contains(RadiclePrebuiltDownloader.ForceBuildEnvVar, StringComparison.Ordinal));
    }

    [Fact]
    public void TryDownload_CleanPriorInstallAtDifferentHead_AllowsUpdatingToNewPin()
    {
        using var t = new TempDir();
        WriteSampleCMakeLists(t.Path, SampleCommit);
        string srcDir = Path.Combine(t.Path, "native", "radicle", "src");
        InitGitRepoWithCommit(srcDir);

        int httpCalls = 0;
        var logs = new List<string>();
        bool ok = RadiclePrebuiltDownloader.TryDownload(
            t.Path,
            logs.Add,
            new RadiclePrebuiltOptions
            {
                IsWindows = true,
                GetEnvironmentVariable = _ => null,
                GetAuthToken = () => null,
                HttpHandler = new StubHttpHandler(_ => { httpCalls++; return new HttpResponseMessage(HttpStatusCode.NotFound); }),
            });

        Assert.False(ok);
        Assert.True(httpCalls > 0);
        Assert.DoesNotContain(logs, l => l.Contains("differs from pinned", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TryDownload_LocalSrcDirtyWorkingTree_SkipsPrebuiltWithoutHttpCalls()
    {
        using var t = new TempDir();
        string srcDir = Path.Combine(t.Path, "native", "radicle", "src");
        string headSha = InitGitRepoWithCommit(srcDir);
        WriteSampleCMakeLists(t.Path, headSha);
        File.WriteAllText(Path.Combine(srcDir, "dirty.txt"), "local edit");

        int httpCalls = 0;
        var logs = new List<string>();
        bool ok = RadiclePrebuiltDownloader.TryDownload(
            t.Path,
            logs.Add,
            new RadiclePrebuiltOptions
            {
                IsWindows = true,
                GetEnvironmentVariable = _ => null,
                GetAuthToken = () => null,
                HttpHandler = new StubHttpHandler(_ => { httpCalls++; return new HttpResponseMessage(HttpStatusCode.OK); }),
            });

        Assert.False(ok);
        Assert.Equal(0, httpCalls);
        Assert.Contains(logs, l => l.Contains("uncommitted changes", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TryDownload_NonEmptyNonGitSrcDir_SkipsPrebuiltWithoutHttpCalls()
    {
        using var t = new TempDir();
        WriteSampleCMakeLists(t.Path, SampleCommit);
        string srcDir = Path.Combine(t.Path, "native", "radicle", "src");
        Directory.CreateDirectory(srcDir);
        File.WriteAllText(Path.Combine(srcDir, "custom.cpp"), "// local file");

        int httpCalls = 0;
        var logs = new List<string>();
        bool ok = RadiclePrebuiltDownloader.TryDownload(
            t.Path,
            logs.Add,
            new RadiclePrebuiltOptions
            {
                IsWindows = true,
                GetEnvironmentVariable = _ => null,
                GetAuthToken = () => null,
                HttpHandler = new StubHttpHandler(_ => { httpCalls++; return new HttpResponseMessage(HttpStatusCode.OK); }),
            });

        Assert.False(ok);
        Assert.Equal(0, httpCalls);
        Assert.Contains(logs, l => l.Contains("without git metadata", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Build_SuccessfulPrebuiltDownload_WritesDllAndRadiclePropsAndSkipsCmake()
    {
        using var t = new TempDir();
        WriteSampleCMakeLists(t.Path, SampleCommit);

        byte[] zipBytes = CreateArchiveBytes("radicle.dll", "fake-pe-binary"u8.ToArray());
        string shaHex = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
        string releaseJson = $$"""
            {
              "tag_name": "{{SampleTag}}",
              "draft": false,
              "assets": [
                {
                  "name": "radicle-win64.zip",
                  "url": "https://api.github.com/repos/G-A-R-D-E-N/Garden-Engine/releases/assets/101",
                  "browser_download_url": "https://github.com/G-A-R-D-E-N/Garden-Engine/releases/download/{{SampleTag}}/radicle-win64.zip"
                },
                {
                  "name": "radicle-win64.zip.sha256",
                  "url": "https://api.github.com/repos/G-A-R-D-E-N/Garden-Engine/releases/assets/102",
                  "browser_download_url": "https://github.com/G-A-R-D-E-N/Garden-Engine/releases/download/{{SampleTag}}/radicle-win64.zip.sha256"
                }
              ]
            }
            """;

        bool sawAssetRedirect = false;
        var handler = new StubHttpHandler(req =>
        {
            string uri = req.RequestUri!.AbsoluteUri;
            if (uri.EndsWith($"/releases/tags/{SampleTag}", StringComparison.Ordinal))
                return JsonResponse(releaseJson);
            if (uri.EndsWith("/releases/assets/101", StringComparison.Ordinal))
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://objects.githubusercontent.com/signed/radicle-win64.zip");
                return redirect;
            }
            if (uri == "https://objects.githubusercontent.com/signed/radicle-win64.zip")
            {
                sawAssetRedirect = true;
                Assert.Null(req.Headers.Authorization);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
            }
            if (uri.EndsWith("/releases/assets/102", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{shaHex}  radicle-win64.zip\n") };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        int cmakeInvocations = 0;
        var logs = new List<string>();
        bool ok = RadicleBuilder.Build(
            t.Path,
            logs.Add,
            findCmake: () => "cmake",
            runProcess: (_, _, _, _) => { cmakeInvocations++; return 0; },
            tryDownloadPrebuilt: (dir, log) => RadiclePrebuiltDownloader.TryDownload(
                dir,
                log,
                new RadiclePrebuiltOptions
                {
                    IsWindows = true,
                    GetEnvironmentVariable = _ => null,
                    GetAuthToken = () => "test-token",
                    HttpHandler = handler,
                    EnsureSourceCheckout = (srcDir, _, _) =>
                    {
                        Directory.CreateDirectory(Path.Combine(srcDir, "Radicle", "include", "fo4"));
                        File.WriteAllText(
                            Path.Combine(srcDir, "Radicle", "include", "fo4", "c_api.h"),
                            "#define RADICLE_ABI_MAJOR 7u\n#define RADICLE_ABI_MINOR 700u\n");
                        return true;
                    },
                    VerifyInstalled = (_, _, _) => true,
                }));

        Assert.True(ok);
        Assert.True(sawAssetRedirect);
        Assert.Equal(0, cmakeInvocations);

        string dllPath = Path.Combine(t.Path, "native", "radicle", "bin", "radicle.dll");
        string propsPath = Path.Combine(t.Path, "native", "radicle", "bin", "Radicle.props");
        Assert.True(File.Exists(dllPath));
        Assert.True(File.Exists(propsPath));
        XDocument propsDoc = XDocument.Load(propsPath);
        string? actualSrc = propsDoc.Descendants("RadicleSourceDir").FirstOrDefault()?.Value;
        string expectedSrc = Path.Combine(t.Path, "native", "radicle", "src").Replace('\\', '/');
        Assert.Equal(expectedSrc, actualSrc);
        Assert.Equal(new RadicleAbiVersion(7, 700), RadicleRuntimeCheck.TryReadSourceHeaderAbi(propsPath));
    }

    [Fact]
    public void Build_ReleaseNotFound_FailsCleanlyWithoutInvokingCmake()
    {
        using var t = new TempDir();
        WriteSampleCMakeLists(t.Path, SampleCommit);

        var requestedUrls = new List<string>();
        var handler = new StubHttpHandler(req =>
        {
            requestedUrls.Add(req.RequestUri!.AbsoluteUri);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var cmakeArgs = new List<string>();
        var logs = new List<string>();

        bool ok = RadicleBuilder.Build(
            t.Path,
            logs.Add,
            findCmake: () => "cmake",
            runProcess: (_, args, _, _) => { cmakeArgs.Add(args); return 0; },
            tryDownloadPrebuilt: (dir, log) => RadiclePrebuiltDownloader.TryDownload(
                dir,
                log,
                new RadiclePrebuiltOptions
                {
                    IsWindows = true,
                    GetEnvironmentVariable = _ => null,
                    GetAuthToken = () => null,
                    HttpHandler = handler,
                }));

        Assert.False(ok);
        Assert.Empty(cmakeArgs);
        Assert.All(requestedUrls, u => Assert.Contains("/releases/tags/", u, StringComparison.Ordinal));
        Assert.Contains(requestedUrls, u => u.Contains("/repos/G-A-R-D-E-N/GardenTools/", StringComparison.Ordinal));
        Assert.Contains(requestedUrls, u => u.Contains("/repos/G-A-R-D-E-N/Garden-Engine/", StringComparison.Ordinal));
        Assert.Contains(logs, l => l.Contains("radicle-a15900bc28", StringComparison.Ordinal));
        Assert.Contains(logs, l => l.Contains("G-A-R-D-E-N/GardenTools", StringComparison.Ordinal));
    }

    [Fact]
    public void TryFetchReleaseArchive_TriesEveryTagInGardenToolsBeforeTheFallbackRepo()
    {
        using var t = new TempDir();
        var requested = new List<string>();
        var handler = new StubHttpHandler(req =>
        {
            string path = req.RequestUri!.AbsolutePath;
            requested.Add(path);
            return new HttpResponseMessage(path.Contains("/Garden-Engine/", StringComparison.Ordinal)
                ? HttpStatusCode.ServiceUnavailable
                : HttpStatusCode.NotFound);
        });

        bool ok = RadicleReleaseClient.TryFetchReleaseArchive(
            new[] { "radicle-short", "radicle-full" },
            "radicle-win64.zip",
            Path.Combine(t.Path, "radicle-win64.zip"),
            new RadiclePrebuiltOptions { GetAuthToken = () => null, HttpHandler = handler },
            out _,
            out string? error);

        Assert.False(ok);
        Assert.Equal("GitHub returned 503", error);
        Assert.Equal(
            new[]
            {
                "/repos/G-A-R-D-E-N/GardenTools/releases/tags/radicle-short",
                "/repos/G-A-R-D-E-N/GardenTools/releases/tags/radicle-full",
                "/repos/G-A-R-D-E-N/Garden-Engine/releases/tags/radicle-short",
            },
            requested);
    }

    [Fact]
    public void TryDownload_MissingSha256Asset_ReturnsFalseForCmakeFallback()
    {
        using var t = new TempDir();
        WriteSampleCMakeLists(t.Path, SampleCommit);

        string releaseJson = $$"""
            {
              "tag_name": "{{SampleTag}}",
              "draft": false,
              "assets": [
                { "name": "radicle-win64.zip", "browser_download_url": "https://github.com/G-A-R-D-E-N/Garden-Engine/releases/download/{{SampleTag}}/radicle-win64.zip" }
              ]
            }
            """;

        var handler = new StubHttpHandler(_ => JsonResponse(releaseJson));
        var logs = new List<string>();
        bool ok = RadiclePrebuiltDownloader.TryDownload(
            t.Path,
            logs.Add,
            new RadiclePrebuiltOptions
            {
                IsWindows = true,
                GetEnvironmentVariable = _ => null,
                GetAuthToken = () => null,
                HttpHandler = handler,
            });

        Assert.False(ok);
        Assert.Contains(logs, l => l.Contains(".sha256", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TryDownload_Sha256Mismatch_ReturnsFalseForCmakeFallback()
    {
        using var t = new TempDir();
        WriteSampleCMakeLists(t.Path, SampleCommit);

        byte[] zipBytes = CreateArchiveBytes("radicle.dll", "fake-pe-binary"u8.ToArray());
        var handler = CreateReleaseHandler("radicle-win64.zip", zipBytes, "0000000000000000000000000000000000000000000000000000000000000000");

        var logs = new List<string>();
        bool ok = RadiclePrebuiltDownloader.TryDownload(
            t.Path,
            logs.Add,
            new RadiclePrebuiltOptions
            {
                IsWindows = true,
                GetEnvironmentVariable = _ => null,
                GetAuthToken = () => null,
                HttpHandler = handler,
            });

        Assert.False(ok);
        Assert.Contains(logs, l => l.Contains("SHA-256 checksum mismatch", StringComparison.OrdinalIgnoreCase));
        Assert.False(File.Exists(Path.Combine(t.Path, "native", "radicle", "bin", "radicle.dll")));
    }

    [Fact]
    public void TryDownload_LinuxWithValidSha256_ExtractsLibradicleSoAndSucceeds()
    {
        using var t = new TempDir();
        WriteSampleCMakeLists(t.Path, SampleCommit);

        byte[] zipBytes = CreateArchiveBytes("bin/libradicle.so", "fake-elf"u8.ToArray());
        string shaHex = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
        var handler = CreateReleaseHandler("radicle-linux64.zip", zipBytes, shaHex);

        bool ok = RadiclePrebuiltDownloader.TryDownload(
            t.Path,
            _ => { },
            new RadiclePrebuiltOptions
            {
                IsWindows = false,
                GetEnvironmentVariable = _ => null,
                GetAuthToken = () => null,
                HttpHandler = handler,
                EnsureSourceCheckout = (_, _, _) => true,
                VerifyInstalled = (_, _, _) => true,
            });

        Assert.True(ok);
        Assert.True(File.Exists(Path.Combine(t.Path, "native", "radicle", "bin", "libradicle.so")));
        Assert.True(File.Exists(Path.Combine(t.Path, "native", "radicle", "bin", "Radicle.props")));
    }

    [Fact]
    public void Build_PrebuiltFailsAbiVerification_RestoresExistingBinFilesAndFallsBackToCmake()
    {
        using var t = new TempDir();
        WriteSampleCMakeLists(t.Path, SampleCommit);

        string binDir = Path.Combine(t.Path, "native", "radicle", "bin");
        Directory.CreateDirectory(binDir);
        string dllPath = Path.Combine(binDir, "radicle.dll");
        string propsPath = Path.Combine(binDir, "Radicle.props");
        byte[] originalDll = "original-valid-dll"u8.ToArray();
        File.WriteAllBytes(dllPath, originalDll);
        File.WriteAllText(propsPath, "<Project><PropertyGroup><RadicleSourceDir>/original/src</RadicleSourceDir></PropertyGroup></Project>\n");

        byte[] zipBytes = CreateArchiveBytes("radicle.dll", "bad-abi"u8.ToArray());
        string shaHex = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
        var handler = CreateReleaseHandler("radicle-win64.zip", zipBytes, shaHex);

        int cmakeCalls = 0;
        var logs = new List<string>();
        bool ok = RadicleBuilder.Build(
            t.Path,
            logs.Add,
            findCmake: () => "cmake",
            runProcess: (_, _, _, _) => { cmakeCalls++; return 0; },
            tryDownloadPrebuilt: (dir, log) => RadiclePrebuiltDownloader.TryDownload(
                dir,
                log,
                new RadiclePrebuiltOptions
                {
                    IsWindows = true,
                    GetEnvironmentVariable = _ => null,
                    GetAuthToken = () => null,
                    HttpHandler = handler,
                    EnsureSourceCheckout = (_, _, _) => true,
                    VerifyInstalled = (_, _, _) => false,
                }));

        Assert.False(ok);
        Assert.Equal(0, cmakeCalls);
        Assert.Contains(logs, l => l.Contains("failed ABI verification", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(originalDll, File.ReadAllBytes(dllPath));
        Assert.Equal("/original/src", XDocument.Load(propsPath).Descendants("RadicleSourceDir").FirstOrDefault()?.Value);
    }

    [Theory]
    [InlineData("../evil/radicle.dll")]
    [InlineData(@"C:\evil\radicle.dll")]
    [InlineData("C:evil.dll")]
    public void TryDownload_ZipSlipEntry_RejectsArchiveAndFallsBack(string unsafeEntry)
    {
        using var t = new TempDir();
        WriteSampleCMakeLists(t.Path, SampleCommit);

        byte[] zipBytes = CreateArchiveBytes(unsafeEntry, "malicious"u8.ToArray());
        string shaHex = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
        var handler = CreateReleaseHandler("radicle-win64.zip", zipBytes, shaHex);

        var logs = new List<string>();
        bool ok = RadiclePrebuiltDownloader.TryDownload(
            t.Path,
            logs.Add,
            new RadiclePrebuiltOptions
            {
                IsWindows = true,
                GetEnvironmentVariable = _ => null,
                GetAuthToken = () => null,
                HttpHandler = handler,
            });

        Assert.False(ok);
        Assert.Contains(logs, l => l.Contains("unsafe zip entry path", StringComparison.OrdinalIgnoreCase));
        Assert.False(File.Exists(Path.Combine(t.Path, "native", "radicle", "bin", "radicle.dll")));
    }

    private static StubHttpHandler CreateReleaseHandler(string assetName, byte[] zipBytes, string shaHex)
    {
        string releaseJson = $$"""
            {
              "tag_name": "{{SampleTag}}",
              "draft": false,
              "assets": [
                { "name": "{{assetName}}", "browser_download_url": "https://github.com/G-A-R-D-E-N/Garden-Engine/releases/download/{{SampleTag}}/{{assetName}}" },
                { "name": "{{assetName}}.sha256", "browser_download_url": "https://github.com/G-A-R-D-E-N/Garden-Engine/releases/download/{{SampleTag}}/{{assetName}}.sha256" }
              ]
            }
            """;

        return new StubHttpHandler(req =>
        {
            string uri = req.RequestUri!.AbsoluteUri;
            if (uri.EndsWith($"/releases/tags/{SampleTag}", StringComparison.Ordinal))
                return JsonResponse(releaseJson);
            if (uri.EndsWith($"/{assetName}", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
            if (uri.EndsWith($"/{assetName}.sha256", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{shaHex}  {assetName}\n") };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
    }

    private static void WriteSampleCMakeLists(string projectDir, string commit)
    {
        string radicleDir = Path.Combine(projectDir, "native", "radicle");
        Directory.CreateDirectory(radicleDir);
        File.WriteAllText(
            Path.Combine(radicleDir, "CMakeLists.txt"),
            $"cmake_minimum_required(VERSION 3.25)\nset(RADICLE_COMMIT {commit})\n");
    }

    private static string InitGitRepoWithCommit(string dir)
    {
        Directory.CreateDirectory(dir);
        Repository.Init(dir);
        using var repo = new Repository(dir);
        File.WriteAllText(Path.Combine(dir, "README.md"), "test\n");
        Commands.Stage(repo, "README.md");
        var sig = new Signature("Nomad", "nomad@example.com", DateTimeOffset.UtcNow);
        Commit commit = repo.Commit("initial", sig, sig);
        return commit.Sha;
    }

    private static byte[] CreateArchiveBytes(string entryName, byte[] content)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry entry = zip.CreateEntry(entryName);
            using var s = entry.Open();
            s.Write(content, 0, content.Length);
        }
        return ms.ToArray();
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
