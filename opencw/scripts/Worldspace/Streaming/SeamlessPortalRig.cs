using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Worldspace.Seamless;
using NumVec3 = System.Numerics.Vector3;

namespace OpenCommonwealth;

internal sealed class MountedCellRig
{
    public string CellFormKey { get; }
    public SeamlessMode Mode { get; }
    public Node3D? CellRoot { get; set; }
    public Services.Lighting.InteriorLighting? Interior { get; set; }
    public SubViewport? PortalViewport { get; set; }
    public Camera3D? PortalCamera { get; set; }
    public MeshInstance3D? PortalQuad { get; set; }
    public SubViewport? ReturnPortalViewport { get; set; }
    public Camera3D? ReturnPortalCamera { get; set; }
    public MeshInstance3D? ReturnPortalQuad { get; set; }
    public RigidTransform3D WorldToInterior { get; set; }
    public RigidTransform3D InteriorToWorld => WorldToInterior.Inverse();
    public PortalQuadFrame QuadFrame { get; set; }
    public int QuadFrameDoor { get; set; }
    public PortalQuadFrame ReturnQuadFrame { get; set; }
    public DoorwayCrossingState CrossingSide { get; set; }
    public NumVec3? LastCrossingProbe { get; set; }
    public Aabb? CellBounds { get; set; }
    public SeamlessOpenings? Openings { get; set; }
    public Lighting.EnvironmentController? PortalEnvironment { get; set; }
    public Dictionary<int, Node3D> ExteriorDoors { get; } = new();
    public Dictionary<int, Node3D> InteriorDoors { get; } = new();

    public MountedCellRig(string cellFormKey, SeamlessMode mode)
    {
        CellFormKey = cellFormKey;
        Mode = mode;
    }
}

internal static class SeamlessPortalRig
{
    public static readonly Vector3 PortalActiveOffset = new(0f, -500f, 0f);
    private const string PortalShaderPath = "res://shaders/lighting/doorway_portal.gdshader";
    private const string GiHoldMethod = "viewport_set_gi_hold";
    private static readonly bool GiHoldHook = ClassDB.ClassHasMethod("RenderingServer", GiHoldMethod);
    private static Shader? _portalShader;

    public static MountedCellRig MountPortal(ActiveSeamlessMount mount, Node3D instance, Node3D exteriorDoor, Node3D hostRoot)
    {
        var entry = mount.Entry;
        var door = entry.Doors[Math.Clamp(mount.ActiveDoorIndex, 0, entry.Doors.Count - 1)];
        var viewport = CreateViewport(entry.CellFormKey);
        var portalEnv = new Lighting.EnvironmentController { Name = PlayCellLifecycle.EnvironmentNodeName };
        portalEnv.SuppressGlobalShaderWritesForGood();
        portalEnv.ReferenceView = true;
        var portalCam = new Camera3D
        {
            Name = "PortalCamera",
            Attributes = Services.Lighting.LightingUnits.StorageAttributes(new CameraAttributesPractical { AutoExposureEnabled = false }),
        };
        viewport.AddChild(portalEnv);
        viewport.AddChild(instance);
        viewport.AddChild(portalCam);
        portalCam.MakeCurrent();
        hostRoot.AddChild(viewport);
        if (GiHoldHook) RenderingServer.Singleton.Call(GiHoldMethod, viewport.GetViewportRid(), true);
        var interior = Lighting.EnvironmentController.CellInterior(instance);
        portalEnv.AdoptCell(instance, hideMarkers: true);

        var doorOrigin = ToNum(exteriorDoor.GlobalPosition);
        var interiorDoor = SeamlessCellRuntime.FindNodeByFormKey(instance, door.InteriorDoorKey);
        var quadFrame = ExteriorQuadFrame(exteriorDoor, door);
        var quad = CreateQuad(entry.CellFormKey, viewport, quadFrame);
        hostRoot.AddChild(quad);

        var w2i = DoorwayPortalTransform.DoorWorldToInterior(door, doorOrigin);
        var returnQuadFrame = ReturnFrame(instance, interiorDoor, door, w2i, quadFrame);
        var returnVp = CreateReturnViewport(entry.CellFormKey);
        var returnCam = new Camera3D { Name = "ReturnPortalCamera" };
        returnVp.AddChild(returnCam);
        returnCam.MakeCurrent();
        hostRoot.AddChild(returnVp);
        if (GiHoldHook) RenderingServer.Singleton.Call(GiHoldMethod, returnVp.GetViewportRid(), true);
        var mainVp = hostRoot.GetViewport();
        if (mainVp != null) returnVp.World3D = mainVp.World3D;
        var returnQuad = CreateQuad($"Return_{entry.CellFormKey}", returnVp, returnQuadFrame);
        instance.AddChild(returnQuad);

        var rig = new MountedCellRig(entry.CellFormKey, SeamlessMode.DoorwayPortal)
        {
            CellRoot = instance,
            Interior = interior,
            PortalViewport = viewport,
            PortalCamera = portalCam,
            PortalQuad = quad,
            PortalEnvironment = portalEnv,
            ReturnPortalViewport = returnVp,
            ReturnPortalCamera = returnCam,
            ReturnPortalQuad = returnQuad,
            WorldToInterior = w2i,
            QuadFrame = quadFrame,
            ReturnQuadFrame = returnQuadFrame,
            CellBounds = SeamlessCellRuntime.MeasureCellBounds(instance),
        };
        rig.ExteriorDoors[mount.ActiveDoorIndex] = exteriorDoor;
        if (interiorDoor != null) rig.InteriorDoors[mount.ActiveDoorIndex] = interiorDoor;
        return rig;
    }

