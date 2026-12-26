using System;
using System.Collections.Generic;
using System.IO;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Session;

public static class GameSessionLoader
{
    public sealed class LoadOptions
    {
        public IScriptCacheStore? Store { get; init; }
        public IReadOnlyList<string>? ExpectedLoadOrderRoots { get; init; }
        public IReadOnlyList<string>? ExpectedPlugins { get; init; }
        public string? AssetCacheRoot { get; init; }
        public IReadOnlyList<string>? ExpectedArchives { get; init; }
        public string? ExpectedOpeningQuestSetting { get; init; }
    }

    public sealed class SessionOptions
    {
        public LoadOptions Load { get; init; } = new LoadOptions();
        public QuestStartupReader? ReadQuestStartup { get; init; }
        public QuestStartupDatabaseReader? ReadQuestStartupDatabase { get; init; }
        public LiveStateStore? State { get; init; }
    }

    public delegate byte[] QuestStartupReader(IScriptCacheStore store, ScriptCacheManifest manifest, string? assetCacheRoot);
    public delegate QuestStartupDatabase QuestStartupDatabaseReader(IScriptCacheStore store, ScriptCacheManifest manifest, string? assetCacheRoot);

    public static GameSession Load(IScriptCacheStore store, IReadOnlyList<string>? expectedLoadOrderRoots = null,
        IReadOnlyList<string>? expectedPlugins = null, string? assetCacheRoot = null,
        QuestStartupReader? readQuestStartup = null, LiveStateStore? state = null,
        IReadOnlyList<string>? expectedArchives = null) =>
        LoadCore(
            new SessionOptions
            {
                Load = new LoadOptions
                {
                    Store = store,
                    ExpectedLoadOrderRoots = expectedLoadOrderRoots,
                    ExpectedPlugins = expectedPlugins,
                    AssetCacheRoot = assetCacheRoot,
                    ExpectedArchives = expectedArchives,
                },
                ReadQuestStartup = readQuestStartup,
                State = state,
            });

    private static GameSession LoadCore(SessionOptions opts)
    {
        var load = opts.Load;
        var store = load.Store ?? throw new InvalidOperationException("no script cache store was given to the session loader");
        if (Refusal(store, load.ExpectedLoadOrderRoots, load.ExpectedPlugins, load.ExpectedArchives, out var manifest, out var manifestBytes) is { } refusal)
            throw new InvalidOperationException(refusal);
        var startup = ReadStartupDatabase(store, manifest, load.AssetCacheRoot, opts.ReadQuestStartupDatabase, opts.ReadQuestStartup);
        var state = opts.State;
        if (startup.Inputs.Count != manifest.QuestStartupCount)
            throw new InvalidOperationException("the converted quest startup payload does not match the script cache manifest");
        var pex = LoadPexScripts(store, manifest);
        if (store.Read(ScriptCacheLayout.ManifestEntry) is not { } after || !after.AsSpan().SequenceEqual(manifestBytes))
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

    private static Dictionary<string, byte[]> LoadPexScripts(IScriptCacheStore store, ScriptCacheManifest manifest)
    {
        var count = manifest.Entries.Count;
        var paths = new string[count];
        for (int i = 0; i < count; i++)
        {
            var entry = manifest.Entries[i];
            if (entry.PexFile != ScriptCacheLayout.PexRelativePath(entry.Name))
                throw new InvalidOperationException($"the cached PEX for {entry.Name} does not match its manifest fingerprint; reconvert assets into a fresh cache");
            paths[i] = entry.PexFile;
        }
        var payloads = store.ReadMany(paths);
        var pex = new Dictionary<string, byte[]>(count, StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            var entry = manifest.Entries[i];
            var pexBytes = payloads[i];
            if (pexBytes is null || ScriptCacheBuilder.Fingerprint(pexBytes) != entry.PexSha256)
                throw new InvalidOperationException($"the cached PEX for {entry.Name} does not match its manifest fingerprint; reconvert assets into a fresh cache");
            pex[entry.Name] = pexBytes;
        }
        return pex;
    }

    public delegate void CacheRebuild(string refusal);

    public static GameSession LoadOrRebuild(CacheRebuild rebuild, SessionOptions? options = null, IScriptCacheStore? store = null)
    {
        var opts = options ?? new SessionOptions();
        var load = opts.Load;
        var root = store ?? load.Store ?? throw new InvalidOperationException("no script cache store was given to the session loader");
        var stale = StaleReason(root, load.ExpectedLoadOrderRoots, load.ExpectedPlugins, load.ExpectedArchives);
        var (cacheRoot, setting) = (load.AssetCacheRoot, load.ExpectedOpeningQuestSetting);
        if (stale is null && cacheRoot is not null && setting is not null && !ScriptCacheStageSupport.OpeningQuestSettingMatches(cacheRoot, setting, null))
            stale = "the script cache was built for a different opening quest setting; rebuild it with the asset converter (--scripts-only)";
        if (stale is { } refusal)
        {
            try { rebuild(refusal); }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                throw new InvalidOperationException($"{refusal}; rebuilding it failed: {failure.Message}", failure);
            }
            if (cacheRoot is not null && setting is not null) ScriptCacheStageSupport.WriteOpeningQuestStamp(cacheRoot, setting);
        }
        return LoadCore(new SessionOptions
        {
            Load = new LoadOptions
            {
                Store = root,
                ExpectedLoadOrderRoots = load.ExpectedLoadOrderRoots,
                ExpectedPlugins = load.ExpectedPlugins,
                AssetCacheRoot = load.AssetCacheRoot,
                ExpectedArchives = load.ExpectedArchives,
            },
            ReadQuestStartup = opts.ReadQuestStartup,
            ReadQuestStartupDatabase = opts.ReadQuestStartupDatabase,
            State = opts.State,
        });
    }

