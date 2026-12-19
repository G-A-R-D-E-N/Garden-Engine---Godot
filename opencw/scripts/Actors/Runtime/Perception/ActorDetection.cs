using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Physics;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public partial class ActorDetection : Node
{
    public const string NodeName = "ActorDetection";
    public static readonly NodePath NodePath = new(NodeName);

    [Signal] public delegate void AggroStartedEventHandler(string targetRefKey);

    [Export] public float Range = PerceptionProfile.DefaultSightRange;
    [Export] public float EyeHeight = PerceptionMath.EyeHeight;
    [Export] public float TargetHeight = PerceptionMath.TargetHeight;
    [Export] public double Interval = PerceptionMath.SightInterval;
    [Export] public float FieldOfView = PerceptionProfile.OmniFovDegrees;

    private double _elapsed;
    private TickStepClamper? _tickSteps;

    internal ITickStepService TickSteps => _tickSteps ??= new TickStepClamper { Config = UnifiedPlayRuntimeHost.ReadTickConfig() };

    private const int MaxNpcRaysPerScan = 4;
    private Godot.Collections.Array<Rid>? _detectionOwnColliders;
    private PhysicsRayQueryParameters3D? _rayQuery;
    private long _detectionColliderStamp;
    private ActorPerception? _cachedPerception;
    private PackageRunner? _cachedPackages;
    private int _npcScanCursor;

    public ActorIdentity Observer { get; private set; } = null!;
    public ActorCombat Combat { get; private set; } = null!;
    public IRelationSource? Relations { get; set; }
    public string? AggroTarget { get; private set; }
    public string? ForcedTarget { get; private set; }
    internal string? ParkedTarget { get; private set; }
    internal string? AssistFrom { get; private set; }
    internal bool ScanForced { get; private set; }
    internal string? EstablishedTarget => _forcedPending && AssistFrom is not null ? null : AggroTarget;
    private bool _forcedPending;
    private bool? _unaggressive;
    private ActorIdentity? _alerted;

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
        ActorCombat.Hit += OnHit;
    }

    public override void _ExitTree()
    {
        SetPhysicsProcess(false);
        ActorCombat.Hit -= OnHit;
        base._ExitTree();
    }

    private void OnHit(ActorCombat combat, ActorIdentity? source, string? weapon, OpenCommonwealth.Services.Papyrus.Actors.ActorBodyPart? part, float? mitigated, bool partDamageAlreadyMultiplied)
    {
        if (combat != Combat || source is null || source.RefKey == Observer.RefKey) return;
        if ((ForcedTarget ?? AggroTarget) is { } held && ActorRegistry.Find(held) is { } still && !IsDead(still)) return;
        if (!IsActive(Combat, Observer.Node) || IsDead(source)) return;
        if ((Relations ?? ActorRelations.Source).Between(Observer, source) is ActorRelation.Ally or ActorRelation.Friend) return;
        Engage(source.RefKey);
        FaceTarget(source);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            ReleaseOwnColliders();
            _rayQuery?.Dispose();
            _rayQuery = null;
        }
        base._Notification(what);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (Observer is null || !GodotObject.IsInstanceValid(Observer.Node)) return;
        if (Combat is { State.Life: ActorLife.Dead })
        {
            AggroTarget = null;
            return;
        }
        if (!TickSteps.TryClamp(delta, out delta)) return;
        _elapsed += delta;
        if (_elapsed < NpcCrowdBudget.ScaledInterval(Observer.Node, Interval)) return;
        _elapsed = 0;
        Evaluate();
    }

    public void ClearAggro()
    {
        AggroTarget = ForcedTarget = ParkedTarget = AssistFrom = null;
        ScanForced = false;
        _forcedPending = false;
        _alerted = null;
    }

    public void Engage(string targetKey)
    {
        AggroTarget = ForcedTarget = targetKey;
        ParkedTarget = AssistFrom = null;
        ScanForced = false;
        _forcedPending = true;
        _alerted = null;
        EmitSignal(SignalName.AggroStarted, targetKey);
    }

    internal void EngageAssist(string attackerKey)
    {
        Engage(attackerKey);
        AssistFrom = attackerKey;
    }

    internal void EngageScan(string foeKey)
    {
        Engage(foeKey);
        ScanForced = true;
    }

    internal void Alert(ActorIdentity target)
    {
        Engage(target.RefKey);
        _alerted = target;
    }

    private bool AlertLapsed(ActorIdentity held) =>
        _alerted is { } order
        && (order.Node != held.Node || (Relations ?? ActorRelations.Source).Between(Observer, held) is ActorRelation.Ally or ActorRelation.Friend);

    internal (string? AssistFrom, bool Scan, ActorIdentity? Alerted) OrderBasis => (AssistFrom, ScanForced, _alerted);

    internal void Park(string? fighting, string? forced, (string? AssistFrom, bool Scan, ActorIdentity? Alerted)? basis = null)
    {
        if (basis is { } held) (AssistFrom, ScanForced, _alerted) = held;
        ParkedTarget = fighting;
        ForcedTarget = forced;
        if (forced != AssistFrom) AssistFrom = null;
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
        if (TryKeepHeldAggro()) return true;
        var player = ActorRegistry.Player;
        if (TryAssistPlayer(player)) return true;
        var perception = PerceptionOf(self);
        if (ActorPerception.CachedPackagesOf(self, ref _cachedPackages) is { Current.IgnoreCombat: true })
        {
            if (player is not null) perception?.ConsumeAlertFor(player.RefKey);
            return false;
        }
        return (player is not null && TryAggroPlayer(player, perception)) || TryAggroNpc();
    }

    private bool TryKeepHeldAggro()
    {
        if ((ForcedTarget ?? AggroTarget) is not { } held) return false;
        if (ActorRegistry.Find(held) is { } still && !IsDead(still) && !AlertLapsed(still))
        {
            AggroTarget = held;
            return true;
        }
        ClearAggro();
        return false;
    }

    private bool TryAssistPlayer(ActorIdentity? player)
    {
        if (player is null || !IsPresent(player) || TeammateAssist.FoeOf(this, player) is not { } foe) return false;
        EngageScan(foe);
        return true;
    }

    private bool TryAggroPlayer(ActorIdentity player, ActorPerception? perception)
    {
        if (!IsPresent(player) || !IsEnemy(player)) return false;
        if (perception is not null && perception.ConsumeAlertFor(player.RefKey)) return Aggro(player);
        if (perception is not null && ActorPerception.IsTargetSneaking(player)) return false;
        return InRange(player) && Sees(player) && Aggro(player);
    }

    private bool TryAggroNpc()
    {
        if (StartsNoFights()) return false;
        var npcs = ActorRegistry.Npcs();
        int count = npcs.Length;
        if (count == 0) return false;
        var self = Observer.Node;
        var eye = Eye;
        var forward = -self.GlobalBasis.Z;
        float rangeSq = Range * Range;
        int start = _npcScanCursor % count;
        int raysCast = 0;
        for (int step = 0; step < count; step++)
        {
            int idx = (start + step) % count;
            var other = npcs[idx];
            if (other.RefKey == Observer.RefKey || !GodotObject.IsInstanceValid(other.Node) || !other.Node.IsInsideTree()) continue;
            var aim = AimAt(other);
            if (eye.DistanceSquaredTo(aim) > rangeSq) continue;
            var combat = ActorCombat.Of(other.Node);
            if (combat is { State.IsDead: true } or { State.Unconscious: true } || !IsEnemy(other)) continue;
            if (!PerceptionMath.InFieldOfView(eye, forward, aim, FieldOfView)) continue;
            raysCast++;
            if (CanSeeCached(self, eye, aim, other.Node))
            {
                _npcScanCursor = (idx + 1) % count;
                return Aggro(other);
            }
            if (raysCast >= MaxNpcRaysPerScan)
            {
                _npcScanCursor = (idx + 1) % count;
                return false;
            }
        }
        _npcScanCursor = 0;
        return false;
    }

    private bool StartsNoFights() => NpcCombatRuntimePort.Current.ScriptedAggression(this, Observer.RefKey) is { } scripted
        ? scripted <= NpcCombatProfile.Unaggressive
        : (_unaggressive ??= NpcCombatRuntimePort.Current.IsUnaggressive(Observer.NpcKey));

    private static bool IsPresent(ActorIdentity target) =>
        GodotObject.IsInstanceValid(target.Node) && target.Node.IsInsideTree() && !IsDead(target);

    private bool IsEnemy(ActorIdentity target) =>
        (Relations ?? ActorRelations.Source).Between(Observer, target) == ActorRelation.Enemy;

    private Vector3 Eye => Observer.Node.GlobalPosition + Vector3.Up * EyeHeight;

    private Vector3 AimAt(ActorIdentity target) => target.Node.GlobalPosition + Vector3.Up * TargetHeight;

    private bool InRange(ActorIdentity target) => Eye.DistanceTo(AimAt(target)) <= Range;

    private bool Sees(ActorIdentity target)
    {
        var self = Observer.Node;
        var eye = Eye;
        var aim = AimAt(target);
        return PerceptionMath.InFieldOfView(eye, -self.GlobalBasis.Z, aim, FieldOfView)
            && CanSeeCached(self, eye, aim, target.Node);
    }

    private bool CanSeeCached(Node3D self, Vector3 eye, Vector3 aim, Node3D target)
    {
        if (!GodotObject.IsInstanceValid(self) || !GodotObject.IsInstanceValid(target)
            || self.GetWorld3D() is not { } world || world.DirectSpaceState is not { } space)
            return false;
        var query = _rayQuery ??= new PhysicsRayQueryParameters3D();
        query.From = eye;
        query.To = aim;
        query.Exclude = DetectionOwnColliders(self);
        using var hit = space.IntersectRay(query);
        if (hit.Count == 0) return true;
        using var colliderVar = hit["collider"];
        return colliderVar.AsGodotObject() is Node collider && (collider == target || target.IsAncestorOf(collider));
    }

    private bool Aggro(ActorIdentity target)
    {
        AggroTarget = target.RefKey;
        FaceTarget(target);
        EmitSignal(SignalName.AggroStarted, target.RefKey);
        return true;
    }

    private void FaceTarget(ActorIdentity target)
    {
        if (GodotObject.IsInstanceValid(target.Node) && target.Node.IsInsideTree())
            NpcAnimation.TurnTo(Observer.Node, target.Node.GlobalPosition, out _);
    }

    internal static bool IsActive(ActorCombat? combat, Node3D? self) =>
        combat is not null && combat.State.Life == ActorLife.Alive && !combat.State.Unconscious && self is not null && GodotObject.IsInstanceValid(self) && self.IsInsideTree() && NpcPuppetMeta.IsEnabled(self);

    internal static bool IsDead(ActorIdentity actor) => GodotObject.IsInstanceValid(actor.Node) && ActorCombat.Of(actor.Node)?.State.IsDead == true;

    private ActorPerception? PerceptionOf(Node3D self)
    {
        if (_cachedPerception is { } cached && GodotObject.IsInstanceValid(cached))
            return cached;
        _cachedPerception = self.GetNodeOrNull<ActorPerception>(ActorPerception.NodeName);
        return _cachedPerception;
    }

    private Godot.Collections.Array<Rid> DetectionOwnColliders(Node3D self)
    {
        long stamp = ActorPerception.CurrentColliderVersion(self);
        if (ColliderCachePolicy.CanReuse(_detectionOwnColliders is not null, _detectionColliderStamp, stamp))
            return _detectionOwnColliders!;
        ReleaseOwnColliders();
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

    private void ReleaseOwnColliders()
    {
        ((Godot.Collections.Array?)_detectionOwnColliders)?.Dispose();
        _detectionOwnColliders = null;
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

    private static PhysicsRayQueryParameters3D? s_staticRayQuery;
    private static readonly StringName ColliderKey = new("collider");

    internal static bool CanSee(Node3D self, Vector3 eye, Vector3 aim, Node3D target, Godot.Collections.Array<Rid> own)
    {
        if (!GodotObject.IsInstanceValid(self) || !GodotObject.IsInstanceValid(target)
            || self.GetWorld3D() is not { } world || world.DirectSpaceState is not { } space)
            return false;
        var query = s_staticRayQuery ??= new PhysicsRayQueryParameters3D();
        query.From = eye;
        query.To = aim;
        query.CollisionMask = uint.MaxValue;
        query.Exclude = own;
        using var hit = space.IntersectRay(query);
        if (hit.Count == 0) return true;
        using var colliderVar = hit[ColliderKey];
        return colliderVar.AsGodotObject() is Node collider && (collider == target || target.IsAncestorOf(collider));
    }

    internal static bool HasClearRay(Node3D self, Vector3 eye, Vector3 aim, Godot.Collections.Array<Rid> own)
    {
        if (!GodotObject.IsInstanceValid(self) || self.GetWorld3D()?.DirectSpaceState is not { } space)
            return false;
        var query = s_staticRayQuery ??= new PhysicsRayQueryParameters3D();
        query.From = eye;
        query.To = aim;
        query.CollisionMask = uint.MaxValue;
        query.Exclude = own;
        using var hit = space.IntersectRay(query);
        return hit.Count == 0;
    }
}