    public static void Sync(
        ActiveSeamlessMount mount,
        MountedCellRig rig,
        Camera3D? mainCamera,
        Viewport? mainViewport,
        bool logicallyInside)
    {
        if (rig.Mode != SeamlessMode.DoorwayPortal || rig.PortalViewport == null || rig.PortalCamera == null)
            return;

        bool promoted = rig.CrossingSide == DoorwayCrossingState.Interior;
        if (promoted || logicallyInside)
        {
            if (rig.PortalQuad != null && GodotObject.IsInstanceValid(rig.PortalQuad))
                rig.PortalQuad.Visible = false;
            SyncReturn(rig, promoted ? mainCamera : rig.PortalCamera, mount.AnyDoorOpen, promoted);
            return;
        }

        SyncReturn(rig, null, false, false);
        bool active = mount.PortalViewportActive && mainCamera != null && GodotObject.IsInstanceValid(mainCamera);
        rig.PortalViewport.RenderTargetUpdateMode = active
            ? SubViewport.UpdateMode.Always
            : SubViewport.UpdateMode.Disabled;
        if (rig.PortalQuad != null && GodotObject.IsInstanceValid(rig.PortalQuad))
            rig.PortalQuad.Visible = active;
        if (!active || mainCamera == null) return;

        if (mainViewport != null)
        {
            var vpSize = (Vector2I)mainViewport.GetVisibleRect().Size;
            if (vpSize.X > 0 && vpSize.Y > 0 && rig.PortalViewport.Size != vpSize)
                rig.PortalViewport.Size = vpSize;
        }

        var camWorld = mainCamera.GlobalTransform;
        rig.PortalCamera.Fov = mainCamera.Fov;
        rig.PortalCamera.Far = mainCamera.Far;
        rig.PortalCamera.Near = DoorwayPortalTransform.ComputeForwardNearPlane(
            ToNum(camWorld.Origin), ToNum(-camWorld.Basis.Z), rig.QuadFrame, (float)mainCamera.Near, (float)mainCamera.Far);
        rig.PortalCamera.GlobalTransform = CameraToInterior(camWorld, rig.WorldToInterior);
        CompositeIntoMainView(rig);
    }

    private static void CompositeIntoMainView(MountedCellRig rig)
    {
        var env = rig.PortalEnvironment?.WorldEnvironmentNode?.Environment;
        if (env != null)
        {
            if (env.GlowEnabled) env.GlowEnabled = false;
            if (env.AdjustmentEnabled) env.AdjustmentEnabled = false;
        }
        double display = rig.PortalEnvironment?.DisplayExposure ?? 1.0;
        if (rig.PortalQuad?.Mesh is QuadMesh qm && qm.Material is ShaderMaterial mat)
            mat.SetShaderParameter("portal_gain", display > 0.0 ? (float)(1.0 / display) : 1f);
    }

