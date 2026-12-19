using System;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Navigation;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public sealed class PackageRoamPicker
{
    private const int MaxRoamSamples = 4;

    private readonly Random _rng;

    internal PackageRoamPicker(Random rng)
    {
        _rng = rng;
    }

    internal bool TryPickRoamPoint(Node3D puppet, Vector3 home, float radius, float heightLimit, out Vector3 snapped)
    {
        snapped = Vector3.Zero;
        if (!IsRoamable(puppet, out var navMap)) return false;
        for (int attempt = 0; attempt < MaxRoamSamples; attempt++)
        {
            float angle = (float)(_rng.NextDouble() * Math.Tau);
            float distance = radius * MathF.Sqrt((float)_rng.NextDouble());
            var point = home + new Vector3(MathF.Cos(angle), 0f, MathF.Sin(angle)) * distance;
            snapped = NavigationServer3D.MapGetClosestPoint(navMap, point);
            if (IsRoamPointValid(home, snapped, radius, heightLimit)) return true;
        }
        return false;
    }

    private static bool IsRoamable(Node3D puppet, out Rid navMap)
    {
        navMap = default;
        if (!GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree()) return false;
        if (puppet.GetWorld3D() is not { } world || !NavMapState.IsMapReady(world.NavigationMap)) return false;
        navMap = world.NavigationMap;
        return true;
    }

    public static bool IsRoamPointValid(Vector3 home, Vector3 snapped, float radius, float heightLimit)
    {
        float maxVerticalGap = heightLimit > 0f ? heightLimit : CombatSteeringCandidates.DefaultMaxSnapVerticalGapMeters;
        if (!CombatSteeringCandidates.IsSnapOnFloor((float)home.Y, (float)snapped.Y, maxVerticalGap)) return false;
        return snapped.DistanceTo(home) <= radius + NavService.ReachTolerance;
    }
}

internal sealed class PackageWalkerLink
{
    private NavWalker? _walker;
    private Action? _onArrived;
    private Action? _onFailed;

    internal bool HasWalker => _walker != null && GodotObject.IsInstanceValid(_walker);

    internal bool IsMoving => HasWalker && _walker!.Moving;

    internal bool Link(NavWalker walker, Action onArrived, Action onFailed)
    {
        _onArrived = onArrived;
        _onFailed = onFailed;
        if (_walker == walker) return true;
        Detach();
        _walker = walker;
        walker.Arrived += HandleArrived;
        walker.Failed += HandleFailed;
        return true;
    }

    internal void Unbind()
    {
        _onArrived = null;
        _onFailed = null;
    }

    internal void Stop()
    {
        Detach();
        _walker?.Stop();
        _walker = null;
        _onArrived = null;
        _onFailed = null;
    }

    internal void Pause()
    {
        if (HasWalker) _walker!.Stop();
    }

    internal float MovingSpeed => HasWalker ? _walker!.Speed : 0f;

    private void Detach()
    {
        if (!HasWalker) return;
        _walker!.Arrived -= HandleArrived;
        _walker.Failed -= HandleFailed;
    }

    private void HandleArrived() => _onArrived?.Invoke();

    private void HandleFailed() => _onFailed?.Invoke();
}

internal sealed class PackageMovement
{
    private static NodePath? _locomotionPath;
    private readonly PackageRoamPicker _roamPicker;
    private readonly PackageWalkerLink _link = new();
    private Node3D? _cachedPuppet;
    private NpcLocomotion? _cachedLocomotion;

    internal PackageMovement(Random rng)
    {
        _roamPicker = new PackageRoamPicker(rng);
    }

    internal bool HasWalker => _link.HasWalker;

    internal bool IsMoving => _link.IsMoving;

    internal bool WalkTo(Node3D puppet, Vector3 target, NavProfile? profile, Action onArrived, Action onFailed, bool run = false)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return false;
        var locomotion = puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName);
        var speed = (run ? locomotion?.RunSpeed : locomotion?.WalkSpeed) ?? NavWalker.DefaultSpeed;
        _link.Unbind(); // a failed plan emits Failed inside WalkTo
        var walker = NavService.WalkTo(puppet, target, speed, profile);
        if (walker == null) return false;
        return _link.Link(walker, onArrived, onFailed);
    }

    internal static float? RoamRadiusMeters(ActivePackage package)
    {
        if (package.Kind == PackageProcedureKind.Patrol)
            return package.Patrol?.PointRadiusMeters is { } point && point > 0f ? point : null;
        if (package.Sandbox is { AllowWandering: false }) return null;
        return IsRoamKind(package.Kind) && package.RadiusMeters > 0f ? package.RadiusMeters : null;
    }

    private static bool IsRoamKind(PackageProcedureKind kind) =>
        kind is PackageProcedureKind.Sandbox or PackageProcedureKind.Wander;

    internal bool TryRoam(Node3D puppet, Vector3 home, ActivePackage package, NavProfile? profile, Action onArrived, Action onFailed)
    {
        if (RoamRadiusMeters(package) is not { } radius) return false;
        float heightLimit = package.Sandbox?.HeightDifferenceMeters ?? 0f;
        if (!_roamPicker.TryPickRoamPoint(puppet, home, radius, heightLimit, out var snapped)) return false;
        return WalkTo(puppet, snapped, profile, onArrived, onFailed);
    }

    private NpcLocomotion? LocomotionOf(Node3D puppet)
    {
        if (ReferenceEquals(_cachedPuppet, puppet) && _cachedLocomotion is { } cached
            && GodotObject.IsInstanceValid(cached) && ReferenceEquals(cached.GetParent(), puppet))
            return cached;
        _cachedPuppet = puppet;
        return _cachedLocomotion = puppet.GetNodeOrNull<NpcLocomotion>(_locomotionPath ??= new(NpcLocomotion.NodeName));
    }

    internal void FeedLocomotion(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return;
        if (LocomotionOf(puppet) is not { } locomotion) return;
        locomotion.SetVelocity(_link.IsMoving ? new Vector3(_link.MovingSpeed, 0f, 0f) : Vector3.Zero);
    }

    internal void PauseAndRelease(Node3D puppet)
    {
        _link.Pause();
        ReleaseLocomotion(puppet);
    }

    internal void Stop(Node3D? puppet)
    {
        _link.Stop();
        if (puppet != null && GodotObject.IsInstanceValid(puppet)
            && LocomotionOf(puppet) is { } locomotion)
        {
            locomotion.SetVelocity(Vector3.Zero);
            locomotion.Release();
        }
    }

    private void ReleaseLocomotion(Node3D puppet)
    {
        if (GodotObject.IsInstanceValid(puppet))
            LocomotionOf(puppet)?.Release();
    }
}
