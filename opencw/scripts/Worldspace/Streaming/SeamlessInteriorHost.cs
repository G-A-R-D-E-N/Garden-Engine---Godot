using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Worldspace.Seamless;
using NumVec3 = System.Numerics.Vector3;
using static OpenCommonwealth.SeamlessPortalRig;

namespace OpenCommonwealth;

internal sealed class SeamlessInteriorHost
{
    private const float LeftCellMarginM = 2.0f;

    private readonly DoorwayCoResidencyBook _book = new();
    private readonly SeamlessCrossingCoordinator _crossing = new();
    private readonly Dictionary<string, MountedCellRig> _rigs = new(StringComparer.OrdinalIgnoreCase);
    private Node3D? _hostRoot;
    private readonly SeamlessCellRuntime _runtime = new();

    public DoorwayCoResidencyBook Book => _book;
    public SeamlessCrossingCoordinator Crossing => _crossing;
    public SeamlessCellRuntime Runtime => _runtime;

    public bool IsPlayerInside(string cellFormKey) =>
        _rigs.TryGetValue(cellFormKey, out var rig) && rig.CrossingSide == DoorwayCrossingState.Interior;

    public string? PlayerInteriorCell
    {
        get
        {
            if (_crossing.ActiveLogicalInteriorKey is { } active) return active;
            foreach (var (cell, rig) in _rigs)
                if (rig.Mode == SeamlessMode.DoorwayPortal && rig.CrossingSide == DoorwayCrossingState.Interior) return cell;
            return null;
        }
    }

    public bool TryCapturePlayerPlace(Node3D player, out string cellKey, out Vector3 interiorPos, out float interiorYaw)
    {
        cellKey = "";
        interiorPos = Vector3.Zero;
        interiorYaw = 0f;
        if (!GodotObject.IsInstanceValid(player) || FindActiveInteriorRig() is not { } rig) return false;
        float currentYaw = player is PlayerController controller ? (float)controller._yaw : (float)player.GlobalRotation.Y;
        cellKey = rig.CellFormKey;
        if (rig.Mode == SeamlessMode.DoorwayPortal)
        {
            interiorPos = player.GlobalPosition - PortalActiveOffset;
            interiorYaw = currentYaw;
            return true;
        }
        interiorPos = ToGodotVec(rig.WorldToInterior.TransformPoint(ToNum(player.GlobalPosition)));
        interiorYaw = DoorwayPortalTransform.MapYaw(rig.WorldToInterior, currentYaw);
        return true;
    }

    public bool TryRestorePlayerPlace(
        Node3D player,
        SeamlessInteriorRegistry? registry,
        SeamlessInteriorPrestreamer prestreamer,
        string cellKey,
        Vector3 interiorPos,
        float interiorYaw)
    {
        if (_hostRoot == null || !GodotObject.IsInstanceValid(_hostRoot) || !GodotObject.IsInstanceValid(player)) return false;
        var rig = EnsureRigForRestore(registry, prestreamer, cellKey);
        if (rig == null || rig.CellRoot == null || !GodotObject.IsInstanceValid(rig.CellRoot)) return false;
        ExitActiveInteriorExcept(rig.CellFormKey);
        if (rig.Mode == SeamlessMode.DoorwayPortal)
            RestoreIntoPortalRig(rig, player, interiorPos, interiorYaw);
        else
            RestoreIntoInPlaceRig(rig, player, interiorPos, interiorYaw);
        return true;
    }

    public void ExitActiveInterior() => ExitActiveInteriorExcept(null);

    private MountedCellRig? FindActiveInteriorRig()
    {
        if (_crossing.ActiveLogicalInteriorKey is { } active
            && _rigs.TryGetValue(active, out var logical)
            && logical.CrossingSide == DoorwayCrossingState.Interior)
            return logical;
        foreach (var rig in _rigs.Values)
            if (rig.CrossingSide == DoorwayCrossingState.Interior) return rig;
        return null;
    }

