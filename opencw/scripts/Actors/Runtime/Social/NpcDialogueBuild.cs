using System;
using Godot;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services;
using FormKey = Radicle.Interop.FormKey;
using EffectOutcome = OpenCommonwealth.Services.Dialogue.EffectOutcome;

namespace OpenCommonwealth;

internal static class NpcDialogueBuild
{
    private static object? _questSessionToken;
    private static IQuestState? _previousLiveQuests;

    internal sealed record BuildCapture(RadicleDialogueRecords Records, IDialogueEffects? StageEffects, string RefKey, string BaseKey, bool OffersCommand, ISceneStarter? Starter, IQuestState? BuildQuests, IAliasState? BuildAliases, string? SpeakerName, DialogueActorSnapshot? Actors);

    internal sealed class BinderAliases(IQuestState? runningQuests, Func<IQuestState?>? liveQuests = null) : IAliasState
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
                && quests.StateOf(key) is OpenCommonwealth.Services.Papyrus.Quest.QuestState.Running or OpenCommonwealth.Services.Papyrus.Quest.QuestState.Stopping;
        }
    }

    private static IAliasState WithFills(Func<string, int, string?>? filled, IQuestState? quests, IAliasState recorded) =>
        filled is null || quests is null ? recorded : new LiveAliasState(filled, quests, recorded);

    internal static void ResetSession()
    {
        _questSessionToken = null;
        _previousLiveQuests = null;
    }

    internal static BuildCapture? Capture(IndexLoader<RadicleDialogueRecords> index, Node3D reference, FormKey npc, ISceneStarter? sceneStarter, RecordSource sources)
    {
        if (!GodotObject.IsInstanceValid(reference))
        {
            GD.PushWarning($"[Dialogue] {npc}: not opened, reference node is no longer valid.");
            return null;
        }
        if (index.Value is not { } records)
        {
            GD.Print($"[Dialogue] {npc}: no applicable dialogue (the topic index is unavailable{(index.Failure is null ? ", still building" : ", it failed: " + index.Failure)}).");
            return null;
        }
        var context = NpcDialoguePort.Current.CaptureContext(reference);
        SyncQuestSession(records, reference, context);
        string refKey;
        using (var refKeyMeta = reference.GetMeta(NpcPuppetMeta.RefKeyMeta, ""))
            refKey = refKeyMeta.AsString();
        var baseKey = NpcSnapshots.BaseKeyOf(reference);
        GD.Print($"[Dialogue] open ref={refKey} base={baseKey} papyrusSession={(context?.SessionToken is null ? "unavailable" : "ready")} indexUnevaluableSoFar={records.UnevaluableSummary()}");
        IQuestState? buildQuests = context?.CaptureFrozenQuests() ?? records.Quests;
        var buildAliases = WithFills(context?.CaptureAliases(sources), buildQuests,
            new BinderAliases(buildQuests, () => LiveQuestsOf(reference)));
        var offersCommand = SettlerCommands.CanCommand(reference);
        var starter = sceneStarter ?? context?.SceneStarter();
        var stageEffects = context?.StageEffects(refKey);
        var speakerName = NpcDisplayNameLookup.Of(reference);
        var actors = DialogueActorSnapshot.Capture();
        return new BuildCapture(records, stageEffects, refKey, baseKey, offersCommand, starter, buildQuests, buildAliases, speakerName, actors);
    }

    private static void SyncQuestSession(RadicleDialogueRecords records, Node3D reference, NpcDialogueContext? context)
    {
        var sessionToken = context?.SessionToken;
        if (ReferenceEquals(sessionToken, _questSessionToken)) return;
        if (context?.LiveQuests is { } liveQuests) records.Quests = liveQuests;
        else if (_previousLiveQuests is { } previous) records.Store.ClearQuestsIf(previous);
        _previousLiveQuests = context?.LiveQuests;
        records.Aliases = WithFills(context?.LiveAlias, context?.LiveQuests,
            new BinderAliases(null, () => LiveQuestsOf(reference)));
        _questSessionToken = sessionToken;
    }

    private static IQuestState? LiveQuestsOf(Node3D reference) =>
        GodotObject.IsInstanceValid(reference) ? NpcDialoguePort.Current.CaptureContext(reference)?.LiveQuests : null;

    internal static DialogueConversation? Finish(BuildCapture cap, FormKey npc, RecordSource sources, IVendorChests vendorChests, bool barkOnly = false, BarkKind? barkKind = null,
        Radicle.Interop.PackageTopic? forced = null)
    {
        using var pinned = DialogueBuildScope.Pin(cap.BuildQuests, cap.BuildAliases);
        using var pinnedActors = DialogueActorSnapshot.Pin(cap.Actors);
        if (!LoadSession.TryRead(sources, () =>
        {
            cap.BuildAliases?.Prime();
            return new DialogueConversation(npc, cap.Records, new DialogueConversationOptions
            {
                OffersTrade = vendorChests.ChestKey(cap.RefKey, cap.BaseKey) != null,
                OffersCommand = cap.OffersCommand,
                Effects = cap.StageEffects,
                Scenes = cap.Starter,
                Reference = GameLoader.TryParseKey(cap.RefKey, out var reference0) ? reference0 : null,
                BarkOnly = barkOnly,
                BarkKind = barkKind,
                Forced = forced,
                SpeakerNameOverride = cap.SpeakerName,
            });
        }, out var conversation))
        {
            GD.Print($"[Dialogue] {npc}: not opened, the game environment was replaced while the conversation was built.");
            return null;
        }
        if (conversation.ForcedUnavailable)
        {
            GD.Print($"[Dialogue] {npc}: not opened, the forced greeting topic has no applicable line.");
            return null;
        }
        if (conversation.First.Line.Length == 0 && conversation.First.Choices.Count == 0)
        {
            GD.Print($"[Dialogue] {npc}: no applicable dialogue ({cap.Records.UnevaluableSummary()}).");
            return null;
        }
        conversation.EffectReported += ReportEffect;
        return conversation;
    }

    private static void ReportEffect(FormKey info, EffectOutcome outcome)
    {
        if (outcome.Status != EffectStatus.Applied)
            GD.PushWarning($"[Dialogue] effect of {info} was {outcome.Status}: {outcome.Effect} ({outcome.Detail})");
        else if (DialogueConversation.Trace is not null)
            GD.Print($"[Dialogue] effect of {info} applied: {outcome.Effect} ({outcome.Detail})");
    }
}
