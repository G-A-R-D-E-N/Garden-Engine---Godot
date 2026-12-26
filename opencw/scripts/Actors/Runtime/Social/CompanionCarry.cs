using System.Collections.Generic;
using System.Linq;
using System;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Ui.Records;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public static class CompanionCarry
{
    public const string NodeName = CompanionCarryService.NodeName;
    public const string BudgetName = CompanionCarryService.BudgetName;
    public const float RespawnGraceSeconds = CompanionCarryService.RespawnGraceSeconds;
    public const float RespawnRetrySeconds = CompanionCarryService.RespawnRetrySeconds;
    public const float PendingTimeoutSeconds = CompanionCarryService.PendingTimeoutSeconds;
    public const int PlaceAttempts = CompanionCarryService.PlaceAttempts;
    public const int SettleFrames = CompanionCarryService.SettleFrames;

    private static readonly CompanionCarryService Service = new(() => ContainerLedger.Current.Companions.Current);

    static CompanionCarry() => ContainerLedger.Current.Companions.Released += SavedSpawns.SettleReleased;

    public static Node3D? Holder => Service.Holder;
    public static void Ensure(SceneTree tree, PuppetBuilder build) => Service.Ensure(tree, build);
    public static bool SkipsMarker(string markerRefKey) => Service.SkipsMarker(markerRefKey);
    public static bool Rescue(Node scope, bool pending, bool clearHolder = true) => Service.Rescue(scope, pending, clearHolder);
    public static void KeepPending() => Service.KeepPending();
    public static void Arrived(Node3D player) => Service.Arrived(player);
    public static void Heading(string? cell) => Service.Heading(cell);
    public static void ScriptMoved(Node3D node) => Service.ScriptMoved(node);
    internal static void Tick(double delta) => Service.Tick(delta);
}

public delegate Node3D? PuppetBuilder(string npcKey, string baseKey, string refKey, ulong seed, string name, Node puppetParent, Transform3D at, bool dynamic);

public sealed class CompanionCarryService
{
    public const string NodeName = "CompanionPuppets";
    public const string BudgetName = "CompanionCrowdBudget";
    public const float RespawnGraceSeconds = 2f;
    public const float RespawnRetrySeconds = 30f;
    public const float PendingTimeoutSeconds = 10f;
    public const int PlaceAttempts = 60;
    public const int SettleFrames = 5;
    internal const float MaxCompanionSnapVerticalGapMeters = 2.5f;

    private readonly Func<CompanionEntry?> _currentCompanion;

    public CompanionCarryService(Func<CompanionEntry?> currentCompanion) => _currentCompanion = currentCompanion ?? throw new ArgumentNullException(nameof(currentCompanion));

    private CompanionCarryNode? _holder;
    private Node3D? _pending;
    private readonly List<Node3D> _pendingFollowers = new();
    private Node3D? _arrived;
    private readonly HashSet<string> _followers = new(StringComparer.OrdinalIgnoreCase);
    private float _pendingSeconds;
    private int _attempts;
    private float _missingSeconds;
    private float _retrySeconds;
    private string? _gaveUp;
    private PuppetBuilder? _build;
    private string? _heading;

    public Node3D? Holder => _holder != null && GodotObject.IsInstanceValid(_holder) ? _holder : null;

    /* Requires: main thread; the holder joins the tree root deferred because adding to the root during scene setup fails. */
    public void Ensure(SceneTree tree, PuppetBuilder build)
    {
        _build = build;
        if (Holder != null) return;
        var holder = new CompanionCarryNode { Name = NodeName, Service = this };
        _holder = holder;
        Callable.From(() =>
        {
            if (GodotObject.IsInstanceValid(holder) && !holder.IsInsideTree() && GodotObject.IsInstanceValid(tree) && GodotObject.IsInstanceValid(tree.Root))
                tree.Root.AddChild(holder);
        }).CallDeferred();
    }

    // A companion waiting at a spot respawns there, so their editor marker must not spawn them too.
    public bool SkipsMarker(string markerRefKey) =>
        CompanionFollowRules.SkipsMarker(markerRefKey,
            _currentCompanion() is { Spot: not null } waiting && waiting.RefKey == markerRefKey
            || markerRefKey.Length > 0 && ActorRegistry.Find(markerRefKey) is { } present
            && GodotObject.IsInstanceValid(present.Node) && present.Node.IsInsideTree());

