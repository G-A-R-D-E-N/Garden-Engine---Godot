using System.Threading.Tasks;
using System;
using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services;
using Radicle.Interop;
using EffectOutcome = OpenCommonwealth.Services.Dialogue.EffectOutcome;

namespace OpenCommonwealth;

public static class NpcDialogue
{
    private static readonly LoadSession.EnvStamp EnvStamp = new();
    private static readonly IndexLoader<RadicleDialogueRecords> Index = new();
    private static object? _questSessionToken;
    private static IQuestState? _previousLiveQuests;
    private static int _ticket;

    private sealed class BinderAliases(IQuestState? runningQuests, Func<IQuestState?>? liveQuests = null) : IAliasState
    {
        public void Prime() => NpcDialoguePort.Current.PrimeAliases();

        public bool? IsAliasRef(FormKey quest, int alias, FormKey reference, FormKey? baseForm) =>
            alias < 0 ? null : NpcDialoguePort.Current.CheckAliasRef(NpcDialoguePort.Current.FormatFormKey(quest), (uint)alias,
                NpcDialoguePort.Current.FormatFormKey(reference), baseForm is { } b ? NpcDialoguePort.Current.FormatFormKey(b) : null,
                QuestRunning);

        private bool QuestRunning(string quest)
        {
            var quests = runningQuests ?? liveQuests?.Invoke();
            return quests is not null && GameLoader.TryParseKey(quest, out var key)
                && quests.StateOf(key) == OpenCommonwealth.Services.Papyrus.Quest.QuestState.Running;
        }
    }

    public static DialogueSession? Active { get; private set; }

    private static Node3D? s_activeFor;

    public static string? ActiveRefKey =>
        Active is { State: not DialogueState.Ended } && s_activeFor is { } node && GodotObject.IsInstanceValid(node)
            ? node.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString() : null;

    public static void EndFor(Node puppet)
    {
        if (Active is not { State: not DialogueState.Ended } open || !ReferenceEquals(s_activeFor, puppet)) return;
        try { open.Abort(); }
        catch (Exception abort) when (abort is not OutOfMemoryException)
        {
            GD.PrintErr($"[Dialogue] aborting the dialogue on death threw ({abort.GetType().Name}: {abort.Message}).");
        }
        if (ReferenceEquals(Active, open)) Active = null;
        s_activeFor = null;
    }

    public static void AbandonActive()
    {
        if (Active is not { State: not DialogueState.Ended } open)
        {
            Active = null;
            s_activeFor = null;
            return;
        }
        try { open.Abort(); }
        catch (Exception abort) when (abort is not OutOfMemoryException)
        {
            GD.PrintErr($"[Dialogue] aborting the open dialogue on overlay clear threw ({abort.GetType().Name}: {abort.Message}).");
        }
        if (ReferenceEquals(Active, open)) Active = null;
        s_activeFor = null;
    }

    public static string? CapsItemId { get; set; } = NpcDialoguePort.Current.DefaultCapsItemId;

    public static IVendorChests VendorChests { get; set; } = NpcDialoguePort.Current.CreateEmptyVendorChests();

    public static bool IsNpc(Node3D reference) =>
        reference.HasMeta(NpcPuppetMeta.RefKeyMeta) && reference.HasMeta(NpcPuppetMeta.BaseKeyMeta) &&
        CanEngage(reference);

    public static bool CanEngage(Node3D reference) => NpcInteraction.CanEngage(NpcSnapshots.Read(reference));

    public static bool CanLoot(bool alive, bool enabled) => !alive && enabled;

    public static bool CanLoot(Node3D reference) =>
        reference.IsInGroup("actors") && reference.HasMeta(NpcPuppetMeta.RefKeyMeta) && reference.HasMeta(NpcPuppetMeta.BaseKeyMeta) &&
        CanLoot(NpcPuppetMeta.IsAlive(reference), NpcPuppetMeta.IsEnabled(reference));

