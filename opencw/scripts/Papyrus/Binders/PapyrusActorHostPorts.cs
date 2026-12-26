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
        new(NpcSpawnStats.BaseFlags, new LiveActorRecordFacts(), new LivePlayerMovement(), LivePlayerBase, () => PlayerLevelSource.Current, LiveActorRecordFacts.ListsSpell);

    private static (string BaseKey, int Sex)? LivePlayerBase() =>
        PlayRecordAccess.TryReadRecords(records => RadiclePackageSource.LivePlayerSex(records.Environment), out var sex,
            ex => Godot.GD.PushWarning($"PapyrusActorHostPorts.LivePlayerBase sex read failed: {ex.Message}"))
        && sex is { } known && PapyrusRecordBinder.PlayerBaseObject() is { } key ? (key, known) : null;

    internal static LiveActorCombat CreateCombat() => PapyrusCombatHost.CreateLiveCombat();

    internal static LiveActorRuntime CreateRuntime(
        ActorRuntimeOverlay runtimeOverlay,
        PlayerTeammates teammates,
        Func<string, bool> isPlayerReference,
        Func<string, bool> reevaluatePackage,
        Func<string, bool, bool>? reevaluatePackageWithReset = null) =>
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
            static key => ScriptRuntimeAccess.CurrentPackage?.Invoke(key),
            ReevaluatePackageWithReset: reevaluatePackageWithReset,
            SetPlayerAiDriven: PlayerControlLock.Current.SetPlayerAiDriven);

    internal static IActorStateAccess StateAccess() => new ActorStateAccess(StateOf, LiveStates);

    internal static IPerkNativeHost Perks(Func<string, bool> isPlayerReference)
    {
        var perks = PlayerPerks.Current;
        return new PerkNativeHost(isPlayerReference, perks.Has, perks.Add, perks.Remove);
    }

    internal static ITeammateNativeHost Teammates(PlayerTeammates teammates) => new LiveTeammates(teammates);

    private sealed class LiveTeammates(PlayerTeammates teammates) : ITeammateNativeHost
    {
        public void SetTeammate(string actor, bool on) => teammates.Set(actor, on);
        public bool IsTeammate(string actor) => ContainerLedger.Current.Companions.IsTeammate(actor, teammates.IsTeammate(actor));
        public void GiveXp(string actor, bool on) => teammates.SetGivesXp(actor, on);
        public IReadOnlyList<string> Followers() => teammates.Followers(ContainerLedger.Current.Companions.Current);
    }

    internal static IXpNativeHost Xp() => new XpNativeHost(RewardFromScript, PlayerXp.TotalFor, PlayerExperience.Current.AddPerkPoints);

    private static void RewardFromScript(long amount, bool direct) => PlayerXp.Reward(amount, direct);

    internal static LiveActorLife? LifeOf(string refKey) =>
        StateOf(refKey) is { } state ? new LiveActorLife(state.IsDead, state.IsEssentialDown) : null;

    internal static ActorState? StateOf(string refKey) =>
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