    public void Heading(string? cell) => _heading = cell;

    public bool Rescue(Node scope, bool pending, bool clearHolder = true)
    {
        if (Holder is not { } holder || !holder.IsInsideTree()) return false;
        var (puppet, carries) = ResolvePrimaryCompanion();
        bool barred = Barred(_heading);
        carries &= !barred;
        var carried = new List<Node3D>();
        var followers = new List<string>();
        if (carries && puppet != null) carried.Add(puppet);
        if (!barred) CollectCarriedNpcs(scope, holder, puppet, carried, followers);
        if (pending && clearHolder) FreeChildren(holder, carried);
        if (carried.Count == 0) return false;
        ReparentAndArmPending(scope, holder, carried, puppet, carries, pending);
        if (pending)
        {
            _followers.Clear();
            _followers.UnionWith(followers);
        }
        return true;
    }

    private (Node3D? Puppet, bool Carries) ResolvePrimaryCompanion()
    {
        var entry = _currentCompanion();
        if (entry is not null
            && NetSessionController.Active is { IsNetworked: true } net
            && net.CompanionOwners.TryGetOwner(entry.RefKey, out var owner))
        {
            var localId = net.Client is { LocalPlayerId.IsValid: true } c ? c.LocalPlayerId : PlayerId.Primary;
            if (owner != localId) return (null, false);
        }
        var candidate = entry == null ? null : ActorRegistry.Find(entry.RefKey)?.Node;
        var puppet = candidate != null && GodotObject.IsInstanceValid(candidate) ? candidate : null;
        if (puppet == null) return (null, false);
        bool alive = NpcPuppetMeta.IsAlive(puppet);
        if (!alive && entry != null) _gaveUp = entry.RefKey;
        return (puppet, CompanionFollowRules.Carries(entry, entry!.RefKey, alive));
    }

    private void CollectCarriedNpcs(Node scope, Node3D holder, Node3D? primary, List<Node3D> carried, List<string> followers)
    {
        foreach (var actor in ActorRegistry.Npcs())
        {
            if (actor.Node == primary || !GodotObject.IsInstanceValid(actor.Node) || !actor.Node.IsInsideTree()) continue;
            if (!NpcPuppetMeta.IsAlive(actor.Node)) continue;
            if (CompanionPackDriver.IsWaiting(scope, actor.RefKey)) continue;
            if (!FollowsPlayer(scope, actor) && !AwaitsPlacement(holder, actor)) continue;
            if (actor.Node.GetParent() != holder && !scope.IsAncestorOf(actor.Node)) continue;
            carried.Add(actor.Node);
            followers.Add(actor.RefKey);
        }
    }

