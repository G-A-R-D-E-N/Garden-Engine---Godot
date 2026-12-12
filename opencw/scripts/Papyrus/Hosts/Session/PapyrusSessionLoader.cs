using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus;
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
        return Task.Run(() =>
        {
            var session = LoadGameSession(sessionId, snapshot.DataRoots, snapshot.PluginPaths,
                ScriptCacheLayout.DefaultRoot, assetCacheRoot);
            ReadQuestTable();
            return session;
        });
    }

    private static volatile bool _readingQuests;

    internal static bool ReadingQuests => _readingQuests;

    private static void ReadQuestTable()
    {
        if (GameLoader.ActiveRecords is not { } records) return;
        _readingQuests = true;
        try
        {
            LoadSession.TryRead(records.Environment, () =>
            {
                RadicleQuestStartup.ReadQuestTable(records.Environment);
                return true;
            }, out _);
        }
        finally { _readingQuests = false; }
    }

    internal static GameSession LoadGameSession(int sessionId, string[] dataRoots, string[] pluginPaths,
        string cacheRoot, string assetCacheRoot)
    {
        SessionLoadGate.Wait();
        try
        {
            if (!GameLoader.IsSessionCurrent(sessionId)) throw new OperationCanceledException("Papyrus session generation changed before loading.");
            var plugins = ScriptCacheLoadOrder.Require(pluginPaths);
            var session = GameSessionLoader.LoadOrRebuild(
                refusal => RebuildScriptCache(sessionId, refusal, dataRoots, plugins, cacheRoot, assetCacheRoot),
                cacheRoot, dataRoots.Length == 0 ? null : dataRoots, plugins, assetCacheRoot,
                (root, manifest, assets) => QuestStartupCacheReader.Read(root, manifest, assets, sessionId),
                EngineLiveState.Store);
            if (GameLoader.IsSessionCurrent(sessionId)) return session;
            session.Dispose();
            throw new OperationCanceledException("Papyrus session generation changed while loading.");
        }
        finally { SessionLoadGate.Release(); }
    }

    private static volatile bool _rebuildingScriptCache;

    internal static bool RebuildingScriptCache => _rebuildingScriptCache;

    private static void RebuildScriptCache(int sessionId, string refusal, string[] dataRoots, IReadOnlyList<string> plugins,
        string cacheRoot, string assetCacheRoot)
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
                        cacheRoot, plugins, assetCacheRoot)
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
            var manifest = ScriptCacheManifest.FromJson(System.IO.File.ReadAllText(ScriptCacheLayout.ManifestPath(ScriptCacheLayout.DefaultRoot)));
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

    internal static int? SelectLogEntry(GameSession session, Func<string, int, string?> aliasRef, string quest, int stage)
    {
        var locked = false;
        try
        {
            if (!GameLoader.EnvLifetime.IsReadLockHeld && !GameLoader.EnvLifetime.IsWriteLockHeld)
            {
                GameLoader.EnvLifetime.EnterReadLock();
                locked = true;
            }
            if (!GameLoader.HasLoadOrder || !GameLoader.TryParseKey(quest, out var key))
                throw new InvalidOperationException($"Quest records are unavailable for {quest}.");
            var env = GameLoader.Records.Environment;
            var reader = new RadicleRecordReader(GameLoader.Records);
            return QuestLogEntries.Select(RecordEnvironmentAdapter.Of(env), key, stage, global =>
                GlobalVariables.Current.Get(RecordKey.Format(global))
                ?? GlobalValues.Value(reader, global),
                EngineLiveState.Store, alias => aliasRef(quest, alias),
                (rows, typed, rules, inputs) => RadiclePackageSource.FillVmQuestVariables(session.Host, rows, typed, rules, inputs));
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException or LockRecursionException)
        {
            GD.Print($"[Papyrus] log entry selection unavailable for {quest} stage {stage}: {ex.Message}");
            throw;
        }
        finally
        {
            if (locked) GameLoader.EnvLifetime.ExitReadLock();
        }
    }

    internal static IEnumerable<string> QuestOwners(GameSession session)
    {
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