    // Requires: GameLoader.EnvLifetime read lock for the lookup; taken here unless the caller already holds it. A reload or failed read keeps the fixed caps id.
    private static string ResolveCaps(RecordSource sources) => NpcDialoguePort.Current.ResolveCapsItemId(sources);

    public static void Warm(RecordSource sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var env = sources.Environment;
        bool envChanged = EnvStamp.Changed(env);
        if (envChanged)
        {
            Index.Reset();
            _questSessionToken = null;
            _previousLiveQuests = null;
        }
        if (envChanged || NpcDialoguePort.Current.IsEmptyVendorChests(VendorChests))
        {
            VendorChests = NpcDialoguePort.Current.CreateVendorChests(sources);
            CapsItemId = ResolveCaps(sources);
        }
        if (Index.Current is null)
            GD.Print("[Dialogue] indexing topics.");
        Index.Start(() =>
        {
            EngineLiveState.Readiness.Pending(Subsystem.Dialogue);
            var lockHere = !GameLoader.EnvLifetime.IsReadLockHeld && !GameLoader.EnvLifetime.IsWriteLockHeld;
            if (lockHere) GameLoader.EnvLifetime.EnterReadLock();
            try
            {
                var records = new RadicleDialogueRecords(sources, () => NpcDialoguePort.Current.CurrentClockHour());
                records.BuildIndex();
                EngineLiveState.Readiness.Ready(Subsystem.Dialogue);
                return records;
            }
            catch (Exception error)
            {
                EngineLiveState.Readiness.Fail(Subsystem.Dialogue, error);
                throw;
            }
            finally { if (lockHere) GameLoader.EnvLifetime.ExitReadLock(); }
        }, (failure, attempt, retry) =>
            GD.PrintErr($"[Dialogue] topic index failed ({failure}); attempt {attempt} of {IndexLoader<RadicleDialogueRecords>.MaxAttempts}, {(retry ? "the next dialogue start retries it" : "giving up for this load")}."));
        NpcDialoguePort.Current.WarmAliasesAsync();
    }

    public static bool TryStart(Node3D reference, Action onEnded, Func<bool> stillActive, Action? onStarted = null)
    {
        var hasUi = NpcDialoguePort.Current.HasUi;
        if (!IsNpc(reference) || !GameLoader.HasLoadOrder || !hasUi)
        {
            GD.Print($"[Dialogue] start refused for {reference.Name}: isNpc={IsNpc(reference)} hasLoadOrder={GameLoader.HasLoadOrder} gameUi={(hasUi ? "present" : "absent")}");
            return false;
        }
        if (!TryReserveStart(reference))
            return false;
        SettlerCommands.End();
        RadicleEnvironment env;
        try { env = GameLoader.Records.Environment; }
        catch (InvalidOperationException e) when (e is not RadicleException)
        {
            GD.Print($"[Dialogue] start refused for {reference.Name}: environment unavailable ({e.Message})");
            return false;
        }
        string key = reference.GetMeta(NpcPuppetMeta.ResolvedMeta, reference.GetMeta(NpcPuppetMeta.BaseKeyMeta, "")).AsString();
        if (!GameLoader.TryParseKey(key, out var npc))
        {
            GD.Print($"[Dialogue] start refused for {reference.Name}: npc key '{key}' does not parse");
            return false;
        }
        int ticket = ++_ticket;
        Task? indexing;
        try
        {
            Warm(GameLoader.Records);
            indexing = Index.Current;
            if (indexing is null)
            {
                Warm(GameLoader.Records);
                indexing = Index.Current;
            }
        }
        catch (Exception error)
        {
            GD.PushWarning($"[Dialogue] record warm refused: {error.Message}");
            return false;
        }
        if (indexing is null)
        {
            GD.Print($"[Dialogue] start refused for {reference.Name}: the topic index is being retried ({Index.Failure}).");
            return false;
        }
        if (!indexing.IsCompleted)
        {
            indexing.ContinueWith(_ => Callable.From(() =>
            {
                if (ticket != _ticket || !stillActive() || !LoadSession.IsCurrent(env))
                    return;
                if (!GodotObject.IsInstanceValid(reference) || !OpenAsync(reference, npc, onStarted, onEnded, env, ticket, stillActive))
                    onEnded();
            }).CallDeferred());
            return true;
        }
        if (!LoadSession.IsCurrent(env) || !OpenAsync(reference, npc, onStarted, onEnded, env, ticket, stillActive))
            Callable.From(() => { if (ticket == _ticket && stillActive()) onEnded(); }).CallDeferred();
        return true;
    }

