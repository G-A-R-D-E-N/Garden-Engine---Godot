using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.Services;
using OpenCommonwealth.UI;
using Radicle.Interop;
using EffectOutcome = OpenCommonwealth.Services.Dialogue.EffectOutcome;
using RadicleKey = Radicle.Interop.FormKey;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public partial class ActorCombat : Node
{
    public const string NodeName = "ActorCombat";

    [Signal] public delegate void DiedEventHandler(string killerRefKey);

    public static event Action<ActorCombat, string?>? Killed;
    public static event Action<ActorCombat, ActorIdentity?, string?>? Hit;

    public ActorState State { get; private set; } = null!;
    public ActorIdentity Identity { get; private set; } = null!;

    public static ActorCombat Attach(Node3D puppet, ActorIdentity identity, ActorState state)
    {
        if (Of(puppet) is { } existing) return existing;
        var combat = new ActorCombat { Name = NodeName, State = state, Identity = identity };
        puppet.AddChild(combat);
        return combat;
    }

    public static ActorCombat? Of(Node puppet) => puppet.GetNodeOrNull<ActorCombat>(NodeName);

    public bool Damage(float amount, ActorIdentity? source, string? weapon = null)
    {
        if (!ActorResistance.Damage(State, Identity.NpcKey, NpcSpawnStats.ResistanceFor, amount, source?.RefKey, () => Hit?.Invoke(this, source, weapon), source?.Kind == ActorKind.Player)) return false;
        Node3D? origin = source is { } attacker && GodotObject.IsInstanceValid(attacker.Node) && attacker.Node.IsInsideTree() ? attacker.Node : GetParent() as Node3D;
        if (origin is { } at && at.IsInsideTree()) PerceptionBus.EmitNoise(new NoiseEvent(at.GlobalPosition, PerceptionBus.CombatLoudness, NoiseKind.Combat, source?.RefKey ?? Identity.RefKey));
        return true;
    }

    public bool Kill(ActorIdentity? source) => State.Kill(source?.RefKey);

    private static EssentialDownSettings _settings = EssentialDownSettings.Default;
    private static object? _settingsFor;

    // Requires: main thread; the settings are read from the loaded records once per record source and fall back to the defaults without one.
    private static EssentialDownSettings Settings()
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

    // Invariant: this is the only driver of essential-down recovery and knock expiry; without it a downed essential actor would stay unable to talk for good.
    public override void _Process(double delta)
    {
        if (!State.Timed) return;
        var settings = State.IsEssentialDown ? Settings() : EssentialDownSettings.Default;
        State.Tick((float)delta, settings.RecoverSeconds, settings.RegainFraction);
    }

    public override void _EnterTree() => State.Died += OnDied;

    public override void _ExitTree() => State.Died -= OnDied;

    public void RestoreDead()
    {
        State.RestoreDead();
        FreezeDead(GetParent());
        ActorRagdoll.Settle(GetParent());
    }

    public static void RestoreAlive(Node3D puppet)
    {
        var combat = Of(puppet);
        bool wasDead = !NpcPuppetMeta.IsAlive(puppet) || combat?.State.IsDead == true;
        puppet.SetMeta(NpcPuppetMeta.AliveMeta, true);
        puppet.GetNodeOrNull<StaticBody3D>(NpcPickBody.BodyName)?.SetCollisionLayerValue(PhysicsLayers.CombatActor, true);
        if (wasDead)
        {
            combat?.State.RestoreAlive();
            ActorRagdoll.Reset(puppet);
            puppet.GetNodeOrNull<FurniturePlayback>(FurniturePlayback.NodeName)?.Reset();
            if (puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is { } locomotion) locomotion.Tree.Active = true;
            if (puppet.GetNodeOrNull<AnimationPlayer>("IdlePlayer") is { } idle) idle.Play(NpcIdle.ClipName);
        }
        NpcPickBody.RefitToStanding(puppet);
    }

    private static void SilenceDead(Node puppet)
    {
        if (puppet.GetNodeOrNull<NpcVoice>(NpcVoice.NodeName) is { } voice) voice.Stop();
        if (puppet.GetNodeOrNull<NpcFacing>(NpcFacing.NodeName) is { } facing) facing.Cancel();
    }

    private static void FreezeDead(Node puppet)
    {
        puppet.SetMeta(NpcPuppetMeta.AliveMeta, false);
        puppet.GetNodeOrNull<StaticBody3D>(NpcPickBody.BodyName)?.SetCollisionLayerValue(PhysicsLayers.CombatActor, false);
        foreach (var player in puppet.FindChildren("*", "AnimationPlayer", true, false)) ((AnimationPlayer)player).Stop();
        foreach (var tree in puppet.FindChildren("*", "AnimationTree", true, false)) ((AnimationTree)tree).Active = false;
    }

    private void OnDied(ActorState state)
    {
        var puppet = GetParent();
        FreezeDead(puppet);
        NpcDialogue.EndFor(puppet);
        SilenceDead(puppet);
        GD.Print($"[Combat] {puppet.Name} died; stub, the clip set has no death clip, so it stops where it stands.");
        SettlerAssignments.Current.SettlerGone(Identity.RefKey);
        SettlerCommands.EndFor(puppet);
        EmitSignal(SignalName.Died, state.Killer ?? "");
        Killed?.Invoke(this, state.Killer);
        if (GodotObject.IsInstanceValid(puppet)) ActorRagdoll.Begin(puppet);
    }
}

public static class ActorCombatTarget
{
    public static IEffectTarget Of(ActorCombat combat) =>
        new ActorStateTarget(combat.State, null, () => GodotObject.IsInstanceValid(combat));
}
