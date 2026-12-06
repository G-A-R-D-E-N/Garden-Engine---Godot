using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.Services;
using Radicle.Interop;
using CombatReaction = Radicle.Interop.Native.CombatReaction;
using NpcTemplateReason = Radicle.Interop.Native.NpcTemplateReason;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;
using PickpocketSkillRule = OpenCommonwealth.Services.Ui.Trade.PickpocketSkills;
using RadicleKey = Radicle.Interop.FormKey;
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

    public static Node3D? Holder => Service.Holder;
    public static void Ensure(SceneTree tree, PuppetBuilder build) => Service.Ensure(tree, build);
    public static bool SkipsMarker(string markerRefKey) => Service.SkipsMarker(markerRefKey);
    public static bool Rescue(Node scope, bool pending) => Service.Rescue(scope, pending);
    public static void Arrived(Node3D player) => Service.Arrived(player);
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

    private readonly Func<CompanionEntry?> _currentCompanion;

    public CompanionCarryService(Func<CompanionEntry?> currentCompanion) => _currentCompanion = currentCompanion ?? throw new ArgumentNullException(nameof(currentCompanion));

    private CompanionCarryNode? _holder;
    private Node3D? _pending;
    private readonly List<Node3D> _pendingFollowers = new();
    private Node3D? _arrived;
    private float _pendingSeconds;
    private int _attempts;
    private float _missingSeconds;
    private float _retrySeconds;
    private string? _gaveUp;
    private PuppetBuilder? _build;

    public Node3D? Holder => _holder != null && GodotObject.IsInstanceValid(_holder) ? _holder : null;

    /* Requires: main thread; the holder joins the tree root deferred because adding to the root during scene setup fails. */
    public void Ensure(SceneTree tree, PuppetBuilder build)
    {
        _build = build;
        if (Holder != null) return;
        var holder = new CompanionCarryNode { Name = NodeName, Service = this };
        _holder = holder;
        Callable.From(() => { if (GodotObject.IsInstanceValid(holder) && !holder.IsInsideTree()) tree.Root.AddChild(holder); }).CallDeferred();
    }

    public bool SkipsMarker(string markerRefKey) =>
        CompanionFollowRules.SkipsMarker(markerRefKey,
            markerRefKey.Length > 0 && ActorRegistry.Find(markerRefKey) is { } present && present.Node.IsInsideTree());

    public bool Rescue(Node scope, bool pending)
    {
        if (Holder is not { } holder || !holder.IsInsideTree()) return false;
        var entry = _currentCompanion();
        var puppet = entry == null ? null : ActorRegistry.Find(entry.RefKey)?.Node;
        bool alive = puppet != null && NpcPuppetMeta.IsAlive(puppet);
        if (puppet != null && !alive && entry != null) _gaveUp = entry.RefKey;
        bool carries = puppet != null && CompanionFollowRules.Carries(entry, entry!.RefKey, alive);
        var runtime = PlayHost.RuntimeOf(scope);
        var carried = new List<Node3D>();
        if (carries && puppet != null) carried.Add(puppet);
        foreach (var actor in ActorRegistry.Npcs())
        {
            if (actor.Node == puppet || !GodotObject.IsInstanceValid(actor.Node) || !actor.Node.IsInsideTree()) continue;
            if (!NpcPuppetMeta.IsAlive(actor.Node)) continue;
            bool isEscortOrFollower = runtime?.Teammates.IsTeammate(actor.RefKey) == true
                || actor.Node.GetNodeOrNull<CompanionFollower>(CompanionFollower.NodeName) is not null;
            if (!isEscortOrFollower) continue;
            if (actor.Node.GetParent() != holder && !scope.IsAncestorOf(actor.Node)) continue;
            carried.Add(actor.Node);
        }
        if (pending) FreeChildren(holder, carried);
        if (carried.Count == 0) return false;
        foreach (var node in carried)
        {
            if (node.GetParent() != holder)
            {
                if (!scope.IsAncestorOf(node)) continue;
                node.Reparent(holder, true);
            }
            if (pending) node.SetMeta(CompanionFollower.PendingMeta, true);
        }
        if (pending)
        {
            _pending = carries ? puppet : carried[0];
            _pendingFollowers.Clear();
            foreach (var node in carried)
                if (node != _pending) _pendingFollowers.Add(node);
            _arrived = null;
            _pendingSeconds = 0f;
            _attempts = 0;
        }
        return true;
    }

    public void Arrived(Node3D player)
    {
        if (_pending == null) return;
        _arrived = player;
        _attempts = -SettleFrames;
    }

    internal void Tick(double delta)
    {
        TickPending((float)delta);
        TickRespawn((float)delta);
    }

    private void TickPending(float delta)
    {
        if (_pending == null) return;
        if (!GodotObject.IsInstanceValid(_pending) || !_pending.IsInsideTree() || !_pending.GetMeta(CompanionFollower.PendingMeta, false).AsBool())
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

    private void FreeChildren(Node3D holder, IReadOnlyCollection<Node3D>? keep)
    {
        foreach (var child in holder.GetChildren().OfType<Node3D>().ToArray())
            if (keep is null || !keep.Contains(child))
            {
                holder.RemoveChild(child);
                child.QueueFree();
            }
    }

    private bool PlaceBeside(Node3D player, bool force)
    {
        if (_pending is not { } puppet) return true;
        var entry = _currentCompanion();
        float meters = CompanionFollowRules.PlaceUnits(entry?.Distance ?? 0, FollowTunables.Default) / WorldScale.Fo4UnitsPerMeter;
        var origin = player.GlobalPosition;
        var map = player.GetWorld3D().NavigationMap;
        var candidates = CompanionFollowRules.Candidates(new System.Numerics.Vector3((float)origin.X, (float)origin.Y, (float)origin.Z), (float)player.GlobalRotation.Y, meters).ToArray();
        Vector3? FindSlot(int offset)
        {
            for (var i = 0; i < candidates.Length; i++)
            {
                var candidate = candidates[(i + offset) % candidates.Length];
                var point = new Vector3(candidate.X, candidate.Y, candidate.Z);
                var snapped = NavigationServer3D.MapGetClosestPoint(map, point);
                if (snapped.DistanceTo(point) > PackageAnchorResolver.DefaultMaxSnapMeters) continue;
                return snapped;
            }
            return null;
        }
        var target = FindSlot(0);
        if (target == null && !force) return false;
        puppet.GlobalPosition = target ?? origin;
        puppet.RemoveMeta(CompanionFollower.PendingMeta);
        for (var i = 0; i < _pendingFollowers.Count; i++)
        {
            var follower = _pendingFollowers[i];
            if (!GodotObject.IsInstanceValid(follower) || !follower.IsInsideTree()) continue;
            follower.GlobalPosition = FindSlot(i + 1) ?? target ?? origin;
            follower.RemoveMeta(CompanionFollower.PendingMeta);
        }
        return true;
    }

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
        bool present = found is { } identity && identity.Node.IsInsideTree();
        if (present && !NpcPuppetMeta.IsAlive(found!.Node)) _gaveUp = entry.RefKey;
        if (!CompanionFollowRules.NeedsRespawn(entry, present, ActorEnableState.StateOf(entry.RefKey) != false))
        {
            _missingSeconds = 0f;
            return;
        }
        _missingSeconds += delta;
        if (_missingSeconds < RespawnGraceSeconds) return;
        _missingSeconds = 0f;
        Respawn(entry);
    }

    private void Respawn(CompanionEntry entry)
    {
        if (_gaveUp == entry.RefKey || _retrySeconds > 0f || Holder is not { } holder || !holder.IsInsideTree()
            || ActorRegistry.Player?.Node is not { } player || !GodotObject.IsInstanceValid(player) || !player.IsInsideTree() || !player.CanProcess()) return;
        var puppet = _build?.Invoke(entry.BaseKey, entry.BaseKey, entry.RefKey, NpcPuppetMeta.SeedFor(entry.RefKey), "Companion",
            holder, new Transform3D(Basis.Identity, player.GlobalPosition), false);
        if (puppet == null)
        {
            _retrySeconds = RespawnRetrySeconds;
            GD.Print($"[Companion] {entry.RefKey}: stub, could not respawn from base {entry.BaseKey}; retry in {RespawnRetrySeconds} s.");
            return;
        }
        puppet.SetMeta(CompanionFollower.PendingMeta, true);
        _pending = puppet;
        _arrived = player;
        _pendingSeconds = 0f;
        _attempts = 0;
    }
}

