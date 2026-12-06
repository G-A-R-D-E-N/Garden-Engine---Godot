using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Session;

public static class GameSessionLoader
{
    public delegate byte[] QuestStartupReader(string cacheRoot, ScriptCacheManifest manifest, string? assetCacheRoot);

    public static GameSession Load(string cacheRoot, IReadOnlyList<string>? expectedLoadOrderRoots = null,
        IReadOnlyList<string>? expectedPlugins = null, string? assetCacheRoot = null,
        QuestStartupReader? readQuestStartup = null, LiveStateStore? state = null)
    {
        if (File.Exists(ScriptCacheLayout.MarkerPath(cacheRoot)))
            throw new InvalidOperationException("the script cache swap is incomplete; rebuild or recover it before play");
        var manifestPath = ScriptCacheLayout.ManifestPath(cacheRoot);
        if (!File.Exists(manifestPath))
            throw new InvalidOperationException($"no script cache has been built at {cacheRoot}; build it with the asset converter (--scripts-only) for this profile");
        var manifestJson = File.ReadAllText(manifestPath);
        var manifest = ScriptCacheManifest.FromJson(manifestJson);
        if (manifest.DescribeMismatch() is { } mismatch)
            throw new InvalidOperationException($"the script cache format, count or Radicle pin does not match: {mismatch}; rebuild it with the asset converter (--scripts-only)");
        var expectedRoots = ScriptCacheBuilder.NormalizeRoots(expectedLoadOrderRoots);
        if (expectedRoots.Count != 0 && !manifest.MatchesLoadOrder(expectedRoots))
            throw new InvalidOperationException(
                $"the script cache was built for {Describe(manifest.LoadOrderRoots)}; this load order is {Describe(expectedRoots)}; rebuild the cache for this profile");
        if (expectedRoots.Count != 0 && !manifest.MatchesSourceStats(expectedRoots))
            throw new InvalidOperationException(
                "the script sources changed since the cache was built (a loose .pex or a .ba2 was added, removed or modified); rebuild it with the asset converter (--scripts-only)");
        var plugins = ScriptCacheBuilder.NormalizePlugins(expectedPlugins);
        if (plugins.Count != 0 && !manifest.MatchesPluginOrder(plugins))
            throw new InvalidOperationException(
                $"the script cache was built for plugins {Describe(manifest.LoadOrderPlugins)}; this plugin order is {Describe(plugins)}; rebuild the cache for this profile");
        if (plugins.Count != 0 && !manifest.MatchesPluginStats(expectedPlugins!))
            throw new InvalidOperationException(
                "the script cache was built against different plugin files (size or modified time changed); rebuild the cache for this profile");
        var readStartup = readQuestStartup ?? ((root, man, _) => ScriptCacheBuilder.ReadQuestStartupFromScriptCache(root, man));
        var startupBytes = readStartup(cacheRoot, manifest, assetCacheRoot);
        var startup = QuestStartupDatabase.FromJson(System.Text.Encoding.UTF8.GetString(startupBytes));
        if (startup.Inputs.Count != manifest.QuestStartupCount)
            throw new InvalidOperationException("the converted quest startup payload does not match the script cache manifest");
        var entries = manifest.Entries;
        var loadedPex = new byte[entries.Count][];
        var parallelism = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
        try
        {
            Parallel.For(0, entries.Count, new ParallelOptions { MaxDegreeOfParallelism = parallelism }, i =>
            {
                var entry = entries[i];
                var pexBytes = File.ReadAllBytes(ScriptCacheLayout.PexPath(cacheRoot, entry.Name));
                if (entry.PexFile != ScriptCacheLayout.PexRelativePath(entry.Name)
                    || ScriptCacheBuilder.Fingerprint(pexBytes) != entry.PexSha256)
                    throw new InvalidOperationException($"the cached PEX for {entry.Name} does not match its manifest fingerprint; reconvert assets into a fresh cache");
                loadedPex[i] = pexBytes;
            });
        }
        catch (AggregateException ex) when (ex.InnerExceptions.Count > 0)
        {
            ExceptionDispatchInfo.Capture(ex.InnerExceptions[0]).Throw();
            throw;
        }
        var pex = new Dictionary<string, byte[]>(entries.Count, StringComparer.Ordinal);
        for (var i = 0; i < entries.Count; i++)
            pex[entries[i].Name] = loadedPex[i];
        if (File.Exists(ScriptCacheLayout.MarkerPath(cacheRoot))
            || File.ReadAllText(ScriptCacheLayout.ManifestPath(cacheRoot)) != manifestJson)
            throw new InvalidOperationException("the script cache changed while loading; restart with a stable cache");
        using var resource = typeof(GameSession).Assembly.GetManifestResourceStream("OpenCw.Papyrus.EvidenceRegistry")
            ?? throw new InvalidOperationException("the canonical Papyrus evidence registry is missing");
        using var reader = new StreamReader(resource);
        var gate = new EvidenceGate(EvidenceRegistry.Load(reader.ReadToEnd()));
        var host = new RadicleScriptHost(gate, pex.Values);
        try
        {
            var session = new GameSession(host, gate, startup.Inputs, state) { PexScripts = pex };
            session.NativeSinks.BindBaseSet();
            session.NativeSinks.Install(session.Host);
            return session;
        }
        catch
        {
            host.Dispose();
            throw;
        }
    }

    private static string Describe(IReadOnlyList<string>? roots) =>
        roots is { Count: > 0 } ? string.Join("; ", roots) : "(no load order recorded)";
}