    private static QuestStartupDatabase ReadStartupDatabase(
        IScriptCacheStore store,
        ScriptCacheManifest manifest,
        string? assetCacheRoot,
        QuestStartupDatabaseReader? readDatabase,
        QuestStartupReader? readBytes)
    {
        if (readDatabase is not null)
            return readDatabase(store, manifest, assetCacheRoot);
        if (readBytes is not null)
            return QuestStartupDatabase.FromJson(System.Text.Encoding.UTF8.GetString(readBytes(store, manifest, assetCacheRoot)));
        return QuestStartupBinaryCodec.DecodeOrParse(
            store.Read(ScriptCacheLayout.QuestStartupBinaryEntry),
            manifest.QuestStartupSha256,
            () => System.Text.Encoding.UTF8.GetString(ScriptCacheBuilder.ReadQuestStartupFromScriptCache(store, manifest)));
    }

    public static GameSession LoadOrRebuild(CacheRebuild rebuild, IScriptCacheStore store) =>
        LoadOrRebuild(rebuild, new SessionOptions { Load = new LoadOptions { Store = store } });

    public static string? StaleReason(IScriptCacheStore store, IReadOnlyList<string>? expectedLoadOrderRoots = null,
        IReadOnlyList<string>? expectedPlugins = null, IReadOnlyList<string>? expectedArchives = null) =>
        Refusal(store, expectedLoadOrderRoots, expectedPlugins, expectedArchives, out _, out _);

    private static string? Refusal(IScriptCacheStore store, IReadOnlyList<string>? expectedLoadOrderRoots,
        IReadOnlyList<string>? expectedPlugins, IReadOnlyList<string>? expectedArchives, out ScriptCacheManifest manifest, out byte[] manifestBytes)
    {
        manifest = null!;
        manifestBytes = Array.Empty<byte>();
        if (store.Read(ScriptCacheLayout.ManifestEntry) is not { } bytes)
            return $"no script cache has been built at {store.Location}; build it with the asset converter (--scripts-only) for this profile";
        manifestBytes = bytes;
        try { manifest = ScriptCacheManifest.FromJson(System.Text.Encoding.UTF8.GetString(bytes)); }
        catch (Exception unreadable) when (unreadable is System.Text.Json.JsonException or InvalidOperationException)
        {
            return $"the script cache manifest is unreadable: {unreadable.Message}; rebuild it with the asset converter (--scripts-only)";
        }
        if (manifest.DescribeMismatch() is { } mismatch)
            return $"the script cache format, count or Radicle pin does not match: {mismatch}; rebuild it with the asset converter (--scripts-only)";
        var expectedRoots = ScriptCacheBuilder.NormalizeRoots(expectedLoadOrderRoots);
        if (expectedRoots.Count != 0 && !manifest.MatchesLoadOrder(expectedRoots))
            return $"the script cache was built for {Describe(manifest.LoadOrderRoots)}; this load order is {Describe(expectedRoots)}; rebuild the cache for this profile";
        if (expectedRoots.Count != 0 && !manifest.MatchesSourceStats(expectedRoots, expectedArchives))
            return "the script sources changed since the cache was built (a loose .pex or a .ba2 was added, removed or modified); rebuild it with the asset converter (--scripts-only)";
        var plugins = ScriptCacheBuilder.NormalizePlugins(expectedPlugins);
        if (plugins.Count != 0 && !manifest.MatchesPluginOrder(plugins))
            return $"the script cache was built for plugins {Describe(manifest.LoadOrderPlugins)}; this plugin order is {Describe(plugins)}; rebuild the cache for this profile";
        if (plugins.Count != 0 && !manifest.MatchesPluginStats(expectedPlugins!))
            return "the script cache was built against different plugin files (size or modified time changed); rebuild the cache for this profile";
        return null;
    }

    private static string Describe(IReadOnlyList<string>? roots) =>
        roots is { Count: > 0 } ? string.Join("; ", roots) : "(no load order recorded)";
}
