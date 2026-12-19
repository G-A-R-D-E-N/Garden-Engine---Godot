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
        var invCell = CellRootTransform(puppets).AffineInverse();
        for (int i = 0, count = puppets.GetChildCount(); i < count; i++)
        {
            if (puppets.GetChild(i) is not Node3D puppet || !GodotObject.IsInstanceValid(puppet) || puppet.IsQueuedForDeletion()
                || !puppet.HasMeta(NpcPuppetMeta.RefKeyMeta))
                continue;
            var worldTransform = puppet.IsInsideTree() ? puppet.GlobalTransform : puppet.Transform;
            var transform = puppet.IsInsideTree() ? invCell * worldTransform : worldTransform;
            var q = transform.Basis.GetRotationQuaternion();
            var live = ActorCombat.Of(puppet)?.State;
            var alive = NpcPuppetMeta.IsAlive(puppet) && live?.IsDead != true;
            var life = !alive ? ActorLife.Dead : live?.IsEssentialDown == true ? ActorLife.EssentialDown : ActorLife.Alive;
            using var refKeyMeta = puppet.GetMeta(NpcPuppetMeta.RefKeyMeta);
            using var baseKeyMeta = puppet.GetMeta(NpcPuppetMeta.BaseKeyMeta, "");
            states.Add(new NpcActorState(
                refKeyMeta.AsString(), baseKeyMeta.AsString(),
                transform.Origin.X, transform.Origin.Y, transform.Origin.Z, q.X, q.Y, q.Z, q.W,
                NpcPuppetMeta.IsEnabled(puppet), alive, live?.Health, life.ToString()) { CellLocal = true });
        }
        return states;
    }

    public static Quaternion SanitizeRotation(double qx, double qy, double qz, double qw)
    {
        if (!double.IsFinite(qx) || !double.IsFinite(qy) || !double.IsFinite(qz) || !double.IsFinite(qw))
            return Quaternion.Identity;
        var rotation = new Quaternion(qx, qy, qz, qw);
        var lenSq = rotation.LengthSquared();
        return double.IsFinite(lenSq) && lenSq > 0 ? rotation.Normalized() : Quaternion.Identity;
    }

    public static bool KeysMatch(string? a, string? b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public static ActorApplyReport Apply(Node puppets, IEnumerable<NpcActorState> states)
    {
        if (!GodotObject.IsInstanceValid(puppets))
            return new ActorApplyReport(0, Array.Empty<string>(), Array.Empty<string>());
        var byRef = IndexPuppetsByRef(puppets);

        var cellTransform = CellRootTransform(puppets);
        int applied = 0;
        var missing = new List<string>();
        var mismatched = new List<string>();
        foreach (var state in states)
        {
            if (!byRef.TryGetValue(state.RefKey, out var target)) { missing.Add(state.RefKey); continue; }
            using var targetBaseMeta = target.GetMeta(NpcPuppetMeta.BaseKeyMeta, "");
            if (!KeysMatch(targetBaseMeta.AsString(), state.BaseKey)) { mismatched.Add(state.RefKey); continue; }
            ApplySavedTransform(target, state, cellTransform);
            ApplyLifeState(target, state);
            applied++;
        }
        if (puppets.GetParent() is { } parent && GodotObject.IsInstanceValid(parent))
            parent.GetNodeOrNull<NpcCrowdBudget>(NpcCrowdBudget.NodeName)?.Evaluate();
        return new ActorApplyReport(applied, missing, mismatched);
    }

    private static Dictionary<string, Node3D> IndexPuppetsByRef(Node puppets)
    {
        var byRef = new Dictionary<string, Node3D>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0, count = puppets.GetChildCount(); i < count; i++)
        {
            if (puppets.GetChild(i) is Node3D puppet && GodotObject.IsInstanceValid(puppet) && !puppet.IsQueuedForDeletion()
                && puppet.HasMeta(NpcPuppetMeta.RefKeyMeta))
            {
                using var refKeyMeta = puppet.GetMeta(NpcPuppetMeta.RefKeyMeta);
                byRef[refKeyMeta.AsString()] = puppet;
            }
        }
        return byRef;
    }

    private static Transform3D CellRootTransform(Node puppets) =>
        puppets.GetParent() is Node3D cellRoot && GodotObject.IsInstanceValid(cellRoot) && cellRoot.IsInsideTree()
            ? cellRoot.GlobalTransform
            : Transform3D.Identity;

    private static void ApplySavedTransform(Node3D target, NpcActorState state, Transform3D cellTransform)
    {
        if (target.IsInsideTree()) target.GlobalTransform = SavedTransform(state, target.GlobalTransform, cellTransform);
        else target.Transform = SavedTransform(state, target.Transform, Transform3D.Identity);
        target.SetMeta(NpcPuppetMeta.EnabledMeta, state.Enabled);
    }

    public static Transform3D SavedTransform(NpcActorState state, Transform3D current, Transform3D cellTransform)
    {
        var scale = current.Basis.Scale;
        var basis = new Basis(SanitizeRotation(state.Qx, state.Qy, state.Qz, state.Qw))
            * new Basis(new Vector3(scale.X, 0, 0), new Vector3(0, scale.Y, 0), new Vector3(0, 0, scale.Z));
        var origin = double.IsFinite(state.X) && double.IsFinite(state.Y) && double.IsFinite(state.Z)
            ? new Vector3(state.X, state.Y, state.Z)
            : current.Origin;
        var saved = new Transform3D(basis, origin);
        return state.CellLocal ? cellTransform * saved : saved;
    }

    private static void ApplyLifeState(Node3D target, NpcActorState state)
    {
        if (state.Alive)
        {
            ActorCombat.RestoreAlive(target);
            if (state.Health is { } health && Enum.TryParse<ActorLife>(state.Life, out var life) && ActorCombat.Of(target)?.State is { } live)
                live.RestoreHealth(health, life);
            return;
        }
        target.SetMeta(NpcPuppetMeta.AliveMeta, false);
        target.GetNodeOrNull<StaticBody3D>(NpcPickBody.BodyName)?.SetCollisionLayerValue(PhysicsLayers.CombatActor, false);
        ActorCombat.Of(target)?.RestoreDead();
    }
}
