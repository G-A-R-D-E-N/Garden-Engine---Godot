using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Physics;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public partial class ActorDetection : Node
{
    public const string NodeName = "ActorDetection";

    [Signal] public delegate void AggroStartedEventHandler(string targetRefKey);

    [Export] public float Range = PerceptionProfile.DefaultSightRange;
    [Export] public float EyeHeight = PerceptionMath.EyeHeight;
    [Export] public float TargetHeight = PerceptionMath.TargetHeight;
    [Export] public double Interval = PerceptionMath.SightInterval;
    [Export] public float FieldOfView = PerceptionProfile.OmniFovDegrees;

    private double _elapsed;
    private TickStepClamper? _tickSteps;

    internal ITickStepService TickSteps => _tickSteps ??= new TickStepClamper { Config = UnifiedPlayRuntimeHost.ReadTickConfig() };

    private Godot.Collections.Array<Rid>? _detectionOwnColliders;
    private long _detectionColliderStamp;

    public ActorIdentity Observer { get; private set; } = null!;
    public ActorCombat Combat { get; private set; } = null!;
    public IRelationSource? Relations { get; set; }
    public string? AggroTarget { get; private set; }
    public string? ForcedTarget { get; private set; }
    internal string? ParkedTarget { get; private set; }
    private bool _forcedPending;

    internal int Scans { get; private set; }

    public static ActorDetection Attach(Node3D puppet, ActorIdentity observer, ActorCombat combat)
    {
        if (puppet.GetNodeOrNull<ActorDetection>(NodeName) is { } existing) return existing;
        var detection = new ActorDetection { Name = NodeName, Observer = observer, Combat = combat };
        detection._elapsed = detection.Interval * (NpcPuppetMeta.SeedFor(observer.RefKey) % 1000) / 1000.0;
        puppet.AddChild(detection);
        return detection;
    }

    public override void _EnterTree()
    {
        base._EnterTree();
        SetPhysicsProcess(true);
    }

    public override void _ExitTree()
    {
        SetPhysicsProcess(false);
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
            _detectionOwnColliders = null;
        base._Notification(what);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (Observer is null || !GodotObject.IsInstanceValid(Observer.Node)) return;
        if (!TickSteps.TryClamp(delta, out delta)) return;
        _elapsed += delta;
        if (_elapsed < NpcCrowdBudget.ScaledInterval(Observer.Node, Interval)) return;
        _elapsed = 0;
        Evaluate();
    }

    public void ClearAggro()
    {
        AggroTarget = ForcedTarget = ParkedTarget = null;
        _forcedPending = false;
    }

    public void Engage(string targetKey)
    {
        AggroTarget = ForcedTarget = targetKey;
        ParkedTarget = null;
        _forcedPending = true;
        EmitSignal(SignalName.AggroStarted, targetKey);
    }

    internal void Park(string? fighting, string? forced)
    {
        ParkedTarget = fighting;
        ForcedTarget = forced;
        _forcedPending = forced is not null && forced != fighting;
    }

    internal string? Unpark()
    {
        var parked = ParkedTarget;
        ParkedTarget = null;
        AggroTarget ??= parked;
        return parked;
    }

    internal bool TakeForcedStart()
    {
        var pending = _forcedPending;
        _forcedPending = false;
        return pending;
    }

    public bool Evaluate()
    {
        if (Observer is null || !IsActive(Combat, Observer.Node) || !NpcCrowdBudget.IsActive(Observer.Node))
        {
            AggroTarget = null;
            return false;
        }
        var self = Observer.Node;
        Scans++;
        var player = ActorRegistry.Player;
        if ((ForcedTarget ?? AggroTarget) is { } held)
        {
            // TODO: a held aggro ends only when the target dies or leaves the registry; losing sight and distance rules belong to Radicle (phase6-radicle.md).
            if (ActorRegistry.Find(held) is { } still && !IsDead(still))
            {
                AggroTarget = held;
                return true;
            }
            ClearAggro();
        }
        if (player is null || !GodotObject.IsInstanceValid(player.Node) || !player.Node.IsInsideTree() || IsDead(player)) return false;

        Vector3 eye = self.GlobalPosition + Vector3.Up * EyeHeight;
        Vector3 aim = player.Node.GlobalPosition + Vector3.Up * TargetHeight;
        if (eye.DistanceTo(aim) > Range) return false;
        if (!PerceptionMath.InFieldOfView(eye, -self.GlobalBasis.Z, aim, FieldOfView)) return false;
        if ((Relations ?? ActorRelations.Source).Between(Observer, player) != ActorRelation.Enemy) return false;
        if (!CanSee(self, eye, aim, player.Node, DetectionOwnColliders(self))) return false;

        AggroTarget = player.RefKey;
        EmitSignal(SignalName.AggroStarted, player.RefKey);
        return true;
    }

    internal static bool IsActive(ActorCombat? combat, Node3D? self) =>
        combat is not null && combat.State.Life == ActorLife.Alive && !combat.State.Unconscious && self is not null && GodotObject.IsInstanceValid(self) && self.IsInsideTree() && NpcPuppetMeta.IsEnabled(self);

    internal static bool IsDead(ActorIdentity actor) => GodotObject.IsInstanceValid(actor.Node) && ActorCombat.Of(actor.Node)?.State.IsDead == true;

    private Godot.Collections.Array<Rid> DetectionOwnColliders(Node3D self)
    {
        long stamp = SubtreeColliderStamp(self);
        if (ColliderCachePolicy.CanReuse(_detectionOwnColliders is not null, _detectionColliderStamp, stamp))
            return _detectionOwnColliders!;
        _detectionOwnColliders = Colliders(self);
        _detectionColliderStamp = stamp;
        return _detectionOwnColliders;
    }

    internal static long SubtreeColliderStamp(Node node)
    {
        long stamp = 17L;
        AccumulateSubtreeColliderStamp(node, ref stamp);
        return stamp;
    }

    private static void AccumulateSubtreeColliderStamp(Node node, ref long stamp)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        if (node is CollisionObject3D)
            stamp = unchecked((stamp * 31L) ^ (long)node.GetInstanceId());
        int count = node.GetChildCount();
        stamp = unchecked((stamp * 31L) + count);
        for (int i = 0; i < count; i++)
            AccumulateSubtreeColliderStamp(node.GetChild(i), ref stamp);
    }

    internal static Godot.Collections.Array<Rid> Colliders(Node3D self)
    {
        var own = new Godot.Collections.Array<Rid>();
        CollectSelfColliders(self, own);
        return own;
    }

    private static void CollectSelfColliders(Node node, Godot.Collections.Array<Rid> own)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        if (node is CollisionObject3D body) own.Add(body.GetRid());
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
            CollectSelfColliders(node.GetChild(i), own);
    }

    internal static bool CanSee(Node3D self, Vector3 eye, Vector3 aim, Node3D target) => CanSee(self, eye, aim, target, Colliders(self));

    internal static bool CanSee(Node3D self, Vector3 eye, Vector3 aim, Node3D target, Godot.Collections.Array<Rid> own)
    {
        if (!GodotObject.IsInstanceValid(self) || !GodotObject.IsInstanceValid(target)
            || self.GetWorld3D() is not { } world || world.DirectSpaceState is not { } space)
            return false;
        using var query = PhysicsRayQueryParameters3D.Create(eye, aim);
        query.Exclude = own;
        using var hit = space.IntersectRay(query);
        if (hit.Count == 0) return true;
        using var colliderVar = hit["collider"];
        return colliderVar.AsGodotObject() is Node collider && (collider == target || target.IsAncestorOf(collider));
    }

    internal static bool HasClearRay(Node3D self, Vector3 eye, Vector3 aim, Godot.Collections.Array<Rid> own)
    {
        var query = PhysicsRayQueryParameters3D.Create(eye, aim);
        query.Exclude = own;
        return self.GetWorld3D().DirectSpaceState.IntersectRay(query).Count == 0;
    }
}