    private static bool TryReserveStart(Node3D reference)
    {
        var open = Active is { State: not DialogueState.Ended } live ? live : null;
        switch (NpcDialoguePort.Current.PlanDialogueStart(open is not null, s_activeFor is Node3D activeFor && CanOpen(activeFor), CanOpen(reference)))
        {
            case DialogueStartPlan.RefuseBusy:
                GD.Print($"[Dialogue] start refused for {reference.Name}: a dialogue is already open.");
                return false;
            case DialogueStartPlan.RefuseTarget:
                GD.Print($"[Dialogue] start refused for {reference.Name}: the actor is dead, disabled or no longer in the tree.");
                return false;
            case DialogueStartPlan.AbortStaleThenStart:
                try { open!.Abort(); }
                catch (Exception abort) when (abort is not OutOfMemoryException)
                {
                    GD.PrintErr($"[Dialogue] aborting the stale open dialogue threw ({abort.GetType().Name}: {abort.Message}).");
                }
                if (ReferenceEquals(Active, open)) Active = null;
                s_activeFor = null;
                break;
        }
        return true;
    }

    private sealed record BuildCapture(RadicleDialogueRecords Records, IDialogueEffects? StageEffects, string RefKey, string BaseKey, bool OffersCommand, ISceneStarter? Starter, IQuestState? BuildQuests, IAliasState? BuildAliases);

    private static BuildCapture? CaptureForBuild(Node3D reference, FormKey npc)
    {
        if (Index.Value is not { } records)
        {
            GD.Print($"[Dialogue] {npc}: no applicable dialogue (the topic index is unavailable{(Index.Failure is null ? ", still building" : ", it failed: " + Index.Failure)}).");
            return null;
        }
        var context = NpcDialoguePort.Current.CaptureContext(reference);
        var sessionToken = context?.SessionToken;
        if (!ReferenceEquals(sessionToken, _questSessionToken))
        {
            if (context?.LiveQuests is { } liveQuests) records.Quests = liveQuests;
            else if (_previousLiveQuests is { } previous) records.Store.ClearQuestsIf(previous);
            _previousLiveQuests = context?.LiveQuests;
            records.Aliases = new BinderAliases(null, () => NpcDialoguePort.Current.CaptureContext(reference)?.LiveQuests);
            _questSessionToken = sessionToken;
        }
        var refKey = reference.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString();
        var baseKey = NpcSnapshots.BaseKeyOf(reference);
        GD.Print($"[Dialogue] open ref={refKey} base={baseKey} papyrusSession={(sessionToken is null ? "unavailable" : "ready")} indexUnevaluableSoFar={Skipped(records)}");
        IQuestState? buildQuests = context?.CaptureFrozenQuests() ?? records.Quests;
        var buildAliases = new BinderAliases(buildQuests, () => NpcDialoguePort.Current.CaptureContext(reference)?.LiveQuests);
        var offersCommand = SettlerCommands.CanCommand(reference);
        var starter = SceneStarter ?? context?.SceneStarter();
        var stageEffects = context?.StageEffects(refKey);
        return new BuildCapture(records, stageEffects, refKey, baseKey, offersCommand, starter, buildQuests, buildAliases);
    }