    private MountedCellRig? EnsureRigForRestore(SeamlessInteriorRegistry? registry, SeamlessInteriorPrestreamer prestreamer, string cellKey)
    {
        if (_rigs.TryGetValue(cellKey, out var existing) && existing.CellRoot != null && GodotObject.IsInstanceValid(existing.CellRoot))
            return existing;
        var entry = registry?.FindByCell(cellKey);
        if (entry == null || entry.Mode == SeamlessMode.LoadDoorFallback || entry.Doors.Count == 0) return null;
        if (!prestreamer.TryGetReadyScene(entry.CellFormKey, out _)) return null;
        var doorNode = SeamlessCellRuntime.FindNodeByFormKey(_hostRoot!, entry.Doors[0].ExteriorDoorKey);
        if (doorNode == null) return null;
        bool wasMounted = _book.FindMounted(entry.CellFormKey) != null;
        var decision = _book.TryOpenDoorway(registry, entry.Doors[0].ExteriorDoorKey, sceneReady: true, out var mount);
        if (!decision.HandledSeamlessly || mount == null) return null;
        if (!wasMounted) mount.SetDoorOpenState(0, false);
        if (!TryEnsureMounted(mount, prestreamer, doorNode)) return null;
        return _rigs.TryGetValue(entry.CellFormKey, out var mounted) ? mounted : null;
    }

    private void ExitActiveInteriorExcept(string? keepCellKey)
    {
        foreach (var rig in _rigs.Values)
        {
            if (rig.CrossingSide != DoorwayCrossingState.Interior) continue;
            if (keepCellKey != null && string.Equals(rig.CellFormKey, keepCellKey, StringComparison.OrdinalIgnoreCase)) continue;
            if (rig.Mode == SeamlessMode.DoorwayPortal)
            {
                LeavePromotedInterior(rig);
                continue;
            }
            rig.CrossingSide = DoorwayCrossingState.Exterior;
            rig.LastCrossingProbe = null;
            if (_book.FindMounted(rig.CellFormKey) is { } mount)
                _crossing.Reconcile(mount, DoorwayCrossingState.Exterior);
            ApplyInPlaceCrossing(rig, enteringInterior: false, holdExposure: false);
        }
    }

    private void RestoreIntoPortalRig(MountedCellRig rig, Node3D player, Vector3 interiorPos, float interiorYaw)
    {
        bool alreadyInside = rig.CrossingSide == DoorwayCrossingState.Interior;
        rig.CrossingSide = DoorwayCrossingState.Interior;
        if (!alreadyInside)
        {
            rig.CellRoot!.Transform = new Transform3D(Basis.Identity, PortalActiveOffset);
            rig.CellRoot.Reparent(_hostRoot!, keepGlobalTransform: false);
            if (rig.PortalViewport != null && GodotObject.IsInstanceValid(rig.PortalViewport))
                rig.PortalViewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
            if (rig.PortalQuad != null && GodotObject.IsInstanceValid(rig.PortalQuad))
                rig.PortalQuad.Visible = false;
            SeamlessPortalRig.HoldExteriorLook(rig, _hostRoot!.GetWorld3D());
            _runtime.SettleAfterPortalJump();
            _runtime.EnterInterior(rig.CellRoot, rig.CellFormKey, rig.Interior);
        }
        var targetPos = interiorPos + PortalActiveOffset;
        TeleportPlayerRaw(player, targetPos, interiorYaw);
        rig.LastCrossingProbe = rig.WorldToInterior.Inverse().TransformPoint(ToNum(interiorPos));
    }

    private void RestoreIntoInPlaceRig(MountedCellRig rig, Node3D player, Vector3 interiorPos, float interiorYaw)
    {
        var worldPos = ToGodotVec(rig.InteriorToWorld.TransformPoint(ToNum(interiorPos)));
        float worldYaw = DoorwayPortalTransform.MapYaw(rig.InteriorToWorld, interiorYaw);
        bool alreadyInside = rig.CrossingSide == DoorwayCrossingState.Interior;
        rig.CrossingSide = DoorwayCrossingState.Interior;
        TeleportPlayerRaw(player, worldPos, worldYaw);
        rig.LastCrossingProbe = ToNum(worldPos);
        if (!alreadyInside)
        {
            if (_book.FindMounted(rig.CellFormKey) is { } mount)
                _crossing.Reconcile(mount, DoorwayCrossingState.Interior);
            ApplyInPlaceCrossing(rig, enteringInterior: true, holdExposure: false);
        }
    }

    private static void TeleportPlayerRaw(Node3D player, Vector3 position, float yaw)
    {
        if (player is PlayerController controller) controller.TeleportTo(position, yaw);
        else
        {
            player.GlobalPosition = position;
            player.Rotation = new Vector3(player.Rotation.X, yaw, player.Rotation.Z);
        }
    }

