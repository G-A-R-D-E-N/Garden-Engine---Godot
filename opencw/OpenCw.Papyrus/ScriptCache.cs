namespace OpenCommonwealth.Services.Papyrus
{
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Papyrus.Quest;

public sealed record ScriptCacheBuildResult(
    ScriptCacheManifest Manifest,
    int ReplacedCount,
    IReadOnlyList<string> Unsupported,
    int ConvertedCount = 0,
    int ReusedCount = 0);

public static class ScriptCacheBuilder
{
    public static ScriptCacheBuildResult Build(
        IEnumerable<ScriptSourceCandidate> candidates,
        string dataFolder,
        IScriptCacheStore store,
        IEnumerable<string>? unavailableSources = null,
        IReadOnlyList<QuestStartupInput>? questStartup = null,
        IReadOnlyList<string>? loadOrderRoots = null,
        IReadOnlyList<string>? loadOrderPlugins = null,
        IReadOnlyList<string>? loadOrderArchives = null,
        Func<string, bool>? isScriptSuppressed = null) =>
        Build(new BuildRequest(
            ScriptSelection.ResolveCandidates(candidates as IReadOnlyList<ScriptSourceCandidate> ?? candidates.ToList()),
            dataFolder, store, unavailableSources, questStartup, loadOrderRoots, loadOrderPlugins, loadOrderArchives, isScriptSuppressed));

    public static ScriptCacheBuildResult Build(
        OpenedScriptSet scripts,
        string dataFolder,
        IScriptCacheStore store,
        IReadOnlyList<QuestStartupInput>? questStartup = null,
        IReadOnlyList<string>? loadOrderRoots = null,
        IReadOnlyList<string>? loadOrderPlugins = null,
        Func<string, bool>? isScriptSuppressed = null) =>
        Build(new BuildRequest(scripts.Winners, dataFolder, store, scripts.Unavailable, questStartup,
            loadOrderRoots, loadOrderPlugins, scripts.Archives, isScriptSuppressed));

    private sealed record BuildRequest(
        IReadOnlyList<(string Name, ScriptSourceCandidate Winner, int Replaced)> Winners,
        string DataFolder,
        IScriptCacheStore Store,
        IEnumerable<string>? UnavailableSources,
        IReadOnlyList<QuestStartupInput>? QuestStartup,
        IReadOnlyList<string>? LoadOrderRoots,
        IReadOnlyList<string>? LoadOrderPlugins,
        IReadOnlyList<string>? LoadOrderArchives,
        Func<string, bool>? IsScriptSuppressed);

    private sealed class BuildState
    {
        public List<ScriptCacheEntry> Entries { get; } = new();
        public List<ScriptCacheFile> Files { get; } = new();
        public List<string> Unsupported { get; init; } = new();
        public int Loose { get; set; }
        public int Archive { get; set; }
        public int Replaced { get; set; }
        public int Converted { get; set; }
        public int Reused { get; set; }
    }

    private static ScriptCacheBuildResult Build(BuildRequest request)
    {
        ArgumentNullException.ThrowIfNull(request.Store);
        var state = new BuildState { Unsupported = (request.UnavailableSources ?? Array.Empty<string>()).ToList() };
        var previousEntries = new Dictionary<string, ScriptCacheEntry>(StringComparer.Ordinal);
        foreach (var entry in Reusable(request.Store)?.Entries ?? Array.Empty<ScriptCacheEntry>())
        {
            previousEntries.TryAdd(entry.Name, entry);
        }
        foreach (var (name, winner, replacedCount) in request.Winners)
        {
            if (request.IsScriptSuppressed is not null && request.IsScriptSuppressed(name))
            {
                continue;
            }
            state.Replaced += replacedCount;
            AddScript(request.Store, previousEntries, state, name, winner);
        }
        RejectDuplicateObjects(state);

        var startupBytes = QuestStartupDatabase.ToBytes(request.QuestStartup ?? Array.Empty<QuestStartupInput>());
        var startup = QuestStartupDatabase.FromJson(Encoding.UTF8.GetString(startupBytes));
        var manifest = NewManifest(request, state, Fingerprint(startupBytes), startup.Inputs.Count);
        state.Files.Add(new ScriptCacheFile(ScriptCacheLayout.QuestStartupEntry, startupBytes, true));
        state.Files.Add(new ScriptCacheFile(ScriptCacheLayout.QuestStartupBinaryEntry,
            QuestStartupBinaryCodec.Encode(startup, manifest.QuestStartupSha256), true));
        state.Files.Add(new ScriptCacheFile(ScriptCacheLayout.ManifestEntry,
            new UTF8Encoding(false).GetBytes(manifest.ToJson()), false));
        request.Store.Commit(state.Files);
        return new ScriptCacheBuildResult(manifest, state.Replaced, state.Unsupported, state.Converted, state.Reused);
    }

    private static void AddScript(
        IScriptCacheStore store,
        IReadOnlyDictionary<string, ScriptCacheEntry> previousEntries,
        BuildState state,
        string name,
        ScriptSourceCandidate winner)
    {
        var payload = winner.Read();
        var fingerprint = Fingerprint(payload);
        var pexFile = ScriptCacheLayout.PexRelativePath(name);
        var cached = previousEntries.TryGetValue(name, out var entry) && entry.Sha256 == fingerprint
            ? store.Read(entry.PexFile)
            : null;
        byte[] pexBytes;
        if (cached is not null)
        {
            if (Fingerprint(cached) != entry!.PexSha256)
                throw new InvalidOperationException($"the cached PEX for {name} does not match its manifest fingerprint; reconvert assets into a fresh cache");
            pexBytes = cached;
            state.Reused++;
        }
        else
        {
            try
            {
                ObjectNames(payload);
            }
            catch (Exception failure) when (failure is not OutOfMemoryException)
            {
                state.Unsupported.Add($"{name}: {failure.Message}");
                return;
            }
            pexBytes = payload;
            state.Converted++;
        }
        if (winner.Kind == ScriptSourceKind.Loose) state.Loose++;
        else state.Archive++;
        state.Entries.Add(new ScriptCacheEntry(name, KindName(winner.Kind), winner.ContainerPath,
            winner.LoadIndex, payload.LongLength, fingerprint, pexFile, Fingerprint(pexBytes)));
        state.Files.Add(new ScriptCacheFile(pexFile, pexBytes, true));
    }

    private static void RejectDuplicateObjects(BuildState state)
    {
        // Auto-resolve misplaced duplicate .pex files (e.g. a mod shipping both "foo/bar.pex" and "bar.pex"
        // that declare the same Papyrus object name "bar") by grouping all candidates per declared object name
        // first, keeping the unique canonical path (Namespace:Object -> namespace/object) when present, and
        // failing closed on truly ambiguous collisions where no canonical candidate exists.
        var entriesByScript = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < state.Entries.Count; ++index)
        {
            foreach (var script in ObjectNames(state.Files[index].Bytes))
            {
                if (!entriesByScript.TryGetValue(script, out var indices))
                {
                    indices = new List<int>(1);
                    entriesByScript[script] = indices;
                }
                if (!indices.Contains(index))
                    indices.Add(index);
            }
        }

        var droppedIndices = new HashSet<int>();
        foreach (var (script, indices) in entriesByScript)
        {
            if (indices.Count <= 1) continue;

            var canonical = script.Replace(':', '/');
            var canonicalIdx = -1;
            var canonicalCount = 0;
            foreach (var idx in indices)
            {
                if (state.Entries[idx].Name.Equals(canonical, StringComparison.OrdinalIgnoreCase))
                {
                    canonicalIdx = idx;
                    canonicalCount++;
                }
            }

            if (canonicalCount != 1)
            {
                var first = state.Entries[indices[0]];
                var second = state.Entries[indices[1]];
                throw new InvalidOperationException(
                    $"the script {script} is already in the library; sources: {first.ContainerPath}:{first.Name} / {second.ContainerPath}:{second.Name}");
            }

            foreach (var idx in indices)
            {
                if (idx == canonicalIdx) continue;
                if (droppedIndices.Add(idx))
                {
                    state.Replaced++;
                    if (string.Equals(state.Entries[idx].Kind, KindName(ScriptSourceKind.Loose), StringComparison.OrdinalIgnoreCase)) state.Loose--;
                    else state.Archive--;
                }
            }
        }

        if (droppedIndices.Count == 0) return;

        var keptEntries = new List<ScriptCacheEntry>(state.Entries.Count - droppedIndices.Count);
        var keptFiles = new List<ScriptCacheFile>(state.Files.Count - droppedIndices.Count);
        for (var index = 0; index < state.Entries.Count; ++index)
        {
            if (droppedIndices.Contains(index)) continue;
            keptEntries.Add(state.Entries[index]);
            keptFiles.Add(state.Files[index]);
        }
        state.Entries.Clear();
        state.Entries.AddRange(keptEntries);
        state.Files.Clear();
        state.Files.AddRange(keptFiles);
    }

    private static ScriptCacheManifest NewManifest(BuildRequest request, BuildState state, string startupSha, int startupCount) =>
        new(
            ScriptCacheManifest.CurrentFormatVersion,
            RadiclePin.Repository,
            RadiclePin.Commit,
            RadiclePin.AbiVersion,
            request.DataFolder,
            state.Entries.Count,
            state.Loose,
            state.Archive,
            state.Replaced,
            state.Unsupported,
            state.Entries,
            startupSha,
            startupCount,
            NormalizeRoots(request.LoadOrderRoots),
            SourceSetFingerprint(state.Entries),
            NormalizePlugins(request.LoadOrderPlugins),
            PluginStatLines(request.LoadOrderPlugins),
            ScriptSourceStats.Lines(NormalizeRoots(request.LoadOrderRoots), request.LoadOrderArchives));

    private static ScriptCacheManifest? Reusable(IScriptCacheStore store)
    {
        ScriptCacheManifest? previous;
        try
        {
            previous = Load(store);
        }
        catch (Exception failure) when (failure is System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
        return previous is not null
               && previous.FormatVersion == ScriptCacheManifest.CurrentFormatVersion
               && previous.MatchesRadiclePin()
            ? previous
            : null;
    }

    public static ScriptCacheManifest? Load(IScriptCacheStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store.Read(ScriptCacheLayout.ManifestEntry) is { } bytes
            ? ScriptCacheManifest.FromJson(Encoding.UTF8.GetString(bytes))
            : null;
    }

    public static string KindName(ScriptSourceKind kind) =>
        kind == ScriptSourceKind.Loose ? "loose" : "archive";

    public static byte[] ReadQuestStartupFromScriptCache(IScriptCacheStore store, ScriptCacheManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(store);
        var scriptBytes = store.Read(ScriptCacheLayout.QuestStartupEntry);
        if (scriptBytes is null || Fingerprint(scriptBytes) != manifest.QuestStartupSha256)
            throw new InvalidOperationException("the converted quest startup payload does not match the script cache manifest");
        return scriptBytes;
    }

    public static string Fingerprint(byte[] payload) => Sha256Hex.Of(payload);

    public static IReadOnlyList<string> NormalizeRoots(IReadOnlyList<string>? roots) => ScriptCacheLayout.NormalizeRoots(roots);

    public static IReadOnlyList<string> NormalizePlugins(IReadOnlyList<string>? plugins) => ScriptCacheLayout.NormalizePlugins(plugins);

    public static IReadOnlyList<string> PluginStatLines(IReadOnlyList<string>? plugins) => ScriptCacheLayout.PluginStatLines(plugins);

    public static string SourceSetFingerprint(IEnumerable<ScriptCacheEntry> entries)
    {
        const char unit = (char)31;
        const char row = (char)10;
        var text = new StringBuilder();
        foreach (var entry in entries.OrderBy(entry => entry.Name, StringComparer.Ordinal))
        {
            text.Append(entry.Name).Append(unit).Append(entry.Kind).Append(unit).Append(entry.ContainerPath)
                .Append(unit).Append(entry.LoadIndex.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Append(unit).Append(entry.Sha256).Append(row);
        }
        return Fingerprint(Encoding.UTF8.GetBytes(text.ToString()));
    }

    private static List<string> ObjectNames(byte[] payload)
    {
        using var pex = Radicle.Interop.PexFile.FromBytes(payload);
        var names = new List<string>(pex.Objects.Count);
        for (var index = 0; index < pex.Objects.Count; ++index)
        {
            pex.ReadCode(index);
            names.Add(Encoding.Latin1.GetString(pex.Objects[index].Name));
        }
        return names;
    }
}
}