    private static DialogueConversation? FinishBuild(BuildCapture cap, FormKey npc, RadicleEnvironment env)
    {
        using var pinned = DialogueBuildScope.Pin(cap.BuildQuests, cap.BuildAliases);
        if (!LoadSession.TryRead(env, () =>
        {
            cap.BuildAliases?.Prime();
            return new DialogueConversation(npc, cap.Records, VendorChests.ChestKey(cap.RefKey, cap.BaseKey) != null, cap.OffersCommand,
                cap.StageEffects, cap.Starter, GameLoader.TryParseKey(cap.RefKey, out var reference0) ? reference0 : null);
        }, out var conversation))
        {
            GD.Print($"[Dialogue] {npc}: not opened, the game environment was replaced while the conversation was built.");
            return null;
        }
        if (conversation.First.Line.Length == 0 && conversation.First.Choices.Count == 0)
        {
            GD.Print($"[Dialogue] {npc}: no applicable dialogue ({Skipped(cap.Records)}).");
            return null;
        }
        conversation.EffectReported += ReportEffect;
        return conversation;
    }

    public static DialogueConversation? BuildConversation(Node3D reference, FormKey npc, RadicleEnvironment env)
    {
        if (CaptureForBuild(reference, npc) is not { } cap) return null;
        var conversation = FinishBuild(cap, npc, env);
        return conversation is not null && GodotObject.IsInstanceValid(reference) ? conversation : null;
    }

    private static void ReportEffect(FormKey info, EffectOutcome outcome)
    {
        if (outcome.Status != EffectStatus.Applied)
            GD.PushWarning($"[Dialogue] effect of {info} was {outcome.Status}: {outcome.Effect} ({outcome.Detail})");
        else if (DialogueConversation.Trace is not null)
            GD.Print($"[Dialogue] effect of {info} applied: {outcome.Effect} ({outcome.Detail})");
    }

    public static ISceneStarter? SceneStarter { get; set; }

    public static bool IndexReady => Index.Value is not null;

    public static void WarmForProbe() => Warm(GameLoader.Records);

    private static bool CanOpen(Node3D reference) =>
        GodotObject.IsInstanceValid(reference) && !reference.IsQueuedForDeletion() && reference.IsInsideTree()
        && NpcPuppetMeta.IsAlive(reference) && NpcPuppetMeta.IsEnabled(reference)
        && ActorCombat.Of(reference)?.State.IsDead != true;

    private static bool OpenAsync(Node3D reference, FormKey npc, Action? onStarted, Action onEnded, RadicleEnvironment env, int ticket, Func<bool> stillActive)
    {
        if (!CanOpen(reference))
        {
            GD.Print($"[Dialogue] {npc}: not opened, the actor is dead, disabled or no longer in the tree.");
            return false;
        }
        if (CaptureForBuild(reference, npc) is not { } cap) return false;
        Task.Run(() =>
        {
            DialogueConversation? conversation = null;
            VoiceClip? preloaded = null;
            try
            {
                conversation = FinishBuild(cap, npc, env);
                if (conversation is not null)
                    preloaded = NpcVoice.PreloadVoice(conversation.First);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                GD.PrintErr($"[Dialogue] {npc}: async build failed ({ex.GetType().Name}: {ex.Message}).");
            }
            Callable.From(() =>
            {
                if (ticket != _ticket || !stillActive() || !LoadSession.IsCurrent(env))
                    return;
                if (conversation is null || !TryReserveStart(reference) || !OpenWithConversation(reference, npc, conversation, onStarted, onEnded, preloaded, true))
                    onEnded();
            }).CallDeferred();
        });
        return true;
    }

