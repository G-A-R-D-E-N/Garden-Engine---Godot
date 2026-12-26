using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Services.Papyrus.Lists;

namespace OpenCommonwealth.Services.Papyrus.Session;

public sealed class SessionSaveException : FormatException
{
    public SessionSaveException(string section, Exception inner) : base($"{section} could not be captured: {inner.Message}", inner) => Section = section;

    public string Section { get; }
}

public static class SessionSave
{
    public static IReadOnlyDictionary<string, byte[]> Sections(GameSession? session)
    {
        if (session?.SettleBeforeSave() == false)
            throw new SessionSaveException("scene endings", new InvalidOperationException("held scene endings have not run"));
        if (session?.Quests.CleanupFailure is { } failure)
            throw new SessionSaveException("quest cleanup", new QuestCleanupException(failure));
        var sections = new Dictionary<string, byte[]>();
        CaptureQuestSections(sections, session);
        CaptureRuntimeSections(sections, session);
        CaptureStateSections(sections, session);
        return sections;
    }

    private static void CaptureQuestSections(Dictionary<string, byte[]> sections, GameSession? session)
    {
        Capture(sections, QuestStateSave.SectionName, () => QuestStateSave.Sections(session?.QuestStages));
        Capture(sections, QuestScriptSave.SectionName, () => QuestScriptSave.Sections(session?.Quests, session?.Host));
        Capture(sections, QuestDecodedStartupSave.SectionName, () => QuestDecodedStartupSave.Sections(session?.DecodedQuestStartup.ToArray() ?? Array.Empty<QuestStartupInput>()));
        Capture(sections, PapyrusStateSave.SectionName, () => PapyrusStateSave.Sections(session?.Host));
    }

    private static void CaptureRuntimeSections(Dictionary<string, byte[]> sections, GameSession? session)
    {
        Capture(sections, PersistentReferencesSave.SectionName, () => session is null ? new Dictionary<string, byte[]>() : PersistentReferencesSave.Sections(session.CapturePersistentReferences(), session.CapturePersistentPositions()));
        Capture(sections, FormListRuntime.SectionName, () => session?.FormLists?.Sections() ?? new Dictionary<string, byte[]>());
        Capture(sections, LeveledListRuntime.SectionName, () => session?.LeveledLists?.Sections() ?? new Dictionary<string, byte[]>());
        Capture(sections, EncounterZoneRuntime.SectionName, () => session?.LeveledLists?.Zones.Sections() ?? new Dictionary<string, byte[]>());
        Capture(sections, OpenCommonwealth.Services.Papyrus.World.FastTravelState.SectionName, () => session?.FastTravel?.Sections() ?? new Dictionary<string, byte[]>());
        Capture(sections, OpenCommonwealth.Services.Papyrus.Natives.ObjectModStack.SectionName, () => session?.ObjectMods?.Sections() ?? new Dictionary<string, byte[]>());
    }

    private static void CaptureStateSections(Dictionary<string, byte[]> sections, GameSession? session)
    {
        Capture(sections, RadioStateSave.SectionName, () => RadioStateSave.Sections(session?.Radio));
        Capture(sections, SoundSnapshotSave.SectionName, () => SoundSnapshotSave.Sections(SoundSnapshotStack.Shared));
        Capture(sections, F4seCoSaveSave.SectionName, () => F4seCoSaveSave.Sections(session?.F4seCoSave));
        Capture(sections, StoryRadiantTracker.SectionName, () => session?.StoryTracker.Sections() ?? new Dictionary<string, byte[]>());
    }

    public static void RegisterObjectMods(LoadTransaction transaction, GameSession? session, IReadOnlyDictionary<string, byte[]> saved)
    {
        OpenCommonwealth.Services.Papyrus.Natives.ObjectModStack.Parse(saved);
        if (session?.ObjectMods is not { } stack)
        {
            if (saved.ContainsKey(OpenCommonwealth.Services.Papyrus.Natives.ObjectModStack.SectionName)) throw new FormatException("object mod runtime is unavailable");
            return;
        }
        var before = stack.Sections();
        transaction.RegisterRollback(_ => stack.Apply(before));
        transaction.Add(LoadStage.State, "object mods", () => stack.Apply(saved));
    }

    public static void RegisterFormLists(LoadTransaction transaction, GameSession? session, IReadOnlyDictionary<string, byte[]> saved)
    {
        FormListRuntime.Parse(saved);
        if (session?.FormLists is not { } lists)
        {
            if (saved.ContainsKey(FormListRuntime.SectionName)) throw new FormatException("form list runtime is unavailable");
            return;
        }
        var before = lists.Sections();
        transaction.RegisterRollback(_ => lists.Apply(before));
        transaction.Add(LoadStage.Quests, "form list additions", () => lists.Apply(saved));
    }

