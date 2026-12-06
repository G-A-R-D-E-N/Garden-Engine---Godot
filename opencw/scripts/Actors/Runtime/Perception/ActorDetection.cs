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

public partial class ActorDetection : Node
{
    public const string NodeName = "ActorDetection";

    [Signal] public delegate void AggroStartedEventHandler(string targetRefKey);

    // Constraint: range, eye height and interval are our own placeholders with no FO4 source (UNVERIFIED), see CodeNotes:Garden Engine/history/docs/code-notes/opencw.md.
    [Export] public float Range = PerceptionProfile.DefaultSightRange;
    [Export] public float EyeHeight = PerceptionMath.EyeHeight;
    [Export] public float TargetHeight = PerceptionMath.TargetHeight;
    [Export] public double Interval = PerceptionMath.SightInterval;
    [Export] public float FieldOfView = PerceptionProfile.OmniFovDegrees;

    private double _elapsed;

    public ActorIdentity Observer { get; private set; } = null!;
    public ActorCombat Combat { get; private set; } = null!;
    public IRelationSource? Relations { get; set; }
    public string? Target { get; private set; }

    internal int Scans { get; private set; }

    public static ActorDetection Attach(Node3D puppet, ActorIdentity observer, ActorCombat combat)
    {
        if (puppet.GetNodeOrNull<ActorDetection>(NodeName) is { } existing) return existing;
        var detection = new ActorDetection { Name = NodeName, Observer = observer, Combat = combat };
        detection._elapsed = detection.Interval * (NpcPuppetMeta.SeedFor(observer.RefKey) % 1000) / 1000.0;
        puppet.AddChild(detection);
        return detection;
    }

    public override void _PhysicsProcess(double delta)
    {
        _elapsed += delta;
        if (_elapsed < NpcCrowdBudget.ScaledInterval(Observer.Node, Interval)) return;
        _elapsed = 0;
        Evaluate();
    }

    public void ClearAggro() => Target = null;

    public bool Evaluate()
    {
        if (!IsActive(Combat, Observer.Node) || !NpcCrowdBudget.IsActive(Observer.Node))
        {
            Target = null;
            return false;
        }
        var self = Observer.Node;
        Scans++;
        var player = ActorRegistry.Player;
        if (Target is { } held)
        {
            // TODO: a held aggro ends only when the target dies or leaves the registry; losing sight and distance rules belong to Radicle (phase6-radicle.md).
            if (ActorRegistry.Find(held) is { } still && !IsDead(still)) return true;
            Target = null;
        }
        if (player is null || !GodotObject.IsInstanceValid(player.Node) || !player.Node.IsInsideTree() || IsDead(player)) return false;

        Vector3 eye = self.GlobalPosition + Vector3.Up * EyeHeight;
        Vector3 aim = player.Node.GlobalPosition + Vector3.Up * TargetHeight;
        if (eye.DistanceTo(aim) > Range) return false;
        if (!PerceptionMath.InFieldOfView(eye, -self.GlobalBasis.Z, aim, FieldOfView)) return false;
        if ((Relations ?? ActorRelations.Source).Between(Observer, player) != ActorRelation.Enemy) return false;
        if (!CanSee(self, eye, aim, player.Node)) return false;

        Target = player.RefKey;
        EmitSignal(SignalName.AggroStarted, player.RefKey);
        return true;
    }

    internal static bool IsActive(ActorCombat combat, Node3D? self) =>
        combat.State.Life == ActorLife.Alive && !combat.State.Unconscious && self is not null && GodotObject.IsInstanceValid(self) && self.IsInsideTree() && NpcPuppetMeta.IsEnabled(self);

    internal static bool IsDead(ActorIdentity actor) => ActorCombat.Of(actor.Node)?.State.IsDead == true;

    internal static Godot.Collections.Array<Rid> Colliders(Node3D self)
    {
        var own = new Godot.Collections.Array<Rid>();
        foreach (var body in self.FindChildren("*", "CollisionObject3D", true, false)) own.Add(((CollisionObject3D)body).GetRid());
        if (self is CollisionObject3D selfBody) own.Add(selfBody.GetRid());
        return own;
    }

    internal static bool CanSee(Node3D self, Vector3 eye, Vector3 aim, Node3D target) => CanSee(self, eye, aim, target, Colliders(self));

