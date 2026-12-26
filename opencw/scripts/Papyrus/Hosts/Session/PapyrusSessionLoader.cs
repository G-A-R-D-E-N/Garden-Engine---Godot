using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal static class PapyrusSessionLoader
{
    private static readonly SemaphoreSlim SessionLoadGate = new(1, 1);
    private static readonly ConditionalWeakTable<GameSession, PreloadedSessionAssets> Preloaded = new();

    private sealed class PreloadedSessionAssets(
        Task<StoryManagerTree?>? storyTreeTask,
        IReadOnlyList<string>? questOwners)
    {
        public Task<StoryManagerTree?>? StoryTreeTask { get; } = storyTreeTask;
        public IReadOnlyList<string>? QuestOwners { get; } = questOwners;
    }

    internal static int CaptureSessionId() => GameLoader.CaptureSession().SessionId;

    internal static bool IsSessionCurrent(int sessionId) => GameLoader.IsSessionCurrent(sessionId);

    internal static bool IsPlayerReference(string refKey) =>
        GameLoader.HasLoadOrder && string.Equals(PlayerIdentity.PlayerRefKey, refKey, StringComparison.OrdinalIgnoreCase);

    internal static void MarkVmPending() => EngineLiveState.Readiness.Pending(Subsystem.Vm);

    internal static void MarkVmReady() => EngineLiveState.Readiness.Ready(Subsystem.Vm);

    internal static void MarkVmFailed(Exception error) => EngineLiveState.Readiness.Fail(Subsystem.Vm, error);

    internal static void MarkQuestsPending() => EngineLiveState.Readiness.Pending(Subsystem.Quests);

    internal static void MarkQuestsReady() => EngineLiveState.Readiness.Ready(Subsystem.Quests);

    internal static void MarkQuestsFailed(Exception error) => EngineLiveState.Readiness.Fail(Subsystem.Quests, error);

    internal static Task<GameSession> StartLoadGameSession(int sessionId)
    {
        var snapshot = GameLoader.CaptureSession();
        var assetCacheRoot = ProjectSettings.GlobalizePath(AssetCachePaths.Root);
        var store = GpakScriptCacheStore.ForAssetCache(AssetCachePaths.Root);
        return Task.Run(() =>
        {
            var openingQuest = Services.NewGameRuntimeService.ResolveStartTarget().OpeningQuestKey;
            return LoadGameSession(sessionId, snapshot.DataRoots, snapshot.PluginPaths,
                store, assetCacheRoot, snapshot.Archives, openingQuest);
        });
    }

    internal static GameSession LoadGameSession(int sessionId, string[] dataRoots, string[] pluginPaths,
        IScriptCacheStore store, string assetCacheRoot, string[]? archives = null, string? openingQuest = null)
    {
        SessionLoadGate.Wait();
        try
        {
            if (!GameLoader.IsSessionCurrent(sessionId)) throw new OperationCanceledException("Papyrus session generation changed before loading.");
            var plugins = ScriptCacheLoadOrder.Require(pluginPaths);
            var session = GameSessionLoader.LoadOrRebuild(
                refusal => RebuildScriptCache(sessionId, refusal, dataRoots, plugins, store, assetCacheRoot),
                new GameSessionLoader.SessionOptions
                {
                    Load = new GameSessionLoader.LoadOptions
                    {
                        Store = store,
                        ExpectedLoadOrderRoots = dataRoots.Length == 0 ? null : dataRoots,
                        ExpectedPlugins = plugins,
                        AssetCacheRoot = assetCacheRoot,
                        ExpectedArchives = archives,
                        ExpectedOpeningQuestSetting = EngineSettingDefaults.Text(NewGameStartReader.CharGenQuestSetting),
                    },
                    ReadQuestStartup = (root, manifest, assets) => QuestStartupCacheReader.Read(root, manifest, assets, sessionId),
                    ReadQuestStartupDatabase = (root, manifest, assets) => QuestStartupCacheReader.ReadDatabase(root, manifest, assets, sessionId),
                    State = EngineLiveState.Store,
                });
            if (GameLoader.IsSessionCurrent(sessionId))
            {
                session.OpeningQuest = openingQuest;
                session.OnDemandStartup = true;
                session.VanillaPlugins = new[] { "Fallout4.esm" }
                    .Concat(Radicle.Interop.LoadOrderFiles.OfficialPlugins(Radicle.Interop.Native.OfficialTable.OgNg)).ToArray();
                PreloadSessionAssets(session, sessionId, assetCacheRoot);
                if (GameLoader.IsSessionCurrent(sessionId)) return session;
            }
            session.Dispose();
            throw new OperationCanceledException("Papyrus session generation changed while loading.");
        }
        finally { SessionLoadGate.Release(); }
    }

    private static volatile bool _rebuildingScriptCache;

    internal static bool RebuildingScriptCache => _rebuildingScriptCache;

    private static void RebuildScriptCache(int sessionId, string refusal, string[] dataRoots, IReadOnlyList<string> plugins,
        IScriptCacheStore store, string assetCacheRoot)
    {
        if (dataRoots.Length == 0 || GameLoader.ActiveRecords is not { } records)
            throw new InvalidOperationException("no game data is loaded to rebuild it from");
        GD.Print($"[Papyrus] rebuilding the script cache: {refusal}");
        _rebuildingScriptCache = true;
        try
        {
            if (!LoadSession.TryRead(records.Environment, () => GameLoader.IsSessionCurrent(sessionId)
                    ? PapyrusCacheConversion.Build(records, dataRoots,
                        GameLoader.DataFolder ?? throw new InvalidOperationException("the activated data folder is missing"),
                        store, plugins, assetCacheRoot)
                    : null, out var built) || built is null)
                throw new OperationCanceledException("Papyrus session generation changed before the script cache rebuild.");
            GD.Print($"[Papyrus] script cache rebuilt: {built.Manifest.ScriptCount} scripts, {built.ConvertedCount} converted, " +
                $"{built.ReusedCount} reused, {built.Unsupported.Count} unsupported");
        }
        finally { _rebuildingScriptCache = false; }
    }

    internal static string CacheFingerprint()
    {
        try
        {
            var manifest = ScriptCacheBuilder.Load(GpakScriptCacheStore.ForAssetCache(AssetCachePaths.Root))
                ?? throw new System.IO.FileNotFoundException("no script cache has been built");
            return $"format={manifest.FormatVersion} pin={manifest.RadicleCommit} sourceSet={manifest.SourceSetSha256} startup={manifest.QuestStartupSha256}";
        }
        catch (Exception error) { return $"unreadable({error.Message})"; }
    }

    internal static void WireDecodeQuest(GameSession session)
    {
        session.QuestStartFailed = failure => GD.Print($"[Papyrus] quest start: {failure}");
        if (GameLoader.ActiveRecords is null)
        {
            GD.PushWarning("[Papyrus] no game records are loaded; quests started mid-game will not attach scripts");
            return;
        }
        session.DecodeQuests = quests => GameLoader.ActiveRecords is { } records
            && LoadSession.TryRead(records.Environment, () => RadicleQuestStartup.BuildFor(records, quests), out var inputs)
                ? inputs
                : Array.Empty<QuestStartupInput>();
        session.DecodeQuest = quest => GameLoader.ActiveRecords is { } records
            && LoadSession.TryRead(records.Environment, () => RadicleQuestStartup.BuildOne(records, quest), out var input)
                ? input
                : null;
    }

    internal static QuestLogPicks? SelectLogEntry(GameSession session, Func<string, int, string?> aliasRef, string quest, int stage)
    {
        Exception? failure = null;
        QuestLogPicks? selected = null;
        var read = PlayRecordAccess.TryReadRecords(records =>
        {
            if (!GameLoader.TryParseKey(quest, out var key))
                throw new InvalidOperationException($"Quest records are unavailable for {quest}.");
            var env = records.Environment;
            var reader = new RadicleRecordReader(records);
            selected = QuestLogEntries.Passing(RecordEnvironmentAdapter.Of(env), key, stage, global =>
                GlobalVariables.Current.Get(RecordKey.Format(global))
                ?? GlobalValues.Value(reader, global),
                EngineLiveState.Store, alias => aliasRef(quest, alias),
                (rows, typed, rules, inputs) => RadiclePackageSource.FillVmQuestVariables(session.Host, rows, typed, rules, inputs));
        }, ex => failure = ex);
        if (read) return selected;
        if (failure is not null)
        {
            GD.Print($"[Papyrus] log entry selection unavailable for {quest} stage {stage}: {failure.Message}");
            throw failure;
        }
        GD.Print($"[Papyrus] log entry selection unavailable for {quest} stage {stage}: Quest records are unavailable for {quest}.");
        throw new InvalidOperationException($"Quest records are unavailable for {quest}.");
    }

    internal static bool TryGetStoryTreeTask(GameSession session, out Task<StoryManagerTree?>? task)
    {
        if (Preloaded.TryGetValue(session, out var cached) && cached.StoryTreeTask is not null)
        {
            task = cached.StoryTreeTask;
            return true;
        }
        task = null;
        return false;
    }

    private static void PreloadSessionAssets(GameSession session, int sessionId, string assetCacheRoot)
    {
        if (GameLoader.ActiveRecords is not { } records || !GameLoader.IsSessionCurrent(sessionId)) return;
        var storyTask = StartLoadStoryTree(records, sessionId, assetCacheRoot);
        IReadOnlyList<string>? owners = null;
        try
        {
            if (GameLoader.IsSessionCurrent(sessionId)
                && LoadSession.TryRead(records.Environment, () => QuestOwnerCache.Resolve(records, assetCacheRoot), out var resolved))
                owners = resolved;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PushWarning($"[Papyrus] quest owner cache unavailable, using startup quests: {ex.Message}");
        }
        Preloaded.AddOrUpdate(session, new PreloadedSessionAssets(storyTask, owners));
    }

    private static Task<StoryManagerTree?> StartLoadStoryTree(RecordSource records, int sessionId, string assetCacheRoot) =>
        Task.Run(() => LoadStoryTreeCached(records, sessionId, assetCacheRoot));

    internal static StoryManagerTree? LoadStoryTreeCached(RecordSource records, int sessionId, string assetCacheRoot)
    {
        if (!GameLoader.IsSessionCurrent(sessionId)) return null;
        try
        {
            var recordsDir = records.RecordsDirectory(assetCacheRoot);
            var plugins = records.Environment.Plugins
                .Select(plugin => StoryManagerTreeCache.StatPlugin(plugin.Filename, plugin.Path))
                .ToArray();
            var fingerprint = StoryManagerTreeCache.Fingerprint(plugins, RadiclePin.Commit);
            return StoryManagerTreeCache.Resolve(recordsDir, fingerprint, () =>
            {
                if (!GameLoader.IsSessionCurrent(sessionId)) return null;
                return LoadSession.TryRead(records.Environment,
                    () => StoryManagerRadiant.FromRadicle(Radicle.Interop.StoryManager.ReadTreeEnv(records.Environment)),
                    out var tree) ? tree : null;
            }, warn: message => GD.PushWarning($"[Papyrus] {message}"));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PushWarning($"[Papyrus] Story Manager tree unavailable: {ex.Message}");
            return null;
        }
    }

    internal static IEnumerable<string> QuestOwners(GameSession session)
    {
        if (Preloaded.TryGetValue(session, out var cached) && cached.QuestOwners is { } preloaded)
            return preloaded;
        var startup = session.QuestStartup.Select(input => input.Quest);
        if (GameLoader.ActiveRecords is not { } records) return startup;
        try
        {
            return LoadSession.TryRead(records.Environment, () => QuestOwnerCache.Resolve(records,
                ProjectSettings.GlobalizePath(AssetCachePaths.Root)), out var owners) ? owners : startup;
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[Papyrus] quest owner cache unavailable, using startup quests: {ex.Message}");
            return startup;
        }
    }
}
