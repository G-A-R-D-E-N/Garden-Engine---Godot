using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Graphics;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Looks;

namespace OpenCommonwealth;

public readonly struct CameraPose
{
    public readonly Vector3 Offset;
    public readonly float Fov;
    public readonly float LookScale;
    public readonly float YawLimit;
    public readonly bool BodyVisible;
    public readonly bool AllowsMovement;
    public readonly bool AimsAtFocus;

    public CameraPose(
        Vector3 offset,
        float fov = 75f,
        float lookScale = 1f,
        float yawLimit = 0f,
        bool bodyVisible = false,
        bool allowsMovement = true,
        bool aimsAtFocus = false)
    {
        Offset = offset;
        Fov = fov;
        LookScale = lookScale;
        YawLimit = yawLimit;
        BodyVisible = bodyVisible;
        AllowsMovement = allowsMovement;
        AimsAtFocus = aimsAtFocus;
    }
}

public static class CameraPoses
{
    public const float AimFov = 55f;

    public static float BaseFov { get; set; } = (float)GraphicsOptions.DefaultVerticalFov;

    public static float Scaled(float poseFov) => (float)GraphicsOptions.PoseFov(poseFov, BaseFov);

    public static CameraPose For(CameraMode mode, float thirdDistance, float thirdHeight) => mode switch
    {
        CameraMode.FirstPerson => new CameraPose(Vector3.Zero),
        CameraMode.ThirdPerson => new CameraPose(new Vector3(0f, thirdHeight, thirdDistance), bodyVisible: true),
        CameraMode.IronSights => new CameraPose(Vector3.Zero, fov: AimFov, lookScale: 0.6f),
        CameraMode.Furniture => new CameraPose(Vector3.Zero, yawLimit: Mathf.DegToRad(80f), allowsMovement: false),
        CameraMode.Dialogue => new CameraPose(
            Vector3.Zero, fov: 65f, lookScale: 0f,
            bodyVisible: false, allowsMovement: false, aimsAtFocus: true),
        CameraMode.Mount => new CameraPose(
            new Vector3(0f, 1.0f, 4.2f), bodyVisible: true, allowsMovement: false),
        CameraMode.Vats => new CameraPose(
            new Vector3(0f, 0.6f, 3.5f), fov: 60f, lookScale: 0f,
            bodyVisible: true, allowsMovement: false, aimsAtFocus: true),
        CameraMode.CharGen => new CameraPose(
            new Vector3(0f, 0f, -CharGenCamera.DefaultDistance), fov: CharGenCamera.DefaultFov, lookScale: 0f,
            bodyVisible: true, allowsMovement: false, aimsAtFocus: true),
        _ => new CameraPose(Vector3.Zero),
    };
}

internal sealed class CharGenCameraHost
{
    private float _orbitYaw;
    private CharGenCameraState? _state;
    private Node3D? _lightRig;
    private readonly List<(OmniLight3D Light, Vector3 Offset, double Energy)> _lights = new();

    internal void PrepareEnter(CharGenCameraState? state)
    {
        _orbitYaw = 0f;
        _state = state;
    }

    internal void EnsureLightRig(Node3D host, Node3D subject, float cameraRadius)
    {
        if (!host.IsInsideTree() || !GodotObject.IsInstanceValid(subject)) return;
        if (_lightRig is not null && GodotObject.IsInstanceValid(_lightRig))
        {
            UpdateLightRig(host, subject, cameraRadius);
            return;
        }
        var rig = new Node3D { Name = "CharGenLightRig", TopLevel = true };
        var key = new OmniLight3D
        {
            Name = "CharGenKeyLight",
            LightColor = new Color(1.0f, 0.91f, 0.76f),
            LightEnergy = 3.20f,
            OmniRange = 6.0f,
            OmniAttenuation = 1.0f,
            ShadowEnabled = false,
            Position = new Vector3(-0.75f, 1.92f, -0.95f),
        };
        var fill = new OmniLight3D
        {
            Name = "CharGenFillLight",
            LightColor = new Color(0.96f, 0.93f, 0.88f),
            LightEnergy = 1.55f,
            OmniRange = 5.5f,
            OmniAttenuation = 1.1f,
            ShadowEnabled = false,
            Position = new Vector3(0.95f, 1.62f, -0.88f),
        };
        var rim = new OmniLight3D
        {
            Name = "CharGenRimLight",
            LightColor = new Color(1.0f, 0.94f, 0.82f),
            LightEnergy = 1.45f,
            OmniRange = 5.0f,
            OmniAttenuation = 1.1f,
            ShadowEnabled = false,
            Position = new Vector3(0.45f, 2.10f, 0.95f),
        };
        rig.AddChild(key);
        rig.AddChild(fill);
        rig.AddChild(rim);
        host.AddChild(rig);
        _lightRig = rig;
        _lights.Clear();
        foreach (var light in new[] { key, fill, rim }) _lights.Add((light, light.Position, light.LightEnergy));
        UpdateLightRig(host, subject, cameraRadius);
    }

    internal bool Orbit(float deltaRadians, Node3D host, Camera3D? camera, Node3D? subject, float cameraRadius)
    {
        if (!float.IsFinite(deltaRadians)) return true;
        _orbitYaw = CharGenCamera.ClampOrbitYaw(_orbitYaw + deltaRadians);
        return PositionCamera(host, camera, subject, cameraRadius);
    }

