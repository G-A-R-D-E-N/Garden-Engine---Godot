using System;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth;

internal interface IPapyrusNativeBinder
{
    void BindActorSystems();
    void AdoptQuestNatives();
}

internal static class PapyrusNativeBinderFactory
{
    internal static Func<Node, IPapyrusNativeBinder>? Create { get; set; }
}

internal sealed class PapyrusRuntimeLifecycle
{
    internal const string RuntimeKey = "papyrus_runtime";
    internal const int DefaultStepBudget = PapyrusHostDefaults.StepBudget;
    private static readonly TimeSpan QuestStartSlice = TimeSpan.FromMilliseconds(8);

    internal SessionLease Lease { get; } = new();
    internal StartupOutcome Initialization { get; } = new();
    internal Task<GameSession>? Loading { get; set; }
    internal GameSession? Loaded { get; set; }
    internal bool Exited { get; set; }
    internal bool OwnsSession { get; set; }
    internal bool DeferredEntry { get; set; }
    internal long QuestStartBegan { get; set; }
    internal int QuestStartFrames { get; set; }

    internal bool IsLive => Lease.IsLive(PapyrusSessionHost.IsSessionCurrent);
    internal bool IsCurrentSession => Lease.IsCurrent(PapyrusSessionHost.IsSessionCurrent);

    internal static void RetireActive(Node root, Node? runtime)
    {
        root.RemoveMeta(RuntimeKey);
        PapyrusChargenUiWiring.DetachUi();
        if (runtime is not null && GodotObject.IsInstanceValid(runtime)) runtime.QueueFree();
    }

    internal static bool EnterTree(
        Node host,
        PapyrusRuntimeLifecycle lifecycle,
        PapyrusSessionHost flow,
        Action retireSession)
    {
        if (lifecycle.Lease.Retired)
        {
            host.QueueFree();
            return false;
        }
        if (lifecycle.Lease.Id < 0) lifecycle.Lease.Id = PapyrusSessionHost.CaptureSessionId();
        if (!lifecycle.IsCurrentSession)
        {
            retireSession();
            return false;
        }
        lifecycle.Exited = false;
        host.ProcessMode = Node.ProcessModeEnum.Always;
        host.GetTree().Root.SetMeta(RuntimeKey, host);
        flow.SubscribeActorEvents();
        return true;
    }

    internal static void Ready(
        Node host,
        PapyrusRuntimeLifecycle lifecycle,
        Func<GameSession?> getSession,
        Func<bool> questCleanupFailed,
        Action initializeSession,
        Action retireSession)
    {
        if (!lifecycle.IsLive)
        {
            retireSession();
            return;
        }
        PapyrusAudioUiWiring.SyncAudioSession();
        if (getSession() is not null)
        {
            initializeSession();
            if (questCleanupFailed()) return;
        }
        PapyrusCellHost.AttachExistingStreams(host.GetTree().Root);
        if (getSession() is not null || lifecycle.Initialization.State == StartupState.Failed) return;
        PapyrusSessionHost.MarkVmPending();
        var sessionId = PapyrusSessionHost.CaptureSessionId();
        if (sessionId != lifecycle.Lease.Id)
        {
            retireSession();
            return;
        }
        lifecycle.Loading = UI.Bootstrap.NewGamePreloadSession.TakePapyrusSession(sessionId)
            ?? PapyrusSessionHost.StartLoadGameSession(sessionId);
        StartupTimeline.Mark("Papyrus session load started");
    }

    internal static void ExitTree(
        Node host,
        PapyrusRuntimeLifecycle lifecycle,
        PapyrusReferenceHost references,
        PapyrusSessionHost flow)
    {
        lifecycle.Exited = true;
        references.Audio.ClearScriptSounds();
        flow.ClearQuestsIfBound();
        flow.UnsubscribeActorEvents();
        var root = host.GetTree().Root;
        if (root.HasMeta(RuntimeKey) && root.GetMeta(RuntimeKey).AsGodotObject() == host)
            root.RemoveMeta(RuntimeKey);
    }

    internal static GameSession? TryCompletePendingLoad(
        PapyrusRuntimeLifecycle lifecycle,
        Action retireSession,
        Action<Exception> failInitialization,
        int cachedCellCount,
        out bool completedThisFrame)
    {
        completedThisFrame = false;
        if (lifecycle.Loading?.IsCompleted != true) return null;
        var loading = lifecycle.Loading;
        lifecycle.Loading = null;
        if (lifecycle.Lease.Retired || !lifecycle.IsCurrentSession || lifecycle.Initialization.State == StartupState.Failed)
        {
            PendingSessionLoad.Abandon(loading, session => session.Dispose());
            if (!lifecycle.Lease.Retired && !lifecycle.IsCurrentSession) retireSession();
            return null;
        }
        try
        {
            var session = lifecycle.Loaded = loading.GetAwaiter().GetResult();
            lifecycle.OwnsSession = true;
            session.FragmentFailed = failure => GD.Print($"[Papyrus] {failure}");
            GD.Print($"[Papyrus] session loaded: scripts={session.PexScripts.Count} questStartup={session.QuestStartup.Count} cachedCells={cachedCellCount} cache={PapyrusSessionHost.CacheFingerprint()}");
            StartupTimeline.Mark("Papyrus session loaded");
            completedThisFrame = true;
            return session;
        }
        catch (Exception error)
        {
            failInitialization(error);
            return null;
        }
    }

