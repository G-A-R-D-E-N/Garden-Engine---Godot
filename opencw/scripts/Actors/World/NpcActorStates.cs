using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Physics;

namespace OpenCommonwealth;

public sealed record ActorApplyReport(int Applied, IReadOnlyList<string> Missing, IReadOnlyList<string> Mismatched);

public static class NpcActorStates
{
    public static List<NpcActorState> Capture(Node puppets)
    {
        var states = new List<NpcActorState>();
        if (!GodotObject.IsInstanceValid(puppets)) return states;
        for (int i = 0, count = puppets.GetChildCount(); i < count; i++)
        {
            if (puppets.GetChild(i) is not Node3D puppet || !GodotObject.IsInstanceValid(puppet) || puppet.IsQueuedForDeletion()
                || !puppet.HasMeta(NpcPuppetMeta.RefKeyMeta))
                continue;
            var transform = puppet.IsInsideTree() ? puppet.GlobalTransform : puppet.Transform;
            var q = transform.Basis.GetRotationQuaternion();
            var live = ActorCombat.Of(puppet)?.State;
            var alive = NpcPuppetMeta.IsAlive(puppet) && live?.IsDead != true;
            var life = !alive ? ActorLife.Dead : live?.IsEssentialDown == true ? ActorLife.EssentialDown : ActorLife.Alive;
            using var refKeyMeta = puppet.GetMeta(NpcPuppetMeta.RefKeyMeta);
            using var baseKeyMeta = puppet.GetMeta(NpcPuppetMeta.BaseKeyMeta, "");
            states.Add(new NpcActorState(
                refKeyMeta.AsString(), baseKeyMeta.AsString(),
                transform.Origin.X, transform.Origin.Y, transform.Origin.Z, q.X, q.Y, q.Z, q.W,
                NpcPuppetMeta.IsEnabled(puppet), alive, live?.Health, life.ToString()));
        }
        return states;
    }

    public static ActorApplyReport Apply(Node puppets, IEnumerable<NpcActorState> states)
    {
        if (!GodotObject.IsInstanceValid(puppets))
            return new ActorApplyReport(0, Array.Empty<string>(), Array.Empty<string>());
        var byRef = new Dictionary<string, Node3D>(StringComparer.Ordinal);
        for (int i = 0, count = puppets.GetChildCount(); i < count; i++)
        {
            if (puppets.GetChild(i) is Node3D puppet && GodotObject.IsInstanceValid(puppet) && !puppet.IsQueuedForDeletion()
                && puppet.HasMeta(NpcPuppetMeta.RefKeyMeta))
            {
                using var refKeyMeta = puppet.GetMeta(NpcPuppetMeta.RefKeyMeta);
                byRef[refKeyMeta.AsString()] = puppet;
            }
        }

        int applied = 0;
        var missing = new List<string>();
        var mismatched = new List<string>();
        foreach (var state in states)
        {
            if (!byRef.TryGetValue(state.RefKey, out var target)) { missing.Add(state.RefKey); continue; }
            using var targetBaseMeta = target.GetMeta(NpcPuppetMeta.BaseKeyMeta, "");
            if (targetBaseMeta.AsString() != state.BaseKey) { mismatched.Add(state.RefKey); continue; }
            var rotation = new Quaternion(state.Qx, state.Qy, state.Qz, state.Qw);
            var currentTransform = target.IsInsideTree() ? target.GlobalTransform : target.Transform;
            var scale = currentTransform.Basis.Scale;
            var basis = new Basis(rotation.LengthSquared() > 0 ? rotation.Normalized() : Quaternion.Identity)
                * new Basis(new Vector3(scale.X, 0, 0), new Vector3(0, scale.Y, 0), new Vector3(0, 0, scale.Z));
            var updated = new Transform3D(basis, new Vector3(state.X, state.Y, state.Z));
            if (target.IsInsideTree()) target.GlobalTransform = updated;
            else target.Transform = updated;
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
        if (puppets.GetParent() is { } parent && GodotObject.IsInstanceValid(parent))
            parent.GetNodeOrNull<NpcCrowdBudget>(NpcCrowdBudget.NodeName)?.Evaluate();
        return new ActorApplyReport(applied, missing, mismatched);
    }
}