    private bool AwaitsPlacement(Node3D holder, ActorIdentity actor) =>
        actor.Node.GetParent() == holder && _followers.Contains(actor.RefKey)
        && (ReadBoolMeta(actor.Node, CompanionFollower.PendingMeta) || actor.Node.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName)?.Current is null);

    // Invariant: read before the reparent, which stops the package runner and clears its package.
    private static bool FollowsPlayer(Node scope, ActorIdentity actor)
    {
        if (ScriptRuntimeAccess.Of(scope) is PapyrusRuntime rt && rt.Teammates.IsTeammate(actor.RefKey))
            return true;
        if (actor.Node.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName)?.Current?.Led is not { } led
            || PackageAnchorResolver.AnchorRefKey(actor.RefKey, led, scope) is not { } key) return false;
        return LiveFactionOwner.IsPlayer(RuntimeFormKey.Normalize(key) ?? key);
    }

    private void ReparentAndArmPending(Node scope, Node3D holder, List<Node3D> carried, Node3D? primary, bool carries, bool pending)
    {
        if (pending) ReleaseBatch();
        foreach (var node in carried)
        {
            if (node.GetParent() != holder)
            {
                if (!scope.IsAncestorOf(node)) continue;
                node.Reparent(holder, true);
            }
            if (pending) node.SetMeta(CompanionFollower.PendingMeta, true);
        }
        if (!pending) return;
        _pending = carries ? primary : carried[0];
        _pendingFollowers.Clear();
        foreach (var node in carried)
            if (node != _pending) _pendingFollowers.Add(node);
        _arrived = null;
        _pendingSeconds = 0f;
        _attempts = 0;
    }

    public void KeepPending()
    {
        if (_pending != null && _arrived == null) _pendingSeconds = 0f;
    }

    public void Arrived(Node3D player)
    {
        _heading = null;
        if (_pending == null) return;
        _arrived = player;
        _attempts = -SettleFrames;
    }

    public void ScriptMoved(Node3D node)
    {
        if (_pending == null) return;
        _pendingFollowers.RemoveAll(follower => follower == node && ReleasePending(follower));
        if (_pending != node) return;
        ReleasePending(node);
        PromoteFollower();
        if (_pending == null) Settle();
    }

    private void ReleaseBatch()
    {
        if (_pending is { } primary) ReleasePending(primary);
        foreach (var node in _pendingFollowers) ReleasePending(node);
    }

    internal void Tick(double delta)
    {
        TickPending((float)delta);
        TickRespawn((float)delta);
    }

    private void TickPending(float delta)
    {
        if (_pending == null) return;
        if (!GodotObject.IsInstanceValid(_pending) || !_pending.IsInsideTree() || !ReadBoolMeta(_pending, CompanionFollower.PendingMeta))
        {
            Settle();
            return;
        }
        DropRevoked();
        if (_pending == null)
        {
            Settle();
            return;
        }
        _pendingSeconds += delta;
        if (_arrived == null && _pendingSeconds >= PendingTimeoutSeconds) _arrived = ActorRegistry.Player?.Node;
        if (_arrived == null) return;
        if (!GodotObject.IsInstanceValid(_arrived) || !_arrived.IsInsideTree())
        {
            Settle();
            return;
        }
        if (++_attempts <= 0) return;
        if (PlaceBeside(_arrived, _attempts >= PlaceAttempts)) Settle();
    }

    private void Settle()
    {
        _pending = null;
        _pendingFollowers.Clear();
        _arrived = null;
        _pendingSeconds = 0f;
        _attempts = 0;
    }

    private void DropRevoked()
    {
        _pendingFollowers.RemoveAll(node => !StillCarried(node) && ReleasePending(node));
        if (_pending is not { } primary || StillCarried(primary)) return;
        ReleasePending(primary);
        PromoteFollower();
    }

    private void PromoteFollower()
    {
        _pending = null;
        if (_pendingFollowers.Count == 0) return;
        _pending = _pendingFollowers[0];
        _pendingFollowers.RemoveAt(0);
    }

    private bool StillCarried(Node3D node)
    {
        if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree()) return false;
        using var refKeyMeta = node.GetMeta(NpcPuppetMeta.RefKeyMeta, "");
        var refKey = refKeyMeta.AsString();
        return !CompanionPackDriver.IsWaiting(node, refKey)
            && (_followers.Contains(refKey) || CompanionFollowRules.Carries(_currentCompanion(), refKey, alive: true));
    }

    private static bool ReleasePending(Node3D node)
    {
        if (GodotObject.IsInstanceValid(node)) node.RemoveMeta(CompanionFollower.PendingMeta);
        return true;
    }

    private static bool ReadBoolMeta(Node node, StringName key)
    {
        using var meta = node.GetMeta(key, false);
        return meta.AsBool();
    }

    private void FreeChildren(Node3D holder, List<Node3D>? keep)
    {
        for (int i = holder.GetChildCount() - 1; i >= 0; i--)
        {
            if (holder.GetChild(i) is not Node3D child) continue;
            if (keep is not null && keep.Contains(child)) continue;
            holder.RemoveChild(child);
            child.QueueFree();
        }
    }

    private bool PlaceBeside(Node3D player, bool force)
    {
        if (_pending is not { } puppet) return true;
        var followers = _pendingFollowers.Where(node => GodotObject.IsInstanceValid(node) && node.IsInsideTree()).Prepend(puppet).ToList();
        var spots = LineBehind(player, followers);
        if (spots is null && !force) return false;
        var yaw = player.GlobalRotation.Y;
        for (var i = 0; i < followers.Count; i++)
        {
            followers[i].GlobalPosition = spots?[i] ?? player.GlobalPosition;
            followers[i].GlobalRotation = followers[i].GlobalRotation with { Y = yaw };
            followers[i].RemoveMeta(CompanionFollower.PendingMeta);
        }
        return true;
    }

    private static Vector3[]? LineBehind(Node3D player, List<Node3D> followers)
    {
        if (player.GetWorld3D() is not { } world || !NavMapState.IsMapReady(world.NavigationMap)) return null;
        var along = CompanionFollowRules.LineDistances(RadiusOf(player), followers.Select(RadiusOf).ToArray(), Spacing());
        var yaw = (float)player.GlobalRotation.Y;
        var origin = player.GlobalPosition;
        var behind = origin + new Vector3(MathF.Sin(yaw), 0f, MathF.Cos(yaw)) * along[^1];
        var path = NavService.FindPath(world, origin, behind)
            .Select(point => new System.Numerics.Vector3((float)point.X, (float)point.Y, (float)point.Z)).ToArray();
        if (path.Length == 0) return null;
        return along.Select(distance => CompanionFollowRules.PointAlong(path, distance))
            .Select(point => new Vector3(point.X, point.Y, point.Z)).ToArray();
    }

    private static float RadiusOf(Node3D node) =>
        ((node as PlayerController)?._capsule
            ?? node.GetNodeOrNull(NpcPickBody.BodyName)?.GetNodeOrNull<CollisionShape3D>(NpcPickBody.ShapeName)?.Shape as CapsuleShape3D)?.Radius
        ?? NavProfile.MinRadiusMeters;

    private static float Spacing() =>
        PlayRecordAccess.TryReadRecords(records => GmstSettings.FloatOrNull(new RadicleRecordReader(records), "fFollowerSpacingAtDoors"),
            out var units, ex => GD.PushWarning($"Follower spacing read failed: {ex.Message}"))
            ? (units ?? 0f) * WorldScale.Fo4ToGodot : 0f;

    private static bool Barred(string? cell) =>
        cell is not null
        && PlayRecordAccess.TryReadRecords(records =>
            GameLoader.TryParseKey(cell, out var key) && records.Winner(key) is { } record && records.Info(record).Signature == "CELL"
            && Radicle.Interop.RecordFieldSchemaEx.ValueOf("CELL", "CELL\\Flags", CompanionFollowRules.BarredCellFlag) is { } mask
            && ((long)(records.Environment.Cell(record).Flags ?? 0) & mask) != 0,
            out var barred, ex => GD.PushWarning($"Follower cell read failed: {ex.Message}"))
        && barred;

    private void TickRespawn(float delta)
    {
        if (_retrySeconds > 0f) _retrySeconds -= delta;
        var entry = _currentCompanion();
        if (entry == null)
        {
            _missingSeconds = 0f;
            _retrySeconds = 0f;
            _gaveUp = null;
            return;
        }
        var found = ActorRegistry.Find(entry.RefKey);
        bool present = found is { } identity && GodotObject.IsInstanceValid(identity.Node) && identity.Node.IsInsideTree();
        if (present && !NpcPuppetMeta.IsAlive(found!.Node)) _gaveUp = entry.RefKey;
        var playerCell = entry.Spot is null || present ? null : PlayerCellLocation.CellKey();
        if (!CompanionFollowRules.NeedsRespawn(entry, present, ActorEnableState.StateOf(entry.RefKey) != false, playerCell))
        {
            _missingSeconds = 0f;
            return;
        }
        _missingSeconds += delta;
        if (_missingSeconds < RespawnGraceSeconds) return;
        _missingSeconds = 0f;
        if (entry.Spot is null && Barred(PlayerCellLocation.CellKey())) return;
        Respawn(entry);
    }

    private void Respawn(CompanionEntry entry)
    {
        if (_gaveUp == entry.RefKey || _retrySeconds > 0f || Holder is not { } holder || !holder.IsInsideTree()
            || ActorRegistry.Player?.Node is not { } player || !GodotObject.IsInstanceValid(player) || !player.IsInsideTree() || !player.CanProcess()) return;
        var at = entry.Spot is { } spot ? new Vector3(spot.X, spot.Y, spot.Z) : player.GlobalPosition;
        var puppet = _build?.Invoke(entry.BaseKey, entry.BaseKey, entry.RefKey, NpcPuppetMeta.SeedFor(entry.RefKey), "Companion",
            holder, new Transform3D(Basis.Identity, at), entry.RefKey.StartsWith(SpawnService.DynamicPrefix, StringComparison.Ordinal));
        if (puppet == null)
        {
            _retrySeconds = RespawnRetrySeconds;
            GD.Print($"[Companion] {entry.RefKey}: stub, could not respawn from base {entry.BaseKey}; retry in {RespawnRetrySeconds} s.");
            return;
        }
        if (entry.Spot is not null) return;
        puppet.SetMeta(CompanionFollower.PendingMeta, true);
        if (_pending is { } earlier) _pendingFollowers.Insert(0, earlier);
        else _followers.Clear();
        _pending = puppet;
        _arrived = player;
        _pendingSeconds = 0f;
        _attempts = 0;
    }
}