    public static void BindActiveDoor(MountedCellRig rig, SeamlessInteriorEntry entry, int doorIndex, Node3D exteriorDoor)
    {
        if (doorIndex < 0 || doorIndex >= entry.Doors.Count) return;
        var door = entry.Doors[doorIndex];
        var quadFrame = ExteriorQuadFrame(exteriorDoor, door);
        rig.WorldToInterior = DoorwayPortalTransform.DoorWorldToInterior(door, ToNum(exteriorDoor.GlobalPosition));
        rig.QuadFrame = quadFrame;
        rig.ReturnQuadFrame = ReturnFrame(rig.CellRoot, rig.InteriorDoors.GetValueOrDefault(doorIndex), door, rig.WorldToInterior, quadFrame);
        rig.LastCrossingProbe = null;
        PlaceQuad(rig.PortalQuad, quadFrame);
        PlaceQuad(rig.ReturnPortalQuad, rig.ReturnQuadFrame);
    }

    private static void PlaceQuad(MeshInstance3D? quad, PortalQuadFrame frame)
    {
        if (quad == null || !GodotObject.IsInstanceValid(quad)) return;
        quad.Transform = QuadTransform(frame);
        if (quad.Mesh is QuadMesh mesh) mesh.Size = new Vector2(frame.WidthM, frame.HeightM);
    }

    private static Transform3D QuadTransform(PortalQuadFrame frame) =>
        new(new Basis(ToGodotVec(frame.Right), ToGodotVec(frame.Up), ToGodotVec(frame.Outward)), ToGodotVec(frame.Origin));

    public static void HoldExteriorLook(MountedCellRig rig, World3D? world)
    {
        if (rig.ReturnPortalCamera == null || !GodotObject.IsInstanceValid(rig.ReturnPortalCamera)) return;
        var env = world?.Environment?.Duplicate() as Godot.Environment;
        if (env != null)
        {
            env.TonemapMode = Godot.Environment.ToneMapper.Linear;
            env.GlowEnabled = false;
            env.AdjustmentEnabled = false;
            foreach (var prop in new[] { Lighting.ExposureHost.LocalExposureEnabledProperty, Lighting.ExposureHost.NightVisionEnabledProperty })
                if (env.Get(prop).VariantType == Variant.Type.Bool) env.Set(prop, false);
        }
        rig.ReturnPortalCamera.Environment = env;
        rig.ReturnPortalCamera.Attributes = Services.Lighting.LightingUnits.StorageAttributes(new CameraAttributesPractical { AutoExposureEnabled = false });
    }

    public static void ReleaseExteriorLook(MountedCellRig rig)
    {
        SyncReturn(rig, null, false, false);
        if (rig.ReturnPortalCamera == null || !GodotObject.IsInstanceValid(rig.ReturnPortalCamera)) return;
        rig.ReturnPortalCamera.Environment = null;
        rig.ReturnPortalCamera.Attributes = null;
    }

    public static bool IsVisible(MountedCellRig rig, Camera3D? mainCamera)
    {
        if (rig.Mode != SeamlessMode.DoorwayPortal || mainCamera == null || !GodotObject.IsInstanceValid(mainCamera))
            return false;
        var frame = rig.QuadFrame;
        var center = ToGodotVec(frame.Origin);
        double radius = 0.5 * Math.Sqrt(frame.WidthM * frame.WidthM + frame.HeightM * frame.HeightM);
        foreach (var plane in mainCamera.GetFrustum())
        {
            if (plane.DistanceTo(center) > radius) return false;
        }
        return true;
    }

    public static void Dispose(MountedCellRig rig)
    {
        if (rig.PortalCamera != null && GodotObject.IsInstanceValid(rig.PortalCamera)) rig.PortalCamera.ClearCurrent(false);
        if (rig.ReturnPortalCamera != null && GodotObject.IsInstanceValid(rig.ReturnPortalCamera)) rig.ReturnPortalCamera.ClearCurrent(false);
        if (rig.CellRoot != null && GodotObject.IsInstanceValid(rig.CellRoot) && !rig.CellRoot.IsQueuedForDeletion())
            rig.CellRoot.QueueFree();
        if (rig.PortalQuad != null && GodotObject.IsInstanceValid(rig.PortalQuad)) rig.PortalQuad.QueueFree();
        if (rig.ReturnPortalQuad != null && GodotObject.IsInstanceValid(rig.ReturnPortalQuad)) rig.ReturnPortalQuad.QueueFree();
        if (rig.ReturnPortalViewport != null && GodotObject.IsInstanceValid(rig.ReturnPortalViewport)) rig.ReturnPortalViewport.QueueFree();
        if (rig.PortalViewport != null && GodotObject.IsInstanceValid(rig.PortalViewport)) rig.PortalViewport.QueueFree();
    }

