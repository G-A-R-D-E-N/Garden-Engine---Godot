using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Simulation.Services;

namespace OpenCommonwealth;

internal static class PapyrusRuntimeWiring
{
    internal static bool DefaultPackageReevaluator(string refKey) => NpcPuppetSpawner.ReevaluatePackage(refKey);

    internal static ScriptedDoorLocks CreateDoorLocks() =>
        new(() => DoorInteraction.Create(null)?.Doors, ContainerLedger.Current);

    internal static ReferenceAnimations CreateAnimationPlayback(ReferencePoseSink poseSink) =>
        new(new NifAnimationClipSource(), poseSink);

    internal static AnimationEventRouter CreateAnimationEvents(ReferenceAnimations playback, AttackTiming attackTiming)
    {
        var router = new AnimationEventRouter(message => GD.PushWarning($"[Anim] {message}"));
        router.Add(new PapyrusAnimationConsumer(playback, message => GD.PrintErr($"[NpcSpawn] {message}")));
        router.Add(attackTiming);
        router.Add(new AnimationSounds(refKey =>
            string.Equals(refKey, PlayerIdentity.PlayerRefKey, StringComparison.OrdinalIgnoreCase)
                ? ActorRegistry.Player?.Node
                : ActorRegistry.Find(refKey)?.Node));
        return router;
    }

    internal static bool IsPlayerReference(string refKey) =>
        GameLoader.HasLoadOrder && string.Equals(PlayerIdentity.PlayerRefKey, refKey, StringComparison.OrdinalIgnoreCase);

    internal static (int SessionId, string[] DataRoots, string[] PluginPaths) CaptureSession() => GameLoader.CaptureSession();

    internal static bool IsSessionCurrent(int sessionId) => GameLoader.IsSessionCurrent(sessionId);

    internal static string DefaultAssetCacheRoot() => ProjectSettings.GlobalizePath(AssetCachePaths.Root);

    internal static void MarkVmPending() => EngineLiveState.Readiness.Pending(Subsystem.Vm);

    internal static void MarkVmReady() => EngineLiveState.Readiness.Ready(Subsystem.Vm);

    internal static void MarkVmFailed(Exception error) => EngineLiveState.Readiness.Fail(Subsystem.Vm, error);

    internal static void SetRadioOn(LoopingRefs refLoops, string refKey, bool on)
    {
        RefLoopAudio.Apply(refKey, on);
        refLoops.Set(refKey, on);
        GD.Print($"[Audio] radio {refKey} switched {(on ? "on" : "off")}");
    }

    internal static IAudioVisualService CreateAudioVisualService(
        LoopingRefs refLoops,
        Func<string, string?, int> playScriptSound,
        Func<int, bool> stopScriptSound) =>
        new AudioVisualService(new LiveAudioVisualSink(
            PlayImageSpaceHost.Modifiers,
            () => GameUI.Current?.Fade.Controller,
            (sound, source) => new AudioPlayHandle(playScriptSound(sound, source)),
            handle => handle.InstanceId <= int.MaxValue && stopScriptSound((int)handle.InstanceId),
            (reference, on) => SetRadioOn(refLoops, reference, on),
            reference => refLoops.IsOn(reference)));

    internal static IActorStateService CreateActorValueService(
        ActorValueOverlay overlay,
        ActiveMagicEffects activeMagicEffects,
        ActorValueBaseReader readBase,
        Func<string, LiveActorLife?> readLife,
        ActorRuntimeOverlay runtimeOverlay,
        PlayerTeammates teammates,
        Func<string, bool> isPlayerReference) =>
        new LiveActorValueService(new ActorStateService(), overlay, activeMagicEffects, readBase, readLife, PapyrusActorNativeBinder.Facts(),
            PapyrusCombatNativeBinder.Combat(), new LiveActorRuntime(runtimeOverlay, PapyrusActorStateHost.StateAccess(), PapyrusBinderLog.Print,
                PapyrusActorStateHost.Perks(isPlayerReference), PapyrusActorHostBinder.Teammates(teammates), PapyrusActorHostBinder.Xp(), PapyrusReferenceQueryHost.CombatTargetsOf));

    internal static EngineVector3? ToEnginePosition((double X, double Y, double Z)? at) =>
        at is { } value ? new EngineVector3(value.X, value.Y, value.Z) : null;

    internal static void DetachUi() => UiRuntimeHost.Current?.DetachPapyrus();

    internal static void SyncAudioSession() => RefLoopAudio.SyncSession();

    internal static void TickPresentation(double delta) => PlayImageSpaceHost.Tick(delta);

    internal sealed class LooksHost(Action<CharGenResult> recordCharGenResult) : ILooksMenuNativeHost
    {
        public bool Open(int mode, Action closed)
        {
            if (UiRuntimeHost.Current is not { } ui) return false;
            return mode == 0
                ? ui.OpenCharGen(result =>
                {
                    recordCharGenResult(result);
                    closed();
                })
                : ui.OpenLooks(closed, mode switch { 1 => LooksEdit.CharGen, 2 => LooksEdit.Haircut, _ => LooksEdit.BodyMod });
        }
    }
}

