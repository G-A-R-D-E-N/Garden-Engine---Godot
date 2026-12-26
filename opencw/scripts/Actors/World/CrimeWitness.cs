using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public sealed class CrimeWitnessService : IWitnessSource
{
    private readonly Func<string, string, string?> _factionOfActor;
    private readonly Func<string, IReadOnlyList<string>> _memberFactions;
    private readonly Func<string, string, bool>? _isGuard;

    public CrimeWitnessService(Func<string, string, string?> factionOfActor, Func<string, IReadOnlyList<string>> memberFactions,
        Func<string, string, bool>? isGuard = null)
    {
        _factionOfActor = factionOfActor ?? throw new ArgumentNullException(nameof(factionOfActor));
        _memberFactions = memberFactions ?? throw new ArgumentNullException(nameof(memberFactions));
        _isGuard = isGuard;
    }

    /* Requires: main thread. Evaluates witness candidates using FOV and continuous visual/sound detection rather than an omni-directional raycast. */
    public IReadOnlyList<WitnessCandidate> Candidates()
    {
        var candidates = new List<WitnessCandidate>();
        var player = ActorRegistry.Player;
        if (player is null || !GodotObject.IsInstanceValid(player.Node) || !player.Node.IsInsideTree()) return candidates;
        Vector3 aim = player.Node.GlobalPosition + Vector3.Up * PerceptionMath.TargetHeight;
        bool sneaking = ActorPerception.IsTargetSneaking(player);
        var sightRules = PerceptionSettings.Sight;
        foreach (var actor in ActorRegistry.Npcs())
        {
            var node = actor.Node;
            if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree()) continue;
            var detection = node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName);
            var perception = node.GetNodeOrNull<ActorPerception>(ActorPerception.NodeName);
            double range = detection?.Range ?? PerceptionProfile.DefaultSightRange;
            Vector3 eye = node.GlobalPosition + Vector3.Up * (detection?.EyeHeight ?? PerceptionMath.EyeHeight);
            double distance = eye.DistanceTo(aim);
            bool alive = NpcPuppetMeta.IsAlive(node) && NpcPuppetMeta.IsEnabled(node) && ActorCombat.Of(node)?.State.IsDead != true;
            bool asleep = node.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName) is { IsAsleep: true };
            bool heardOrAlert = perception is not null && (perception.HasNoticed(player.RefKey) || perception.IsAlert);
            bool inFov = sightRules is not null
                ? SightSensor.InView(sightRules, node, player.Node)
                : PerceptionMath.InFieldOfView(eye, -node.GlobalBasis.Z, aim, detection?.FieldOfView ?? PerceptionProfile.DefaultFovDegrees);
            bool detectedBySight = alive && !asleep && distance <= range && inFov && (sightRules is not null
                ? (SightSensor.Strength(actor, player, detection, perception, ActorDetection.Colliders(node)) ?? 0f) > 0f
                : ActorDetection.CanSee(node, eye, aim, player.Node));
            bool lineOfSight = detectedBySight
                || (alive && !asleep && distance <= range && heardOrAlert && ActorDetection.CanSee(node, eye, aim, player.Node));
            string? faction = null;
            IReadOnlyList<string> factions = [];
            var baseKey = NpcPuppetMeta.BaseKeyOf(node);
            var resolvedBase = baseKey.Length > 0 ? baseKey : actor.BaseKey;
            if (lineOfSight)
            {
                faction = _factionOfActor(actor.RefKey, resolvedBase);
                if (faction is not null) factions = _memberFactions(actor.RefKey);
            }
            bool unnoticed = sneaking
                && (detection?.RadiusStartPending == true || !string.Equals(detection?.AggroTarget, player.RefKey, StringComparison.OrdinalIgnoreCase))
                && perception is not null
                && !perception.HasNoticed(player.RefKey);
            bool guard = _isGuard?.Invoke(actor.RefKey, resolvedBase) ?? true;
            candidates.Add(new WitnessCandidate(actor.RefKey, alive, asleep, distance, range, lineOfSight, faction)
            {
                PlayerUnnoticed = unnoticed,
                Factions = factions,
                IsGuard = guard,
            });
        }
        return candidates;
    }

    /* Requires: main thread. */
    public IReadOnlyList<WitnessCandidate> Helpers(string raiser)
    {
        var helpers = new List<WitnessCandidate>();
        var player = ActorRegistry.Player;
        if (player is null || !GodotObject.IsInstanceValid(player.Node) || !player.Node.IsInsideTree()) return helpers;
        if (ActorRegistry.Find(raiser)?.Node is not { } alarm || !GodotObject.IsInstanceValid(alarm) || !alarm.IsInsideTree()) return helpers;
        if (!PlayRecordAccess.TryReadActiveRecords(records =>
            {
                var reader = new RadicleRecordReader(records);
                return (Near: GmstSettings.Int(reader, "iCrimeAlarmRecDistance"), Door: GmstSettings.Int(reader, "iCrimeAlarmLowRecDistance"));
            }, out var radius, ex => GD.PushWarning($"Crime alarm distance read failed: {ex.Message}"))
            || radius.Near is not { } near) return helpers;
        float reach = near * WorldScale.Fo4ToGodot;
        float doorReach = (radius.Door ?? 0) * WorldScale.Fo4ToGodot;
        var doors = player.Node.GetTree().GetNodesInGroup("teleport_doors").OfType<Node3D>()
            .Where(door => door.GlobalPosition.DistanceTo(alarm.GlobalPosition) <= reach).ToList();
        foreach (var actor in ActorRegistry.Npcs())
        {
            var node = actor.Node;
            if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree()) continue;
            float distance = (float)node.GlobalPosition.DistanceTo(player.Node.GlobalPosition);
            if (distance > reach && !doors.Any(door => door.GlobalPosition.DistanceTo(node.GlobalPosition) <= doorReach)) continue;
            if (!NpcPuppetMeta.IsAlive(node) || !NpcPuppetMeta.IsEnabled(node) || ActorCombat.Of(node)?.State.IsDead == true) continue;
            if (node.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName) is { IsAsleep: true }) continue;
            if (node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName)?.AggroTarget is not null
                || node.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName) is { Brain.Engaged: true }) continue;
            if (ContainerLedger.Current.Companions.IsTeammate(actor.RefKey, NpcPuppetMeta.TeammatePredicate(node)?.Invoke(actor.RefKey) == true)) continue;
            var baseKey = NpcPuppetMeta.BaseKeyOf(node);
            var resolvedBase = baseKey.Length > 0 ? baseKey : actor.BaseKey;
            var faction = _factionOfActor(actor.RefKey, resolvedBase);
            bool guard = _isGuard?.Invoke(actor.RefKey, resolvedBase) ?? true;
            helpers.Add(new WitnessCandidate(actor.RefKey, true, false, distance, reach, false, faction)
            {
                Factions = _memberFactions(actor.RefKey),
                IsGuard = guard,
            });
        }
        return helpers;
    }
}
