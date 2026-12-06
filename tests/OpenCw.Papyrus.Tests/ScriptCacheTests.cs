namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using OpenCommonwealth.Services.Papyrus;
using ScriptNames = OpenCommonwealth.Services.Papyrus.ScriptNames;
using ScriptSelection = OpenCommonwealth.Services.Papyrus.ScriptSelection;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;
using OpenCommonwealth.Services.Papyrus.Session;
using System.Globalization;
using System.Threading;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services;
using Radicle.Interop;
using Radicle.Interop.Native;
using InteropScriptSet = Radicle.Interop.ScriptSet;
using InteropAssetResolver = Radicle.Interop.AssetResolver;

public sealed class TempCache : IDisposable
{
    public TempCache()
    {
        Root = Path.Combine(Path.GetTempPath(), "opencw_papyrus_cache_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }
    public string DataRoot => Path.Combine(Root, "Data");

    public void Dispose()
    {
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, true);
        }
    }
}

public class ScriptCacheTests
{
    private static byte[] Pex(string payload)
    {
        var token = System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)))[..16];
        return CacheFixture.Candidates(TestHosts.Stub("Pex" + token)).Single().Read();
    }

    private static ScriptSourceCandidate Candidate(
        string name,
        ScriptSourceKind kind,
        int loadIndex,
        string payload,
        string? container = null)
    {
        var pex = Pex(payload);
        return new(name, kind, container ?? $"{kind}-{loadIndex}-{name}", loadIndex, pex.Length, () => pex);
    }

    private static IEnumerable<ScriptSourceCandidate[]> Permutations(
        IReadOnlyList<ScriptSourceCandidate> candidates)
    {
        if (candidates.Count == 0)
        {
            yield return Array.Empty<ScriptSourceCandidate>();
            yield break;
        }
        for (var index = 0; index < candidates.Count; ++index)
        {
            var rest = candidates.Where((_, position) => position != index).ToList();
            foreach (var tail in Permutations(rest))
            {
                yield return new[] { candidates[index] }.Concat(tail).ToArray();
            }
        }
    }

    [Fact]
    public void NormalizeNameLowercasesAndStripsTheExtension()
    {
        Assert.Equal("quests/qf_test", ScriptNames.NormalizeName("Quests\\QF_Test.PEX"));
        Assert.Equal("alias_script", ScriptNames.NormalizeName("alias_script"));
    }

    [Fact]
    public void NormalizeNameRefusesAParentComponentAsAnArgumentException()
    {
        Assert.Throws<ArgumentException>(() => ScriptNames.NormalizeName("Scripts/../escape.pex"));
    }

    [Fact]
    public void WinnerIsIndependentOfEnumerationOrder()
    {
        var candidates = new[]
        {
            Candidate("a", ScriptSourceKind.Loose, 1, "loose-one"),
            Candidate("a", ScriptSourceKind.Archive, 9, "archive-nine"),
            Candidate("a", ScriptSourceKind.Loose, 0, "loose-zero"),
        };

        foreach (var permutation in Permutations(candidates))
        {
            var winner = ScriptSelection.ResolveCandidates(permutation).Single().Winner;
            Assert.NotNull(winner);
            Assert.Equal(ScriptSourceKind.Loose, winner!.Kind);
            Assert.Equal(1, winner.LoadIndex);
        }
    }

    [Fact]
    public void LooseBeatsArchiveEvenAtALowerLoadIndex()
    {
        var loose = Candidate("a", ScriptSourceKind.Loose, 0, "loose");
        var winner = ScriptSelection.ResolveCandidates(new[]
        {
            Candidate("a", ScriptSourceKind.Archive, 50, "archive"),
            loose,
        }).Single().Winner;

        Assert.Equal(ScriptSourceKind.Loose, winner!.Kind);
        Assert.Equal(loose.Read(), winner.Read());
    }

    [Fact]
    public void HigherLoadIndexWinsAmongLooseScripts()
    {
        var seven = Candidate("a", ScriptSourceKind.Loose, 7, "seven");
        var winner = ScriptSelection.ResolveCandidates(new[]
        {
            Candidate("a", ScriptSourceKind.Loose, 2, "two"),
            seven,
        }).Single().Winner;

        Assert.Equal(7, winner!.LoadIndex);
        Assert.Equal(seven.Read(), winner.Read());
    }

    [Fact]
    public void ResolveCountsReplacedCandidatesAndOrdersByName()
    {
        var resolved = ScriptSelection.ResolveCandidates(new[]
        {
            Candidate("b", ScriptSourceKind.Loose, 0, "b"),
            Candidate("a", ScriptSourceKind.Archive, 3, "a3"),
            Candidate("a", ScriptSourceKind.Archive, 4, "a4"),
        });

        Assert.Equal(new[] { "a", "b" }, resolved.Select(entry => entry.Name).ToArray());
        Assert.Equal(1, resolved[0].Replaced);
        Assert.Equal(0, resolved[1].Replaced);
    }

    [Fact]
    public void BuildWritesWinnersAndManifest()
    {
        using var cache = new TempCache();
        var loose = Candidate("quests/qf_one", ScriptSourceKind.Loose, 1, "loose-payload");
        var result = ScriptCacheBuilder.Build(new[]
        {
            loose,
            Candidate("quests/qf_one", ScriptSourceKind.Archive, 4, "archive-payload"),
            Candidate("alias_script", ScriptSourceKind.Archive, 4, "archive-only"),
        }, cache.DataRoot, cache.Root);

        Assert.Equal(2, result.Manifest.ScriptCount);
        Assert.Equal(1, result.Manifest.LooseCount);
        Assert.Equal(1, result.Manifest.ArchiveCount);
        Assert.Equal(1, result.ReplacedCount);

        var pex = ScriptCacheLayout.PexPath(cache.Root, "quests/qf_one");
        Assert.True(File.Exists(pex));
        Assert.Equal(loose.Read(), File.ReadAllBytes(pex));

        var manifest = ScriptCacheBuilder.Load(cache.Root);
        Assert.NotNull(manifest);
        Assert.Equal("loose", manifest!.Find("quests/qf_one")!.Kind);
        Assert.Equal("archive", manifest.Find("alias_script")!.Kind);
    }

    [Fact]
    public void RebuildDropsRemovedScripts()
    {
        using var cache = new TempCache();
        ScriptCacheBuilder.Build(new[]
        {
            Candidate("a", ScriptSourceKind.Loose, 0, "a"),
            Candidate("b", ScriptSourceKind.Loose, 0, "b"),
        }, cache.DataRoot, cache.Root);
        Assert.True(File.Exists(ScriptCacheLayout.PexPath(cache.Root, "b")));

        var rebuilt = ScriptCacheBuilder.Build(new[]
        {
            Candidate("a", ScriptSourceKind.Loose, 0, "a"),
        }, cache.DataRoot, cache.Root);

        Assert.Equal(1, rebuilt.Manifest.ScriptCount);
        Assert.False(File.Exists(ScriptCacheLayout.PexPath(cache.Root, "b")));
        Assert.Null(ScriptCacheBuilder.Load(cache.Root)!.Find("b"));
        Assert.False(Directory.Exists(ScriptCacheLayout.ObsoleteDirectory(cache.Root)));
        Assert.False(File.Exists(ScriptCacheLayout.MarkerPath(cache.Root)));
    }

    [Fact]
    public void BuildRecoversFromAnInterruptedSwapBeforeTheFirstRename()
    {
        using var cache = new TempCache();
        var first = Candidate("a", ScriptSourceKind.Loose, 0, "first");
        ScriptCacheBuilder.Build(new[] { first }, cache.DataRoot, cache.Root);

        var incoming = ScriptCacheLayout.IncomingDirectory(cache.Root);
        Directory.CreateDirectory(Path.Combine(incoming, ScriptCacheLayout.ScriptsDirectoryName));
        File.WriteAllText(Path.Combine(incoming, ScriptCacheLayout.ManifestFileName), "{ partial");
        File.WriteAllText(ScriptCacheLayout.MarkerPath(cache.Root), "swapping");
        Assert.Equal(first.Read(), File.ReadAllBytes(ScriptCacheLayout.PexPath(cache.Root, "a")));

        var second = Candidate("a", ScriptSourceKind.Loose, 0, "second");
        var rebuilt = ScriptCacheBuilder.Build(new[] { second }, cache.DataRoot, cache.Root);

        Assert.Equal(1, rebuilt.Manifest.ScriptCount);
        Assert.Equal(second.Read(), File.ReadAllBytes(ScriptCacheLayout.PexPath(cache.Root, "a")));
        Assert.False(Directory.Exists(incoming));
        Assert.False(File.Exists(ScriptCacheLayout.MarkerPath(cache.Root)));
    }

    [Fact]
    public void RecoverRestoresThePreviousCacheWhenInterruptedBetweenRenames()
    {
        using var cache = new TempCache();
        var previous = Candidate("a", ScriptSourceKind.Loose, 0, "previous");
        ScriptCacheBuilder.Build(new[] { previous }, cache.DataRoot, cache.Root);

        Directory.Move(ScriptCacheLayout.CurrentDirectory(cache.Root),
            ScriptCacheLayout.ObsoleteDirectory(cache.Root));
        File.WriteAllText(ScriptCacheLayout.MarkerPath(cache.Root), "swapping");

        ScriptCacheBuilder.Recover(cache.Root);

        Assert.True(Directory.Exists(ScriptCacheLayout.CurrentDirectory(cache.Root)));
        Assert.False(Directory.Exists(ScriptCacheLayout.ObsoleteDirectory(cache.Root)));
        Assert.False(File.Exists(ScriptCacheLayout.MarkerPath(cache.Root)));
        Assert.Equal(previous.Read(), File.ReadAllBytes(ScriptCacheLayout.PexPath(cache.Root, "a")));
        Assert.Equal(1, ScriptCacheBuilder.Load(cache.Root)!.ScriptCount);
    }

    [Fact]
    public void RecoverIsSafeWithNoCacheAndNoMarker()
    {
        using var cache = new TempCache();
        ScriptCacheBuilder.Recover(cache.Root);

        Assert.Null(ScriptCacheBuilder.Load(cache.Root));
        Assert.False(Directory.Exists(ScriptCacheLayout.IncomingDirectory(cache.Root)));
    }

    [Fact]
    public void ManifestCarriesFingerprintsAndNotPayloads()
    {
        using var cache = new TempCache();
        const string payload = "payload-that-must-not-appear-in-the-manifest";
        var candidate = Candidate("a", ScriptSourceKind.Loose, 0, payload);
        var result = ScriptCacheBuilder.Build(new[] { candidate }, cache.DataRoot, cache.Root);

        var json = Encoding.UTF8.GetString(File.ReadAllBytes(ScriptCacheLayout.ManifestPath(cache.Root)));
        var pex = candidate.Read();

        Assert.Contains(ScriptCacheBuilder.Fingerprint(pex), json);
        Assert.DoesNotContain(payload, json);
        Assert.DoesNotContain(Convert.ToBase64String(pex), json);
        Assert.Equal(64, result.Manifest.Entries[0].Sha256.Length);
        Assert.Equal(pex.Length, result.Manifest.Entries[0].ByteSize);
    }

    [Fact]
    public void ManifestRecordsTheRadiclePin()
    {
        using var cache = new TempCache();
        var result = ScriptCacheBuilder.Build(Array.Empty<ScriptSourceCandidate>(), cache.DataRoot, cache.Root);

        Assert.True(result.Manifest.MatchesRadiclePin());
        Assert.Equal(RadiclePin.Repository, result.Manifest.RadicleRepository);
        Assert.Equal(RadiclePin.Commit, result.Manifest.RadicleCommit);
        Assert.Equal(RadiclePin.AbiVersion, result.Manifest.RadicleAbiVersion);
    }

    [Fact]
    public void UnavailableSourcesAreCountedNotIgnored()
    {
        using var cache = new TempCache();
        const string reason = "a stand-in unavailable source";
        var result = ScriptCacheBuilder.Build(new[] { Candidate("a", ScriptSourceKind.Loose, 0, "a") },
            cache.DataRoot, cache.Root, new[] { reason });

        Assert.Contains(reason, result.Unsupported);
        Assert.Contains(reason, result.Manifest.Unsupported);
        Assert.Equal(0, result.Manifest.ArchiveCount);
    }

    [Fact]
    public void LooseSourceEnumeratesNestedScriptsWithNormalizedNames()
    {
        using var data = new TempCache();
        var scripts = Path.Combine(data.Root, LooseScriptSource.ScriptsFolderName);
        Directory.CreateDirectory(Path.Combine(scripts, "Quest"));
        File.WriteAllText(Path.Combine(scripts, "Quest", "QF_Test.PEX"), "one");
        File.WriteAllText(Path.Combine(scripts, "TopScript.pex"), "two");
        File.WriteAllText(Path.Combine(scripts, "notes.txt"), "not a script");

        using var source = LooseScriptSource.Open(new[] { (data.Root, 4) });
        var found = source.Candidates
            .OrderBy(candidate => candidate.Name, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(2, found.Count);
        Assert.Equal(new[] { "quest/qf_test", "topscript" }, found.Select(c => c.Name).ToArray());
        Assert.All(found, candidate =>
        {
            Assert.Equal(ScriptSourceKind.Loose, candidate.Kind);
            Assert.Equal(4, candidate.LoadIndex);
            Assert.Equal(3L, candidate.ByteSize);
        });
        Assert.Equal("one", Encoding.UTF8.GetString(found[0].Read()));
    }

    [Fact]
    public void LooseSourceSkipsMissingDataTrees()
    {
        using var data = new TempCache();
        using var source = LooseScriptSource.Open(new[] { (data.Root, 0) });
        Assert.Empty(source.Candidates);
    }

    [Fact]
    public void LooseSourceShadowsAcrossRootsAndCountsReplacedLikeTheDirectoryWalk()
    {
        using var data = new TempCache();
        var low = Path.Combine(data.Root, "low", LooseScriptSource.ScriptsFolderName);
        var high = Path.Combine(data.Root, "high", LooseScriptSource.ScriptsFolderName);
        Directory.CreateDirectory(Path.Combine(low, "Quest"));
        Directory.CreateDirectory(Path.Combine(high, "Quest"));
        File.WriteAllText(Path.Combine(low, "Quest", "QF_Test.pex"), "low");
        File.WriteAllText(Path.Combine(high, "Quest", "QF_Test.pex"), "high");
        File.WriteAllText(Path.Combine(low, "OnlyLow.pex"), "only-low");
        var roots = new[] { (Path.GetDirectoryName(low)!, 0), (Path.GetDirectoryName(high)!, 1) };

        var expected = roots
            .SelectMany(root => Directory.EnumerateFiles(Path.Combine(root.Item1, LooseScriptSource.ScriptsFolderName), "*.pex", SearchOption.AllDirectories)
                .Select(path => Candidate(ScriptNames.NormalizeName(Path.GetRelativePath(root.Item1, path)),
                    ScriptSourceKind.Loose, root.Item2, Encoding.UTF8.GetString(File.ReadAllBytes(path)), path)))
            .ToList();
        var oldPath = ScriptSelection.ResolveCandidates(expected);

        using var source = LooseScriptSource.Open(roots);
        var newPath = ScriptSelection.ResolveCandidates(source.Candidates);

        Assert.Equal(oldPath.Select(r => (r.Name, r.Winner.LoadIndex, r.Replaced)).ToArray(),
            newPath.Select(r => (r.Name, r.Winner.LoadIndex, r.Replaced)).ToArray());
        var qf = Assert.Single(newPath, r => r.Name == "quest/qf_test");
        Assert.Equal(1, qf.Replaced);
        Assert.Equal(1, qf.Winner.LoadIndex);
        Assert.Equal("high", Encoding.UTF8.GetString(qf.Winner.Read()));
        Assert.Equal(0, Assert.Single(newPath, r => r.Name == "onlylow").Replaced);
    }

    [Fact]
    public void AWarmRebuildReusesEveryUnchangedScript()
    {
        using var cache = new TempCache();
        var a = Candidate("a", ScriptSourceKind.Loose, 0, "a");
        var b = Candidate("b", ScriptSourceKind.Archive, 1, "b");
        var cold = ScriptCacheBuilder.Build(new[] { a, b }, cache.DataRoot, cache.Root);
        var warm = ScriptCacheBuilder.Build(new[] { a, b }, cache.DataRoot, cache.Root);

        Assert.Equal((2, 0), (cold.ConvertedCount, cold.ReusedCount));
        Assert.Equal((0, 2), (warm.ConvertedCount, warm.ReusedCount));
        Assert.Equal(b.Read(), File.ReadAllBytes(ScriptCacheLayout.PexPath(cache.Root, "b")));
    }

    [Fact]
    public void AMissingPexFileIsReconvertedNotReused()
    {
        using var cache = new TempCache();
        var a = Candidate("a", ScriptSourceKind.Loose, 0, "a");
        var b = Candidate("b", ScriptSourceKind.Loose, 0, "b");
        ScriptCacheBuilder.Build(new[] { a, b }, cache.DataRoot, cache.Root);
        File.Delete(ScriptCacheLayout.PexPath(cache.Root, "b"));

        var warm = ScriptCacheBuilder.Build(new[] { a, b }, cache.DataRoot, cache.Root);

        Assert.Equal((1, 1), (warm.ConvertedCount, warm.ReusedCount));
        Assert.Equal(b.Read(), File.ReadAllBytes(ScriptCacheLayout.PexPath(cache.Root, "b")));
    }

    [Fact]
    public void OnlyAChangedOrNewScriptIsReconverted()
    {
        using var cache = new TempCache();
        var a = Candidate("a", ScriptSourceKind.Loose, 0, "a");
        ScriptCacheBuilder.Build(new[]
        {
            a,
            Candidate("b", ScriptSourceKind.Loose, 0, "b"),
        }, cache.DataRoot, cache.Root);

        var b2 = Candidate("b", ScriptSourceKind.Loose, 0, "b2");
        var result = ScriptCacheBuilder.Build(new[]
        {
            a,
            b2,
            Candidate("c", ScriptSourceKind.Loose, 0, "c"),
        }, cache.DataRoot, cache.Root);

        Assert.Equal((2, 1), (result.ConvertedCount, result.ReusedCount));
        Assert.Equal(b2.Read(), File.ReadAllBytes(ScriptCacheLayout.PexPath(cache.Root, "b")));
    }

    [Fact]
    public void AFailedConversionIsCountedAndNotCached()
    {
        using var cache = new TempCache();

        var result = ScriptCacheBuilder.Build(new[]
        {
            Candidate("good", ScriptSourceKind.Loose, 0, "good"),
            CacheFixture.Candidate("bad", Encoding.UTF8.GetBytes("bad")),
        }, cache.DataRoot, cache.Root);

        Assert.Equal(1, result.Manifest.ScriptCount);
        Assert.Contains(result.Unsupported, line => line.StartsWith("bad: ", StringComparison.Ordinal));
        Assert.False(File.Exists(ScriptCacheLayout.PexPath(cache.Root, "bad")));
    }

    [Fact]
    public void TheCacheHoldsEachWinnersPexPayloadAndNoIr()
    {
        using var cache = new TempCache();
        ScriptCacheBuilder.Build(new[] { Candidate("quest/qf_a", ScriptSourceKind.Loose, 0, "a") }, cache.DataRoot,
            cache.Root);

        var files = Directory.EnumerateFiles(cache.Root, "*", SearchOption.AllDirectories).ToList();
        Assert.DoesNotContain(files, path => path.EndsWith(".gir", StringComparison.Ordinal));
        Assert.Contains(files, path => path.EndsWith(ScriptCacheLayout.PexExtension, StringComparison.OrdinalIgnoreCase));
        Assert.Equal("scripts/quest/qf_a.pex", ScriptCacheBuilder.Load(cache.Root)!.Find("quest/qf_a")!.PexFile);
    }

    [Fact]
    public void PexPayloadRoundTripsThroughBuildAndLoad()
    {
        using var cache = new TempCache();
        var candidate = Assert.Single(CacheFixture.Candidates(TestHosts.Stub("Probe")));
        var payload = candidate.Read();

        var built = CacheFixture.Build(cache.Root, new[] { candidate });

        var entry = Assert.Single(built.Manifest.Entries);
        Assert.Equal(ScriptCacheBuilder.Fingerprint(payload), entry.PexSha256);
        Assert.Equal(payload, File.ReadAllBytes(ScriptCacheLayout.PexPath(cache.Root, "Probe")));
        using var session = GameSessionLoader.Load(cache.Root);
        Assert.Equal(payload, session.PexScripts["Probe"]);
        Assert.True(session.Host.HasScript("Probe"));
    }
}