    public void AttachHost(Node3D hostRoot, string exteriorWorldspaceKey = "")
    {
        _hostRoot = hostRoot;
        _runtime.Attach(hostRoot);
        _crossing.Configure(exteriorWorldspaceKey);
    }

    public Camera3D? ExteriorViewCamera(Camera3D? camera)
    {
        if (camera == null || !GodotObject.IsInstanceValid(camera)) return camera;
        foreach (var rig in _rigs.Values)
        {
            if (rig.Mode == SeamlessMode.DoorwayPortal && rig.CrossingSide == DoorwayCrossingState.Interior)
                return SeamlessPortalRig.PlaceReturnCamera(rig, camera, promotedToMainWorld: true) ?? camera;
        }
        return camera;
    }

    public Vector3 ExteriorFocus(Vector3 focus, bool pinned)
    {
        if (pinned) return focus;
        foreach (var rig in _rigs.Values)
        {
            if (rig.Mode == SeamlessMode.DoorwayPortal && rig.CrossingSide == DoorwayCrossingState.Interior)
                return ToGodotVec(rig.WorldToInterior.Inverse().TransformPoint(ToNum(focus - PortalActiveOffset)));
        }
        return focus;
    }

    public bool TryInterceptDoorActivation(
        SeamlessInteriorRegistry? registry,
        SeamlessInteriorPrestreamer prestreamer,
        Node3D exteriorDoor,
        string? cellKey)
    {
        if (_hostRoot == null || !GodotObject.IsInstanceValid(_hostRoot) || !GodotObject.IsInstanceValid(exteriorDoor))
            return false;
        string doorKey = SeamlessCellRuntime.ReadDoorFormKey(exteriorDoor);
        if (string.IsNullOrEmpty(doorKey)) return false;

        if (TryHandleInteriorDoorExit(doorKey))
            return true;

        bool ready = TryLookupReadyEntry(registry, prestreamer, doorKey, out var lookup, out int doorIndex);
        bool wasMounted = lookup != null && _book.FindMounted(lookup.CellFormKey) != null;
        bool wasPhysicallyOpen = DoorToggle.IsOpen(exteriorDoor);

        var decision = _book.TryOpenDoorway(registry, doorKey, ready, out var mount);
        if (!decision.HandledSeamlessly || mount == null) return false;
        if (!wasMounted && wasPhysicallyOpen)
            mount.SetDoorOpenState(doorIndex, false);
        if (!TryEnsureMounted(mount, prestreamer, exteriorDoor))
            return false;

        SyncDoorPairState(mount, doorIndex, exteriorDoor);
        GD.Print($"[Seamless] {mount.Entry.EditorId} ({mount.ActiveMode}) {decision.Reason} (no loading screen, actorsStaged={decision.LifecycleEvents.SpawnActors}).");
        return true;
    }

    private bool TryHandleInteriorDoorExit(string doorKey)
    {
        foreach (var rig in _rigs.Values)
        {
            if (rig.Mode != SeamlessMode.DoorwayPortal || rig.CrossingSide != DoorwayCrossingState.Interior) continue;
            var mount = _book.FindMounted(rig.CellFormKey);
            if (mount == null || !MatchesInteriorDoor(mount.Entry, doorKey, out int doorIdx)) continue;
            var player = ActorRegistry.Player?.Node;
            if (player == null || !GodotObject.IsInstanceValid(player)) return false;
            var door = mount.Entry.Doors[doorIdx];
            var exitNode = ExteriorDoorNode(rig, mount.Entry, doorIdx);
            var exit = DoorwayPortalTransform.ExitThrough(door, exitNode != null ? ToNum(exitNode.GlobalPosition) : door.ExteriorWorldMeters());
            rig.CrossingSide = DoorwayCrossingState.Exterior;
            DemotePortalInteriorToSubViewport(rig, player, exit.ArrivalWorld, exit.InteriorToWorld);
            mount.ExitedThrough(doorIdx, exit.ArrivalWorld);
            BindOpenActiveDoor(mount, rig);
            return true;
        }
        return false;
    }

    private void BindOpenActiveDoor(ActiveSeamlessMount mount, MountedCellRig rig)
    {
        if (rig.Mode != SeamlessMode.DoorwayPortal || !mount.IsDoorOpen(mount.ActiveDoorIndex)) return;
        if (ExteriorDoorNode(rig, mount.Entry, mount.ActiveDoorIndex) is { } door)
            SeamlessPortalRig.BindActiveDoor(rig, mount.Entry, mount.ActiveDoorIndex, door);
    }