    public static void RegisterLeveledLists(LoadTransaction transaction, GameSession? session, IReadOnlyDictionary<string, byte[]> saved)
    {
        LeveledListRuntime.Parse(saved);
        EncounterZoneRuntime.Parse(saved);
        if (session?.LeveledLists is not { } lists)
        {
            if (saved.ContainsKey(LeveledListRuntime.SectionName) || saved.ContainsKey(EncounterZoneRuntime.SectionName))
                throw new FormatException("leveled list runtime is unavailable");
            return;
        }
        var added = lists.Sections();
        var zones = lists.Zones.Sections();
        transaction.RegisterRollback(_ =>
        {
            lists.Apply(added);
            lists.Zones.Apply(zones);
        });
        transaction.Add(LoadStage.Quests, "leveled list additions", () => lists.Apply(saved));
        transaction.Add(LoadStage.State, "encounter zones", () => lists.Zones.Apply(saved));
    }

    public static void RegisterStoryCooldowns(LoadTransaction transaction, GameSession? session, IReadOnlyDictionary<string, byte[]> saved)
    {
        StoryRadiantTracker.Parse(saved);
        if (session is null) return;
        var before = session.StoryTracker.Sections();
        transaction.RegisterRollback(_ => session.StoryTracker.Apply(before));
        transaction.Add(LoadStage.State, "story cooldowns", () => session.StoryTracker.Apply(saved));
    }

    public static void RegisterRadio(LoadTransaction transaction, GameSession? session, IReadOnlyDictionary<string, byte[]> saved)
    {
        var snapshot = RadioStateSave.Read(saved);
        var radio = session?.Radio ?? RadioBroadcaster.Shared;
        var before = RadioStateSave.Capture(radio);
        transaction.RegisterRollback(_ => RadioStateSave.Restore(before, radio));
        transaction.Add(LoadStage.State, "radio", () => RadioStateSave.Restore(snapshot, radio));
    }

    public static void RegisterSoundSnapshots(LoadTransaction transaction, IReadOnlyDictionary<string, byte[]> saved)
    {
        var pushed = SoundSnapshotSave.Read(saved);
        var stack = SoundSnapshotStack.Shared;
        var before = stack.Active.ToArray();
        transaction.RegisterRollback(_ => stack.Restore(before));
        transaction.Add(LoadStage.State, "sound snapshots", () => stack.Restore(pushed));
    }

    public static void RegisterF4seCoSave(LoadTransaction transaction, GameSession? session, IReadOnlyDictionary<string, byte[]> saved)
    {
        var snapshot = F4seCoSaveSave.Read(saved);
        if (session is null) return;
        var before = session.F4seCoSave;
        var inspected = session.InspectedF4seCoSave;
        transaction.RegisterRollback(_ => session.F4seCoSave = before);
        transaction.RegisterRollback(_ => session.InspectedF4seCoSave = inspected);
        transaction.Add(LoadStage.State, "F4SE co-save", () => ApplyF4seCoSave(session, snapshot));
    }

    private static void ApplyF4seCoSave(GameSession session, F4seCoSaveSnapshot? snapshot)
    {
        var inspected = session.InspectedF4seCoSave;
        session.InspectedF4seCoSave = null;
        if (inspected is { IsLoaded: true }) session.F4seCoSave = inspected;
        else if (snapshot is not null) session.F4seCoSave = snapshot;
        else if (inspected is null) session.F4seCoSave = null;
    }

    public static void RegisterFastTravel(LoadTransaction transaction, GameSession? session, IReadOnlyDictionary<string, byte[]> saved)
    {
        var validated = new OpenCommonwealth.Services.Papyrus.World.FastTravelState(_ => null);
        validated.Apply(saved);
        if (session?.FastTravel is not { } state)
        {
            if (saved.ContainsKey(OpenCommonwealth.Services.Papyrus.World.FastTravelState.SectionName))
                throw new FormatException("fast travel state is present but its runtime is unavailable");
            return;
        }
        var before = state.Sections();
        transaction.RegisterRollback(_ => state.Apply(before));
        transaction.Add(LoadStage.State, "fast travel", () => state.Apply(saved));
    }

    public static string? LoadRefusal(IReadOnlyDictionary<string, byte[]> saved, bool hasSession) =>
        hasSession || !PapyrusSectionNames.Any(saved.ContainsKey) ? null : "it holds quest and Papyrus state and no Papyrus session is running, so loading would drop that state";