internal static class PapyrusActorHostBinder
{
    internal static AdapterReport Bind(
        GameSession session, ActivationBlocks blocks, PlayerTeammates teammates, Func<string, int, string?> resolveAlias)
    {
        var combat = new CombatNativeAdapters(session.Host, session.Gate, new ActorLifeSource()).Bind();
        PapyrusBinderLog.PrintUnbound(combat);
        PapyrusBinderLog.PrintUnbound(new ActivationNativeAdapters(session.Host, session.Gate, new ActivationHost(blocks, resolveAlias)).Bind());
        PapyrusBinderLog.PrintUnbound(new EnableNativeAdapters(session.Host, session.Gate, new ServiceEnableHost(new EnableHost(resolveAlias), session)).Bind());
        PapyrusBinderLog.PrintUnbound(new TeammateNativeAdapters(session.Host, session.Gate, Teammates(teammates)).Bind());
        PapyrusBinderLog.PrintUnbound(new XpNativeAdapters(session.Host, session.Gate, Xp()).Bind());
        return combat;
    }

    internal static ITeammateNativeHost Teammates(PlayerTeammates teammates) =>
        new TeammateNativeHost(teammates.Set, key => ContainerLedger.Current.Companions.IsTeammate(key, teammates.IsTeammate(key)), teammates.SetGivesXp);

    internal static IXpNativeHost Xp() => new XpNativeHost(PlayerXp.Reward, PlayerXp.TotalFor);

    private sealed class ActivationHost(ActivationBlocks blocks, Func<string, int, string?> resolveAlias) : IActivationNativeHost
    {
        public void SetBlocked(string reference, bool blocked, bool defaultProcessingOnly) => blocks.Set(reference, blocked, defaultProcessingOnly);
        public bool IsBlocked(string reference) => blocks.IsBlocked(reference);
        public bool CanResolveAlias => true;
        public string? ResolveAlias(string quest, int aliasId) => resolveAlias(quest, aliasId);
    }

    private sealed class EnableHost(Func<string, int, string?> resolveAlias) : IEnableNativeHost
    {
        public void SetEnabled(string reference, bool enabled) => SpawnService.QueueEnabled(reference, enabled);
        public bool CanDelete => true;
        public void DeleteReference(string reference) => SpawnService.QueueEnabled(reference, false);
        public bool CanQueryEnabled => true;
        public bool IsEnabled(string reference) => ActorEnableState.IsEnabled(reference);
        public bool CanResolveAlias => true;
        public string? ResolveAlias(string quest, int aliasId) => resolveAlias(quest, aliasId);
    }
}

internal static class PapyrusActorStateHost
{
    internal static AdapterReport BindState(GameSession session)
    {
        var state = new ActorStateNativeAdapters(session.Host, session.Gate, StateAccess()).Bind();
        PapyrusBinderLog.PrintUnbound(state);
        return state;
    }

    internal static IActorStateAccess StateAccess() => new ActorStateAccess(StateOf, LiveStates);

    internal static void BindCrime(GameSession session) =>
        PapyrusBinderLog.PrintUnbound(new CrimeFactionNativeAdapters(session.Host, session.Gate, ReadCrimeFaction, CrimeLedger.Current.CrimeFactions.Set).Bind());

    internal static void BindFaction(GameSession session, Func<string, bool> isPlayerReference)
    {
        var factions = PlayerFactions.Current;
        PapyrusBinderLog.PrintUnbound(new FactionNativeAdapters(session.Host, session.Gate, isPlayerReference, PlayerOwnership.Rank, factions.SetRank, factions.Leave, new RadicleActorFactions()).Bind());
    }

    internal static void BindPerks(GameSession session, Func<string, bool> isPlayerReference) =>
        PapyrusBinderLog.PrintUnbound(new PerkNativeAdapters(session.Host, session.Gate, Perks(isPlayerReference)).Bind());

    internal static IPerkNativeHost Perks(Func<string, bool> isPlayerReference)
    {
        var perks = PlayerPerks.Current;
        return new PerkNativeHost(isPlayerReference, perks.Has, perks.Add, perks.Remove);
    }

    internal static LiveActorLife? LifeOf(string refKey) =>
        StateOf(refKey) is { } state ? new LiveActorLife(state.IsDead, state.IsEssentialDown) : null;

    private static ActorState? StateOf(string refKey) =>
        ActorRegistry.Find(refKey) is { } actor && ActorCombat.Of(actor.Node) is { } combat ? combat.State : null;

    private static IEnumerable<ActorState> LiveStates() =>
        ActorRegistry.Npcs().Where(actor => GodotObject.IsInstanceValid(actor.Node)).Select(actor => ActorCombat.Of(actor.Node)?.State).OfType<ActorState>();

    private static bool ReadCrimeFaction(string refKey, out string? faction)
    {
        var read = RadicleCrimeFactions.Read(refKey);
        faction = read is { Known: true, Faction: { } key } ? RecordKey.Format(key) : null;
        return read.Known;
    }
}