    private Node3D? ExteriorDoorNode(MountedCellRig rig, SeamlessInteriorEntry entry, int doorIndex)
    {
        if (rig.ExteriorDoors.TryGetValue(doorIndex, out var known) && GodotObject.IsInstanceValid(known)) return known;
        if (_hostRoot == null || doorIndex < 0 || doorIndex >= entry.Doors.Count) return null;
        var found = SeamlessCellRuntime.FindNodeByFormKey(_hostRoot, entry.Doors[doorIndex].ExteriorDoorKey);
        if (found != null) rig.ExteriorDoors[doorIndex] = found;
        return found;
    }

    private static bool MatchesInteriorDoor(SeamlessInteriorEntry entry, string doorKey, out int doorIndex)
    {
        doorIndex = entry.Doors.FindIndex(d => string.Equals(d.InteriorDoorKey, doorKey, StringComparison.OrdinalIgnoreCase));
        return doorIndex >= 0;
    }

    private static bool TryLookupReadyEntry(
        SeamlessInteriorRegistry? registry,
        SeamlessInteriorPrestreamer prestreamer,
        string doorKey,
        out SeamlessInteriorEntry? lookup,
        out int doorIndex)
    {
        lookup = null;
        doorIndex = 0;
        return registry != null
            && registry.TryFindByExteriorDoor(doorKey, out lookup, out doorIndex)
            && lookup != null
            && prestreamer.TryGetReadyScene(lookup.CellFormKey, out _);
    }

    private bool TryEnsureMounted(
        ActiveSeamlessMount mount,
        SeamlessInteriorPrestreamer prestreamer,
        Node3D exteriorDoor)
    {
        string key = mount.Entry.CellFormKey;
        var rigState = RigState(key);
        if (rigState == SeamlessRigState.Detached)
        {
            DropRig(key);
            rigState = SeamlessRigState.None;
        }
        bool mountedNow = rigState == SeamlessRigState.None && prestreamer.TryGetReadyScene(key, out var packed) && packed != null
            && MountCell(mount, packed, exteriorDoor, prestreamer.ResolveScenePathForCell(key));
        if (!_book.Settle(mount, SeamlessMountContract.KeepsEntry(rigState, mountedNow)))
        {
            prestreamer.MarkUnmounted(key);
            return false;
        }
        prestreamer.MarkMounted(key);
        return true;
    }

    private SeamlessRigState RigState(string key)
    {
        if (!_rigs.TryGetValue(key, out var rig)) return SeamlessRigState.None;
        var root = rig.CellRoot;
        bool valid = root != null && GodotObject.IsInstanceValid(root);
        return SeamlessMountContract.Classify(valid, valid && root!.IsQueuedForDeletion(), valid && root!.IsInsideTree());
    }

    private void DropRig(string key)
    {
        if (!_rigs.Remove(key, out var rig)) return;
        CloseExteriorDoors(rig);
        _runtime.DetachMounted(rig.CellRoot, key);
        _crossing.CleanupUnmountedCell(key);
        SeamlessPortalRig.Dispose(rig);
    }

    private void SyncDoorPairState(ActiveSeamlessMount mount, int toggledDoorIndex, Node3D exteriorDoor)
    {
        bool doorNowOpen = mount.IsDoorOpen(toggledDoorIndex);
        SeamlessCellRuntime.SetSeamlessDoorOpen(exteriorDoor, doorNowOpen);
        if (!_rigs.TryGetValue(mount.Entry.CellFormKey, out var activeRig)) return;

        activeRig.ExteriorDoors[toggledDoorIndex] = exteriorDoor;
        var intDoor = ResolveInteriorDoor(activeRig, mount.Entry, toggledDoorIndex);
        if (intDoor != null) SeamlessCellRuntime.SetSeamlessDoorOpen(intDoor, doorNowOpen);
        SeamlessCellRuntime.ApplyPlugs(activeRig.Openings, mount.Entry.OpenPlugKeys(mount.IsDoorOpen));
        BindOpenActiveDoor(mount, activeRig);
    }

