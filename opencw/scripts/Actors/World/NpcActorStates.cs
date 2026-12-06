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
using Radicle.Interop;
using EffectOutcome = OpenCommonwealth.Services.Dialogue.EffectOutcome;
using RadicleKey = Radicle.Interop.FormKey;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public sealed record ActorApplyReport(int Applied, IReadOnlyList<string> Missing, IReadOnlyList<string> Mismatched);

public static class NpcActorStates
{
    public static List<NpcActorState> Capture(Node puppets)
    {
        var states = new List<NpcActorState>();
        foreach (var child in puppets.GetChildren())
        {
            if (child is not Node3D puppet || !puppet.HasMeta(NpcPuppetMeta.RefKeyMeta)) continue;
            var transform = puppet.GlobalTransform;
            var q = transform.Basis.GetRotationQuaternion();
            var live = ActorCombat.Of(puppet)?.State;
            var alive = NpcPuppetMeta.IsAlive(puppet) && live?.IsDead != true;
            var life = !alive ? ActorLife.Dead : live?.IsEssentialDown == true ? ActorLife.EssentialDown : ActorLife.Alive;
            states.Add(new NpcActorState(
                puppet.GetMeta(NpcPuppetMeta.RefKeyMeta).AsString(), puppet.GetMeta(NpcPuppetMeta.BaseKeyMeta, "").AsString(),
                transform.Origin.X, transform.Origin.Y, transform.Origin.Z, q.X, q.Y, q.Z, q.W,
                NpcPuppetMeta.IsEnabled(puppet), alive, live?.Health, life.ToString()));
        }
        return states;
    }

    public static ActorApplyReport Apply(Node puppets, IEnumerable<NpcActorState> states)
    {
        var byRef = new Dictionary<string, Node3D>(StringComparer.Ordinal);
        foreach (var child in puppets.GetChildren())
            if (child is Node3D puppet && puppet.HasMeta(NpcPuppetMeta.RefKeyMeta))
                byRef[puppet.GetMeta(NpcPuppetMeta.RefKeyMeta).AsString()] = puppet;

        int applied = 0;
        var missing = new List<string>();
        var mismatched = new List<string>();
        foreach (var state in states)
        {
            if (!byRef.TryGetValue(state.RefKey, out var target)) { missing.Add(state.RefKey); continue; }
            if (target.GetMeta(NpcPuppetMeta.BaseKeyMeta, "").AsString() != state.BaseKey) { mismatched.Add(state.RefKey); continue; }
            var rotation = new Quaternion(state.Qx, state.Qy, state.Qz, state.Qw);
            var scale = target.GlobalTransform.Basis.Scale;
            var basis = new Basis(rotation.LengthSquared() > 0 ? rotation.Normalized() : Quaternion.Identity)
                * new Basis(new Vector3(scale.X, 0, 0), new Vector3(0, scale.Y, 0), new Vector3(0, 0, scale.Z));
            target.GlobalTransform = new Transform3D(basis, new Vector3(state.X, state.Y, state.Z));
            target.SetMeta(NpcPuppetMeta.EnabledMeta, state.Enabled);
            if (state.Alive)
            {
                ActorCombat.RestoreAlive(target);
                if (state.Health is { } health && Enum.TryParse<ActorLife>(state.Life, out var life) && ActorCombat.Of(target)?.State is { } live)
                    live.RestoreHealth(health, life);
            }
            else
            {
                target.SetMeta(NpcPuppetMeta.AliveMeta, false);
                target.GetNodeOrNull<StaticBody3D>(NpcPickBody.BodyName)?.SetCollisionLayerValue(PhysicsLayers.CombatActor, false);
                ActorCombat.Of(target)?.RestoreDead();
            }
            applied++;
        }
        puppets.GetParent()?.GetNodeOrNull<NpcCrowdBudget>(NpcCrowdBudget.NodeName)?.Evaluate();
        return new ActorApplyReport(applied, missing, mismatched);
    }

}