    internal static bool CanSee(Node3D self, Vector3 eye, Vector3 aim, Node3D target, Godot.Collections.Array<Rid> own)
    {
        var query = PhysicsRayQueryParameters3D.Create(eye, aim);
        query.Exclude = own;
        var hit = self.GetWorld3D().DirectSpaceState.IntersectRay(query);
        if (hit.Count == 0) return true;
        return hit["collider"].AsGodotObject() is Node collider && (collider == target || target.IsAncestorOf(collider));
    }
}

public static class NpcSnapshots
{
    public const string RaceFlagsPath = RaceView.FlagsPath;

    /* Requires: main thread; the race, ghost and loot reads reuse a held GameLoader.EnvLifetime read lock or take it. In combat = held aggro (ActorDetection only sets it for an enemy that sees the player); race flags are read for every living actor (the Talk gate), the ghost flag only while sneaking, items only for the dead, teammate from the SetPlayerTeammate native set or a companion roster member (not saved in the flag set); essential-down, knock, mount and rider from ActorCombat's ActorState (not saved, no puppet without one reads as neutral). */
    public static NpcSnapshot Read(Node3D reference, bool playerSneaking = false)
    {
        bool alive = NpcPuppetMeta.IsAlive(reference);
        string refKey = reference.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString();
        var state = ActorCombat.Of(reference)?.State;
        return new NpcSnapshot(
            alive,
            NpcPuppetMeta.IsEnabled(reference),
            reference.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName)?.Target is not null,
            reference.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName) is { } runner && Asleep(runner.Current, runner.Phase),
            () => DeadHasItems(reference),
            alive ? RaceFlags(reference) : null,
            ContainerLedger.Current.IsCaught(refKey),
            alive && playerSneaking && Ghost(reference),
            ContainerLedger.Current.Companions.IsTeammate(refKey, PapyrusRuntime.Find(reference)?.Teammates.IsTeammate(refKey) == true),
            EssentialDown: state?.IsEssentialDown == true,
            CanSpeakToEssentialDown: state?.CanSpeakWhenDown == true,
            KnockState: (int)(state?.Knock ?? ActorKnock.Normal),
            IsMount: state?.IsMount == true,
            HasRider: state?.Rider is not null);
    }

    public static bool Asleep(ActivePackage? package, PackagePhase phase) => package?.Kind == PackageProcedureKind.Sleep && phase == PackagePhase.Holding;

    public static string BaseKeyOf(Node3D reference) => NpcPuppetMeta.BaseKeyOf(reference);

    private static bool DeadHasItems(Node3D reference)
    {
        return PlayHost.TryReadRecords(records => ActorLoot.HasItems(new RadicleNpcInventoryRecords(records, PlayerLevelSource.Current, true), ContainerLedger.Current, reference.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString(), BaseKeyOf(reference)), out var hasItems, ex => GD.PushWarning($"NpcSnapshots.DeadHasItems record read failed: {ex.Message}")) ? hasItems : true;
    }

    /* Constraint: bit 29 of the NPC_ own ACBS flags, matched to Actor::GetGhost by name only (UNVERIFIED); unreadable reads as not a ghost. Requires: main thread; the read reuses a held GameLoader.EnvLifetime read lock. */
    private static bool Ghost(Node3D reference)
    {
        if (!GameLoader.TryParseKey(BaseKeyOf(reference), out RadicleKey npc)) return false;
        return PlayHost.TryReadRecords(records => records.Winner(npc) is { } record && NpcInteraction.IsGhost(records.Environment.NpcGameplay(record).ConfigurationFlags), out var ghost, ex => GD.PushWarning($"NpcSnapshots.Ghost record read failed: {ex.Message}")) && ghost;
    }

    /* Constraint: null (race unknown) reads as not pickpocketable and as talkable; the flags text is parsed as a plain integer like NPC_ TemplateFlags, UNVERIFIED against a real plugin. */
    private static uint? RaceFlags(Node3D reference)
    {
        if (!GameLoader.TryParseKey(BaseKeyOf(reference), out RadicleKey npc)) return null;
        return PlayHost.TryReadRecords(records => RadicleNpcRecords.For(records).FactsOf(npc).Race is { } race ? RaceView.Of(records, race)?.Flags : null, out var flags, ex => GD.PushWarning($"NpcSnapshots.RaceFlags record read failed: {ex.Message}")) ? flags : null;
    }
}
