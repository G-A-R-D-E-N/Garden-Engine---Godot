using System;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Cloth;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Simulation.Services;

namespace OpenCommonwealth;

internal static class PlaySessionServices
{
    internal static EngineServicesContainer CreatePapyrusServices(
        Func<string, EngineVector3?> position,
        IWorldValueOwner values,
        IAudioVisualService audioVisual,
        FastTravelState fastTravel,
        PapyrusRuntime runtime,
        IActorStateService actorState,
        IInventoryService inventory,
        PlayerControlLock inputControls,
        Func<string, string, string?>? placeLive)
    {
        return PapyrusServiceComposition.Compose(
            position,
            values,
            placeLive,
            actorState,
            inventory,
            audioVisual,
            new LiveUiMenuService(() => UiRuntimeHost.Current, runtime),
            runtime.References.Audio.PlayActorIdle,
            (key, animation) => runtime.ReferencePlayback.Play(key, animation),
            new LiveFactionOwner(),
            inputControls,
            fastTravel,
            () => runtime.Session,
            () => runtime.Scenes,
            () => runtime.SceneHost?.Aliases,
            new LiveScriptHostState(
                runtime.Timers,
                runtime.GameTimers,
                runtime.Registrations,
                runtime.CustomEvents,
                () => runtime.ReferencePlayback,
                () => runtime.Session?.FormLists,
                () => runtime.Session?.ObjectMods,
                () => runtime.Looks,
                () => runtime.Session?.ChargenHost,
                runtime.Updates,
                runtime.EffectBindings)
            {
                ChargenAdaptersSource = () => runtime.ChargenNatives,
                ReferenceAnimationsAdapterSource = () => runtime.Animations,
                StatSink = (name, amount) =>
                {
                    var counted = OpenCommonwealth.Services.Ui.Character.PlayerStats.Current.AddScripted(name, amount);
                    if (counted) runtime.PlayerSession.StatChanged(name);
                    return counted;
                },
                StatSource = OpenCommonwealth.Services.Ui.Character.PlayerStats.Current.Scripted,
            },
            presentation: new LiveActorPresentationHooks(
                LookAt: runtime.References.SetActorLookAt,
                HeadTracking: runtime.References.SetActorHeadTracking,
                SetExpression: runtime.References.SetActorExpression,
                ClearExpression: runtime.References.ClearActorExpression,
                IsPlaying: (key, animation) => runtime.ReferencePlayback.IsPlaying(key, animation)),
            clothReader: ClothReader(),
            resolveClothActor: ResolveClothActor,
            volumetricLighting: OpenCommonwealth.Lighting.EnvironmentController.Active?.VolumetricService
                ?? new VolumetricLightingService(() =>
                    PlayRecordAccess.TryReadRecords(records => (IRecordReader?)new RadicleRecordReader(records), out var reader) ? reader : null));
    }

    private static RadicleClothHairReader? ClothReader()
    {
        var records = GameLoader.ActiveRecords;
        if (records is null || !GameLoader.HasLoadOrder) return null;
        return new RadicleClothHairReader(new RecordClothAssetSource(records, records.ReadArchive));
    }

    private static (Radicle.Interop.Record? Npc, ushort Level, ulong Seed) ResolveClothActor(string npcKey, string refKey)
    {
        var records = GameLoader.ActiveRecords;
        if (records is null || !GameLoader.TryParseKey(npcKey, out var key)) return (null, 1, 0);
        if (records.Winner(key) is not { } npc) return (null, 1, 0);
        var level = NpcSpawnStats.LevelOf(npcKey, key).Level;
        ulong seed = NpcPuppetMeta.SeedFor(string.IsNullOrWhiteSpace(refKey) ? npcKey : refKey);
        return (npc, level, seed);
    }
}

internal sealed class PlayOpeningSequence(string tag)
{
    public static Action<string>? Warned { get; set; }

    private bool _warnedNoRecords;

    public bool OpeningSettled { get; private set; }

    public void SkipOpening() => OpeningSettled = true;

    public void StartOpening(Node node, string questKey)
    {
        if (GameLoader.ActiveRecords is null)
        {
            if (!_warnedNoRecords) GD.PushWarning($"{tag} no records are loaded yet, so quest {questKey} waits for them.");
            _warnedNoRecords = true;
            return;
        }
        var runtime = PapyrusRuntime.Ensure(node);
        if (runtime.LoadFailure is { } failure)
        {
            GD.PushWarning($"{tag} quest {questKey} not started: the script session failed to load: {failure}");
            Warn("The opening quest could not start: the script session failed to load.");
            OpeningSettled = true;
            return;
        }
        if (runtime.Session is not { } session) return;
        OpeningSettled = true;
        var result = session.StartQuest(questKey);
        GD.Print($"{tag} quest {questKey} start: applied={result.Applied} stage={session.QuestStages.StageOf(questKey)} state={session.QuestStages.StateOf(questKey)} queued={session.QuestStages.QueuedFragments}{(result.Reasons.Count > 0 ? " reasons=" + string.Join("; ", result.Reasons) : "")}");
        if (!result.Applied) Warn("The opening quest could not start; see the log for the reason.");
    }

    private static void Warn(string text) =>
        (Warned ?? (msg => GameUI.Current?.Hud?.Toasts.Post(msg, ToastKind.Warning)))(text);
}