    private static readonly string[] PapyrusSectionNames = { QuestStateSave.SectionName, QuestDecodedStartupSave.SectionName, QuestScriptSave.SectionName, PapyrusStateSave.SectionName, PapyrusVmSave.SectionName, PersistentReferencesSave.SectionName, FormListRuntime.SectionName, LeveledListRuntime.SectionName, EncounterZoneRuntime.SectionName, OpenCommonwealth.Services.Papyrus.World.FastTravelState.SectionName, OpenCommonwealth.Services.Papyrus.Natives.ObjectModStack.SectionName, RadioStateSave.SectionName, SoundSnapshotSave.SectionName, F4seCoSaveSave.SectionName, StoryRadiantTracker.SectionName };

    private static void Capture(Dictionary<string, byte[]> sections, string name, Func<IReadOnlyDictionary<string, byte[]>> capture)
    {
        try
        {
            foreach (var (key, payload) in capture()) sections[key] = payload;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            throw new SessionSaveException(name, error);
        }
    }
}

public sealed record SessionRestoreResult(PapyrusStateRestoreReport? Instances, QuestScriptRestoreReport? Scripts, int DroppedQuestStages, ScriptReferenceReport? References = null);

public sealed class SessionRestoreOutcome
{
    public PapyrusStateRestoreReport? Instances { get; internal set; }

    public QuestScriptRestoreReport? Scripts { get; internal set; }

    public int DroppedQuestStages { get; internal set; }

    public ScriptReferenceReport? References { get; internal set; }

    public SessionRestoreResult ToResult() => new(Instances, Scripts, DroppedQuestStages, References);
}

public static class SessionRestore
{
    public const string RollbackFailureKey = "rollback";
    public const string RollbackUnavailableKey = "rollbackUnavailable";
    public const string StageUndoFailureKey = "stageUndo";

    public const string QuestStartUndoFailureKey = "questStartUndo";

    public static string FailureDetail(Exception? error)
    {
        if (error is null) return "";
        var detail = error.Data[RollbackFailureKey] is string failed ? $" (restoring the earlier instance state also failed: {failed})" : "";
        if (error.Data[QuestScriptSave.UndoFailureKey] is string undo) detail += $" (script undo failed: {undo})";
        if (error.Data[RollbackUnavailableKey] is string unavailable) detail += $" (earlier state unavailable: {unavailable})";
        if (error.Data[StageUndoFailureKey] is string stageUndo) detail += $" (restoring the quest stages also failed: {stageUndo})";
        if (error.Data[QuestStartUndoFailureKey] is string questStartUndo) detail += $" (restoring the started quests also failed: {questStartUndo})";
        if (error.Data[LoadTransaction.UndoFailureKey] is string other) detail += $" (undo failed: {other})";
        return detail;
    }

    public static SessionRestoreResult Apply(GameSession session, PapyrusStateSnapshot? instances, QuestScriptSnapshot? scripts, QuestStateSnapshot? stages,
        IReadOnlyList<QuestStartupInput>? decodedStartup = null, PersistentReferencesSnapshot? persistentRefs = null)
    {
        var transaction = new LoadTransaction();
        var outcome = Register(transaction, session, instances, scripts, stages, decodedStartup, persistentRefs);
        transaction.Run().ThrowFirst();
        return outcome.ToResult();
    }

    public static SessionRestoreOutcome Register(LoadTransaction transaction, GameSession session, PapyrusStateSnapshot? instances, QuestScriptSnapshot? scripts, QuestStateSnapshot? stages,
        IReadOnlyList<QuestStartupInput>? decodedStartup = null, PersistentReferencesSnapshot? persistentRefs = null)
    {
        var ctx = CaptureRestoreContext(session, instances, scripts, stages);
        transaction.RegisterRollback(error => UndoRestore(ctx, instances, error));

        if (stages is not null)
            transaction.Add(LoadStage.Quests, "quest stages", () => ApplyQuestStages(ctx, stages, decodedStartup));
        RegisterScriptSteps(transaction, ctx, instances, scripts, stages, persistentRefs);
        return ctx.Outcome;
    }

