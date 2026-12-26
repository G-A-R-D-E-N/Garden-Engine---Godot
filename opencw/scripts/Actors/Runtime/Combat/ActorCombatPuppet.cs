using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

internal static class ActorCombatPuppet
{
    internal const string ResurrectedMeta = "fo4_resurrected";
    private static EssentialDownSettings _settings = EssentialDownSettings.Default;
    private static object? _settingsFor;
    private static KnockbackSettings _knockback = KnockbackSettings.Default;
    private static object? _knockbackFor;
    private static IRagdollDismemberService _ragdollService = RagdollDismemberService.Unavailable;
    private static object? _ragdollServiceFor;
    private static DeathForceSettings _deathForce = DeathForceSettings.None;
    private static DismemberSettings _dismember = DismemberSettings.None;
    private static object? _dismemberFor;
    private static object? _deathForceFor;

    internal static Action<Node3D>? RestoreAliveAnimations { get; set; }

    internal static KnockbackSettings Knockback()
    {
        var sources = UiRecordSources.Current();
        if (sources is null) return KnockbackSettings.Default;
        if (!ReferenceEquals(sources, _knockbackFor))
        {
            _knockback = KnockbackRecordSettings.Read(sources.Records);
            _knockbackFor = sources;
        }
        return _knockback;
    }

    internal static IRagdollDismemberService RagdollService()
    {
        var sources = UiRecordSources.Current();
        if (sources is null) return RagdollDismemberService.Unavailable;
        if (!ReferenceEquals(sources, _ragdollServiceFor))
        {
            _ragdollService = RagdollRecordSettings.Create(PlayRecordAccess.CreateBodyPartSource());
            _ragdollServiceFor = sources;
        }
        return _ragdollService;
    }

    internal static DeathForceSettings DeathForce()
    {
        var sources = UiRecordSources.Current();
        if (sources is null) return DeathForceSettings.None;
        if (!ReferenceEquals(sources, _deathForceFor))
        {
            _deathForce = DeathForceRecordSettings.Read(sources.Records);
            _deathForceFor = sources;
        }
        return _deathForce;
    }

    internal static DismemberSettings Dismember()
    {
        var sources = UiRecordSources.Current();
        if (sources is null) return DismemberSettings.None;
        if (!ReferenceEquals(sources, _dismemberFor))
        {
            _dismember = RagdollRecordSettings.Dismember(sources.Records);
            _dismemberFor = sources;
        }
        return _dismember;
    }

    internal static int WeaponOnHit(string? weapon) =>
        weapon is not null && UiRecordSources.Current() is { } sources ? RagdollRecordSettings.WeaponOnHit(sources.Records, weapon) : 0;

    internal static bool SubsegmentedDamage(string npcKey) =>
        UiRecordSources.Current() is { } sources && RagdollRecordSettings.SubsegmentedDamage(sources.Records, npcKey);

    internal static RaceGoreData? RaceGore(string npcKey) =>
        UiRecordSources.Current() is { } sources ? RagdollRecordSettings.RaceGore(sources.Records, npcKey) : null;

    internal static EssentialDownSettings DownSettings()
    {
        var sources = UiRecordSources.Current();
        if (sources is null) return EssentialDownSettings.Default;
        if (!ReferenceEquals(sources, _settingsFor))
        {
            _settings = EssentialDownSettings.Read(sources.Records);
            _settingsFor = sources;
        }
        return _settings;
    }

    internal static void TickTimed(ActorState state, double delta)
    {
        if (!state.Timed) return;
        var settings = state.IsEssentialDown ? DownSettings() : EssentialDownSettings.Default;
        state.Tick((float)delta, settings.RecoverSeconds, settings.RegainFraction);
    }

    internal static void FreezeDead(Node puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return;
        puppet.SetMeta(NpcPuppetMeta.AliveMeta, false);
        SceneActorLookup.InvalidateLiveNpcIndex();
        puppet.GetNodeOrNull<StaticBody3D>(NpcPickBody.BodyName)?.SetCollisionLayerValue(PhysicsLayers.CombatActor, false);
        StopAnimationsRecursive(puppet);
    }

    internal static void StopAnimationsRecursive(Node node)
    {
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = node.GetChild(i);
            if (child is AnimationPlayer player) player.Stop();
            else if (child is AnimationTree tree) tree.Active = false;
            StopAnimationsRecursive(child);
        }
    }

    internal static bool TryBeginRestoreAliveVisuals(bool wasAliveMeta, ActorState? combatState, Action? onRestored)
    {
        if (wasAliveMeta && combatState?.IsDead != true) return false;
        combatState?.RestoreAlive();
        onRestored?.Invoke();
        return true;
    }

    internal static void RestoreAliveVisuals(Node3D puppet, ActorState? combatState)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return;
        bool wasAliveMeta = NpcPuppetMeta.IsAlive(puppet);
        puppet.SetMeta(NpcPuppetMeta.AliveMeta, true);
        SceneActorLookup.InvalidateLiveNpcIndex();
        puppet.GetNodeOrNull<StaticBody3D>(NpcPickBody.BodyName)?.SetCollisionLayerValue(PhysicsLayers.CombatActor, true);
        TryBeginRestoreAliveVisuals(wasAliveMeta, combatState, () =>
        {
            ActorRagdoll.Reset(puppet);
            RestoreAliveAnimations?.Invoke(puppet);
        });
        puppet.SetMeta(ResurrectedMeta, true);
        NpcPickBody.RefitToStanding(puppet);
    }

    internal static void SettleDead(Node puppet) => ActorRagdoll.Settle(puppet);

    internal static void Blast(Node puppet, Vector3 direction, float force)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return;
        if (ActorRagdoll.Of(puppet) is not { } ragdoll) return;
        ragdoll.ApplyBlastImpulse(direction, force);
    }

    internal static void BeginRagdoll(Node puppet, Vector3 impulse = default, float impulseStrength = 0f, Vector3? hitLocation = null)
    {
        if (puppet is Node3D puppet3D && GodotObject.IsInstanceValid(puppet3D))
            FurnitureOccupancy.Shared.DetachForRagdoll(puppet3D.GetInstanceId());
        if (PairedRuntime.ModelOfNode(puppet as Node3D) is { } model) ActorIdlePlayback.Stop(model);
        ActorRagdoll.Begin(puppet, null, impulse, impulseStrength, hitLocation);
    }

    internal static void EndRagdoll(Node puppet) => ActorRagdoll.Reset(puppet);
}