    public void Tick(double deltaSeconds, Camera3D? mainCamera)
    {
        if (_rigs.Count == 0 || _hostRoot == null || !GodotObject.IsInstanceValid(_hostRoot)) return;

        NumVec3 camPos = mainCamera != null && GodotObject.IsInstanceValid(mainCamera)
            ? ToNum(mainCamera.GlobalPosition)
            : NumVec3.Zero;

        foreach (var mount in _book.AllMounted())
            mount.PortalVisibleOnScreen = _rigs.TryGetValue(mount.Entry.CellFormKey, out var seen) && SeamlessPortalRig.IsVisible(seen, mainCamera);
        _book.UpdatePortalViewportBudget(camPos);

        var mainViewport = _hostRoot?.GetViewport();
        foreach (var mount in _book.AllMounted())
        {
            if (!_rigs.TryGetValue(mount.Entry.CellFormKey, out var rig)) continue;
            if (rig.Mode == SeamlessMode.InPlace && TrackInPlaceSide(mount, rig) && _crossing.Reconcile(mount, rig.CrossingSide))
                ApplyInPlaceCrossing(rig, rig.CrossingSide == DoorwayCrossingState.Interior, holdExposure: false);
            RetargetActivePortalDoor(mount, rig, camPos);
            RetargetInPlaceDoor(mount, rig);
            bool logicallyInside = string.Equals(_crossing.ActiveLogicalInteriorKey, mount.Entry.CellFormKey, StringComparison.OrdinalIgnoreCase);
            SeamlessPortalRig.Sync(mount, rig, mainCamera, mainViewport, logicallyInside);
            CheckPortalCrossing(mount, rig);
            if (rig.Mode == SeamlessMode.InPlace
                && _crossing.TickCrossing(ActorRegistry.Player?.Node, mount, rig.QuadFrame, rig.WorldToInterior, out bool enteringInterior))
                ApplyInPlaceCrossing(rig, enteringInterior);
        }
    }

    private void ApplyInPlaceCrossing(MountedCellRig rig, bool enteringInterior, bool holdExposure = true)
    {
        if (enteringInterior && rig.CellRoot != null && GodotObject.IsInstanceValid(rig.CellRoot))
            _runtime.EnterInterior(rig.CellRoot, rig.CellFormKey, rig.Interior, holdExposure);
        else if (!enteringInterior)
            _runtime.ExitToExterior(holdExposure);
    }

    private static bool TrackInPlaceSide(ActiveSeamlessMount mount, MountedCellRig rig)
    {
        var player = ActorRegistry.Player?.Node;
        if (player == null || !GodotObject.IsInstanceValid(player)) return false;
        var pos = ToNum(player.GlobalPosition);
        bool insideCell = rig.CellBounds is { } bounds && bounds.HasPoint(player.GlobalPosition);
        float step = DoorwayPortalTransform.InPlaceTeleportStepM;
        bool jumped = rig.LastCrossingProbe is { } from && NumVec3.DistanceSquared(from, pos) > step * step;
        rig.CrossingSide = DoorwayPortalTransform.TrackInPlaceSide(rig.CrossingSide, rig.LastCrossingProbe, pos, mount.Entry, mount.IsDoorPassable, insideCell);
        rig.LastCrossingProbe = pos;
        return jumped;
    }

    private void RetargetActivePortalDoor(ActiveSeamlessMount mount, MountedCellRig rig, NumVec3 camPos)
    {
        if (rig.Mode != SeamlessMode.DoorwayPortal || rig.CrossingSide != DoorwayCrossingState.Exterior) return;
        if (mount.RetargetNearestOpenDoor(camPos)) BindOpenActiveDoor(mount, rig);
    }

    private void RetargetInPlaceDoor(ActiveSeamlessMount mount, MountedCellRig rig)
    {
        if (rig.Mode != SeamlessMode.InPlace || ActorRegistry.Player?.Node is not { } player || !GodotObject.IsInstanceValid(player)) return;
        mount.RetargetNearestOpenDoor(ToNum(player.GlobalPosition));
        int index = mount.ActiveDoorIndex;
        if (index == rig.QuadFrameDoor || index < 0 || index >= mount.Entry.Doors.Count) return;
        var door = mount.Entry.Doors[index];
        rig.QuadFrame = ExteriorDoorNode(rig, mount.Entry, index) is { } node
            ? SeamlessPortalRig.ExteriorQuadFrame(node, door)
            : DoorwayPortalTransform.DoorPortalFrame(door, door.ExteriorWorldMeters());
        rig.QuadFrameDoor = index;
    }