    private static bool OpenWithConversation(Node3D reference, FormKey npc, DialogueConversation conversation, Action? onStarted, Action onEnded, VoiceClip? preloaded = null, bool voicePreloaded = false)
    {
        DialogueSession? dialogue = null;
        bool ended = false;
        try
        {
            var refKey = reference.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString();
            var baseKey = NpcSnapshots.BaseKeyOf(reference);
            var voice = NpcVoice.For(reference);
            voice.Reset();
            var first = voicePreloaded ? voice.AttachPrepared(conversation.First, preloaded) : voice.Prepare(conversation.First);
            if (conversation.IsBarkOnly)
            {
                GD.Print($"[Dialogue] {npc}: bark-only greeting for '{first.SpeakerName}', playing without wheel or camera lock.");
                voice.Play(first);
                if (first.Line.Length > 0)
                    NpcDialoguePort.Current.PostSubtitle(first.Line, first.SpeakerName, first.SpeakingMs / 1000.0);
                conversation.NodeStarted(first.Id);
                conversation.NodeFinished(first.Id);
                conversation.Close();
                ended = true;
                onEnded();
                return true;
            }
            dialogue = new DialogueSession(first, stillValid: () => CanOpen(reference));
            dialogue.NodeStarted += voice.Play;
            dialogue.NodeStarted += node => conversation.NodeStarted(node.Id);
            dialogue.NodeFinished += node => conversation.NodeFinished(node.Id);
            dialogue.SkipRequested += voice.Stop;
            dialogue.Closing += voice.Stop;
            Godot.Vector3? faced = null;
            dialogue.Ended += _ =>
            {
                voice.Reset();
                conversation.Close();
                if (ReferenceEquals(Active, dialogue)) Active = null;
                if (ReferenceEquals(s_activeFor, reference)) s_activeFor = null;
                try { NpcDialogueFacing.End(reference, faced); }
                catch (Exception error) when (error is not OutOfMemoryException) { GD.PushWarning($"[Dialogue] {npc}: restoring the NPC heading failed ({error.GetType().Name}: {error.Message})."); }
            };
            Active = dialogue;
            s_activeFor = reference;
            dialogue.ChoiceSelected += (id, slot) =>
            {
                GD.Print($"[Dialogue] choice node={id} slot={slot}");
                if (conversation.Next(id, slot) is { } next) dialogue.Advance(voice.Prepare(next));
                else if (dialogue.State == DialogueState.Waiting) dialogue.Finish();
            };
            if (!NpcDialoguePort.Current.OpenDialogue(dialogue, outcome => { try { RouteTrade(outcome, refKey, baseKey); RouteCommand(outcome, reference); } finally { ended = true; onEnded(); } }))
            {
                voice.Reset();
                conversation.Close();
                if (ReferenceEquals(Active, dialogue)) Active = null;
                if (ReferenceEquals(s_activeFor, reference)) s_activeFor = null;
                return false;
            }
            if (!ended) onStarted?.Invoke();
            faced = NpcDialogueFacing.Begin(reference);
            voice.Play(first);
            conversation.NodeStarted(first.Id);
            if (dialogue.InitialNodeFinished) conversation.NodeFinished(first.Id);
            return true;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[Dialogue] {npc}: opening failed ({ex.GetType().Name}: {ex.Message}).");
            if (dialogue is not null)
            {
                try { dialogue.Abort(); }
                catch (Exception abort) { GD.PrintErr($"[Dialogue] {npc}: aborting the failed dialogue threw ({abort.GetType().Name}: {abort.Message})."); }
                if (ReferenceEquals(Active, dialogue))
                    Active = null;
                if (ReferenceEquals(s_activeFor, reference)) s_activeFor = null;
            }
            return ended;
        }
    }

    private static void RouteTrade(DialogueOutcome outcome, string refKey, string baseKey)
    {
        var decision = NpcDialoguePort.Current.DecideTrade(outcome, VendorChests, refKey, baseKey);
        if (decision.MissingVendorChest)
            GD.Print($"[Dialogue] {refKey}: trade requested but no vendor chest is known; barter not opened.");
        else if (decision.ShouldOpenBarter)
        {
            if (!NpcDialoguePort.Current.OpenBarter(refKey, baseKey, decision.ChestKey!, CapsItemId))
                GD.PushWarning($"[Dialogue] {refKey}: vendor chest {decision.ChestKey} found but the barter menu could not open (caps item id unset or UI unavailable).");
        }
    }

    private static void RouteCommand(DialogueOutcome outcome, Node3D reference)
    {
        if (outcome == DialogueOutcome.Command && GodotObject.IsInstanceValid(reference)) SettlerCommands.Start(reference);
    }

    private static string Skipped(RadicleDialogueRecords records) => records.UnevaluableSummary();
}