public sealed class ScriptCacheIdentityTests
{
    [Theory]
    [InlineData(false, "Shared")]
    [InlineData(false, "sHaReD")]
    [InlineData(true, "Shared")]
    [InlineData(true, "sHaReD")]
    public void AnAmbiguousLibraryCannotReplaceTheHealthySnapshot(bool reuse, string otherClass)
    {
        using var cache = new TempCache();
        var first = Candidate("first", "Shared");
        ScriptCacheBuilder.Build(new[] { reuse ? first : Candidate("healthy", "Healthy") }, "project-authored", cache.Root);
        var before = Snapshot(cache.Root);
        var error = Assert.Throws<InvalidOperationException>(() => ScriptCacheBuilder.Build(
            new[] { first, Candidate("second", otherClass) }, "project-authored", cache.Root));
        Assert.Contains("already in the library", error.Message);
        Assert.Contains("first", error.Message);
        Assert.Contains("second", error.Message);
        Assert.Equal(before, Snapshot(cache.Root));
        Assert.False(File.Exists(ScriptCacheLayout.MarkerPath(cache.Root)));
        using var session = GameSessionLoader.Load(cache.Root);
        Assert.True(session.Host.HasScript(reuse ? "Shared" : "Healthy"));
    }

    [Fact]
    public void AMissingCacheIsRefusedWithARebuildInstruction()
    {
        using var cache = new TempCache();

        var error = Assert.Throws<InvalidOperationException>(() => GameSessionLoader.Load(cache.Root));

        Assert.Contains("no script cache", error.Message, StringComparison.Ordinal);
        Assert.Contains(cache.Root, error.Message, StringComparison.Ordinal);
        Assert.Contains("--scripts-only", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MalformedReusedPexCannotBeRepublished()
    {
        using var cache = new TempCache();
        var candidate = Candidate("first", "Shared");
        ScriptCacheBuilder.Build(new[] { candidate }, "project-authored", cache.Root);
        File.WriteAllText(ScriptCacheLayout.PexPath(cache.Root, "first"), "malformed PEX");
        var before = Snapshot(cache.Root);
        Assert.ThrowsAny<Exception>(() => ScriptCacheBuilder.Build(new[] { candidate }, "project-authored", cache.Root));
        Assert.Equal(before, Snapshot(cache.Root));
        Assert.False(File.Exists(ScriptCacheLayout.MarkerPath(cache.Root)));
    }

    [Fact]
    public void ACacheBuiltForOneProfileLoadOrderIsRefusedForAnother()
    {
        using var cache = new TempCache();
        var profileA = Path.Combine(cache.Root, "profile-a");
        var profileB = Path.Combine(cache.Root, "profile-b");
        var first = Candidate("first", "Shared");
        var built = ScriptCacheBuilder.Build(new[] { first }, "profile-a", cache.Root,
            loadOrderRoots: new[] { profileA });

        Assert.Equal(new[] { profileA }, built.Manifest.LoadOrderRoots);
        Assert.Equal(64, built.Manifest.SourceSetSha256.Length);
        using (var session = GameSessionLoader.Load(cache.Root, new[] { profileA })) Assert.True(session.Host.HasScript("Shared"));
        var warm = ScriptCacheBuilder.Build(new[] { first }, "profile-a", cache.Root, loadOrderRoots: new[] { profileA });
        Assert.Equal(built.Manifest.SourceSetSha256, warm.Manifest.SourceSetSha256);
        var changed = ScriptCacheBuilder.Build(new[] { Candidate("first", "Changed") }, "profile-a", cache.Root,
            loadOrderRoots: new[] { profileA });
        Assert.NotEqual(built.Manifest.SourceSetSha256, changed.Manifest.SourceSetSha256);

        var error = Assert.Throws<InvalidOperationException>(() => GameSessionLoader.Load(cache.Root, new[] { profileB }));

        Assert.Contains(profileA, error.Message, StringComparison.Ordinal);
        Assert.Contains(profileB, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ACacheBuiltForOnePluginOrderIsRefusedForAnother()
    {
        using var cache = new TempCache();
        var profile = Path.Combine(cache.Root, "profile");
        var order = new[] { Path.Combine(profile, "Fallout4.esm"), Path.Combine(profile, "Mod.esp") };
        var built = ScriptCacheBuilder.Build(new[] { Candidate("first", "Shared") }, "profile", cache.Root,
            loadOrderRoots: new[] { profile }, loadOrderPlugins: order);

        Assert.Equal(new[] { "Fallout4.esm", "Mod.esp" }, built.Manifest.LoadOrderPlugins);
        using (var session = GameSessionLoader.Load(cache.Root, new[] { profile }, new[] { "fallout4.esm", "mod.esp" }))
            Assert.True(session.Host.HasScript("Shared"));

        var reordered = Assert.Throws<InvalidOperationException>(() =>
            GameSessionLoader.Load(cache.Root, new[] { profile }, new[] { "Mod.esp", "Fallout4.esm" }));
        Assert.Contains("plugin order", reordered.Message, StringComparison.Ordinal);
        var added = Assert.Throws<InvalidOperationException>(() =>
            GameSessionLoader.Load(cache.Root, new[] { profile }, new[] { "Fallout4.esm", "Mod.esp", "Other.esp" }));
        Assert.Contains("Other.esp", added.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ACacheIsRefusedWhenAPluginFileChangedUnderTheSameName()
    {
        using var cache = new TempCache();
        var profile = Path.Combine(cache.Root, "profile");
        Directory.CreateDirectory(profile);
        var order = new[] { Path.Combine(profile, "Fallout4.esm"), Path.Combine(profile, "Mod.esp") };
        foreach (var plugin in order) File.WriteAllBytes(plugin, new byte[16]);
        var built = ScriptCacheBuilder.Build(new[] { Candidate("first", "Shared") }, "profile", cache.Root,
            loadOrderRoots: new[] { profile }, loadOrderPlugins: order);

        Assert.Equal(2, built.Manifest.LoadOrderPluginStats!.Count);
        Assert.StartsWith("fallout4.esm|16|", built.Manifest.LoadOrderPluginStats[0], StringComparison.Ordinal);
        Assert.True(built.Manifest.MatchesPluginStats(order));
        using (var session = GameSessionLoader.Load(cache.Root, new[] { profile }, order)) Assert.True(session.Host.HasScript("Shared"));

        File.WriteAllBytes(order[1], new byte[17]);

        Assert.False(built.Manifest.MatchesPluginStats(order));
        var error = Assert.Throws<InvalidOperationException>(() => GameSessionLoader.Load(cache.Root, new[] { profile }, order));
        Assert.Contains("plugin files", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACacheIsRefusedWhenAPluginChangesTimeAtTheSameSizeOrDisappears(bool deleted)
    {
        using var cache = new TempCache();
        var profile = Path.Combine(cache.Root, "profile");
        Directory.CreateDirectory(profile);
        var order = new[] { Path.Combine(profile, "Fallout4.esm"), Path.Combine(profile, "Mod.esp") };
        foreach (var plugin in order) File.WriteAllBytes(plugin, new byte[16]);
        ScriptCacheBuilder.Build(new[] { Candidate("first", "Shared") }, "profile", cache.Root,
            loadOrderRoots: new[] { profile }, loadOrderPlugins: order);
        using (var session = GameSessionLoader.Load(cache.Root, new[] { profile }, order)) Assert.True(session.Host.HasScript("Shared"));

        if (deleted) File.Delete(order[1]);
        else File.SetLastWriteTimeUtc(order[1], File.GetLastWriteTimeUtc(order[1]).AddSeconds(30));

        var error = Assert.Throws<InvalidOperationException>(() => GameSessionLoader.Load(cache.Root, new[] { profile }, order));
        Assert.Contains("plugin files", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ABuildWithoutPluginsRecordsNoStats()
    {
        using var cache = new TempCache();
        var built = ScriptCacheBuilder.Build(new[] { Candidate("first", "Shared") }, "profile", cache.Root);
        Assert.Empty(built.Manifest.LoadOrderPluginStats!);
        Assert.Equal(9, ScriptCacheManifest.CurrentFormatVersion);
    }

    private static ScriptSourceCandidate Candidate(string name, string className) =>
        CacheFixture.Candidate(name, CacheFixture.Candidates(TestHosts.Stub(className)).Single().Read());

    private static KeyValuePair<string, string>[] Snapshot(string root)
    {
        var current = ScriptCacheLayout.CurrentDirectory(root);
        return Directory.EnumerateFiles(current, "*", SearchOption.AllDirectories)
            .Select(path => new KeyValuePair<string, string>(Path.GetRelativePath(current, path),
                ScriptCacheBuilder.Fingerprint(File.ReadAllBytes(path))))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
    }
}

public sealed class ScriptCacheIntegrityTests
{
    private static byte[] Pex(string function) =>
        ConformanceScripts.Compile(new[] { ("Probe", TestHosts.Stub("Probe", null, $"Function {function}()\nEndFunction").Source) })["Probe"];

    private static ScriptSourceCandidate Candidate(byte[] payload) => CacheFixture.Candidate("probe", payload);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TamperedPexIsRefusedOnLoadAndWarmRebuild(bool rebuild)
    {
        using var cache = new TempCache();
        var candidate = Candidate(Pex("Original"));
        ScriptCacheBuilder.Build(new[] { candidate }, "project-authored", cache.Root);
        var damaged = Encoding.UTF8.GetBytes("tampered payload");
        File.WriteAllBytes(ScriptCacheLayout.PexPath(cache.Root, "probe"), damaged);
        var before = Encoding.UTF8.GetString(File.ReadAllBytes(ScriptCacheLayout.ManifestPath(cache.Root)));

        var error = Assert.Throws<InvalidOperationException>(() =>
        {
            if (rebuild) ScriptCacheBuilder.Build(new[] { candidate }, "project-authored", cache.Root);
            else GameSessionLoader.Load(cache.Root);
        });
        Assert.Contains("PEX", error.Message);
        Assert.Contains("probe", error.Message);
        Assert.Equal(before, Encoding.UTF8.GetString(File.ReadAllBytes(ScriptCacheLayout.ManifestPath(cache.Root))));
        Assert.Equal(damaged, File.ReadAllBytes(ScriptCacheLayout.PexPath(cache.Root, "probe")));
        Assert.False(File.Exists(ScriptCacheLayout.MarkerPath(cache.Root)));
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(false, "wrong")]
    [InlineData(true, "")]
    [InlineData(true, "wrong")]
    public void MissingOrWrongPexFingerprintIsRefused(bool rebuild, string fingerprint)
    {
        using var cache = new TempCache();
        var candidate = Candidate(Pex("Original"));
        var built = ScriptCacheBuilder.Build(new[] { candidate }, "project-authored", cache.Root);
        File.WriteAllText(ScriptCacheLayout.ManifestPath(cache.Root), (built.Manifest with
        {
            Entries = new[] { built.Manifest.Entries.Single() with { PexSha256 = fingerprint } },
        }).ToJson());
        var error = Assert.Throws<InvalidOperationException>(() =>
        {
            if (rebuild) ScriptCacheBuilder.Build(new[] { candidate }, "project-authored", cache.Root);
            else GameSessionLoader.Load(cache.Root);
        });
        Assert.Contains("PEX", error.Message);
    }

    [Fact]
    public void TamperedPexFileValueIsRefusedOnLoad()
    {
        using var cache = new TempCache();
        var candidate = Candidate(Pex("Original"));
        var built = ScriptCacheBuilder.Build(new[] { candidate }, "project-authored", cache.Root);
        File.WriteAllText(ScriptCacheLayout.ManifestPath(cache.Root), (built.Manifest with
        {
            Entries = new[] { built.Manifest.Entries.Single() with { PexFile = "scripts/elsewhere.pex" } },
        }).ToJson());
        var error = Assert.Throws<InvalidOperationException>(() => GameSessionLoader.Load(cache.Root));
        Assert.Contains("PEX", error.Message);
    }

    [Fact]
    public void FormatFourManifestIsRejectedOnLoad()
    {
        using var cache = new TempCache();
        var built = ScriptCacheBuilder.Build(new[] { Candidate(Pex("Original")) }, "project-authored", cache.Root);
        File.WriteAllText(ScriptCacheLayout.ManifestPath(cache.Root), (built.Manifest with { FormatVersion = 4 }).ToJson());
        var error = Assert.Throws<InvalidOperationException>(() => GameSessionLoader.Load(cache.Root));
        Assert.Contains("format", error.Message);
    }

    [Fact]
    public void HealthyCacheStillLoadsAndReusesWhileFormatFiveRequiresReconversion()
    {
        using var cache = new TempCache();
        var candidate = Candidate(Pex("Original"));
        var cold = ScriptCacheBuilder.Build(new[] { candidate }, "project-authored", cache.Root);
        var entry = Assert.Single(cold.Manifest.Entries);
        using (var loaded = GameSessionLoader.Load(cache.Root)) Assert.True(loaded.Host.HasScript("Probe"));
        var warm = ScriptCacheBuilder.Build(new[] { candidate }, "project-authored", cache.Root);
        Assert.Equal((0, 1), (warm.ConvertedCount, warm.ReusedCount));
        Assert.Equal(entry, Assert.Single(warm.Manifest.Entries));

        File.WriteAllText(ScriptCacheLayout.ManifestPath(cache.Root), (cold.Manifest with { FormatVersion = 5 }).ToJson());
        Assert.Throws<InvalidOperationException>(() => GameSessionLoader.Load(cache.Root));
        var migrated = ScriptCacheBuilder.Build(new[] { candidate }, "project-authored", cache.Root);
        Assert.Equal((1, 0), (migrated.ConvertedCount, migrated.ReusedCount));
        Assert.Equal(ScriptCacheManifest.CurrentFormatVersion, migrated.Manifest.FormatVersion);
        using (var loaded = GameSessionLoader.Load(cache.Root)) Assert.True(loaded.Host.HasScript("Probe"));
    }

    [Fact]
    public void ParallelPexLoadPreservesManifestOrderAndReadsQuestStartupOnce()
    {
        using var cache = new TempCache();
        var sources = Enumerable.Range(0, 12)
            .Select(i => ($"BatchScript{i:00}", TestHosts.Stub($"BatchScript{i:00}", null, "Function Ping()\nEndFunction").Source))
            .ToArray();
        var compiled = ConformanceScripts.Compile(sources);
        var candidates = sources
            .Select(item => CacheFixture.Candidate(item.Item1.ToLowerInvariant(), compiled[item.Item1]))
            .ToArray();
        var built = ScriptCacheBuilder.Build(candidates, "project-authored", cache.Root);
        var startupReads = 0;
        using var loaded = GameSessionLoader.Load(cache.Root, readQuestStartup: (root, manifest, _) =>
        {
            startupReads++;
            return ScriptCacheBuilder.ReadQuestStartupFromScriptCache(root, manifest);
        });
        Assert.Equal(1, startupReads);
        Assert.Equal(built.Manifest.Entries.Select(entry => entry.Name), loaded.PexScripts.Keys);
        foreach (var (name, _) in sources) Assert.True(loaded.Host.HasScript(name));
    }
}

public class ScriptAttachmentsTests
{
    private const string ProducerJson = """
    [
      {"name":"QuestScript","properties":[
        {"name":"Count","type":"Int","value":"7"},
        {"name":"Speed","type":"Float","value":"1.5"},
        {"name":"Enabled","type":"Bool","value":"True"},
        {"name":"Label","type":"String","value":"hello"},
        {"name":"Target","type":"Object","value":"00012345:Fallout4.esm"}
      ]}
    ]
    """;

    private static string WithCulture(string culture, Func<string> body)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            return body();
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void ParsesTypedValues()
    {
        var attachments = ScriptAttachments.Parse(ProducerJson);

        var script = Assert.Single(attachments);
        Assert.Equal("QuestScript", script.Name);
        Assert.Equal(5, script.Values.Count);
        Assert.Equal(ScriptValueKind.Int, script.Values[0].Kind);
        Assert.Equal("7", script.Values[0].Value);
        Assert.Equal(ScriptValueKind.Float, script.Values[1].Kind);
        Assert.Equal("1.5", script.Values[1].Value);
        Assert.Equal(ScriptValueKind.Bool, script.Values[2].Kind);
        Assert.Equal("true", script.Values[2].Value);
        Assert.Equal(ScriptValueKind.String, script.Values[3].Kind);
        Assert.Equal("hello", script.Values[3].Value);
        Assert.Equal(ScriptValueKind.Object, script.Values[4].Kind);
        Assert.Equal("00012345:Fallout4.esm", script.Values[4].Value);
        Assert.All(script.Values, value => Assert.True(value.IsSupported));
        Assert.Equal(0, ScriptAttachments.CountUnsupportedValues(attachments));
    }

    [Fact]
    public void MetadataRoundTripsEveryValue()
    {
        var attachments = ScriptAttachments.Parse(ProducerJson);
        var metadata = ScriptAttachments.ToMetadataJson(attachments);
        var again = ScriptAttachments.Parse(metadata);

        Assert.Equal(attachments.Count, again.Count);
        for (var index = 0; index < attachments.Count; ++index)
        {
            Assert.Equal(attachments[index].Name, again[index].Name);
            Assert.Equal(attachments[index].Values.Count, again[index].Values.Count);
            for (var value = 0; value < attachments[index].Values.Count; ++value)
            {
                Assert.Equal(attachments[index].Values[value], again[index].Values[value]);
            }
        }
    }

    [Fact]
    public void UnsupportedKindsAreExplicitAndSurviveTheRoundTrip()
    {
        const string json = """
        [{"name":"QuestScript","properties":[
          {"name":"Array","type":"Variable","value":"[1, 2]"},
          {"name":"Weird","type":"ScriptPropertyStruct","value":"{}"}
        ]}]
        """;

        var attachments = ScriptAttachments.Parse(json);
        var script = Assert.Single(attachments);
        Assert.All(script.Values, value =>
        {
            Assert.Equal(ScriptValueKind.Unsupported, value.Kind);
            Assert.Null(value.Value);
            Assert.False(string.IsNullOrWhiteSpace(value.Reason));
        });
        Assert.Equal(2, ScriptAttachments.CountUnsupportedValues(attachments));

        var metadata = ScriptAttachments.ToMetadataJson(attachments);
        Assert.Contains("unsupported", metadata, StringComparison.Ordinal);

        var again = ScriptAttachments.Parse(metadata);
        Assert.Equal(script.Values, Assert.Single(again).Values);
    }

    [Fact]
    public void DuplicateScriptsOnOneOwnerAreCounted()
    {
        const string json = """
        [
          {"name":"Same","properties":[]},
          {"name":"Other","properties":[]},
          {"name":"Same","properties":[]}
        ]
        """;

        var attachments = ScriptAttachments.Parse(json);
        Assert.Equal(3, attachments.Count);
        Assert.Equal(1, ScriptAttachments.CountDuplicateNames(attachments));
        Assert.Equal(0, ScriptAttachments.CountDuplicateNames(ScriptAttachments.Parse(ProducerJson)));
    }

    [Fact]
    public void CaseVariantsCountAsOneDuplicateGroupWithoutRenamingScripts()
    {
        const string json = """
        [{"name":"DoorScript","properties":[]},{"name":"doorscript","properties":[]},
         {"name":"DOORSCRIPT","properties":[]},{"name":"Other","properties":[]}]
        """;
        var attachments = ScriptAttachments.Parse(json);
        var expected = new[] { "DoorScript", "doorscript", "DOORSCRIPT", "Other" };
        Assert.Equal(expected, attachments.Select(script => script.Name));
        Assert.Equal(1, ScriptAttachments.CountDuplicateNames(attachments));
        var roundTrip = ScriptAttachments.Parse(ScriptAttachments.ToMetadataJson(attachments));
        Assert.Equal(expected, roundTrip.Select(script => script.Name));
        Assert.Equal(1, ScriptAttachments.CountDuplicateNames(roundTrip));
    }

    [Fact]
    public void LocaleDoesNotChangeFloats()
    {
        var invariant = WithCulture("en-US", () =>
            ScriptAttachments.ToMetadataJson(ScriptAttachments.Parse(ProducerJson)));
        var comma = WithCulture("de-DE", () =>
            ScriptAttachments.ToMetadataJson(ScriptAttachments.Parse(ProducerJson)));

        Assert.Equal(invariant, comma);
        Assert.Contains("\"1.5\"", invariant, StringComparison.Ordinal);
        Assert.DoesNotContain("1,5", invariant, StringComparison.Ordinal);
    }

    [Fact]
    public void ACommaDecimalProducerValueIsAcceptedAndNormalized()
    {
        const string json = """
        [{"name":"S","properties":[{"name":"Speed","type":"Float","value":"1,5"}]}]
        """;

        var metadata = WithCulture("de-DE", () =>
            ScriptAttachments.ToMetadataJson(ScriptAttachments.Parse(json)));

        Assert.Contains("\"1.5\"", metadata, StringComparison.Ordinal);
        Assert.DoesNotContain("1,5", metadata, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnparseableFloatIsUnsupportedRatherThanZero()
    {
        const string json = """
        [{"name":"S","properties":[{"name":"Speed","type":"Float","value":"not-a-number"}]}]
        """;

        var value = Assert.Single(Assert.Single(ScriptAttachments.Parse(json)).Values);
        Assert.Equal(ScriptValueKind.Unsupported, value.Kind);
        Assert.Null(value.Value);
        Assert.Contains("not-a-number", value.Reason!, StringComparison.Ordinal);
    }

    [Fact]
    public void BlankInputHasNoAttachments()
    {
        Assert.Empty(ScriptAttachments.Parse(null));
        Assert.Empty(ScriptAttachments.Parse(""));
        Assert.Empty(ScriptAttachments.Parse("   "));
        Assert.Equal("[]", ScriptAttachments.ToMetadataJson(Array.Empty<ScriptAttachment>()));
    }

    [Fact]
    public void NaNTextIsUnsupportedAndItsRefusalSurvivesMetadataRoundTrip()
    {
        const string json = """
        [{"name":"S","properties":[{"name":"Speed","type":"Float","value":"NaN"}]}]
        """;
        Assert.False(ScriptAttachments.TryNormalizeFloat("NaN", out _));
        var attachments = ScriptAttachments.Parse(json);
        var value = Assert.Single(Assert.Single(attachments).Values);
        Assert.Equal(ScriptValueKind.Unsupported, value.Kind);
        Assert.Null(value.Value);
        Assert.Contains("NaN", value.Reason!, StringComparison.Ordinal);
        Assert.Equal(1, ScriptAttachments.CountUnsupportedValues(attachments));
        Assert.Equal(value, Assert.Single(Assert.Single(ScriptAttachments.Parse(
            ScriptAttachments.ToMetadataJson(attachments))).Values));
    }

    [Fact]
    public void MalformedJsonFailsLoudly()
    {
        Assert.Throws<FormatException>(() => ScriptAttachments.Parse("{ not json"));
        Assert.Throws<FormatException>(() => ScriptAttachments.Parse("{\"name\":\"S\"}"));
    }

    [Fact]
    public void MetadataKeyIsStable()
    {
        Assert.Equal("fo4_scripts", ScriptAttachments.MetadataKey);
    }
}

public class ScriptAttachmentContainerTests
{
    private static readonly PapyrusOwnerId Owner = PapyrusOwnerId.ForPlacedReference("Base:Probe.esp", "Ref:Probe.esp");

    private const string Metadata = """
    [{"name":"Holder","properties":[
      {"name":"Refs","type":"Array","elementType":"Object","elements":[
        {"name":"","type":"Object","value":"000001:Probe.esp"},
        {"name":"","type":"Object","value":"000002:Probe.esp"},
        {"name":"","type":"Object","value":"000003:Probe.esp"},
        {"name":"","type":"Object","value":null,"none":true}]},
      {"name":"Rows","type":"Array","elementType":"Struct","elements":[
        {"name":"","type":"Struct","members":[{"name":"Speed","type":"Int","value":"4"},{"name":"Label","type":"String","value":"a"}]},
        {"name":"","type":"Struct","members":[{"name":"Speed","type":"Int","value":"9"},{"name":"Label","type":"String","value":"b"}]}]},
      {"name":"Single","type":"Struct","members":[{"name":"Speed","type":"Int","value":"6"},{"name":"Label","type":"String","value":"s"}]}
    ]}]
    """;

    private static GameSession Session(out List<string> reports)
    {
        var rows = new[] { "vm.session.cell_lifecycle", "vmad.reference_compiled_attachments", "owner.engine_identity", "vmad.reference_source", "vmad.value_binding" }
            .Select(key => (key, "ENGINE_POLICY")).ToArray();
        var gate = TestHosts.Gate(rows);
        var session = new GameSession(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference"),
            TestHosts.Stub("External", null, "Function Report(Int count, Int speed, String label, Int single) global native"),
            new ScriptSpec("Holder",
                "Scriptname Holder\n" +
                "Struct Row\n  Int Speed = 1\n  String Label = \"d\"\nEndStruct\n" +
                "ObjectReference[] Property Refs Auto\n" +
                "Row[] Property Rows Auto\n" +
                "Row Property Single Auto\n" +
                "Function OnInit()\n  External.Report(Refs.Length, Rows[1].Speed, Rows[1].Label, Single.Speed)\nEndFunction\n")), gate);
        var seen = new List<string>();
        session.Host.RegisterNative(new NativeId("External", "Report"),
            args => { seen.Add($"{args[0].Integer},{args[1].Integer},{args[2].Text},{args[3].Integer}"); return PapyrusValue.None; });
        reports = seen;
        return session;
    }

    [Fact]
    public void ArrayAndStructPropertiesRoundTripThroughTheMetadata()
    {
        var attachments = ScriptAttachments.Parse(Metadata);
        var properties = attachments.Single().Values;

        Assert.All(properties, value => Assert.True(value.IsSupported));
        Assert.Equal(ScriptValueKind.Array, properties[0].Kind);
        Assert.Equal("Object", properties[0].ElementType);
        Assert.Equal(4, properties[0].Elements!.Count);
        Assert.Null(properties[0].Elements![3].Value);
        Assert.Equal("Struct", properties[1].ElementType);
        Assert.Equal(new[] { "4", "9" }, properties[1].Elements!.Select(item => item.Members![0].Value));
        Assert.Equal(ScriptValueKind.Struct, properties[2].Kind);
        Assert.Equal(ScriptAttachments.ToMetadataJson(attachments), ScriptAttachments.ToMetadataJson(ScriptAttachments.Parse(ScriptAttachments.ToMetadataJson(attachments))));
    }

    [Fact]
    public void OneUndecodableNestedValueMakesTheWholePropertyUnsupported()
    {
        var json = """
        [{"name":"Holder","properties":[{"name":"Refs","type":"Array","elementType":"Object","elements":[
          {"name":"","type":"Object","value":"000001:Probe.esp"},
          {"name":"","type":"Object","value":null,"unsupported":"alias-bound object properties are unproven"}]}]}]
        """;

        var value = Assert.Single(Assert.Single(ScriptAttachments.Parse(json)).Values);

        Assert.Equal(ScriptValueKind.Unsupported, value.Kind);
        Assert.Contains("alias-bound", value.Reason);
    }

    [Theory]
    [InlineData("{\"name\":\"X\",\"type\":\"Array\",\"elements\":[]}")]
    [InlineData("{\"name\":\"X\",\"type\":\"Struct\",\"members\":[]}")]
    [InlineData("{\"name\":\"X\",\"type\":\"Array\",\"elementType\":\"Int\"}")]
    public void AContainerWithoutItsGuideIsUnsupportedNotEmpty(string property)
    {
        var json = "[{\"name\":\"Holder\",\"properties\":[" + property + "]}]";

        Assert.Equal(ScriptValueKind.Unsupported, ScriptAttachments.Parse(json).Single().Values.Single().Kind);
    }

    [Fact]
    public void ASessionAttachesArrayAndStructPropertiesAndTheScriptReadsThem()
    {
        using var session = Session(out var seen);

        var result = session.AttachReference("Cell", Owner, Metadata);

        Assert.Null(result.Refusal);
        Assert.All(result.Initialization, step => Assert.True(step.Completed, step.Message));
        Assert.Equal(new[] { "4,9,b,6" }, seen);
    }

    [Fact]
    public void AttachedReferenceScriptsPromoteHeldReferenceArrays()
    {
        using var session = Session(out _);

        var result = session.AttachReference("Cell", Owner, Metadata);

        Assert.Null(result.Refusal);
        Assert.True(session.IsPersistent("000001:Probe.esp"));
        Assert.True(session.IsPersistent("000002:Probe.esp"));
        Assert.True(session.IsPersistent("000003:Probe.esp"));
    }

    [Fact]
    public void HeldStructsAndArraysPromoteReferencesEvenWhenContainersCycle()
    {
        using var session = Session(out _);
        var members = new Dictionary<string, PapyrusValue>();
        var elements = new List<PapyrusValue>();
        var value = PapyrusValue.FromStruct(members);
        members["array"] = PapyrusValue.FromArray(elements);
        elements.Add(value);
        elements.Add(PapyrusValue.FromObject(new EngineObjectReference("000004:Probe.esp")));

        session.PromoteHeldValue(value);

        Assert.True(session.IsPersistent("000004:Probe.esp"));
    }

    [Fact]
    public void AnUnsupportedNestedValueDegradesOnlyThatPropertyAndStillAttaches()
    {
        using var session = Session(out _);
        var json = """
        [{"name":"Holder","properties":[{"name":"Refs","type":"Array","elementType":"Object","elements":[
          {"name":"","type":"Object","value":null,"unsupported":"object value is empty"}]}]}]
        """;

        var result = session.AttachReference("Cell", Owner, json);

        Assert.Null(result.Refusal);
        Assert.True(result.Partial);
        var instance = Assert.Single(result.Instances);
        Assert.Equal("Holder", instance.ScriptName);
        Assert.False(instance.Properties.ContainsKey("Refs"));
        var issue = Assert.Single(result.Issues);
        Assert.Equal(("Holder", "Refs"), (issue.Script, issue.Property));
        Assert.StartsWith("an attachment carries an unsupported property value", issue.Reason);
    }
}

public sealed class ScriptOverrideTests : HostFixture
{
    private const string Handle = "Handle";
    private const string OnInitEmpty = "Function OnInit()\nEndFunction\n";
    private const string HandleEmpty = "Function Handle()\nEndFunction\n";

    private static readonly ScriptSpec DebugStub = TestHosts.Stub("Debug", null,
        "Function Trace(String asText) global native",
        "Function Notification(String asText) global native",
        "Function MessageBox(String asText) global native");

    private static ScriptOverrideRegistry Overrides(IScriptHost host)
    {
        var registry = new ScriptOverrideRegistry(host.Gate);
        host.Overrides = registry;
        return registry;
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void HandledOverrideReplacesBytecode(HostKind kind)
    {
        var host = Track(TestHosts.Create(kind, TestHosts.Gate((EvidenceKeys.Assignment, "UNPROVEN")),
            TestHosts.Stub("QuestScript", null, OnInitEmpty, HandleEmpty)));
        var overrides = Overrides(host);
        var instance = host.Attach("QuestScript");
        Assert.True(host.Initialize(instance).Completed);

        overrides.Register("QuestScript", Handle, 0, _ => OverrideResult.Handled(PapyrusValue.FromInt(7)));
        var result = host.RunEvent(instance, Handle);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(7, result.Value.Integer);
        Assert.Equal(1, overrides.HandledCount);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void DeclinedOverrideFallsThroughToBytecode(HostKind kind)
    {
        var host = Track(TestHosts.Create(kind, TestHosts.Gate(),
            TestHosts.Stub("Marker", null, "Function Mark() global native"),
            TestHosts.Stub("QuestScript", null, OnInitEmpty, "Function Handle()\n  Marker.Mark()\nEndFunction\n")));
        var marks = 0;
        host.RegisterNative(new NativeId("Marker", "Mark"), _ =>
        {
            marks++;
            return PapyrusValue.None;
        });
        var overrides = Overrides(host);
        var instance = host.Attach("QuestScript");
        Assert.True(host.Initialize(instance).Completed);

        overrides.Register("QuestScript", Handle, 0, _ => OverrideResult.Declined("not mine"));
        var result = host.RunEvent(instance, Handle);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(1, overrides.DeclinedCount);
        Assert.Equal(1, marks);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ANonexistentEventIsRefused(HostKind kind)
    {
        var host = Track(TestHosts.Create(kind, TestHosts.Gate(),
            TestHosts.Stub("QuestScript", null, OnInitEmpty)));
        var overrides = Overrides(host);
        var instance = host.Attach("QuestScript");
        Assert.True(host.Initialize(instance).Completed);

        var missing = host.RunEvent(instance, "NotAnEvent");
        Assert.False(missing.Completed);
        Assert.Contains("no event named", missing.Message!, StringComparison.Ordinal);
        Assert.Equal(1, TestHosts.RefusedEvents(host));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void WrongArgumentCountFailsBeforeTheOverrideRuns(HostKind kind)
    {
        var host = Track(TestHosts.Create(kind, TestHosts.Gate(),
            TestHosts.Stub("QuestScript", null, OnInitEmpty, "Function Handle(Int first, Int second)\nEndFunction\n")));
        var overrides = Overrides(host);
        var instance = host.Attach("QuestScript");
        Assert.True(host.Initialize(instance).Completed);

        var ran = false;
        overrides.Register("QuestScript", Handle, 2, _ =>
        {
            ran = true;
            return OverrideResult.Handled(PapyrusValue.None);
        });

        var result = host.RunEvent(instance, Handle, PapyrusValue.FromInt(1));

        Assert.False(result.Completed);
        Assert.False(ran);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AMethodReturnBecomesTheCallResult(HostKind kind)
    {
        var host = Track(TestHosts.Create(kind, TestHosts.Gate(),
            TestHosts.Stub("QuestScript", null, OnInitEmpty, HandleEmpty)));
        var overrides = Overrides(host);
        var instance = host.Attach("QuestScript");
        Assert.True(host.Initialize(instance).Completed);

        overrides.Register("QuestScript", Handle, 0, _ => OverrideResult.Handled(PapyrusValue.FromString("handled")));
        var result = host.RunEvent(instance, Handle);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal("handled", result.Value.Text);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ASynchronousOnInitOverrideReleasesTheBarrier(HostKind kind)
    {
        var host = Track(TestHosts.Create(kind, TestHosts.Gate(),
            TestHosts.Stub("Utility", null, "Function Wait(Float afSeconds) global native"),
            TestHosts.Stub("QuestScript", null, "Function OnInit()\n  Utility.Wait(1.0)\nEndFunction\n", HandleEmpty)));
        host.RegisterNative(new NativeId("Utility", "Wait"), _ => throw new NativeWait(7));
        var overrides = Overrides(host);
        var instance = host.Attach("QuestScript");

        overrides.Register("QuestScript", "OnInit", 0, _ => OverrideResult.Handled(PapyrusValue.None));
        var initialized = host.Initialize(instance);

        Assert.True(initialized.Completed, TestHosts.Describe(host, initialized));
        Assert.Equal(ScriptLifecycle.Ready, instance.Lifecycle);
        Assert.Equal(1, overrides.HandledCount);
        Assert.True(host.RunEvent(instance, Handle).Completed);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void OverridesNeverInterceptNatives(HostKind kind)
    {
        var gate = TestHosts.Gate((NativeSet.TraceKey, "ENGINE_POLICY"), (NativeSet.NotificationKey, "ENGINE_POLICY"),
            (NativeSet.MessageBoxKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(kind, gate, DebugStub,
            TestHosts.Stub("Caller", null, OnInitEmpty, "Function Handle(String text)\n  Debug.Trace(text)\nEndFunction\n")));
        var natives = new NativeSet(host.Gate);
        natives.BindBaseSet();
        natives.Install(host);
        var overrides = Overrides(host);
        overrides.Register("Debug", "Trace", ScriptOverrideRegistry.AnyParameterCount,
            _ => OverrideResult.Handled(PapyrusValue.None));

        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, Handle, PapyrusValue.FromString("native"));

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { "native" }, natives.Traces);
        Assert.Equal(0, overrides.HandledCount);
    }
}

public sealed class ProcessTempWriteThenMoveTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("write-then-move-");

    public void Dispose() => _dir.Delete(recursive: true);

    private string Dest => Path.Combine(_dir.FullName, "clip.res");

    private string[] Leftovers() => Directory.EnumerateFiles(_dir.FullName).Where(f => f != Dest).ToArray();

    [Fact]
    public void AFailedWriteLeavesNoDestinationSoTheItemIsRedone()
    {
        Assert.Throws<IOException>(() => ProcessTemp.WriteThenMove(Dest, temp =>
        {
            File.WriteAllBytes(temp, new byte[3]);
            throw new IOException("save failed half way");
        }));
        Assert.False(File.Exists(Dest));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public void AFailedWriteKeepsTheOldDestination()
    {
        File.WriteAllBytes(Dest, new byte[] { 1, 2, 3, 4 });
        Assert.Throws<IOException>(() => ProcessTemp.WriteThenMove(Dest, temp =>
        {
            File.WriteAllBytes(temp, new byte[] { 9 });
            throw new IOException("save failed half way");
        }));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(Dest));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public void WhileWritingTheDestinationIsAbsentAndTheTempKeepsTheExtension()
    {
        ProcessTemp.WriteThenMove(Dest, temp =>
        {
            Assert.False(File.Exists(Dest));
            Assert.Equal(_dir.FullName, Path.GetDirectoryName(temp));
            Assert.EndsWith(".tmp.res", temp, StringComparison.Ordinal);
            Assert.StartsWith(".", Path.GetFileName(temp), StringComparison.Ordinal);
            File.WriteAllBytes(temp, new byte[] { 5, 6 });
        });
        Assert.Equal(new byte[] { 5, 6 }, File.ReadAllBytes(Dest));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public void AnOldDeadTempForTheSameItemIsSweptOnTheNextWrite()
    {
        var dead = Path.Combine(_dir.FullName, ".clip.tmp.res");
        File.WriteAllBytes(dead, new byte[] { 7 });
        File.SetLastWriteTimeUtc(dead, DateTime.UtcNow.AddMinutes(-20));
        ProcessTemp.WriteThenMove(Dest, temp => File.WriteAllBytes(temp, new byte[] { 1 }));
        Assert.False(File.Exists(dead));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public void AnOldDeadPidTempForTheSameItemIsSweptOnTheNextWrite()
    {
        var dead = Path.Combine(_dir.FullName, $".clip.{int.MaxValue}.tmp.res");
        File.WriteAllBytes(dead, new byte[] { 7 });
        File.SetLastWriteTimeUtc(dead, DateTime.UtcNow.AddMinutes(-20));
        ProcessTemp.WriteThenMove(Dest, temp => File.WriteAllBytes(temp, new byte[] { 1 }));
        Assert.False(File.Exists(dead));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public void AFreshDeadPidTempForTheSameItemIsSweptOnTheNextWrite()
    {
        var dead = Path.Combine(_dir.FullName, $".clip.{int.MaxValue}.tmp.res");
        File.WriteAllBytes(dead, new byte[] { 7 });
        ProcessTemp.WriteThenMove(Dest, temp => File.WriteAllBytes(temp, new byte[] { 1 }));
        Assert.False(File.Exists(dead));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public void AWriterThatProducesNothingFailsTheItem()
    {
        Assert.ThrowsAny<IOException>(() => ProcessTemp.WriteThenMove(Dest, _ => { }));
        Assert.False(File.Exists(Dest));
    }
}

public sealed class ScriptCacheLayoutTests
{
    [Theory]
    [InlineData("../../outside")]
    [InlineData("C:/outside")]
    [InlineData("/outside")]
    [InlineData("quest/../outside")]
    [InlineData("quest\\..\\outside")]
    public void UnsafeNamesCannotEscapeTheCache(string name)
    {
        Assert.Throws<ArgumentException>(() => ScriptCacheLayout.PexPathIn("incoming", name));
    }
}

public sealed class ScriptCacheManifestPluginOrderTests
{
    [Fact]
    public void PluginOrderMatchesFullPathsByFileName()
    {
        var manifest = new ScriptCacheManifest(ScriptCacheManifest.CurrentFormatVersion,
            RadiclePin.Repository, RadiclePin.Commit, RadiclePin.AbiVersion, "data", 0, 0, 0, 0,
            Array.Empty<string>(), Array.Empty<ScriptCacheEntry>(),
            LoadOrderPlugins: new[] { "Fallout4.esm", "Mod.esp" });
        Assert.True(manifest.MatchesPluginOrder(new[] { "/Game/Data/Fallout4.esm", "/Mods/Mod.esp" }));
        Assert.False(manifest.MatchesPluginOrder(new[] { "/Mods/Mod.esp", "/Game/Data/Fallout4.esm" }));
    }
}

public class ScriptCacheReleaseTests
{
    [Fact]
    public void DefaultCacheRootIsOutsideTheRepository()
    {
        var root = TestRepository.FindRoot();
        Assert.NotNull(root);

        var normalizedRoot = Path.GetFullPath(ScriptCacheLayout.DefaultRoot)
            .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var normalizedRepository = Path.GetFullPath(root!)
            .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        Assert.False(normalizedRoot.StartsWith(normalizedRepository, StringComparison.OrdinalIgnoreCase),
            $"the cache root {normalizedRoot} must not live inside {normalizedRepository}");
        Assert.StartsWith(Path.GetFullPath(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
            ScriptCacheLayout.DefaultRoot, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class ScriptCacheSourceFreshnessTests
{
    [Theory]
    [InlineData("edit-loose")]
    [InlineData("add-loose")]
    [InlineData("delete-loose")]
    [InlineData("touch-archive")]
    [InlineData("add-archive")]
    public void ACacheIsRefusedWhenScriptSourcesChangeInsideTheSameRoots(string change)
    {
        using var cache = new TempCache();
        var profile = Path.Combine(cache.Root, "profile");
        var loose = Path.Combine(profile, "Scripts", "Quest.pex");
        var archive = Path.Combine(profile, "Mod - Main.ba2");
        Directory.CreateDirectory(Path.GetDirectoryName(loose)!);
        File.WriteAllBytes(loose, new byte[8]);
        File.WriteAllBytes(archive, new byte[4]);
        var built = Build(cache, profile);

        Assert.Equal(2, built.Manifest.LoadOrderSourceStats!.Count);
        Assert.True(built.Manifest.MatchesSourceStats(new[] { profile }));
        using (var session = GameSessionLoader.Load(cache.Root, new[] { profile })) Assert.True(session.Host.HasScript("Shared"));

        switch (change)
        {
            case "edit-loose": File.WriteAllBytes(loose, new byte[9]); break;
            case "add-loose": File.WriteAllBytes(Path.Combine(profile, "Scripts", "Other.pex"), new byte[8]); break;
            case "delete-loose": File.Delete(loose); break;
            case "touch-archive": File.SetLastWriteTimeUtc(archive, File.GetLastWriteTimeUtc(archive).AddSeconds(30)); break;
            case "add-archive": File.WriteAllBytes(Path.Combine(profile, "Other - Main.ba2"), new byte[4]); break;
        }

        var error = Assert.Throws<InvalidOperationException>(() => GameSessionLoader.Load(cache.Root, new[] { profile }));
        Assert.Contains("script sources changed", error.Message, StringComparison.Ordinal);

        Build(cache, profile);
        using (var rebuilt = GameSessionLoader.Load(cache.Root, new[] { profile })) Assert.True(rebuilt.Host.HasScript("Shared"));
    }

    [Fact]
    public void NonScriptFilesInTheRootDoNotInvalidateTheCache()
    {
        using var cache = new TempCache();
        var profile = Path.Combine(cache.Root, "profile");
        Directory.CreateDirectory(Path.Combine(profile, "Scripts", "Source"));
        File.WriteAllText(Path.Combine(profile, "Scripts", "Source", "Quest.psc"), "source");
        Build(cache, profile);

        File.WriteAllText(Path.Combine(profile, "Scripts", "Source", "Quest.psc"), "edited source");
        File.WriteAllText(Path.Combine(profile, "readme.txt"), "notes");

        using var session = GameSessionLoader.Load(cache.Root, new[] { profile });
        Assert.True(session.Host.HasScript("Shared"));
    }

    [Fact]
    public void LoadingRefusesWhenTheCacheWasBuiltForAnotherProfile()
    {
        using var cache = new TempCache();
        var builtFor = Path.Combine(cache.Root, "profile-a");
        var other = Path.Combine(cache.Root, "profile-b");
        Directory.CreateDirectory(Path.Combine(builtFor, "Scripts", "Source"));
        File.WriteAllText(Path.Combine(builtFor, "Scripts", "Source", "Quest.psc"), "source");
        Build(cache, builtFor);

        var error = Assert.Throws<InvalidOperationException>(() => GameSessionLoader.Load(cache.Root, new[] { other }));
        Assert.Contains("built for", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AManifestWithoutSourceStatsIsRefusedWhenRootsAreKnown()
    {
        using var cache = new TempCache();
        var profile = Path.Combine(cache.Root, "profile");
        var built = Build(cache, profile);
        File.WriteAllText(ScriptCacheLayout.ManifestPath(cache.Root), (built.Manifest with { LoadOrderSourceStats = null }).ToJson());

        var error = Assert.Throws<InvalidOperationException>(() => GameSessionLoader.Load(cache.Root, new[] { profile }));
        Assert.Contains("script sources changed", error.Message, StringComparison.Ordinal);
        using var unscoped = GameSessionLoader.Load(cache.Root);
        Assert.True(unscoped.Host.HasScript("Shared"));
    }

    private static ScriptCacheBuildResult Build(TempCache cache, string profile) =>
        ScriptCacheBuilder.Build(new[] { CacheFixture.Candidate("first", CacheFixture.Candidates(TestHosts.Stub("Shared")).Single().Read()) },
            "profile", cache.Root, loadOrderRoots: new[] { profile });
}

public class ScriptSetParityTests
{
    private static ScriptSourceCandidate Candidate(string name, ScriptSourceKind kind, int loadIndex, string container,
        string payload) =>
        new(name, kind, container, loadIndex, payload.Length, () => Encoding.UTF8.GetBytes(payload));

    [Fact]
    public void NormalizeNameMatchesThePortedFixtures()
    {
        Assert.Equal("quests/qf_test", ScriptNames.NormalizeName("Quests\\QF_Test.PEX"));
        Assert.Equal("alias_script", ScriptNames.NormalizeName("alias_script"));
        Assert.Equal("quests/qf_test", ScriptNames.NormalizeName(@"Scripts\Quests\QF_Test.pex"));
    }

    [Fact]
    public void LooseBeatsArchiveEvenAtALowerLoadIndex()
    {
        var candidates = new[]
        {
            Candidate("a", ScriptSourceKind.Archive, 50, "archive", "archive"),
            Candidate("a", ScriptSourceKind.Loose, 0, "loose", "loose"),
        };

        var resolved = ScriptSelection.ResolveCandidates(candidates);

        var winner = Assert.Single(resolved);
        Assert.Equal("a", winner.Name);
        Assert.Same(candidates[1], winner.Winner);
        Assert.Equal(1, winner.Replaced);
        Assert.Equal(ScriptSourceKind.Loose, winner.Winner.Kind);
    }

    [Fact]
    public void HigherLoadIndexWinsAmongLooseScripts()
    {
        var candidates = new[]
        {
            Candidate("a", ScriptSourceKind.Loose, 2, "two", "two"),
            Candidate("a", ScriptSourceKind.Loose, 7, "seven", "seven"),
        };

        var resolved = ScriptSelection.ResolveCandidates(candidates);

        var winner = Assert.Single(resolved);
        Assert.Same(candidates[1], winner.Winner);
        Assert.Equal(7, winner.Winner.LoadIndex);
        Assert.Equal("seven", Encoding.UTF8.GetString(winner.Winner.Read()));
    }

    [Fact]
    public void ResolveCountsReplacedCandidatesAndOrdersByName()
    {
        var candidates = new[]
        {
            Candidate("b", ScriptSourceKind.Loose, 0, "b", "b"),
            Candidate("a", ScriptSourceKind.Archive, 3, "a3", "a3"),
            Candidate("a", ScriptSourceKind.Archive, 4, "a4", "a4"),
        };

        var resolved = ScriptSelection.ResolveCandidates(candidates);

        Assert.Equal(new[] { "a", "b" }, resolved.Select(entry => entry.Name).ToArray());
        Assert.Equal(1, resolved[0].Replaced);
        Assert.Equal(0, resolved[1].Replaced);
    }

    [Fact]
    public void AnOrdinallyGreaterContainerBreaksATieOfKindAndLoadIndex()
    {
        var candidates = new[]
        {
            Candidate("a", ScriptSourceKind.Loose, 3, "Z", "upper"),
            Candidate("a", ScriptSourceKind.Loose, 3, "a", "lower"),
        };

        var resolved = ScriptSelection.ResolveCandidates(candidates);

        var winner = Assert.Single(resolved);
        Assert.Same(candidates[1], winner.Winner);
        Assert.Equal(1, winner.Replaced);
    }

    [Fact]
    public void ANestedScriptsFolderKeepsItsOwnNameOnEveryPath()
    {
        var root = Path.Combine(Path.GetTempPath(), "ge-script-set-" + Guid.NewGuid().ToString("N"));
        try
        {
            WriteScript(root, "foo", "top");
            Directory.CreateDirectory(Path.Combine(root, "Scripts", "Scripts"));
            File.WriteAllText(Path.Combine(root, "Scripts", "Scripts", "foo.pex"), "nested", new UTF8Encoding(false));

            using var looseSource = LooseScriptSource.Open(new[] { (root, 0) });
            var loose = looseSource.Candidates
                .Select(candidate => candidate.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            using var set = InteropScriptSet.Open(new[] { root }, Array.Empty<string>());

            Assert.Equal(new[] { "foo", "scripts/foo" }, loose);
            Assert.Equal(loose, set.Winners.Select(winner => winner.Name).ToArray());
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public void TheAssetsResolverPicksTheHigherLoadIndexRootAndReadsItsPayload()
    {
        var root = Path.Combine(Path.GetTempPath(), "ge-script-set-" + Guid.NewGuid().ToString("N"));
        var low = Path.Combine(root, "low");
        var high = Path.Combine(root, "high");
        try
        {
            WriteScript(low, "qf_test", "low");
            WriteScript(high, "qf_test", "high");
            WriteScript(low, "only_low", "only-low");

            using var assets = InteropAssetResolver.OpenRoots(new[] { low, high }, Array.Empty<string>());
            using var set = InteropScriptSet.Resolve(assets, new[] { 0, 1 });

            var winners = set.Winners.ToList();
            Assert.Equal(2, winners.Count);
            Assert.Equal("only_low", winners[0].Name);
            Assert.Equal("qf_test", winners[1].Name);
            var winner = winners[1];
            Assert.Equal(AssetOrigin.Loose, winner.Origin);
            Assert.Equal(1, winner.LoadIndex);
            Assert.Equal("high", Encoding.UTF8.GetString(set.Read(1)));
            Assert.Equal(1, winner.Replaced);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    private static void WriteScript(string dataRoot, string name, string payload)
    {
        var directory = Path.Combine(dataRoot, "Scripts");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, name + ".pex"), payload, new UTF8Encoding(false));
    }
}

public sealed class ScriptInstanceHostNeutralTests : HostFixture
{
    private static Dictionary<string, PapyrusValue> Properties() => new(StringComparer.OrdinalIgnoreCase);

    private static ScriptInstance HostNeutral(string name, Func<string, bool> defines, Func<string, int?> count) =>
        new(name, new TestMetadata(defines, count), 42UL, Properties(), null);

    private sealed record TestMetadata(Func<string, bool> Defines, Func<string, int?> Count) : IScriptFunctionMetadata
    {
        public bool DefinesFunction(ulong hostId, string name) => Defines(name);
        public int? DeclaredParameterCount(ulong hostId, string name) => Count(name);
    }

    [Fact]
    public void HostNeutralInstanceExposesItsNameFunctionsAndHostId()
    {
        var instance = HostNeutral("HostScript", name => name == "OnActivate", name => name == "OnActivate" ? 1 : null);

        Assert.Equal("HostScript", instance.ScriptName);
        Assert.True(instance.DefinesFunction("OnActivate"));
        Assert.False(instance.DefinesFunction("OnMissing"));
        Assert.Equal(1, instance.DeclaredParameterCount("OnActivate"));
        Assert.Null(instance.DeclaredParameterCount("OnMissing"));
        Assert.Equal(42UL, instance.HostId);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void HostedInstanceDeclaredParameterCountMatchesTheFunction(HostKind kind)
    {
        var host = Track(TestHosts.Create(kind, TestHosts.Gate(), new ScriptSpec("HostedScript",
            "Scriptname HostedScript\n" +
            "Function OnActivate(Int first, Int second)\n" +
            "EndFunction\n")));
        var instance = host.Attach("HostedScript");

        Assert.True(instance.DefinesFunction("OnActivate"));
        Assert.Null(instance.DeclaredParameterCount("OnMissing"));
    }

    [Fact]
    public void EntriesListRegistrations()
    {
        var overrides = new ScriptOverrideRegistry(TestHosts.Gate());
        overrides.Register("QuestScript", "Event", 2, _ => OverrideResult.Declined());
        overrides.Register("QuestScript", "OnInit", 0, _ => OverrideResult.Declined());

        var entries = overrides.Entries.OrderBy(entry => entry.Function).ToArray();

        Assert.Equal(new[] { ("QuestScript", "Event", 2), ("QuestScript", "OnInit", 0) }, entries);
    }

    [Fact]
    public void RegisteredFiresOncePerSuccessfulRegister()
    {
        var overrides = new ScriptOverrideRegistry(TestHosts.Gate());
        var fired = new List<(string Script, string Function, int ParamCount)>();
        overrides.Registered += (script, function, parameterCount) => fired.Add((script, function, parameterCount));

        overrides.Register("QuestScript", "Event", 2, _ => OverrideResult.Declined());
        overrides.Register("QuestScript", "OnInit", 0, _ => OverrideResult.Declined());
        Assert.Throws<ArgumentException>(() => overrides.Register("QuestScript", " ", 0, _ => OverrideResult.Declined()));

        Assert.Equal(new[] { ("QuestScript", "Event", 2), ("QuestScript", "OnInit", 0) }, fired);
    }

    [Fact]
    public void TryInvokeOnHostNeutralInstanceSkipsTheCountCheckAndRefusesUndefinedFunctions()
    {
        var overrides = new ScriptOverrideRegistry(TestHosts.Gate());
        var instance = HostNeutral("HostScript", name => name == "Event", _ => null);
        var ran = false;
        overrides.Register("HostScript", "Event", ScriptOverrideRegistry.AnyParameterCount, _ =>
        {
            ran = true;
            return OverrideResult.Handled(PapyrusValue.FromInt(3));
        });
        overrides.Register("HostScript", "Missing", ScriptOverrideRegistry.AnyParameterCount,
            _ => OverrideResult.Handled(PapyrusValue.None));

        var handled = overrides.TryInvoke(instance, "Event", new[] { PapyrusValue.FromInt(1), PapyrusValue.FromInt(2) });
        var refused = overrides.TryInvoke(instance, "Missing", Array.Empty<PapyrusValue>());

        Assert.Equal(OverrideOutcome.Handled, handled.Outcome);
        Assert.True(ran);
        Assert.Equal(3, handled.Value.Integer);
        Assert.Equal(OverrideOutcome.Refused, refused.Outcome);
        Assert.Contains("does not define Missing", refused.Reason, StringComparison.Ordinal);
        Assert.Equal(1, overrides.RefusedCount);
    }
}

public sealed class ScriptInstanceIdentityTests : HostFixture
{
    private const string IdentitySource =
        "Scriptname IdentityScript\n" +
        "Function OnInit()\n" +
        "EndFunction\n" +
        "Function OnActivate(Int value)\n" +
        "EndFunction\n";

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AttachedInstanceExposesItsScriptNameAndDefinedFunctions(HostKind kind)
    {
        var host = Track(TestHosts.Create(kind, TestHosts.Gate(), new ScriptSpec("IdentityScript", IdentitySource)));
        var instance = host.Attach("IdentityScript");

        Assert.Equal("IdentityScript", instance.ScriptName);
        Assert.True(instance.DefinesFunction("OnActivate"));
        Assert.True(instance.DefinesFunction("onactivate"));
        Assert.False(instance.DefinesFunction("OnMissing"));
    }
}

public class ScriptMetadataShapeTests
{
    [Theory]
    [InlineData("[null]")]
    [InlineData("[42]")]
    [InlineData("[[]]")]
    [InlineData("[{\"name\":null,\"properties\":[]}]")]
    [InlineData("[{\"name\":7,\"properties\":[]}]")]
    [InlineData("[{\"name\":\" \",\"properties\":[]}]")]
    [InlineData("[{\"name\":\"S\"}]")]
    [InlineData("[{\"name\":\"S\",\"properties\":null}]")]
    [InlineData("[{\"name\":\"S\",\"properties\":{}}]")]
    [InlineData("[{\"name\":\"S\",\"properties\":[null]}]")]
    [InlineData("[{\"name\":\"S\",\"properties\":[42]}]")]
    [InlineData("[{\"name\":\"S\",\"properties\":[{\"type\":\"String\",\"value\":\"x\"}]}]")]
    [InlineData("[{\"name\":\"S\",\"properties\":[{\"name\":7,\"type\":\"String\",\"value\":\"x\"}]}]")]
    public void MalformedEntriesCannotDisappearOrBecomePropertyFreeScripts(string json) =>
        Assert.Throws<FormatException>(() => ScriptAttachments.Parse(json));

    [Theory]
    [InlineData("String", "null")]
    [InlineData("String", "{}")]
    [InlineData("String", "[]")]
    [InlineData("String", "7")]
    [InlineData("String", "true")]
    [InlineData("String", null)]
    [InlineData("Object", "7")]
    [InlineData("Object", "true")]
    public void NonTextValuesAreUnsupportedAndTheirReasonsRoundTrip(string type, string? raw)
    {
        var value = raw is null ? "" : ",\"value\":" + raw;
        var json = "[{\"name\":\"S\",\"properties\":[{\"name\":\"Value\",\"type\":\"" + type + "\"" + value + "}]}]";
        AssertUnsupportedRoundTrip(json);
    }

    [Theory]
    [InlineData("String", "\"text\"")]
    [InlineData("Int", "\"7\"")]
    public void AnExplicitProducerRefusalCannotBecomeASupportedValue(string type, string raw)
    {
        var json = "[{\"name\":\"S\",\"properties\":[{\"name\":\"Value\",\"type\":\"" + type +
            "\",\"value\":" + raw + ",\"unsupported\":\"producer refusal\"}]}]";
        AssertUnsupportedRoundTrip(json, "producer refusal");
    }

    private static void AssertUnsupportedRoundTrip(string json, string? reason = null)
    {
        var attachments = ScriptAttachments.Parse(json);
        var property = Assert.Single(Assert.Single(attachments).Values);
        Assert.Equal(ScriptValueKind.Unsupported, property.Kind);
        Assert.Null(property.Value);
        Assert.False(string.IsNullOrWhiteSpace(property.Reason));
        if (reason is not null) Assert.Equal(reason, property.Reason);
        Assert.Equal(1, ScriptAttachments.CountUnsupportedValues(attachments));
        var restored = ScriptAttachments.Parse(ScriptAttachments.ToMetadataJson(attachments));
        Assert.Equal(property, Assert.Single(Assert.Single(restored).Values));
        Assert.Equal(1, ScriptAttachments.CountUnsupportedValues(restored));
    }

    [Theory]
    [InlineData("String", "\"\"", "")]
    [InlineData("String", "\"a\\u0000b\"", "a\0b")]
    [InlineData("Object", "\"000123:Probe.esp\"", "000123:Probe.esp")]
    [InlineData("Int", "7", "7")]
    [InlineData("Bool", "true", "true")]
    [InlineData("Float", "1.5", "1.5")]
    public void ValidEmptyTextAndExistingScalarShapesKeepTheirValues(string type, string raw, string expected)
    {
        var json = "[{\"name\":\"S\",\"properties\":[{\"name\":\"Value\",\"type\":\"" + type + "\",\"value\":" + raw + "}]}]";
        var attachments = ScriptAttachments.Parse(json);
        var value = Assert.Single(Assert.Single(attachments).Values);
        Assert.True(value.IsSupported);
        Assert.Equal(expected, value.Value);
        Assert.Equal(0, ScriptAttachments.CountUnsupportedValues(attachments));
        Assert.Equal(value, Assert.Single(Assert.Single(ScriptAttachments.Parse(ScriptAttachments.ToMetadataJson(attachments))).Values));
    }
}

public sealed class ScriptOverrideRegistryTests
{
    private static readonly PapyrusValue[] NoArguments = Array.Empty<PapyrusValue>();

    private static EvidenceGate Gate(params (string Key, string Status)[] rows) =>
        new(EvidenceRegistry.Load(
            $"{{\"schema\":\"{EvidenceRegistry.SchemaName}\",\"rows\":[{string.Join(",", rows.Select(row => $"{{\"key\":\"{row.Key}\",\"status\":\"{row.Status}\"}}"))}]}}"));

    private static ScriptOverrideRegistry Registry() => new(Gate(
        (ScriptOverrideRegistry.Key, "ENGINE_POLICY")));

    private static ScriptInstance Instance(string script, string function, int? declared) =>
        new(script, new FunctionMetadata(function, declared), 1, new Dictionary<string, PapyrusValue>(), null);

    private sealed record FunctionMetadata(string Function, int? Declared) : IScriptFunctionMetadata
    {
        public bool DefinesFunction(ulong hostId, string name) => name == Function;
        public int? DeclaredParameterCount(ulong hostId, string name) => name == Function ? Declared : null;
    }

    [Fact]
    public void TheResultFactoriesCarryTheirOutcomeValueAndReason()
    {
        Assert.Equal(new OverrideResult(OverrideOutcome.NotRegistered, PapyrusValue.None, null), OverrideResult.NotRegistered);
        Assert.Equal(new OverrideResult(OverrideOutcome.Declined, PapyrusValue.None, null), OverrideResult.Declined());
        Assert.Equal(new OverrideResult(OverrideOutcome.Declined, PapyrusValue.None, "why"), OverrideResult.Declined("why"));
        Assert.Equal(new OverrideResult(OverrideOutcome.Refused, PapyrusValue.None, "no"), OverrideResult.Refused("no"));
        var handled = OverrideResult.Handled(PapyrusValue.FromInt(9));
        Assert.Equal(OverrideOutcome.Handled, handled.Outcome);
        Assert.Equal(9, handled.Value.Integer);
        Assert.Null(handled.Reason);
    }

    [Theory]
    [InlineData("", "f")]
    [InlineData("  ", "f")]
    [InlineData("s", "")]
    [InlineData("s", " ")]
    public void ABlankScriptOrFunctionIsRejected(string script, string function)
    {
        var registry = Registry();

        var error = Assert.Throws<ArgumentException>(() => registry.Register(script, function, 0, _ => OverrideResult.Declined()));

        Assert.Equal("an override needs a script and a function", error.Message);
        Assert.Equal(0, registry.Count);
    }

    [Fact]
    public void ARegistrationReplacesAnEarlierOneForTheSameNamesIgnoringCaseAndIsAnnounced()
    {
        var registry = Registry();
        var announced = new List<(string, string, int)>();
        registry.Registered += (script, function, count) => announced.Add((script, function, count));

        registry.Register("Foo", "Bar", 1, _ => OverrideResult.Declined());
        registry.Register("FOO", "bar", ScriptOverrideRegistry.AnyParameterCount, _ => OverrideResult.Declined());

        Assert.Equal(1, registry.Count);
        Assert.Equal(new[] { ("FOO", "bar", -1) }, registry.Entries);
        Assert.Equal(new[] { ("Foo", "Bar", 1), ("FOO", "bar", -1) }, announced);
    }

    [Fact]
    public void AKeyThatIsNotInTheRegistryStillAllowsRegistrationAndCountsAStop()
    {
        var gate = Gate(("other", "PROVEN"));
        var registry = new ScriptOverrideRegistry(gate);

        registry.Register("S", "F", 0, _ => OverrideResult.Declined());

        Assert.Equal(1, registry.Count);
        Assert.Equal(1, gate.StopCount);
        Assert.Equal(1, gate.Stops[ScriptOverrideRegistry.Key]);
    }

    [Fact]
    public void ACallWithNoRegisteredOverrideIsNotRegisteredAndCountsNothing()
    {
        var registry = Registry();
        registry.Register("S", "Other", 0, _ => OverrideResult.Handled(PapyrusValue.None));

        var result = registry.TryInvoke(Instance("S", "F", 0), "F", NoArguments);

        Assert.Equal(OverrideResult.NotRegistered, result);
        Assert.Equal((0, 0, 0), (registry.HandledCount, registry.DeclinedCount, registry.RefusedCount));
    }

    [Fact]
    public void AHandledCallPassesTheInstanceFunctionAndArgumentsAndIsCounted()
    {
        var registry = Registry();
        OverrideContext? seen = null;
        registry.Register("Script", "Run", 1, context =>
        {
            seen = context;
            return OverrideResult.Handled(PapyrusValue.FromInt(5));
        });
        var instance = Instance("SCRIPT", "RUN", 1);
        var arguments = new[] { PapyrusValue.FromString("a") };

        var result = registry.TryInvoke(instance, "RUN", arguments);

        Assert.Equal(5, result.Value.Integer);
        Assert.Same(instance, seen!.Instance);
        Assert.Equal("RUN", seen.Function);
        Assert.Same(arguments, seen.Arguments);
        Assert.Equal((1, 0, 0), (registry.HandledCount, registry.DeclinedCount, registry.RefusedCount));
    }

    [Fact]
    public void ADeclinedCallIsCountedAndKeepsItsReason()
    {
        var registry = Registry();
        registry.Register("S", "F", 0, _ => OverrideResult.Declined("later"));

        var result = registry.TryInvoke(Instance("S", "F", 0), "F", NoArguments);

        Assert.Equal(OverrideResult.Declined("later"), result);
        Assert.Equal((0, 1, 0), (registry.HandledCount, registry.DeclinedCount, registry.RefusedCount));
    }

    private sealed class AllFunctionsMetadata : IScriptFunctionMetadata
    {
        public bool DefinesFunction(ulong hostId, string name) => true;
        public int? DeclaredParameterCount(ulong hostId, string name) => 0;
    }

    [Fact]
    public void AHandlerThatReturnsRefusedOrNotRegisteredIsCountedAsRefused()
    {
        var registry = Registry();
        registry.Register("S", "A", 0, _ => OverrideResult.Refused("no"));
        registry.Register("S", "B", 0, _ => OverrideResult.NotRegistered);
        var instance = new ScriptInstance("S", new AllFunctionsMetadata(), 1, new Dictionary<string, PapyrusValue>(), null);

        Assert.Equal(OverrideResult.Refused("no"), registry.TryInvoke(instance, "A", NoArguments));
        Assert.Equal(OverrideResult.NotRegistered, registry.TryInvoke(instance, "B", NoArguments));

        Assert.Equal((0, 0, 2), (registry.HandledCount, registry.DeclinedCount, registry.RefusedCount));
    }

    [Fact]
    public void AFunctionTheScriptDoesNotDefineIsRefusedBeforeTheHandlerRuns()
    {
        var registry = Registry();
        var ran = false;
        registry.Register("S", "Missing", 0, _ =>
        {
            ran = true;
            return OverrideResult.Handled(PapyrusValue.None);
        });

        var result = registry.TryInvoke(Instance("S", "F", 0), "Missing", NoArguments);

        Assert.False(ran);
        Assert.Equal(OverrideResult.Refused("the script S does not define Missing, so an override must not run"), result);
        Assert.Equal(1, registry.RefusedCount);
    }

    [Theory]
    [InlineData(2, 2, 1, "the override for F requires 2 declared arguments and a compatible registered count; received 1")]
    [InlineData(null, 1, 0, "the override for F requires an unknown number of declared arguments and a compatible registered count; received 0")]
    [InlineData(1, 2, 1, "the override for F requires 1 declared arguments and a compatible registered count; received 1")]
    public void AnArgumentCountThatDisagreesWithTheDeclaredOrRegisteredCountIsRefused(int? declared, int registered, int received, string reason)
    {
        var registry = Registry();
        var ran = false;
        registry.Register("S", "F", registered, _ =>
        {
            ran = true;
            return OverrideResult.Handled(PapyrusValue.None);
        });

        var result = registry.TryInvoke(Instance("S", "F", declared), "F", new PapyrusValue[received]);

        Assert.False(ran);
        Assert.Equal(OverrideResult.Refused(reason), result);
        Assert.Equal(1, registry.RefusedCount);
    }

    [Fact]
    public void AnyParameterCountAcceptsTheDeclaredCountAndAnUnknownDeclaredCountAcceptsTheRegisteredOne()
    {
        var registry = Registry();
        registry.Register("S", "F", ScriptOverrideRegistry.AnyParameterCount, _ => OverrideResult.Handled(PapyrusValue.None));
        registry.Register("S", "G", 2, _ => OverrideResult.Handled(PapyrusValue.None));

        Assert.Equal(OverrideOutcome.Handled, registry.TryInvoke(Instance("S", "F", 3), "F", new PapyrusValue[3]).Outcome);
        Assert.Equal(OverrideOutcome.Handled, registry.TryInvoke(Instance("S", "G", null), "G", new PapyrusValue[2]).Outcome);
        Assert.Equal(2, registry.HandledCount);
    }
}

public class ScriptRegistrationRegistryTests
{
    private static readonly PapyrusOwnerId OwnerA = PapyrusOwnerId.ForPlacedReference("000800:Quests.esp", "000A00");
    private static readonly PapyrusOwnerId OwnerB = PapyrusOwnerId.ForPlacedReference("000800:Quests.esp", "000A01");

    [Fact]
    public void ARegistrationRetainsItsEventNameAndOwner()
    {
        var registry = new ScriptRegistrationRegistry();
        var custom = registry.Register(OwnerA, ScriptRegistration.ForCustomEvent("OnCustomThing"));

        Assert.Equal("OnCustomThing", custom.Registration.EventName);
        Assert.Equal(OwnerA, custom.Owner);
        Assert.Equal(1, registry.Count);
    }

    [Fact]
    public void MatchingDispatchReturnsOnlyMatchingRegistrations()
    {
        var registry = new ScriptRegistrationRegistry();
        registry.Register(OwnerA, ScriptRegistration.ForCustomEvent("OnCustomThing"));
        registry.Register(OwnerB, ScriptRegistration.ForCustomEvent("OnOtherThing"));

        var matched = registry.MatchCustomEvent("OnCustomThing");

        Assert.Single(matched);
        Assert.Equal(OwnerA, matched[0].Owner);
        Assert.Empty(registry.MatchCustomEvent("NothingRegistersForThis"));
    }

    [Fact]
    public void UnregisterRemovesOnlyTheNamedRegistration()
    {
        var registry = new ScriptRegistrationRegistry();
        var first = registry.Register(OwnerA, ScriptRegistration.ForCustomEvent("One"));
        registry.Register(OwnerA, ScriptRegistration.ForCustomEvent("Two"));
        registry.Register(OwnerB, ScriptRegistration.ForCustomEvent("Three"));

        Assert.True(registry.Unregister(first.Handle));
        Assert.False(registry.Unregister(first.Handle));
        Assert.Equal(2, registry.Count);
        Assert.Empty(registry.MatchCustomEvent("One"));
    }

    [Fact]
    public void APayloadWithoutItsRequiredFieldIsRefused()
    {
        Assert.Throws<ArgumentException>(() => ScriptRegistration.ForCustomEvent("  "));
    }
}

public class Sha256HexTests
{
    private const string Abc = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

    [Fact]
    public void FullDigestIsLowercaseHex()
    {
        Assert.Equal(Abc, Sha256Hex.OfText("abc"));
        Assert.Equal(Abc, Sha256Hex.Of("abc"u8));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(16)]
    public void TruncationCountsBytes(int bytes)
    {
        Assert.Equal(Abc[..(bytes * 2)], Sha256Hex.OfText("abc", bytes));
        Assert.Equal(Abc[..(bytes * 2)], Sha256Hex.Hex(SHA256.HashData("abc"u8), bytes));
    }

    [Fact]
    public void StreamsHashTheSameAsBytes()
    {
        using var stream = new MemoryStream("abc"u8.ToArray());
        Assert.Equal(Abc[..16], Sha256Hex.OfStream(stream, 8));
    }

    [Fact]
    public void FormatsAnyDigestLengthLikeTheOldLoopsDid()
    {
        var sha1 = SHA1.HashData("abc"u8);
        var loop = string.Concat(sha1.Select(b => b.ToString("x2")));
        Assert.Equal(loop[..16], Sha256Hex.Hex(sha1, 8));
        var md5 = MD5.HashData("abc"u8);
        Assert.Equal(Convert.ToHexString(md5).ToLower(), Sha256Hex.Hex(md5, 16));
    }
}
}
