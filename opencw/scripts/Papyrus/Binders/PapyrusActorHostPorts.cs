using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal static class PapyrusActorHostPorts
{
    internal static LiveActorFacts CreateFacts() =>
        new(NpcSpawnStats.BaseFlags, new LiveActorRecordFacts(), new LivePlayerMovement(), LivePlayerBase, () => PlayerLevelSource.Current);

    private static (string BaseKey, int Sex)? LivePlayerBase() =>
        PlayRecordAccess.TryReadRecords(records => RadiclePackageSource.LivePlayerSex(records.Environment), out var sex,
            ex => Godot.GD.PushWarning($"PapyrusActorHostPorts.LivePlayerBase sex read failed: {ex.Message}"))
        && sex is { } known && PapyrusRecordBinder.PlayerBaseObject() is { } key ? (key, known) : null;

    internal static LiveActorCombat CreateCombat() => PapyrusCombatHost.CreateLiveCombat();

    internal static LiveActorRuntime CreateRuntime(
        ActorRuntimeOverlay runtimeOverlay,
        PlayerTeammates teammates,
        Func<string, bool> isPlayerReference,
        Func<string, bool> reevaluatePackage) =>
        new LiveActorRuntime(
            runtimeOverlay,
            StateAccess(),
            PapyrusBinderLog.Print,
            Perks(isPlayerReference),
            Teammates(teammates),
            Xp(),
            PapyrusReferenceQueryHost.CombatTargetsOf,
            reevaluatePackage,
            SceneSpeechPlayer.IsActorTalking,
            static key => ScriptRuntimeAccess.CurrentPackage?.Invoke(key));

    internal static IActorStateAccess StateAccess() => new ActorStateAccess(StateOf, LiveStates);

    internal static IPerkNativeHost Perks(Func<string, bool> isPlayerReference)
    {
        var perks = PlayerPerks.Current;
        return new PerkNativeHost(isPlayerReference, perks.Has, perks.Add, perks.Remove);
    }

    internal static ITeammateNativeHost Teammates(PlayerTeammates teammates) =>
        new TeammateNativeHost(
            teammates.Set,
            key => ContainerLedger.Current.Companions.IsTeammate(key, teammates.IsTeammate(key)),
            teammates.SetGivesXp);

    internal static IXpNativeHost Xp() => new XpNativeHost(PlayerXp.Reward, PlayerXp.TotalFor);

    internal static LiveActorLife? LifeOf(string refKey) =>
        StateOf(refKey) is { } state ? new LiveActorLife(state.IsDead, state.IsEssentialDown) : null;

    private static ActorState? StateOf(string refKey) =>
        ActorRegistry.Find(refKey) is { } actor && ActorCombat.Of(actor.Node) is { } combat ? combat.State : null;

    private static IEnumerable<ActorState> LiveStates()
    {
        foreach (var actor in ActorRegistry.Npcs())
        {
            if (Godot.GodotObject.IsInstanceValid(actor.Node) && ActorCombat.Of(actor.Node)?.State is { } state)
                yield return state;
        }
    }
}