public partial class CompanionCarryNode : Node3D
{
    private const double AdoptSeconds = 1;
    private double _adoptIn = AdoptSeconds;

    internal CompanionCarryService Service { get; set; } = null!;

    public override void _Ready() => AddChild(new NpcCrowdBudget { Name = CompanionCarry.BudgetName, Puppets = this });

    public override void _Process(double delta)
    {
        Service?.Tick(delta);
        if ((_adoptIn -= delta) > 0) return;
        _adoptIn = AdoptSeconds;
        CompanionPackDriver.AdoptScriptFollower(ContainerLedger.Current.Companions);
    }
}

public partial class CompanionFollower : Node
{
    public const string NodeName = "CompanionFollower";
    public const string PendingMeta = "fo4_companion_pending";
    private const float RunSpeedFallback = 4.5f;
    private const float RetrySeconds = 1f;
    private const float GaitHoldSeconds = 1f;

    public ActorIdentity Actor { get; private set; } = null!;
    public NavProfile? Profile { get; private set; }
    public FollowTunables Tunables { get; set; } = FollowTunables.Default;

    private readonly CompanionFollowerLifecycle _lifecycle = new();
    private Node3D _puppet = null!;
    private NavWalker? _walker;

    static CompanionFollower() => NpcPuppetMeta.CompanionControlsOverride ??= Controls;

