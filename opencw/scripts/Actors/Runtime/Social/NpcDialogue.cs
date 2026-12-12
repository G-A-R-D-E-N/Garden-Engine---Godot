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
using FormKey = Radicle.Interop.FormKey;
using EffectOutcome = OpenCommonwealth.Services.Dialogue.EffectOutcome;

namespace OpenCommonwealth;

public static class NpcDialogue
{
    private static readonly LoadSession.EnvStamp EnvStamp = new();
    private static readonly IndexLoader<RadicleDialogueRecords> TopicIndex = new();
    private static int _ticket;
    private static readonly BarkScheduler Barks = new();
    private static double _barkClock;

    public static BarkScheduler BarkScheduler => Barks;

    private static int _cachedIndexVersion;
    private static DialogCameraSettingsCache? _cachedSettings;

    private sealed class DialogCameraSettingsCache(DialogueCameraSettings settings)
    {
        public DialogueCameraSettings Settings { get; } = settings;
    }

    public static DialogueCameraSettings CameraSettings => LoadCameraSettingsCached();

    private static DialogueCameraSettings LoadCameraSettingsCached()
    {
        var records = TopicIndex.Value;
        if (records is null) return DialogueCameraSettings.Default;
        var version = records.SettingsVersion;
        var cache = _cachedSettings;
        if (cache is not null && _cachedIndexVersion == version) return cache.Settings;
        var settings = records.CameraSettings;
        _cachedIndexVersion = version;
        _cachedSettings = new DialogCameraSettingsCache(settings);
        return settings;
    }

    private static DialogueCameraSettings CameraSettingsForCut() => LoadCameraSettingsCached();

    public static DialogueSession? Active { get; private set; }

    private static Node3D? s_activeFor;

    private static string ReadStringMeta(Node node, StringName key)
    {
        using var meta = node.GetMeta(key, "");
        return meta.AsString();
    }

    public static string? ActiveRefKey =>
        Active is { State: not DialogueState.Ended } && s_activeFor is { } node && GodotObject.IsInstanceValid(node)
            ? ReadStringMeta(node, NpcPuppetMeta.RefKeyMeta) : null;

    public static void EndFor(Node puppet)
    {
        if (Active is not { State: not DialogueState.Ended } open || !ReferenceEquals(s_activeFor, puppet)) return;
        NpcDialogueRouting.TryAbort(open, "the dialogue on death");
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
        NpcDialogueRouting.TryAbort(open, "the open dialogue on overlay clear");
        if (ReferenceEquals(Active, open)) Active = null;
        s_activeFor = null;
    }

    public static string? CapsItemId { get; set; } = NpcDialoguePort.Current.DefaultCapsItemId;

    public static IVendorChests VendorChests { get; set; } = NpcDialoguePort.Current.CreateEmptyVendorChests();

    public static bool IsNpc(Node3D reference) =>
        GodotObject.IsInstanceValid(reference) && reference.HasMeta(NpcPuppetMeta.RefKeyMeta) && reference.HasMeta(NpcPuppetMeta.BaseKeyMeta) &&
        CanEngage(reference);

    public static bool CanEngage(Node3D reference) => NpcInteraction.CanEngage(NpcSnapshots.Read(reference));

    public static bool CanLoot(bool alive, bool enabled) => !alive && enabled;

    public static bool CanLoot(Node3D reference) =>
        GodotObject.IsInstanceValid(reference) && reference.IsInGroup("actors") && reference.HasMeta(NpcPuppetMeta.RefKeyMeta) && reference.HasMeta(NpcPuppetMeta.BaseKeyMeta) &&
        CanLoot(NpcPuppetMeta.IsAlive(reference), NpcPuppetMeta.IsEnabled(reference));

    private static string ResolveCaps(RecordSource sources) => NpcDialoguePort.Current.ResolveCapsItemId(sources);

