using System;
using Godot;
using OpenCommonwealth.Services.Navigation;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal sealed class PackageMovement(Random rng)
{
    private const float FallbackRadiusMeters = 5f;

    private NavWalker? _walker;
    private Action? _onArrived;
    private Action? _onFailed;

    internal bool HasWalker => _walker != null;
    internal bool IsMoving => _walker is { Moving: true };

    internal bool WalkTo(Node3D puppet, Vector3 target, NavProfile? profile, Action onArrived, Action onFailed)
    {
        var speed = puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName)?.WalkSpeed ?? NavWalker.DefaultSpeed;
        var walker = NavService.WalkTo(puppet, target, speed, profile);
        if (walker == null) return false;
        _onArrived = onArrived;
        _onFailed = onFailed;
        if (_walker != walker)
        {
            if (_walker != null && GodotObject.IsInstanceValid(_walker))
            {
                _walker.Arrived -= HandleArrived;
                _walker.Failed -= HandleFailed;
            }
            _walker = walker;
            walker.Arrived += HandleArrived;
            walker.Failed += HandleFailed;
        }
        return true;
    }

    internal bool TryRoam(Node3D puppet, Vector3 home, ActivePackage package, NavProfile? profile, Action onArrived, Action onFailed)
    {
        float radius = package.RadiusMeters > 0f ? package.RadiusMeters : FallbackRadiusMeters;
        float angle = (float)(rng.NextDouble() * Math.Tau);
        float distance = radius * MathF.Sqrt((float)rng.NextDouble());
        var point = home + new Vector3(MathF.Cos(angle), 0f, MathF.Sin(angle)) * distance;
        var snapped = NavigationServer3D.MapGetClosestPoint(puppet.GetWorld3D().NavigationMap, point);
        return snapped.DistanceTo(home) <= radius + NavService.ReachTolerance
            && WalkTo(puppet, snapped, profile, onArrived, onFailed);
    }

    internal float DwellSeconds(PackageProcedureKind kind) =>
        kind == PackageProcedureKind.Wander ? 0.5f + (float)rng.NextDouble() * 1.5f : 3f + (float)rng.NextDouble() * 5f;

    internal void FeedLocomotion(Node3D puppet)
    {
        if (puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is not { } locomotion) return;
        locomotion.SetVelocity(_walker is { Moving: true } walker && GodotObject.IsInstanceValid(walker) ? new Vector3(walker.Speed, 0f, 0f) : Vector3.Zero);
    }

    internal void PauseAndRelease(Node3D puppet)
    {
        _walker?.Stop();
        puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName)?.Release();
    }

    internal void Stop(Node3D? puppet)
    {
        if (_walker != null && GodotObject.IsInstanceValid(_walker))
        {
            _walker.Arrived -= HandleArrived;
            _walker.Failed -= HandleFailed;
            _walker.Stop();
        }
        _walker = null;
        _onArrived = null;
        _onFailed = null;
        if (puppet != null && GodotObject.IsInstanceValid(puppet) && puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is { } locomotion)
        {
            locomotion.SetVelocity(Vector3.Zero);
            locomotion.Release();
        }
    }

    private void HandleArrived() => _onArrived?.Invoke();

    private void HandleFailed() => _onFailed?.Invoke();
}