    private static StringName? _refKeyMetaSn;

    public static bool Controls(Node? puppet)
    {
        if (ContainerLedger.Current.Companions.Current is null || puppet == null || !GodotObject.IsInstanceValid(puppet)) return false;
        using var refKeyMeta = puppet.GetMeta(_refKeyMetaSn ??= new(NpcPuppetMeta.RefKeyMeta), "");
        string refKey = refKeyMeta.AsString();
        return CompanionFollowProcess.Controls(
            ContainerLedger.Current.Companions.IsCompanion(refKey),
            NpcPuppetMeta.IsSceneBound(puppet, refKey));
    }

    private static bool SceneBound(Node puppet)
    {
        using var refKeyMeta = puppet.GetMeta(NpcPuppetMeta.RefKeyMeta, "");
        return NpcPuppetMeta.IsSceneBound(puppet, refKeyMeta.AsString());
    }

    private static bool IsPending(Node puppet)
    {
        using var pendingMeta = puppet.GetMeta(PendingMeta, false);
        return pendingMeta.AsBool();
    }

    public static CompanionFollower Attach(Node3D puppet, ActorIdentity actor, NavProfile? profile = null)
    {
        if (puppet.GetNodeOrNull<CompanionFollower>(NodeName) is { } existing) return existing;
        var follower = new CompanionFollower { Name = NodeName, Actor = actor, Profile = profile };
        puppet.AddChild(follower);
        return follower;
    }

    private CompanionRoster? _hookedRoster;
    private bool _wasActive;

    public override void _EnterTree()
    {
        base._EnterTree();
        _puppet = GetParent() as Node3D ?? null!;
        _lifecycle.EnterTree(_puppet is not null);
        _hookedRoster = ContainerLedger.Current.Companions;
        _hookedRoster.Changed += OnCompanionsChanged;
        SyncProcessState();
    }