public partial class CompanionCarryNode : Node3D
{
    internal CompanionCarryService Service { get; set; } = null!;

    public override void _Ready() => AddChild(new NpcCrowdBudget { Name = CompanionCarry.BudgetName, Puppets = this });

    public override void _Process(double delta) => Service.Tick(delta);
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

    private Node3D _puppet = null!;
    private NavWalker? _walker;
    private FollowMemory _memory = FollowMemory.None;
    private FollowGait _gait;
    private float _clock;
    private float _gaitAt;
    private float _retryAt;
    private bool _wasActive;

    /* Requires: main thread; the roster is the ledger singleton's, read each frame and never subscribed to. */
    public static bool Controls(Node? puppet) =>
        puppet != null && GodotObject.IsInstanceValid(puppet)
        && CompanionFollowProcess.Controls(
            ContainerLedger.Current.Companions.IsCompanion(puppet.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString()), SceneBound(puppet));

    private static bool SceneBound(Node puppet) =>
        PapyrusRuntime.Find(puppet)?.SceneHost?.Overrides.Of(puppet.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString()) != null;

    public static CompanionFollower Attach(Node3D puppet, ActorIdentity actor, NavProfile? profile = null)
    {
        if (puppet.GetNodeOrNull<CompanionFollower>(NodeName) is { } existing) return existing;
        var follower = new CompanionFollower { Name = NodeName, Actor = actor, Profile = profile };
        puppet.AddChild(follower);
        return follower;
    }