    public static Transform3D ToGodot(RigidTransform3D t) =>
        new(new Basis(ToGodotVec(t.BasisX), ToGodotVec(t.BasisY), ToGodotVec(t.BasisZ)), ToGodotVec(t.Origin));

    public static Vector3 ToGodotVec(NumVec3 v) => new(v.X, v.Y, v.Z);

    public static NumVec3 ToNum(Vector3 v) => new((float)v.X, (float)v.Y, (float)v.Z);

    public static PortalQuadFrame ExteriorQuadFrame(Node3D exteriorDoor, SeamlessDoorBinding door)
    {
        var origin = ToNum(exteriorDoor.GlobalPosition);
        return DoorwayPortalTransform.ComputePortalFrame(
            origin, DoorwayPortalTransform.OutsideArrivalAt(door, origin), CollectMeshCorners(exteriorDoor), frontOfDoor: true);
    }

    private static void SyncReturn(MountedCellRig rig, Camera3D? interiorCamera, bool active, bool promotedToMainWorld)
    {
        if (rig.ReturnPortalViewport == null || rig.ReturnPortalCamera == null) return;
        bool on = active && interiorCamera != null && GodotObject.IsInstanceValid(interiorCamera);
        rig.ReturnPortalViewport.RenderTargetUpdateMode = on
            ? SubViewport.UpdateMode.Always
            : SubViewport.UpdateMode.Disabled;
        if (rig.ReturnPortalQuad != null && GodotObject.IsInstanceValid(rig.ReturnPortalQuad))
            rig.ReturnPortalQuad.Visible = on;
        if (!on || interiorCamera == null) return;
        if (rig.PortalQuad != null && GodotObject.IsInstanceValid(rig.PortalQuad))
            rig.PortalQuad.Visible = false;
        KeepReturnQuadBehind(rig, interiorCamera);

        var vp = interiorCamera.GetViewport();
        if (vp != null)
        {
            var sz = (Vector2I)vp.GetVisibleRect().Size;
            if (sz.X > 0 && sz.Y > 0 && rig.ReturnPortalViewport.Size != sz)
                rig.ReturnPortalViewport.Size = sz;
        }

        PlaceReturnCamera(rig, interiorCamera, promotedToMainWorld);
        double display = rig.ReturnPortalCamera.Environment?.TonemapExposure ?? 1.0;
        if (rig.ReturnPortalQuad?.Mesh is QuadMesh qm && qm.Material is ShaderMaterial mat)
            mat.SetShaderParameter("portal_gain", display > 0.0 ? (float)(1.0 / display) : 1f);
    }

    public static Camera3D? PlaceReturnCamera(MountedCellRig rig, Camera3D interiorCamera, bool promotedToMainWorld)
    {
        if (rig.ReturnPortalCamera is not { } camera || !GodotObject.IsInstanceValid(camera) || !camera.IsInsideTree()) return null;
        var camXform = interiorCamera.GlobalTransform;
        if (promotedToMainWorld) camXform.Origin -= PortalActiveOffset;
        var extXform = CameraToInterior(camXform, rig.InteriorToWorld);
        camera.GlobalTransform = extXform;
        camera.Fov = interiorCamera.Fov;
        camera.Far = interiorCamera.Far;
        camera.Near = DoorwayPortalTransform.ComputeReturnNearPlane(
            ToNum(extXform.Origin), ToNum(-extXform.Basis.Z), rig.QuadFrame, (float)interiorCamera.Near);
        return camera;
    }

    private static void KeepReturnQuadBehind(MountedCellRig rig, Camera3D camera)
    {
        if (rig.ReturnPortalQuad is not { } quad || !GodotObject.IsInstanceValid(quad)
            || rig.CellRoot is not { } cell || !GodotObject.IsInstanceValid(cell) || !cell.IsInsideTree())
            return;
        var cameraInCell = cell.GlobalTransform.AffineInverse() * camera.GlobalTransform.Origin;
        float clearance = MathF.Max(DoorwayPortalTransform.ReturnCameraClearanceM, (float)camera.Near * 2f);
        var opening = DoorwayPortalTransform.ComputeReturnFrame(rig.WorldToInterior, rig.QuadFrame);
        quad.Transform = QuadTransform(DoorwayPortalTransform.KeepBehindCamera(rig.ReturnQuadFrame, ToNum(cameraInCell), clearance, opening.Outward));
    }