    public override void _ExitTree()
    {
        UnhookRoster();
        _wasActive = false;
        Release();
        _lifecycle.ExitTree();
        SetProcess(false);
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            UnhookRoster();
            _wasActive = false;
            Release();
            _lifecycle.Predelete();
        }
        base._Notification(what);
    }

    private void UnhookRoster()
    {
        if (_hookedRoster is not null)
        {
            _hookedRoster.Changed -= OnCompanionsChanged;
            _hookedRoster = null;
        }
    }

    private void OnCompanionsChanged()
    {
        if (GodotObject.IsInstanceValid(this) && IsInsideTree())
            SyncProcessState();
    }

    private void SyncProcessState()
    {
        bool hasPuppet = _puppet is not null && GodotObject.IsInstanceValid(_puppet);
        string? actorKey = Actor?.RefKey;
        string? currentKey = ContainerLedger.Current.Companions.Current?.RefKey;
        bool active = hasPuppet && actorKey is not null && (string.Equals(currentKey, actorKey, StringComparison.Ordinal) || _wasActive);
        SetProcess(active);
    }

    public override void _Process(double delta)
    {
        bool hasValidPuppet = _puppet is not null && GodotObject.IsInstanceValid(_puppet);
        var entry = hasValidPuppet && Actor is not null ? ContainerLedger.Current.Companions.Current : null;
        bool sceneBound = hasValidPuppet && entry is { } active && active.RefKey == Actor?.RefKey && SceneBound(_puppet!);
        var action = _lifecycle.BeginProcess(hasValidPuppet, Actor is not null, entry?.RefKey, Actor?.RefKey, sceneBound, (float)delta);
        if (action == CompanionProcessAction.Skip)
        {
            SyncProcessState();
            return;
        }
        if (action == CompanionProcessAction.ReleaseInactive)
        {
            _wasActive = false;
            Release();
            SyncProcessState();
            return;
        }
        if (action == CompanionProcessAction.YieldSceneBound)
        {
            _wasActive = true;
            YieldToCombat();
            return;
        }
        _wasActive = true;
        if (Actor is not null && hasValidPuppet)
        {
            CompanionPackDriver.SyncFavorFromOverlay(_puppet, Actor.RefKey);
            if (CompanionCommandHost.TickBleedoutAbandonment(_puppet, Actor.RefKey, delta))
            {
                SyncProcessState();
                return;
            }
            CompanionCommandHost.TickDogmeatAlerts(_puppet, Actor.RefKey);
        }
        StepActiveFollow(entry!);
    }

    private void StepActiveFollow(CompanionEntry held)
    {
        bool combatControls = NpcPuppetMeta.IsCombatControlling(_puppet);
        Node3D? player = ActorRegistry.Player?.Node;
        bool playerReady = player != null && GodotObject.IsInstanceValid(player) && player.IsInsideTree();
        bool movementBlocked = !NpcCrowdBudget.IsActive(_puppet) || IsPending(_puppet) || !playerReady
            || ActorCombat.Of(_puppet)?.State.IsEssentialDown == true;
        switch (CompanionFollowProcess.Phase(true, combatControls, movementBlocked, _lifecycle.CanRetry))
        {
        case CompanionFollowTick.YieldCombat:
            YieldToCombat();
            return;
        case CompanionFollowTick.YieldBlocked:
            Halt();
            Feed();
            return;
        case CompanionFollowTick.PlanFollow:
            if (Actor is not null && CompanionCommandHost.HasActiveCommandMove(Actor.RefKey))
            {
                Feed();
                return;
            }
            PlanFollowStep(held, player!);
            break;
        case CompanionFollowTick.WaitRetry:
            break;
        }
        Feed();
    }

    private void PlanFollowStep(CompanionEntry held, Node3D player)
    {
        float scale = WorldScale.Fo4UnitsPerMeter;
        var step = FollowPlanner.Step(ToUnits(_puppet.GlobalPosition, scale), ToUnits(player.GlobalPosition, scale),
            CompanionFollowRules.StateOf(held.State), CompanionFollowRules.StartUnits(held.Distance), _lifecycle.Clock, _lifecycle.Memory, Tunables);
        if (step.Action == FollowAction.GoTo) Go(step, scale);
        else
        {
            if (step.Action == FollowAction.Stop) Halt();
            _lifecycle.SetMemory(step.Memory);
        }
    }

    private static System.Numerics.Vector3 ToUnits(Vector3 meters, float scale) => new((float)(meters.X * scale), (float)(meters.Y * scale), (float)(meters.Z * scale));

    private void Go(FollowStep step, float scale)
    {
        if (!_lifecycle.ShouldDispatchGo(step, GaitHoldSeconds)) return;
        var goal = new Vector3(step.Memory.Goal.X / scale, step.Memory.Goal.Y / scale, step.Memory.Goal.Z / scale);
        if (!_puppet.IsInsideTree() || _puppet.GetWorld3D() is not { } world || !NavMapState.IsMapReady(world.NavigationMap))
        {
            Backoff();
            return;
        }
        var snapped = NavigationServer3D.MapGetClosestPoint(world.NavigationMap, goal);
        if (snapped.DistanceTo(goal) > PackageSnapDefaults.MaxMeters || Math.Abs(snapped.Y - goal.Y) > CompanionCarryService.MaxCompanionSnapVerticalGapMeters)
        {
            if (TryDoorTripToPlayer(step, goal))
            {
                _lifecycle.RecordGoDispatched(step);
                return;
            }
            Backoff();
            return;
        }
        var walker = NavService.WalkTo(_puppet, snapped, SpeedFor(step.Gait), Profile, PathOwner.Follow);
        if (walker == null)
        {
            Backoff();
            return;
        }
        if (_walker != walker)
        {
            if (_walker != null && GodotObject.IsInstanceValid(_walker)) _walker.Failed -= OnFailed;
            _walker = walker;
            walker.Failed += OnFailed;
        }
        _lifecycle.RecordGoDispatched(step);
    }

    private bool TryDoorTripToPlayer(FollowStep step, Vector3 goal)
    {
        var playerCell = PlayerCellLocation.CellKey();
        var puppetCell = NavService.CellKeyOfNode(_puppet);
        if (string.IsNullOrWhiteSpace(playerCell) || string.Equals(playerCell, puppetCell, System.StringComparison.OrdinalIgnoreCase)) return false;
        var arrivedAt = goal;
        return NpcDoorTrip.Ensure(_puppet).StartToCell(playerCell, arrivedAt, Profile, SpeedFor(step.Gait), OnDoorTripArrived, OnDoorTripFailed);
    }

    private void OnDoorTripArrived() => _lifecycle.SetMemory(FollowMemory.None);

    private void OnDoorTripFailed() => Backoff();

    private float SpeedFor(FollowGait gait)
    {
        var locomotion = _puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName);
        return gait == FollowGait.Run ? locomotion?.RunSpeed ?? RunSpeedFallback : locomotion?.WalkSpeed ?? NavWalker.DefaultSpeed;
    }

    private void OnFailed() => Backoff();

    private void Backoff() => _lifecycle.RecordBackoff(RetrySeconds);

    private void YieldToCombat()
    {
        _lifecycle.ClearMemory();
        if (_walker == null) return;
        if (GodotObject.IsInstanceValid(_walker))
        {
            if (_walker.Ownership.YieldFollow(_walker.Moving)) _walker.Stop();
            _walker.Failed -= OnFailed;
        }
        _walker = null;
    }

    private void Halt()
    {
        if (_walker != null && GodotObject.IsInstanceValid(_walker) && _walker.Moving && _walker.Ownership.Owner != PathOwner.Combat) _walker.Stop();
        _lifecycle.ClearMemory();
    }

    private void Release()
    {
        Halt();
        if (_puppet != null && GodotObject.IsInstanceValid(_puppet)) NpcDoorTrip.Of(_puppet)?.Stop();
        if (_walker != null && GodotObject.IsInstanceValid(_walker)) _walker.Failed -= OnFailed;
        _walker = null;
        if (_puppet != null && GodotObject.IsInstanceValid(_puppet) && _puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is { } locomotion)
            locomotion.SetVelocity(Vector3.Zero);
    }

    private void Feed()
    {
        if (_puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is not { } locomotion) return;
        locomotion.SetVelocity(_walker is { } walker && GodotObject.IsInstanceValid(walker) && walker.Moving ? new Vector3(walker.Speed, 0f, 0f) : Vector3.Zero);
    }
}