    private sealed class RestoreContext
    {
        public GameSession Session = null!;
        public SessionRestoreOutcome Outcome = new();
        public PapyrusStateSnapshot? Before;
        public string? Unavailable;
        public QuestStateSnapshot? StagesBefore;
        public IReadOnlyList<QueuedFragment> QueuedBefore = Array.Empty<QueuedFragment>();
        public (IReadOnlyList<QuestStartupInput> Decoded, IReadOnlyList<string> Pending,
            IReadOnlyDictionary<string, IReadOnlyList<QuestStartupFragment>> Fragments) StartupBefore;
        public (QuestStartupInput[] Quests, (string Quest, bool Stage, Action Send)[] Held) DormantBefore;
        public IReadOnlyList<string> ModWakesBefore = Array.Empty<string>();
        public (IReadOnlyDictionary<string, string> Failed, int BlockedQuests) RuntimeBefore;
        public IReadOnlyList<string> PersistentBefore = Array.Empty<string>();
        public IReadOnlyList<PersistentRefPosition> PersistentPositionsBefore = Array.Empty<PersistentRefPosition>();
        public int Stale;
        public HashSet<string> StartedBefore = null!;
        public bool RestoreStarted;
        public List<string> Abandoned = new();
    }

    private static RestoreContext CaptureRestoreContext(GameSession session, PapyrusStateSnapshot? instances, QuestScriptSnapshot? scripts, QuestStateSnapshot? stages)
    {
        string? unavailable = null;
        var before = instances is not null || scripts is not null || stages is not null ? Capture(session.Host, out unavailable) : null;
        var stagesAtStart = session.QuestStages.Capture();
        return new RestoreContext
        {
            Session = session,
            Before = before,
            Unavailable = unavailable,
            StagesBefore = stages is null ? null : stagesAtStart,
            QueuedBefore = stagesAtStart.QueuedOrEmpty,
            StartupBefore = session.CaptureStartupRestoreState(),
            DormantBefore = session.CaptureDormantStartup(),
            ModWakesBefore = session.CaptureModWakes(),
            RuntimeBefore = session.Quests.CaptureRestoreState(),
            PersistentBefore = session.CapturePersistentReferences(),
            PersistentPositionsBefore = session.CapturePersistentPositions(),
            Stale = session.QuestStages.QueuedFragments,
            StartedBefore = session.Quests.Started.ToHashSet(StringComparer.Ordinal),
        };
    }

    private static void RegisterScriptSteps(LoadTransaction transaction, RestoreContext ctx, PapyrusStateSnapshot? instances,
        QuestScriptSnapshot? scripts, QuestStateSnapshot? stages, PersistentReferencesSnapshot? persistentRefs)
    {
        var session = ctx.Session;
        var outcome = ctx.Outcome;
        if (instances is not null)
            transaction.Add(LoadStage.Scripts, "papyrus instances", () =>
            {
                ctx.RestoreStarted = true;
                outcome.Instances = PapyrusStateSave.Restore(instances, session.Host);
                if (outcome.Instances.Refused is { } refused) transaction.Warn(LoadStage.Scripts, "papyrus instances", $"refused, instance state left as started: {refused}");
            }, null, LoadStage.Quests);
        if (scripts is not null)
            transaction.Add(LoadStage.Scripts, "quest scripts", () =>
            {
                ctx.RestoreStarted = true;
                outcome.Scripts = QuestScriptSave.Restore(scripts, session.Quests, session.Host);
            }, null, LoadStage.Quests, LoadStage.Scripts);
        if (instances is not null && session.Host is RadicleScriptHost radicle)
            transaction.Add(LoadStage.Scripts, "script references", () =>
            {
                ctx.RestoreStarted = true;
                var report = radicle.ResolveReferences();
                outcome.References = report;
                foreach (var name in report.Unresolved) transaction.Warn(LoadStage.Scripts, "script references", $"left unresolved: {name}");
            }, null, LoadStage.Quests, LoadStage.Scripts);
        if (stages is null)
            transaction.Add(LoadStage.Scripts, "queued fragments", () => { ctx.RestoreStarted = true; session.QuestStages.DropFirstQueued(ctx.Stale); }, null, LoadStage.Quests, LoadStage.Scripts);
        if (persistentRefs is not null || ctx.PersistentBefore.Count > 0)
            transaction.Add(LoadStage.Scripts, "persistent references", () =>
            {
                ctx.RestoreStarted = true;
                session.RestorePersistentReferences(persistentRefs?.Refs ?? Array.Empty<string>(), persistentRefs?.Positions);
            }, null, LoadStage.Quests, LoadStage.Scripts);
    }

