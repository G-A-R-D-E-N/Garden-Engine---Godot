using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Trade;
using NpcAiDataRecord = Radicle.Interop.NpcAiDataRecord;

namespace OpenCommonwealth;

public partial class NpcAggroRadius : Node
{
    public const string NodeName = "NpcAggroRadius";

    private ActorDetection _detection = null!;
    private NpcAiDataRecord _ai = null!;
    private double _elapsed;
    private bool _watching;
    private Node3D? _queued;

    internal static void Attach(Node3D puppet, ActorDetection detection)
    {
        if (puppet.HasNode(NodeName)) return;
        if (!ServicesNpcCombatRuntimePort.TryReadAiData(detection.Observer.NpcKey, out var ai,
                ex => GardenLog.Warn($"NpcAggroRadius AIDT read failed: {ex.Message}"))
            || ai is not { AggroRadiusBehavior: not 0 }) return;
        puppet.AddChild(new NpcAggroRadius { Name = NodeName, _detection = detection, _ai = ai });
    }

    public override void _PhysicsProcess(double delta)
    {
        _elapsed += delta;
        var self = _detection.Observer.Node;
        if (!GodotObject.IsInstanceValid(self) || _elapsed < NpcCrowdBudget.ScaledInterval(self, _detection.Interval)) return;
        _elapsed = 0;
        Scan(self);
    }

    private void Scan(Node3D self)
    {
        if (!ActorDetection.IsActive(_detection.Combat, self) || !NpcCrowdBudget.IsActive(self))
        {
            StopWatching(self);
            return;
        }
        if ((_detection.AggroTarget ?? _detection.ForcedTarget ?? _detection.ParkedTarget) is not null) return;
        var (intruder, step) = Nearest(self);
        if (intruder is null || !MayReact(self))
        {
            StopWatching(self);
            return;
        }
        if (step == AggroRadiusStep.Attack)
        {
            StopWatching(self);
            _queued = intruder.Node;
            _detection.EngageRadius(intruder.RefKey);
            return;
        }
        _watching = ActorIkModifier.SetLookAt(self, intruder.Node);
        NpcAnimation.TurnTo(self, intruder.Node.GlobalPosition, out _);
    }

    internal bool StillAttacks(Node3D self, ActorIdentity intruder) =>
        ReferenceEquals(intruder.Node, _queued) && MayReact(self) && Reach(intruder, Distance(self, intruder)) == AggroRadiusStep.Attack;

    private static float Distance(Node3D self, ActorIdentity other) =>
        (float)self.GlobalPosition.DistanceTo(other.Node.GlobalPosition) * WorldScale.Fo4UnitsPerMeter;

    private AggroRadiusStep Reach(ActorIdentity other, float distance)
    {
        if (!NpcPuppetMeta.IsEnabled(other.Node) || (other.Kind == ActorKind.Player && PlayerHealth.Current is { Health: <= 0 }))
            return AggroRadiusStep.None;
        var reached = AggroRadiusRules.Step(distance, _ai.WarnRadius, _ai.WarnAttackRadius, _ai.AttackRadius);
        if (reached == AggroRadiusStep.None) return reached;
        if (ActorCombat.Of(other.Node) is { State.IsDead: true } or { State.Unconscious: true } || !Provokes(other)) return AggroRadiusStep.None;
        return reached;
    }

    private void StopWatching(Node3D self)
    {
        if (_watching) ActorIkModifier.SetLookAt(self, null);
        _watching = false;
    }

    private (ActorIdentity?, AggroRadiusStep) Nearest(Node3D self)
    {
        ActorIdentity? nearest = null;
        var step = AggroRadiusStep.None;
        float best = float.PositiveInfinity;
        if (ActorRegistry.Player is { } player) Consider(player);
        foreach (var other in ActorRegistry.Npcs()) Consider(other);
        return (nearest, step);

        void Consider(ActorIdentity other)
        {
            if (other.RefKey == _detection.Observer.RefKey || !GodotObject.IsInstanceValid(other.Node)
                || !other.Node.IsInsideTree()) return;
            float distance = Distance(self, other);
            if (distance >= best) return;
            var reached = Reach(other, distance);
            if (reached == AggroRadiusStep.None) return;
            (nearest, step, best) = (other, reached, distance);
        }
    }

    private bool Provokes(ActorIdentity other)
    {
        var judged = other.Kind == ActorKind.Npc && IsTeammate(other) ? ActorRegistry.Player ?? other : other;
        var relation = ActorRelations.Source.Between(_detection.Observer, judged);
        return AggroRadiusRules.Provokes(judged.Kind == ActorKind.Player, relation == ActorRelation.Enemy, relation == ActorRelation.Neutral);
    }

    private bool MayReact(Node3D self)
    {
        if (IsTeammate(_detection.Observer)) return false;
        if (self.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName)?.Current is not { } package) return true;
        return !package.IgnoreCombat && AggroRadiusRules.PackageAllows(InterruptFlags(package.Id));
    }

    private static int? InterruptFlags(string packageId) =>
        ServicesNpcCombatRuntimePort.TryReadPackageInterrupts(packageId, out var flags,
            ex => GardenLog.Warn($"NpcAggroRadius package read failed: {ex.Message}"))
            ? flags : null;

    private static bool IsTeammate(ActorIdentity actor) =>
        ContainerLedger.Current.Companions.IsTeammate(actor.RefKey, ScriptRuntimeAccess.Of(actor.Node)?.Teammates.IsTeammate(actor.RefKey) == true);
}