    public static void Warm(RecordSource sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        bool envChanged = EnvStamp.Changed(sources);
        if (envChanged)
        {
            TopicIndex.Reset();
            NpcDialogueBuild.ResetSession();
        }
        if (envChanged || NpcDialoguePort.Current.IsEmptyVendorChests(VendorChests))
        {
            VendorChests = NpcDialoguePort.Current.CreateVendorChests(sources);
            CapsItemId = ResolveCaps(sources);
        }
        if (TopicIndex.Current is null)
            GD.Print("[Dialogue] indexing topics.");
        TopicIndex.Start(() =>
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

    public static bool TryBark(Node3D reference, BarkKind kind = BarkKind.Greeting) =>
        TryStart(reference, () => { }, () => GodotObject.IsInstanceValid(reference), barkOnly: true, barkKind: kind);

    public static bool TryBark(Node3D reference, BarkKind kind, double nowSeconds)
    {
        if (!GodotObject.IsInstanceValid(reference)) return false;
        var refKey = ReadRefKey(reference);
        if (string.IsNullOrEmpty(refKey)) return false;
        Barks.UseSettings(CameraSettings);
        if (!Barks.TryTake(refKey, kind, nowSeconds)) return false;
        if (!TryBark(reference, kind))
        {
            Barks.Cancel(refKey, kind);
            return false;
        }
        return true;
    }

    private static string ReadRefKey(Node3D reference)
    {
        using var meta = reference.GetMeta(NpcPuppetMeta.RefKeyMeta, "");
        return meta.AsString();
    }

    public static void TickBarks(double deltaSeconds)
    {
        if (double.IsFinite(deltaSeconds) && deltaSeconds > 0)
            _barkClock += deltaSeconds;
    }

    public static double BarkClockSeconds => _barkClock;

    public static bool TryStart(Node3D reference, Action onEnded, Func<bool> stillActive, Action? onStarted = null, bool barkOnly = false, BarkKind? barkKind = null)
    {
        if (!ValidateStartTarget(reference) || !TryReserveStart(reference))
            return false;
        if (!barkOnly) SettlerCommands.End();
        if (!TryResolveStartTarget(reference, out var sources, out var npc))
            return false;
        int ticket = barkOnly ? _ticket : ++_ticket;
        if (TryStartIndexing(reference) is not { } indexing)
            return false;
        var request = new DialogueOpenRequest
        {
            Reference = reference,
            Npc = npc,
            OnStarted = onStarted,
            OnEnded = onEnded,
            Sources = sources,
            Ticket = ticket,
            StillActive = stillActive,
            BarkOnly = barkOnly,
            BarkKind = barkKind,
        };
        if (!indexing.IsCompleted)
        {
            indexing.ContinueWith(_ => Callable.From(() =>
            {
                if (ticket != _ticket || !stillActive() || !LoadSession.IsCurrent(sources))
                    return;
                if (!GodotObject.IsInstanceValid(reference) || !OpenAsync(request))
                    onEnded();
            }).CallDeferred());
            return true;
        }
        if (!LoadSession.IsCurrent(sources) || !OpenAsync(request))
            Callable.From(() => { if (ticket == _ticket && stillActive()) onEnded(); }).CallDeferred();
        return true;
    }

    private static bool ValidateStartTarget(Node3D reference)
    {
        if (!GodotObject.IsInstanceValid(reference))
        {
            GD.PushWarning("[Dialogue] start refused: actor reference is no longer valid.");
            return false;
        }
        var hasUi = NpcDialoguePort.Current.HasUi;
        if (!IsNpc(reference) || !GameLoader.HasLoadOrder || !hasUi)
        {
            GD.Print($"[Dialogue] start refused for {reference.Name}: isNpc={IsNpc(reference)} hasLoadOrder={GameLoader.HasLoadOrder} gameUi={(hasUi ? "present" : "absent")}");
            return false;
        }
        return true;
    }

    private static bool TryResolveStartTarget(Node3D reference, out RecordSource sources, out FormKey npc)
    {
        sources = null!;
        npc = default;
        try { sources = LoadSession.Records; }
        catch (InvalidOperationException e) when (e is not Radicle.Interop.RadicleException)
        {
            GD.Print($"[Dialogue] start refused for {reference.Name}: environment unavailable ({e.Message})");
            return false;
        }
        string key = reference.HasMeta(NpcPuppetMeta.ResolvedMeta)
            ? ReadStringMeta(reference, NpcPuppetMeta.ResolvedMeta)
            : ReadStringMeta(reference, NpcPuppetMeta.BaseKeyMeta);
        if (!GameLoader.TryParseKey(key, out npc))
        {
            GD.Print($"[Dialogue] start refused for {reference.Name}: npc key '{key}' does not parse");
            return false;
        }
        return true;
    }

    private static Task? TryStartIndexing(Node3D reference)
    {
        Task? indexing;
        try
        {
            Warm(GameLoader.Records);
            indexing = TopicIndex.Current;
            if (indexing is null)
            {
                Warm(GameLoader.Records);
                indexing = TopicIndex.Current;
            }
        }
        catch (Exception error)
        {
            GD.PushWarning($"[Dialogue] record warm refused: {error.Message}");
            return null;
        }
        if (indexing is null)
            GD.Print($"[Dialogue] start refused for {reference.Name}: the topic index is being retried ({TopicIndex.Failure}).");
        return indexing;
    }

    private static bool TryReserveStart(Node3D reference)
    {
        if (!GodotObject.IsInstanceValid(reference))
            return false;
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
                NpcDialogueRouting.TryAbort(open!, "the stale open dialogue");
                if (ReferenceEquals(Active, open)) Active = null;
                s_activeFor = null;
                break;
        }
        return true;
    }

    public static DialogueConversation? BuildConversation(Node3D reference, FormKey npc, RecordSource sources)
    {
        if (NpcDialogueBuild.Capture(TopicIndex, reference, npc, SceneStarter, sources) is not { } cap) return null;
        var conversation = NpcDialogueBuild.Finish(cap, npc, sources, VendorChests);
        return conversation is not null && GodotObject.IsInstanceValid(reference) ? conversation : null;
    }

    public static ISceneStarter? SceneStarter { get; set; }

    public static bool IndexReady => TopicIndex.Value is not null;

    public static void WarmForProbe() => Warm(GameLoader.Records);

    private static bool CanOpen(Node3D reference) =>
        GodotObject.IsInstanceValid(reference) && !reference.IsQueuedForDeletion() && reference.IsInsideTree()
        && NpcPuppetMeta.IsAlive(reference) && NpcPuppetMeta.IsEnabled(reference)
        && ActorCombat.Of(reference)?.State.IsDead != true;

    private readonly record struct DialogueOpenRequest
    {
        public required Node3D Reference { get; init; }
        public required FormKey Npc { get; init; }
        public Action? OnStarted { get; init; }
        public required Action OnEnded { get; init; }
        public required RecordSource Sources { get; init; }
        public required int Ticket { get; init; }
        public required Func<bool> StillActive { get; init; }
        public bool BarkOnly { get; init; }
        public BarkKind? BarkKind { get; init; }
    }

    private static bool OpenAsync(in DialogueOpenRequest request)
    {
        var req = request;
        if (!CanOpen(req.Reference))
        {
            GD.Print($"[Dialogue] {req.Npc}: not opened, the actor is dead, disabled or no longer in the tree.");
            return false;
        }
        if (NpcDialogueBuild.Capture(TopicIndex, req.Reference, req.Npc, SceneStarter, req.Sources) is not { } cap) return false;
        Task.Run(() =>
        {
            DialogueConversation? conversation = null;
            VoiceClip? preloaded = null;
            try
            {
                conversation = NpcDialogueBuild.Finish(cap, req.Npc, req.Sources, VendorChests, req.BarkOnly, req.BarkKind);
                if (conversation is not null)
                    preloaded = NpcVoice.PreloadVoice(conversation.First);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                GD.PrintErr($"[Dialogue] {req.Npc}: async build failed ({ex.GetType().Name}: {ex.Message}).");
            }
            Callable.From(() =>
            {
                if (req.Ticket != _ticket || !req.StillActive() || !LoadSession.IsCurrent(req.Sources))
                    return;
                var needsWheel = req.BarkOnly && conversation is { IsBarkOnly: false };
                if (needsWheel)
                    GD.Print($"[Dialogue] {req.Npc}: stub, the force greet line needs the dialogue wheel; not opened by a package.");
                if (conversation is null || needsWheel || !GodotObject.IsInstanceValid(req.Reference) || !TryReserveStart(req.Reference) || !OpenWithConversation(req.Reference, req.Npc, conversation, req.OnStarted, req.OnEnded, preloaded, true))
                    req.OnEnded();
            }).CallDeferred();
        });
        return true;
    }

    private static bool OpenWithConversation(Node3D reference, FormKey npc, DialogueConversation conversation, Action? onStarted, Action onEnded, VoiceClip? preloaded = null, bool voicePreloaded = false)
    {
        if (!GodotObject.IsInstanceValid(reference))
            return false;
        DialogueSession? dialogue = null;
        bool ended = false;
        try
        {
            var refKey = ReadStringMeta(reference, NpcPuppetMeta.RefKeyMeta);
            var baseKey = NpcSnapshots.BaseKeyOf(reference);
            var voice = NpcVoice.For(reference);
            voice.Reset();
            var first = voicePreloaded ? voice.AttachPrepared(conversation.First, preloaded) : voice.Prepare(conversation.First);
            if (conversation.IsBarkOnly)
            {
                PlayBarkGreeting(npc, conversation, voice, first);
                ended = true;
                onEnded();
                return true;
            }
            dialogue = new DialogueSession(first, stillValid: () => CanOpen(reference), walkedBeyond: () => WalkedBeyond(reference, TopicIndex.Value));
            Godot.Vector3? faced = null;
            WireSessionCallbacks(dialogue, conversation, reference, npc, voice, () => faced);
            CutCameraToSpeaker(first, reference);
            Active = dialogue;
            s_activeFor = reference;
            if (!NpcDialoguePort.Current.OpenDialogue(dialogue, outcome => { try { NpcDialogueRouting.RouteTrade(outcome, refKey, baseKey, VendorChests, CapsItemId); NpcDialogueRouting.RouteCommand(outcome, reference); } finally { ended = true; onEnded(); } }))
            {
                voice.Reset();
                conversation.Close();
                ClearActiveSession(dialogue, reference);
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
            AbortFailedSession(dialogue, reference, npc);
            return ended;
        }
    }

    private static void PlayBarkGreeting(FormKey npc, DialogueConversation conversation, NpcVoice voice, DialogueNode first)
    {
        GD.Print($"[Dialogue] {npc}: bark-only greeting for '{first.SpeakerName}', playing without wheel or camera lock.");
        voice.Play(first);
        if (first.Line.Length > 0)
            NpcDialoguePort.Current.PostSubtitle(first.Line, first.SpeakerName, first.SpeakingMs / 1000.0);
        conversation.NodeStarted(first.Id);
        conversation.NodeFinished(first.Id);
        conversation.Close();
    }

    private static void WireSessionCallbacks(
        DialogueSession dialogue,
        DialogueConversation conversation,
        Node3D reference,
        FormKey npc,
        NpcVoice voice,
        Func<Godot.Vector3?> readFaced)
    {
        dialogue.NodeStarted += voice.Play;
        dialogue.NodeStarted += node => CutCameraToSpeaker(node, reference);
        dialogue.NodeStarted += node => conversation.NodeStarted(node.Id);
        dialogue.NodeFinished += node => conversation.NodeFinished(node.Id);
        dialogue.SkipRequested += voice.Stop;
        dialogue.Closing += voice.Stop;
        dialogue.Ended += _ =>
        {
            voice.Reset();
            conversation.Close();
            ClearActiveSession(dialogue, reference);
            try { NpcDialogueFacing.End(reference, readFaced()); }
            catch (Exception error) when (error is not OutOfMemoryException) { GD.PushWarning($"[Dialogue] {npc}: restoring the NPC heading failed ({error.GetType().Name}: {error.Message})."); }
        };
        dialogue.ChoiceSelected += (id, slot) =>
        {
            GD.Print($"[Dialogue] choice node={id} slot={slot}");
            var next = conversation.Next(id, slot);
            if (conversation.ConsumeChallenge() is { } passed && dialogue.State == DialogueState.Waiting)
            {
                Action after = null!;
                after = () =>
                {
                    dialogue.ChallengeResultDone -= after;
                    if (next is { } node) dialogue.Advance(voice.Prepare(node));
                    else if (dialogue.State == DialogueState.Waiting) dialogue.Finish();
                };
                dialogue.ChallengeResultDone += after;
                if (!dialogue.PlayChallengeResult(passed))
                {
                    dialogue.ChallengeResultDone -= after;
                    after();
                }
                return;
            }
            if (next is { } node) dialogue.Advance(voice.Prepare(node));
            else if (dialogue.State == DialogueState.Waiting) dialogue.Finish();
        };
    }

    private static bool WalkedBeyond(Node3D reference, RadicleDialogueRecords? records)
    {
        if (records?.DialogueMaxDistanceFo4Units is not { } maxFo4 || !GodotObject.IsInstanceValid(reference) || !reference.IsInsideTree())
            return false;
        if (ActorRegistry.Player?.Node is not { } player || !GodotObject.IsInstanceValid(player) || !player.IsInsideTree())
            return false;
        return player.GlobalPosition.DistanceTo(reference.GlobalPosition) * (double)WorldScale.Fo4UnitsPerMeter > maxFo4;
    }

    private static void CutCameraToSpeaker(DialogueNode node, Node3D reference)
    {
        try
        {
            if (ActorRegistry.Player?.Node is not { } player || !GodotObject.IsInstanceValid(player)) return;
            var rig = player.GetNodeOrNull<CameraRig>("CameraRig");
            if (rig is null || rig.Mode != CameraMode.Dialogue) return;
            var settings = CameraSettingsForCut();
            var playerSpeaking = node.Voice?.PlayerLine == true
                || string.Equals(node.SpeakerName, DialogueConversation.PlayerSpeakerName, StringComparison.OrdinalIgnoreCase);
            var shot = DialogueCameraPlanner.Plan(settings, playerSpeaking,
                (float)reference.GlobalPosition.DistanceTo(player.GlobalPosition));
            if (shot.Exit)
            {
                rig.ExitTransient();
                return;
            }
            rig.CutToSpeaker(shot.LookAtPlayer ? player : reference, shot);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            GD.PushWarning($"[Dialogue] speaker camera cut failed ({error.GetType().Name}: {error.Message}).");
        }
    }

    private static void ClearActiveSession(DialogueSession dialogue, Node3D reference)
    {
        if (ReferenceEquals(Active, dialogue)) Active = null;
        if (ReferenceEquals(s_activeFor, reference)) s_activeFor = null;
    }

    private static void AbortFailedSession(DialogueSession? dialogue, Node3D reference, FormKey npc)
    {
        if (dialogue is null) return;
        try { dialogue.Abort(); }
        catch (Exception abort) { GD.PrintErr($"[Dialogue] {npc}: aborting the failed dialogue threw ({abort.GetType().Name}: {abort.Message})."); }
        ClearActiveSession(dialogue, reference);
    }
}
