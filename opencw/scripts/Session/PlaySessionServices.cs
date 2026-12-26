using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Core.Cloth;
using OpenCommonwealth.Net.Replication;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Cloth;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Simulation.Services;

namespace OpenCommonwealth;

internal static class PlaySessionServices
{
    internal static IEngineServices CreatePapyrusServices(
        Func<string, EngineVector3?> position,
        IWorldValueOwner values,
        IAudioVisualService audioVisual,
        FastTravelState fastTravel,
        PapyrusRuntime runtime,
        IActorStateService actorState,
        IInventoryService inventory,
        PlayerControlLock inputControls,
        Func<string, string, string?>? placeLive,
        LiveActorBehaviourHooks? behaviour = null)
    {
        if (inventory is LiveInventoryService liveInventory && liveInventory.Workshop is null)
        {
            liveInventory.Workshop = new PapyrusWorkshopHost(runtime);
        }

        var container = PapyrusServiceComposition.Compose(
            position,
            values,
            placeLive,
            actorState,
            inventory,
            audioVisual,
            new LiveUiMenuService(() => UiRuntimeHost.Current, runtime),
            runtime.References.Audio.PlayActorIdle,
            (key, animation) => runtime.ReferencePlayback.PlayFromScript(key, animation),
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
                IsPlaying: (key, animation) => runtime.ReferencePlayback.IsPlaying(key, animation),
                PlayIdleAction: runtime.References.Audio.PlayActorIdleAction,
                PlayAnimationDirected: (key, animation, backwards) => runtime.ReferencePlayback.PlayFromScript(key, animation, backwards),
                AttachHeadPart: (actorRefKey, headPartKey) => ChangeLiveHeadPart(actorRefKey, headPartKey, remove: false, removeExtraParts: false, out _),
                RemoveHeadPart: (actorRefKey, headPartKey, removeExtraParts) => ChangeLiveHeadPart(actorRefKey, headPartKey, remove: true, removeExtraParts, out _),
                UpdateBodyPreset: ApplyLiveBodyPreset,
                AttachHeadPartReplacing: (actorRefKey, headPartKey) =>
                {
                    var attached = ChangeLiveHeadPart(actorRefKey, headPartKey, remove: false, removeExtraParts: false, out var replacedKey);
                    return (attached, replacedKey);
                }),
            clothReader: ClothReader(),
            resolveClothActor: ResolveClothActor,
            volumetricLighting: OpenCommonwealth.Lighting.EnvironmentController.Active?.VolumetricService
                ?? new VolumetricLightingService(() =>
                    PlayRecordAccess.TryReadRecords(records => (IRecordReader?)new RadicleRecordReader(records), out var reader) ? reader : null),
            fastTravelRefusal: UI.Bootstrap.PipBoyMapRadioFeed.EligibilityRefusal,
            behaviour: behaviour);

        if (NetSessionController.Active is { IsAuthority: true, IsNetworked: true, ReplicationJournal: { } journal })
        {
            return new ReplicatedEngineServices(container, journal);
        }

        return container;
    }

    internal static bool ClothRecordsReady => GameLoader.ActiveRecords is not null && GameLoader.HasLoadOrder;

    private static Node3D? ResolveNpcAppearanceModel(Node npcNode)
    {
        if (npcNode is not Node3D node3D || !GodotObject.IsInstanceValid(node3D)) return null;
        if (node3D.GetNodeOrNull<Node3D>("Model") is { } model) return model;
        return node3D.GetNodeOrNull<Skeleton3D>("Skeleton3D") is not null ? node3D : null;
    }

    private static bool ChangeLiveHeadPart(string actorRefKey, string headPartKey, bool remove, bool removeExtraParts, out string? replacedKey)
    {
        replacedKey = null;
        if (LiveFactionOwner.IsPlayer(actorRefKey) && ActorRegistry.Player?.Node is PlayerController player
            && player.GetNodeOrNull<Node3D>("Body/Model") is { } playerModel)
        {
            if (!PlayerAppearanceApplier.TryChangeHeadPart(playerModel, player.BodySex, headPartKey, remove, player.CurrentAppearance, out var updated, out replacedKey, removeExtraParts))
                return false;
            if (updated is not null) player.ApplyAppearanceState(updated);
            return true;
        }
        if (ActorRegistry.Find(actorRefKey)?.Node is { } npcNode && ResolveNpcAppearanceModel(npcNode) is { } npcModel)
            return PlayerAppearanceApplier.TryChangeHeadPart(npcModel, "Male", headPartKey, remove, null, out _, out replacedKey, removeExtraParts);
        return false;
    }

    private static bool ApplyLiveBodyPreset(string actorRefKey, string presetJson)
    {
        if (LiveFactionOwner.IsPlayer(actorRefKey) && ActorRegistry.Player?.Node is PlayerController player
            && player.GetNodeOrNull<Node3D>("Body/Model") is { } playerModel)
        {
            if (!PlayerAppearanceApplier.TryApplyBodyPreset(playerModel, presetJson, player.CurrentAppearance, out var updated))
                return false;
            if (updated is not null) player.ApplyAppearanceState(updated);
            return true;
        }
        if (ActorRegistry.Find(actorRefKey)?.Node is { } npcNode && ResolveNpcAppearanceModel(npcNode) is { } npcModel)
            return PlayerAppearanceApplier.TryApplyBodyPreset(npcModel, presetJson, null, out _);
        return false;
    }

    internal static (ClothHairCalibration? Calibration, ClothChain[] Chains) PlayerCloth(IReadOnlyList<string> meshEntries)
    {
        if (GameLoader.ActiveRecords is not { } records || ClothReader() is not { } reader) return (null, []);
        var npcKey = PlayerIdentity.BaseKeyOrFallback(new RadicleRecordReader(records));
        var (npc, level, seed) = ResolveClothActor(npcKey, PlayerIdentity.PlayerRefKey);
        return npc is { } record ? reader.ForMeshes(record, level, seed, meshEntries) : (null, []);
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
