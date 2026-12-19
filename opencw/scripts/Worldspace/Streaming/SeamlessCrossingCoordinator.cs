using System;
using Godot;
using OpenCommonwealth.Services.Worldspace.Seamless;
using NumVec3 = System.Numerics.Vector3;

namespace OpenCommonwealth;

internal sealed class SeamlessCrossingCoordinator
{
    private readonly SeamlessCrossingTracker _tracker = new();
    private string _exteriorWorldspaceKey = "";

    public string? ActiveLogicalInteriorKey => _tracker.ActiveInteriorKey;

    public void Configure(string exteriorWorldspaceKey)
    {
        _exteriorWorldspaceKey = exteriorWorldspaceKey;
        _tracker.Clear();
    }

    public bool TickCrossing(
        Node3D? mover,
        ActiveSeamlessMount mount,
        in PortalQuadFrame doorwayFrame,
        in RigidTransform3D worldToInterior,
        out bool enteringInterior)
    {
        enteringInterior = false;
        if (mover == null || !GodotObject.IsInstanceValid(mover)) return false;

        var action = _tracker.EvaluatePlayer(
            ToNum(mover.GlobalPosition), ToNum(-mover.GlobalTransform.Basis.Z), mount, doorwayFrame, worldToInterior, _exteriorWorldspaceKey);
        if (!action.Crossed) return false;

        enteringInterior = action.TargetSide == DoorwayCrossingState.Interior;
        bool owned = _tracker.FollowCrossing(action);
        if (action.RequiresCoordinateHandoff)
            ApplyHandoff(mover, action.HandoffPosition, action.HandoffForward);
        GD.Print($"[Seamless] Crossed doorway into {(enteringInterior ? action.CellFormKey : _exteriorWorldspaceKey)} (handoff={action.RequiresCoordinateHandoff}, blend={action.ZoneBlend.InteriorWeight:F2}).");
        return owned;
    }

    public bool Reconcile(ActiveSeamlessMount mount, DoorwayCrossingState side)
    {
        if (!_tracker.Reconcile(mount, side, _exteriorWorldspaceKey)) return false;
        GD.Print($"[Seamless] Moved {(side == DoorwayCrossingState.Interior ? "into" : "out of")} {mount.Entry.CellFormKey} without the doorway.");
        return true;
    }

    public void CleanupUnmountedCell(string cellFormKey) => _tracker.Forget(cellFormKey);

    public void Clear() => _tracker.Clear();

    private static void ApplyHandoff(Node3D mover, NumVec3 position, NumVec3 forward)
    {
        mover.GlobalPosition = new Vector3(position.X, position.Y, position.Z);
        if (forward.LengthSquared() > 1e-4f)
        {
            float yaw = MathF.Atan2(-forward.X, -forward.Z);
            mover.GlobalRotation = new Vector3(mover.GlobalRotation.X, yaw, mover.GlobalRotation.Z);
        }
    }

    private static NumVec3 ToNum(Vector3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
}