    internal static void InitializeSession(
        PapyrusRuntimeLifecycle lifecycle,
        GameSession session,
        PapyrusSessionHost flow,
        PapyrusCellHost cells,
        IPapyrusNativeBinder binder,
        Action prepareNewGameOverlays,
        Action adoptQuestNatives,
        Action<Exception> onQuestCleanupFailed,
        Action<string> setRefusal,
        Action releaseSession,
        Action<Exception> failInitialization,
        Func<bool> questCleanupFailed)
    {
        if (!lifecycle.IsLive || lifecycle.Initialization.State != StartupState.Pending) return;
        try
        {
            if (lifecycle.QuestStartBegan == 0)
            {
                PapyrusSessionHost.MarkVmPending();
                PapyrusSessionHost.WireDecodeQuest(session);
                flow.LoadStoryTree(session);
                binder.BindActorSystems();
                lifecycle.QuestStartBegan = System.Diagnostics.Stopwatch.GetTimestamp();
            }
            lifecycle.QuestStartFrames++;
            var started = flow.StartQuests(session, prepareNewGameOverlays, adoptQuestNatives, error =>
            {
                onQuestCleanupFailed(error);
                lifecycle.Initialization.Fail(error);
            }, QuestStartSlice, out var refusal);
            if (started is null) return;
            if (started == false)
            {
                releaseSession();
                return;
            }
            StartupTimeline.Mark($"Papyrus quests started ({System.Diagnostics.Stopwatch.GetElapsedTime(lifecycle.QuestStartBegan).TotalMilliseconds:0} ms over {lifecycle.QuestStartFrames} frames, dormant={session.DormantStartupCount})");
            if (refusal is not null) setRefusal(refusal);
            if (questCleanupFailed()) return;
            StartupTimeline.Time("Papyrus cells attached", cells.AttachAll);
            if (lifecycle.Initialization.Complete()) PapyrusSessionHost.MarkVmReady();
        }
        catch (Exception error)
        {
            failInitialization(error);
        }
    }

    internal static void FailInitialization(
        PapyrusRuntimeLifecycle lifecycle,
        PapyrusSessionHost flow,
        Exception error,
        Action<string> setLoadFailureAndRefusal,
        Action clearSession)
    {
        if (!lifecycle.Initialization.Fail(error)) return;
        flow.ResetStory();
        setLoadFailureAndRefusal(error.Message);
        PapyrusSessionHost.MarkVmFailed(error);
        flow.ReleaseQuests();
        flow.DetachUi();
        flow.UnbindActorEvents();
        if (lifecycle.OwnsSession) lifecycle.Loaded?.Dispose();
        lifecycle.Loaded = null;
        lifecycle.OwnsSession = false;
        clearSession();
        GD.PrintErr($"[Papyrus] initialization failed: {error.Message}");
    }

    internal static void ReleaseSession(
        PapyrusRuntimeLifecycle lifecycle,
        PapyrusReferenceHost references,
        GameSession? currentSession,
        Action clearSession)
    {
        references.Audio.ClearScriptSounds();
        if (lifecycle.OwnsSession) (lifecycle.Loaded ?? currentSession)?.Dispose();
        lifecycle.Loaded = null;
        lifecycle.OwnsSession = false;
        clearSession();
    }

    internal static void RetireSession(
        Node host,
        PapyrusRuntimeLifecycle lifecycle,
        ISessionRetirementTarget target,
        Node? publishedRoot,
        bool queueFree)
    {
        if (!SessionRetirement.Run(lifecycle.Lease, target, queueFree)) return;
        var root = publishedRoot ?? (host.IsInsideTree() ? host.GetTree().Root : null);
        if (root is not null && root.HasMeta(RuntimeKey) && root.GetMeta(RuntimeKey).AsGodotObject() == host)
            root.RemoveMeta(RuntimeKey);
    }

    internal static void DisposePendingLoad(PapyrusRuntimeLifecycle lifecycle)
    {
        if (lifecycle.Loading is not { } loading) return;
        lifecycle.Loading = null;
        PendingSessionLoad.Abandon(loading, session => session.Dispose());
    }

    internal static void ReleaseNode(Node host, bool deferredEntry)
    {
        if (!GodotObject.IsInstanceValid(host)) return;
        if (host.IsInsideTree()) host.QueueFree();
        else if (!deferredEntry) host.Free();
    }
}