    private static void ApplyQuestStages(RestoreContext ctx, QuestStateSnapshot stages, IReadOnlyList<QuestStartupInput>? decodedStartup)
    {
        var session = ctx.Session;
        ctx.RestoreStarted = true;
        /* Ordering: stage events held from before the load belong to the replaced game; a rollback puts them back. */
        session.DropHeldStageEvents();
        var running = stages.Quests.Where(entry => entry.State is not (null or QuestState.NotStarted or QuestState.Stopped))
            .Select(entry => entry.Quest).ToHashSet(StringComparer.Ordinal);
        var recorded = stages.Quests.Where(entry => entry.State is not null).Select(entry => entry.Quest).ToHashSet(StringComparer.Ordinal);
        var stopFailures = session.StopQuestsAbsentFrom(running, recorded, ctx.Abandoned);
        if (stopFailures.Count > 0) throw new InvalidOperationException($"quests started after the save could not be stopped: {string.Join("; ", stopFailures)}");
        session.DropDecodedStartupOutside(running);
        if (decodedStartup is { Count: > 0 })
            session.RestoreDecodedStartup(decodedStartup.Where(row => running.Contains(row.Quest)));
        ctx.Outcome.DroppedQuestStages = session.QuestStages.Restore(stages);
        session.StartGameQuests(recorded);
        session.StartRecordedQuestInstances(stages);
        session.StartRunningQuests(running.ToArray());
    }

    private static void UndoRestore(RestoreContext ctx, PapyrusStateSnapshot? instances, Exception error)
    {
        if (!ctx.RestoreStarted) return;
        var session = ctx.Session;
        UndoHostAndStages(ctx, instances, error);
        TryUndo(() =>
        {
            var failures = session.UndoQuestStarts(ctx.StartedBefore);
            if (failures.Count > 0) error.Data[QuestStartUndoFailureKey] = string.Join("; ", failures);
        }, error, QuestStartUndoFailureKey);
        TryUndo(() => session.Quests.RestoreRestoreState(ctx.RuntimeBefore), error, QuestStartUndoFailureKey);
        TryUndo(() => session.RestoreStartupRestoreState(ctx.StartupBefore), error, QuestStartUndoFailureKey);
        TryUndo(() => session.RestoreDormantStartup(ctx.DormantBefore, ctx.ModWakesBefore), error, QuestStartUndoFailureKey);
        TryUndo(() => session.RestorePersistentReferences(ctx.PersistentBefore, ctx.PersistentPositionsBefore), error, QuestStartUndoFailureKey);
        if (ctx.Abandoned.Count > 0)
            TryUndo(() => RestartAbandonedQuests(ctx, error), error, QuestStartUndoFailureKey);
    }

    private static void UndoHostAndStages(RestoreContext ctx, PapyrusStateSnapshot? instances, Exception error)
    {
        var session = ctx.Session;
        if (ctx.Before is null && ctx.Unavailable is not null) error.Data[RollbackUnavailableKey] = ctx.Unavailable;
        if (ctx.Before is null && instances is not null) (session.Host as RadicleScriptHost)?.DropRetainedState();
        if (ctx.Before is not null)
            TryUndo(() =>
            {
                var put = PapyrusStateSave.Restore(ctx.Before, session.Host);
                if (put.Refused is not null) error.Data[RollbackFailureKey] = put.Refused;
            }, error, RollbackFailureKey);
        if (ctx.StagesBefore is not null)
            TryUndo(() => session.QuestStages.Restore(ctx.StagesBefore), error, StageUndoFailureKey);
        else
            session.QuestStages.RestoreQueuedFragments(ctx.QueuedBefore);
    }

    private static void RestartAbandonedQuests(RestoreContext ctx, Exception error)
    {
        var session = ctx.Session;
        session.StartRunningQuests(ctx.Abandoned.ToArray(), restoreAttachments: true);
        var missing = ctx.Abandoned.Where(quest => !session.Quests.Started.Contains(quest)).ToArray();
        if (missing.Length > 0) error.Data[QuestStartUndoFailureKey] = $"quests stopped during the load could not be restarted: {string.Join(", ", missing)}";
    }

    private static void TryUndo(Action step, Exception error, string key)
    {
        try { step(); }
        catch (Exception failure) { error.Data[key] = failure.Message; }
    }

    private static PapyrusStateSnapshot? Capture(IScriptHost host, out string? unavailable)
    {
        unavailable = null;
        if (host is not RadicleScriptHost radicle) return null;
        try
        {
            var capture = radicle.CaptureState();
            return new PapyrusStateSnapshot(capture.Blob, capture.Digest, capture.Engine);
        }
        catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException)
        {
            unavailable = $"the earlier instance state could not be captured: {error.Message}";
            return null;
        }
    }
}