    private void CheckPortalCrossing(ActiveSeamlessMount mount, MountedCellRig rig)
    {
        if (rig.Mode != SeamlessMode.DoorwayPortal) return;
        var player = ActorRegistry.Player?.Node;
        if (player != null && GodotObject.IsInstanceValid(player) && LeftPromotedCell(rig, player))
        {
            LeavePromotedInterior(rig);
            return;
        }
        if (player == null || !GodotObject.IsInstanceValid(player))
        {
            rig.LastCrossingProbe = null;
            return;
        }

        var pos = ToNum(player.GlobalPosition);
        var evalPos = rig.CrossingSide == DoorwayCrossingState.Interior
            ? rig.WorldToInterior.Inverse().TransformPoint(pos - ToNum(PortalActiveOffset))
            : pos;
        var previous = rig.LastCrossingProbe ?? evalPos;
        rig.LastCrossingProbe = evalPos;
        if (!mount.IsDoorPassable(mount.ActiveDoorIndex)) return;
        var next = DoorwayPortalTransform.EvaluateDoorwayPass(rig.CrossingSide, previous, evalPos, rig.QuadFrame);
        if (next == rig.CrossingSide) return;

        rig.CrossingSide = next;
        if (next == DoorwayCrossingState.Interior)
            PromotePortalInteriorToMainWorld(rig, player, pos);
        else
            DemotePortalInteriorToSubViewport(rig, player, evalPos, rig.WorldToInterior.Inverse());
    }

    private void PromotePortalInteriorToMainWorld(MountedCellRig rig, Node3D player, NumVec3 exteriorPos)
    {
        if (_hostRoot == null || rig.CellRoot == null || !GodotObject.IsInstanceValid(rig.CellRoot)) return;
        rig.CellRoot.Transform = new Transform3D(Basis.Identity, PortalActiveOffset);
        rig.CellRoot.Reparent(_hostRoot, keepGlobalTransform: false);
        if (rig.PortalViewport != null && GodotObject.IsInstanceValid(rig.PortalViewport))
            rig.PortalViewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
        if (rig.PortalQuad != null && GodotObject.IsInstanceValid(rig.PortalQuad))
            rig.PortalQuad.Visible = false;

        SeamlessCellRuntime.PlacePlayer(player, ToGodotVec(rig.WorldToInterior.TransformPoint(exteriorPos)) + PortalActiveOffset, rig.WorldToInterior);
        SeamlessPortalRig.HoldExteriorLook(rig, _hostRoot.GetWorld3D());
        _runtime.SettleAfterPortalJump();
        _runtime.EnterInterior(rig.CellRoot, rig.CellFormKey, rig.Interior);
    }

    private void DemotePortalInteriorToSubViewport(MountedCellRig rig, Node3D player, NumVec3 exteriorPos, in RigidTransform3D interiorToWorld)
    {
        ReturnCellToViewport(rig);
        SeamlessCellRuntime.PlacePlayer(player, ToGodotVec(exteriorPos), interiorToWorld);
        _runtime.SettleAfterPortalJump();
        _runtime.ExitToExterior();
        SeamlessPortalRig.ReleaseExteriorLook(rig);
    }

    private static bool LeftPromotedCell(MountedCellRig rig, Node3D player) =>
        rig.CrossingSide == DoorwayCrossingState.Interior
        && rig.CellBounds is { } bounds
        && !bounds.Grow(LeftCellMarginM).HasPoint(player.GlobalPosition - PortalActiveOffset);

    private void LeavePromotedInterior(MountedCellRig rig)
    {
        rig.CrossingSide = DoorwayCrossingState.Exterior;
        rig.LastCrossingProbe = null;
        ReturnCellToViewport(rig);
        _runtime.ExitToExterior(holdExposure: false);
        SeamlessPortalRig.ReleaseExteriorLook(rig);
        GD.Print($"[Seamless] Left {rig.CellFormKey} without the doorway; the cell is back behind its portal.");
    }

    private static void ReturnCellToViewport(MountedCellRig rig)
    {
        if (rig.CellRoot == null || !GodotObject.IsInstanceValid(rig.CellRoot)
            || rig.PortalViewport == null || !GodotObject.IsInstanceValid(rig.PortalViewport))
            return;
        rig.CellRoot.Transform = Transform3D.Identity;
        rig.CellRoot.Reparent(rig.PortalViewport, keepGlobalTransform: false);
    }