    public override void _EnterTree()
    {
        _puppet = GetParent<Node3D>();
        _memory = FollowMemory.None;
        _wasActive = false;
        _retryAt = 0f;
    }

    public override void _ExitTree()
    {
        Release();
        _wasActive = false;
    }

    public override void _Process(double delta)
    {
        var entry = ContainerLedger.Current.Companions.Current;
        if (entry is not { } held || held.RefKey != Actor.RefKey)
        {
            if (_wasActive) Release();
            _wasActive = false;
            return;
        }
        _wasActive = true;
        if (CompanionFollowProcess.Phase(true, false, false, true, SceneBound(_puppet)) == CompanionFollowTick.YieldCombat)
        {
            YieldToCombat();
            return;
        }
        _clock += (float)delta;
        bool combatControls = NpcCombatDriver.Controls(_puppet);
        Node3D? player = ActorRegistry.Player?.Node;
        bool playerReady = player != null && GodotObject.IsInstanceValid(player) && player.IsInsideTree();
        bool movementBlocked = !NpcCrowdBudget.IsActive(_puppet) || _puppet.GetMeta(PendingMeta, false).AsBool() || !playerReady;
        switch (CompanionFollowProcess.Phase(true, combatControls, movementBlocked, _clock >= _retryAt))
        {
        case CompanionFollowTick.YieldCombat:
            YieldToCombat();
            return;
        case CompanionFollowTick.YieldBlocked:
            Halt();
            Feed();
            return;
        case CompanionFollowTick.PlanFollow:
        {
            float scale = WorldScale.Fo4UnitsPerMeter;
            var step = FollowPlanner.Step(ToUnits(_puppet.GlobalPosition, scale), ToUnits(player!.GlobalPosition, scale),
                CompanionFollowRules.StateOf(held.State), CompanionFollowRules.StartUnits(held.Distance), _clock, _memory, Tunables);
            if (step.Action == FollowAction.GoTo) Go(step, scale);
            else
            {
                if (step.Action == FollowAction.Stop) Halt();
                _memory = step.Memory;
            }
            break;
        }
        case CompanionFollowTick.WaitRetry:
            break;
        }
        Feed();
    }

    private static System.Numerics.Vector3 ToUnits(Vector3 meters, float scale) => new((float)(meters.X * scale), (float)(meters.Y * scale), (float)(meters.Z * scale));

    private void Go(FollowStep step, float scale)
    {
        bool fresh = !step.Memory.Equals(_memory);
        bool regait = !fresh && step.Gait != _gait && _clock - _gaitAt >= GaitHoldSeconds;
        if (!fresh && !regait) return;
        var goal = new Vector3(step.Memory.Goal.X / scale, step.Memory.Goal.Y / scale, step.Memory.Goal.Z / scale);
        var snapped = NavigationServer3D.MapGetClosestPoint(_puppet.GetWorld3D().NavigationMap, goal);
        if (snapped.DistanceTo(goal) > PackageAnchorResolver.DefaultMaxSnapMeters)
        {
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
        _memory = step.Memory;
        _gait = step.Gait;
        _gaitAt = _clock;
    }

    private float SpeedFor(FollowGait gait)
    {
        var locomotion = _puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName);
        return gait == FollowGait.Run ? locomotion?.RunSpeed ?? RunSpeedFallback : locomotion?.WalkSpeed ?? NavWalker.DefaultSpeed;
    }

    private void OnFailed() => Backoff();

    private void Backoff()
    {
        _memory = FollowMemory.None;
        _retryAt = _clock + RetrySeconds;
    }

    private void YieldToCombat()
    {
        _memory = FollowMemory.None;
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
        _memory = FollowMemory.None;
    }

    private void Release()
    {
        Halt();
        if (_walker != null && GodotObject.IsInstanceValid(_walker)) _walker.Failed -= OnFailed;
        _walker = null;
        if (_puppet != null && GodotObject.IsInstanceValid(_puppet) && _puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is { } locomotion)
            locomotion.SetVelocity(Vector3.Zero);
    }

    private void Feed()
    {
        if (_puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is not { } locomotion) return;
        locomotion.SetVelocity(_walker is { Moving: true } walker && GodotObject.IsInstanceValid(walker) ? new Vector3(walker.Speed, 0f, 0f) : Vector3.Zero);
    }
}
