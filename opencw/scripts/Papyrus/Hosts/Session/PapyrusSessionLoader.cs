using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal static class PapyrusSessionLoader
{
    private static readonly SemaphoreSlim SessionLoadGate = new(1, 1);

    internal static GameSession LoadGameSession(int sessionId, string[] dataRoots, string[] pluginPaths,
        string cacheRoot, string assetCacheRoot)
    {
        SessionLoadGate.Wait();
        try
        {
            if (!GameLoader.IsSessionCurrent(sessionId)) throw new OperationCanceledException("Papyrus session generation changed before loading.");
            var session = GameSessionLoader.Load(cacheRoot, dataRoots.Length == 0 ? null : dataRoots,
                ScriptCacheLoadOrder.Require(pluginPaths), assetCacheRoot,
                (root, manifest, assets) => QuestStartupCacheReader.Read(root, manifest, assets, sessionId),
                EngineLiveState.Store);
            if (GameLoader.IsSessionCurrent(sessionId)) return session;
            session.Dispose();
            throw new OperationCanceledException("Papyrus session generation changed while loading.");
        }
        finally { SessionLoadGate.Release(); }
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
        session.QuestStartFailed = failure => GD.PushWarning($"[Papyrus] quest start: {failure}");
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

    internal static int? SelectLogEntry(string quest, int stage)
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
            return QuestLogEntries.Select(env, key, stage, global =>
                GlobalVariables.Current.Get(RecordKey.Format(global))
                ?? (env.Winner(global) is { } record && env.Info(record).Signature == "GLOB" ? env.GlobalValue(record, constantOnly: false).Value : null));
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException or LockRecursionException)
        {
            GD.PushWarning($"[Papyrus] log entry selection unavailable for {quest} stage {stage}: {ex.Message}");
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
