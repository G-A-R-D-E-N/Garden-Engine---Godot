using System;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

internal static class ActorCombatPuppet
{
    private static EssentialDownSettings _settings = EssentialDownSettings.Default;
    private static object? _settingsFor;
    private static KnockbackSettings _knockback = KnockbackSettings.Default;
    private static object? _knockbackFor;
    private static IRagdollDismemberService _ragdollService = RagdollDismemberService.Unavailable;
    private static object? _ragdollServiceFor;
    private static DeathForceSettings _deathForce = DeathForceSettings.Default;
    private static double _dismemberChance;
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
            _ragdollService = RagdollRecordSettings.Create(PlayRecordAccess.CreateBodyPartSource(), sources.Records);
            _ragdollServiceFor = sources;
        }
        return _ragdollService;
    }

    internal static (DeathForceSettings Settings, double DismemberChance) DeathForce()
    {
        var sources = UiRecordSources.Current();
        if (sources is null) return (DeathForceSettings.Default, 0);
        if (!ReferenceEquals(sources, _deathForceFor))
        {
            _deathForce = DeathForceRecordSettings.Read(sources.Records);
            _dismemberChance = DeathForceRecordSettings.DismemberChance(sources.Records);
            _deathForceFor = sources;
        }
        return (_deathForce, _dismemberChance);
    }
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
        puppet.GetNodeOrNull<StaticBody3D>(NpcPickBody.BodyName)?.SetCollisionLayerValue(PhysicsLayers.CombatActor, false);
        StopAnimationsRecursive(puppet);
    }

    private static void StopAnimationsRecursive(Node node)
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
        puppet.GetNodeOrNull<StaticBody3D>(NpcPickBody.BodyName)?.SetCollisionLayerValue(PhysicsLayers.CombatActor, true);
        TryBeginRestoreAliveVisuals(wasAliveMeta, combatState, () =>
        {
            ActorRagdoll.Reset(puppet);
            RestoreAliveAnimations?.Invoke(puppet);
        });
        NpcPickBody.RefitToStanding(puppet);
    }

    internal static void SettleDead(Node puppet) => ActorRagdoll.Settle(puppet);

    internal static void Blast(Node puppet, Vector3 direction, float force)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return;
        if (ActorRagdoll.Of(puppet) is not { } ragdoll) return;
        ragdoll.ApplyBlastImpulse(direction, force);
    }

    internal static void BeginRagdoll(Node puppet, Vector3 impulse = default, float impulseStrength = 0f) =>
        ActorRagdoll.Begin(puppet, null, impulse, impulseStrength);

    internal static void EndRagdoll(Node puppet) => ActorRagdoll.Reset(puppet);
}