    internal bool TickAndPosition(float dt, Node3D host, Camera3D? camera, Node3D? subject, float cameraRadius)
    {
        _state?.Tick(dt);
        return PositionCamera(host, camera, subject, cameraRadius);
    }

    internal bool PositionCamera(Node3D host, Camera3D? camera, Node3D? subject, float cameraRadius)
    {
        if (!host.IsInsideTree() || camera == null || !GodotObject.IsInstanceValid(camera) || !camera.IsInsideTree())
            return true;
        if (subject == null || !GodotObject.IsInstanceValid(subject)) return false;
        if (!subject.IsInsideTree()) return true;

        var origin = subject.GlobalPosition;
        var spec = _state?.CurrentSpec ?? new CharGenCameraZoomSpec(
            CharGenCamera.DefaultDistance,
            CharGenCamera.DefaultCameraHeight,
            CharGenCamera.DefaultTargetHeight,
            CharGenCamera.DefaultFov);
        var lateralOffset = _state?.LateralPanOffset ?? 0f;
        var frame = CharGenCamera.ComputeFrame(
            (float)origin.X,
            (float)origin.Y,
            (float)origin.Z,
            (float)subject.GlobalRotation.Y,
            _orbitYaw,
            spec.Distance,
            spec.CameraHeight,
            spec.TargetHeight,
            lateralOffset);
        camera.Fov = CameraPoses.Scaled(spec.Fov);
        var lookAt = new Vector3(frame.TargetX, frame.TargetY, frame.TargetZ);
        var desired = new Vector3(frame.PositionX, frame.PositionY, frame.PositionZ);
        camera.GlobalPosition = ResolvePosition(host, lookAt, desired, cameraRadius);
        UpdateLightRig(host, subject, cameraRadius);
        if (camera.GlobalPosition.DistanceSquaredTo(lookAt) < 0.0001f) return true;
        camera.LookAt(lookAt, Vector3.Up);
        return true;
    }

    internal void Release()
    {
        if (_lightRig is not null)
        {
            if (GodotObject.IsInstanceValid(_lightRig))
            {
                _lightRig.GetParent()?.RemoveChild(_lightRig);
                _lightRig.QueueFree();
            }
            _lightRig = null;
            _lights.Clear();
        }
        _state = null;
        _orbitYaw = 0f;
    }

    internal static void AvoidObstacles(Node3D host, Camera3D camera, float cameraRadius)
    {
        Vector3 motion = camera.GlobalPosition - host.GlobalPosition;
        if (motion.LengthSquared() < 0.0001f) return;
        var player = host.GetParent<CharacterBody3D>();
        var query = new PhysicsShapeQueryParameters3D
        {
            Shape = new SphereShape3D { Radius = Mathf.Max(0.01f, cameraRadius) },
            Transform = new Transform3D(Basis.Identity, host.GlobalPosition),
            Motion = motion,
            CollisionMask = player.CollisionMask,
            Exclude = new Godot.Collections.Array<Rid> { player.GetRid() },
        };
        var fractions = host.GetWorld3D().DirectSpaceState.CastMotion(query);
        if (fractions.Length > 0) camera.GlobalPosition = host.GlobalPosition + motion * fractions[0];
    }

    private void UpdateLightRig(Node3D host, Node3D subject, float cameraRadius)
    {
        if (_lightRig is null || !GodotObject.IsInstanceValid(_lightRig) || !_lightRig.IsInsideTree() || !subject.IsInsideTree())
            return;
        _lightRig.GlobalPosition = subject.GlobalPosition;
        _lightRig.GlobalRotation = new Vector3(0f, subject.GlobalRotation.Y, 0f);
        var face = subject.GlobalPosition + Vector3.Up * CharGenCamera.DefaultTargetHeight;
        var yaw = new Basis(Vector3.Up, subject.GlobalRotation.Y);
        foreach (var (light, offset, energy) in _lights)
        {
            if (!GodotObject.IsInstanceValid(light) || !light.IsInsideTree()) continue;
            var designed = subject.GlobalPosition + yaw * offset;
            var placed = ResolvePosition(host, face, designed, cameraRadius);
            light.GlobalPosition = placed;
            var designedDistance = face.DistanceTo(designed);
            light.LightEnergy = (float)(designedDistance > 0.01 ? energy * Math.Pow(face.DistanceTo(placed) / designedDistance, light.OmniAttenuation) : energy);
        }
    }

    private static Vector3 ResolvePosition(Node3D host, Vector3 pivot, Vector3 desired, float cameraRadius)
    {
        if (!host.IsInsideTree()) return desired;
        Vector3 motion = desired - pivot;
        float desiredLength = (float)motion.Length();
        if (desiredLength < 0.0001f) return desired;
        var world = host.GetWorld3D();
        if (world is null || host.GetParentOrNull<CharacterBody3D>() is not { } player || !player.IsInsideTree()) return desired;
        var query = new PhysicsShapeQueryParameters3D
        {
            Shape = new SphereShape3D { Radius = Mathf.Max(0.01f, cameraRadius) },
            Transform = new Transform3D(Basis.Identity, pivot),
            Motion = motion,
            CollisionMask = player.CollisionMask,
            Exclude = new Godot.Collections.Array<Rid> { player.GetRid() },
        };
        var fractions = world.DirectSpaceState.CastMotion(query);
        if (fractions.Length == 0) return desired;
        float distance = CharGenCamera.ApplyClearance(desiredLength, (float)fractions[0]);
        return pivot + motion.Normalized() * distance;
    }
}