    public void Unmount(string cellFormKey, SeamlessInteriorPrestreamer prestreamer)
    {
        _book.UnmountOutOfRange(cellFormKey);
        DropRig(cellFormKey);
        prestreamer.MarkUnmounted(cellFormKey);
    }

    public void Clear()
    {
        bool inside = _crossing.ActiveLogicalInteriorKey != null;
        foreach (var rig in _rigs.Values)
        {
            inside |= rig.CrossingSide == DoorwayCrossingState.Interior;
            _runtime.DetachMounted(rig.CellRoot, rig.CellFormKey);
            SeamlessPortalRig.Dispose(rig);
        }
        if (inside) _runtime.ExitToExterior(holdExposure: false);
        _rigs.Clear();
        _book.Clear();
        _runtime.Clear();
        _crossing.Clear();
        _hostRoot = null;
    }

    private bool MountCell(ActiveSeamlessMount mount, PackedScene packed, Node3D exteriorDoor, string scenePath)
    {
        var entry = mount.Entry;
        var instance = packed.Instantiate<Node3D>();
        if (instance == null) return false;

        if (!SeamlessCellRuntime.PrepareCell(instance, entry))
        {
            instance.QueueFree();
            return false;
        }

        var rig = mount.ActiveMode == SeamlessMode.InPlace
            ? MountInPlace(mount, instance, exteriorDoor)
            : SeamlessPortalRig.MountPortal(mount, instance, exteriorDoor, _hostRoot!);
        _rigs[entry.CellFormKey] = rig;
        rig.Openings = _runtime.AttachMounted(instance, scenePath, entry, hideOutsideAir: mount.ActiveMode == SeamlessMode.InPlace);
        SeamlessCellRuntime.ApplyPlugs(rig.Openings, entry.OpenPlugKeys(mount.IsDoorOpen));
        return true;
    }

    private MountedCellRig MountInPlace(ActiveSeamlessMount mount, Node3D instance, Node3D exteriorDoor)
    {
        var entry = mount.Entry;
        var tMeters = DoorwayPortalTransform.Fo4ArrayToGodotMeters(entry.TranslationFo4);
        var toWorld = DoorwayPortalTransform.InteriorToWorld(entry.YawDeg, tMeters);
        var interior = Lighting.EnvironmentController.CellInterior(instance);
        instance.Transform = ToGodot(toWorld);
        _hostRoot!.AddChild(instance);

        var door = entry.Doors[Math.Clamp(mount.ActiveDoorIndex, 0, entry.Doors.Count - 1)];
        var rig = new MountedCellRig(entry.CellFormKey, SeamlessMode.InPlace)
        {
            CellRoot = instance,
            Interior = interior,
            WorldToInterior = toWorld.Inverse(),
            CellBounds = SeamlessCellRuntime.MeasureCellBounds(instance),
            LastCrossingProbe = ActorRegistry.Player?.Node is { } player && GodotObject.IsInstanceValid(player)
                ? ToNum(player.GlobalPosition)
                : null,
            QuadFrame = ExteriorQuadFrame(exteriorDoor, door),
            QuadFrameDoor = mount.ActiveDoorIndex,
        };
        rig.ExteriorDoors[mount.ActiveDoorIndex] = exteriorDoor;
        return rig;
    }

    private static void CloseExteriorDoors(MountedCellRig rig)
    {
        foreach (var door in rig.ExteriorDoors.Values)
        {
            if (GodotObject.IsInstanceValid(door))
                SeamlessCellRuntime.SetSeamlessDoorOpen(door, false);
        }
        rig.ExteriorDoors.Clear();
    }

    private static Node3D? ResolveInteriorDoor(MountedCellRig rig, SeamlessInteriorEntry entry, int doorIndex)
    {
        if (rig.InteriorDoors.TryGetValue(doorIndex, out var cached) && GodotObject.IsInstanceValid(cached))
            return cached;
        if (rig.CellRoot == null || !GodotObject.IsInstanceValid(rig.CellRoot)) return null;
        if (doorIndex < 0 || doorIndex >= entry.Doors.Count) return null;
        var found = SeamlessCellRuntime.FindNodeByFormKey(rig.CellRoot, entry.Doors[doorIndex].InteriorDoorKey);
        if (found != null) rig.InteriorDoors[doorIndex] = found;
        return found;
    }
}
