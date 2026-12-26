using System;
using System.Collections.Generic;
using System.Linq;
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
            var staggerSeconds = live is not null && live.StaggerClock.State != StaggerState.Normal
                ? (float)Math.Max(0.0, live.StaggerClock.PhaseLeftSeconds)
                : 0f;
            double? deathTime = null;
            if (!alive)
            {
                if (puppet.HasMeta("fo4_death_time"))
                    deathTime = puppet.GetMeta("fo4_death_time").AsDouble();
                else if (double.IsFinite(AutosaveCellResetHost.NowGameHours) && AutosaveCellResetHost.NowGameHours >= 0)
                {
                    deathTime = AutosaveCellResetHost.NowGameHours;
                    puppet.SetMeta("fo4_death_time", deathTime.Value);
                }
            }
            float? savedScale = puppet.HasMeta("fo4_runtime_scale") ? puppet.GetMeta("fo4_runtime_scale").AsSingle() : null;
            int? actorLevel = puppet.HasMeta("fo4_actor_level") ? puppet.GetMeta("fo4_actor_level").AsInt32() : null;
            bool looted = puppet.HasMeta("fo4_looted") && puppet.GetMeta("fo4_looted").AsBool();
            var pkg = puppet.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName)?.CaptureProgress();
            string? packageId = pkg?.Id;
            int? packageProc = pkg?.Phase;
            double? packageElapsed = pkg?.Elapsed;
            if (packageId is null && puppet.HasMeta("fo4_saved_package_id"))
            {
                packageId = puppet.GetMeta("fo4_saved_package_id").AsString();
                packageProc = puppet.HasMeta("fo4_saved_package_proc") ? puppet.GetMeta("fo4_saved_package_proc").AsInt32() : null;
                packageElapsed = puppet.HasMeta("fo4_saved_package_elapsed") ? puppet.GetMeta("fo4_saved_package_elapsed").AsDouble() : null;
            }
            states.Add(new NpcActorState(
                refKeyMeta.AsString(), baseKeyMeta.AsString(),
                transform.Origin.X, transform.Origin.Y, transform.Origin.Z, q.X, q.Y, q.Z, q.W,
                NpcPuppetMeta.IsEnabled(puppet), alive, live?.Health, life.ToString())
            {
                CellLocal = true,
                PlayerDamage = live?.PlayerDamage ?? 0f,
                Unconscious = live?.Unconscious == true,
                Knock = live is not null ? (int)live.Knock : 0,
                Stagger = staggerSeconds,
                Killer = live?.Killer,
                NoBleedoutRecovery = live?.NoBleedoutRecovery == true,
                CanSpeakWhenDown = live?.CanSpeakWhenDown == true,
                HasMutated = live?.HasMutated == true,
                SeveredParts = ActorCombat.Of(puppet)?.SeveredPartTypes is { Count: > 0 } severed ? severed.OrderBy(p => p).ToArray() : null,
                DeathTime = deathTime,
                Scale = savedScale is { } s && float.IsFinite(s) && s > 0f ? s : null,
                ActorLevel = actorLevel is { } lvl && lvl >= 1 ? lvl : null,
                Looted = looted,
                PackageId = packageId,
                PackageProcedure = packageProc,
                PackageElapsed = packageElapsed,
            });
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
            if (state.Scale is { } scale && float.IsFinite(scale) && scale > 0f)
            {
                target.SetMeta("fo4_runtime_scale", scale);
                target.Scale = new Vector3(scale, scale, scale);
            }
            if (state.ActorLevel is { } actorLevel && actorLevel >= 1)
                target.SetMeta("fo4_actor_level", actorLevel);
            if (state.Looted)
                target.SetMeta("fo4_looted", true);
            if (!state.Alive && state.DeathTime is { } deathTime && double.IsFinite(deathTime) && deathTime >= 0)
                target.SetMeta("fo4_death_time", deathTime);
            else if (state.Alive && target.HasMeta("fo4_death_time"))
                target.RemoveMeta("fo4_death_time");
            if (!string.IsNullOrEmpty(state.PackageId))
            {
                target.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName)?.RestoreProgress(state.PackageId, state.PackageProcedure ?? 0, state.PackageElapsed ?? 0.0);
            }
            else
            {
                if (target.HasMeta("fo4_saved_package_id")) target.RemoveMeta("fo4_saved_package_id");
                if (target.HasMeta("fo4_saved_package_proc")) target.RemoveMeta("fo4_saved_package_proc");
                if (target.HasMeta("fo4_saved_package_elapsed")) target.RemoveMeta("fo4_saved_package_elapsed");
            }
            ApplyLifeState(target, state);
            applied++;
        }
        if (puppets.GetParent() is { } parent && GodotObject.IsInstanceValid(parent)
            && parent.GetNodeOrNull<NpcCrowdBudget>(NpcCrowdBudget.NodeName) is { } budget)
        {
            if (budget.FocusOverride != null) budget.Evaluate();
            else NpcCrowdBudget.EvaluateAll();
        }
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
            if (ActorCombat.Of(target)?.State is { } live)
            {
                live.RestorePlayerDamage(state.PlayerDamage);
                if (state.Health is { } health && Enum.TryParse<ActorLife>(state.Life, out var life))
                    live.RestoreHealth(health, life);
                live.RestoreSaveFields(state.Unconscious, state.Knock, state.Stagger, state.NoBleedoutRecovery, state.CanSpeakWhenDown, state.HasMutated);
                if (live.KnockedDown && target.IsInsideTree())
                    ActorCombatPuppet.BeginRagdoll(target);
            }
            if (state.SeveredParts is { Count: > 0 })
                ActorRagdollDismemberment.RestoreSeveredPartsSilent(target, state.SeveredParts);
            return;
        }
        target.SetMeta(NpcPuppetMeta.AliveMeta, false);
        target.GetNodeOrNull<StaticBody3D>(NpcPickBody.BodyName)?.SetCollisionLayerValue(PhysicsLayers.CombatActor, false);
        if (ActorCombat.Of(target) is { } combat)
        {
            combat.RestoreDead(state.Killer);
            combat.State.RestoreSaveFields(false, 0, 0f, state.NoBleedoutRecovery, state.CanSpeakWhenDown, state.HasMutated);
        }
        ActorRagdollDismemberment.ResetSeveredState(target);
        if (state.SeveredParts is { Count: > 0 })
            ActorRagdollDismemberment.RestoreSeveredPartsSilent(target, state.SeveredParts);
    }
}