    private static SubViewport CreateViewport(string cellFormKey)
    {
        string safe = cellFormKey.Replace(':', '_');
        return new SubViewport
        {
            Name = $"SeamlessPortalVp_{safe}",
            OwnWorld3D = true,
            UseHdr2D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
            Size = new Vector2I(1280, 720),
        };
    }

    private static SubViewport CreateReturnViewport(string cellFormKey)
    {
        string safe = cellFormKey.Replace(':', '_');
        return new SubViewport
        {
            Name = $"SeamlessReturnVp_{safe}",
            OwnWorld3D = false,
            UseHdr2D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
            Size = new Vector2I(1280, 720),
        };
    }

    private static PortalQuadFrame ReturnFrame(Node3D? cell, Node3D? interiorDoor, SeamlessDoorBinding door, in RigidTransform3D worldToInterior, in PortalQuadFrame exteriorFrame)
    {
        var mapped = DoorwayPortalTransform.ComputeReturnFrame(worldToInterior, exteriorFrame);
        if (cell == null || interiorDoor == null || !GodotObject.IsInstanceValid(cell) || !GodotObject.IsInstanceValid(interiorDoor)) return mapped;
        var toCell = cell.GlobalTransform.AffineInverse();
        var doorInCell = toCell * interiorDoor.GlobalTransform;
        var corners = new List<NumVec3>(16);
        CollectGeometryCorners(interiorDoor, toCell, corners);
        var q = doorInCell.Basis.Orthonormalized().GetRotationQuaternion();
        return DoorwayPortalTransform.ComputeDoorFaceFrame(
            ToNum(doorInCell.Origin),
            new System.Numerics.Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W),
            door.InsideArrivalMeters(),
            corners,
            mapped);
    }

    private static void CollectGeometryCorners(Node node, in Transform3D toCell, List<NumVec3> corners)
    {
        if (node is GeometryInstance3D geometry && geometry.GetAabb() is var aabb && aabb.Size.LengthSquared() > 1e-4f)
        {
            var toCellXf = toCell * geometry.GlobalTransform;
            for (int i = 0; i < 8; i++) corners.Add(ToNum(toCellXf * aabb.GetEndpoint(i)));
        }
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++) CollectGeometryCorners(node.GetChild(i), toCell, corners);
    }

    private static List<NumVec3>? CollectMeshCorners(Node3D doorRoot)
    {
        var corners = new List<NumVec3>(16);
        CollectMeshCornersCore(doorRoot, corners);
        return corners.Count > 0 ? corners : null;
    }

    private static void CollectMeshCornersCore(Node node, List<NumVec3> corners)
    {
        if (node is VisualInstance3D vi && vi.Visible)
        {
            var aabb = vi.GetAabb();
            if (aabb.Size.LengthSquared() > 1e-4f)
            {
                for (int i = 0; i < 8; i++)
                    corners.Add(ToNum(vi.GlobalTransform * aabb.GetEndpoint(i)));
            }
        }
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++) CollectMeshCornersCore(node.GetChild(i), corners);
    }

    private static MeshInstance3D CreateQuad(string cellFormKey, SubViewport viewport, PortalQuadFrame frame)
    {
        _portalShader ??= ResourceLoader.Load<Shader>(PortalShaderPath);
        var mat = new ShaderMaterial { Shader = _portalShader };
        mat.SetShaderParameter("portal_tex", viewport.GetTexture());
        var mesh = new QuadMesh { Size = new Vector2(frame.WidthM, frame.HeightM), Material = mat };
        return new MeshInstance3D
        {
            Name = $"SeamlessPortalQuad_{cellFormKey.Replace(':', '_')}",
            Mesh = mesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            GIMode = GeometryInstance3D.GIModeEnum.Disabled,
            Visible = false,
            Transform = QuadTransform(frame),
        };
    }

    private static Transform3D CameraToInterior(Transform3D camWorld, RigidTransform3D w2i)
    {
        var origin = ToGodotVec(w2i.TransformPoint(ToNum(camWorld.Origin)));
        var bx = ToGodotVec(w2i.TransformDirection(ToNum(camWorld.Basis.X)));
        var by = ToGodotVec(w2i.TransformDirection(ToNum(camWorld.Basis.Y)));
        var bz = ToGodotVec(w2i.TransformDirection(ToNum(camWorld.Basis.Z)));
        return new Transform3D(new Basis(bx, by, bz), origin);
    }
}
