using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Graphics;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Looks;

namespace OpenCommonwealth;

internal interface ICharGenCameraPose
{
    const string NodeName = "CharGenMirrorChoreography";
    bool IsSwapping { get; }
    float SwapProgress { get; }
    bool IsExitingMirror { get; }
    float ExitHandoffProgress { get; }
}

public readonly struct CameraPose
{
    public readonly Vector3 Offset;
    public readonly float PoseFovDeg;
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
        PoseFovDeg = fov;
        LookScale = lookScale;
        YawLimit = yawLimit;
        BodyVisible = bodyVisible;
        AllowsMovement = allowsMovement;
        AimsAtFocus = aimsAtFocus;
    }
}

public static class CameraPoses
{
    public const float AimFov = CameraPoseRules.AimFov;
    public const float MinVisibleBodyDistance = CameraPoseRules.MinVisibleBodyDistance;

    public static float BaseFov { get; set; } = (float)GraphicsOptions.DefaultVerticalFov;

    public static float Scaled(float poseFov) => (float)GraphicsOptions.PoseFov(poseFov, BaseFov);

    public static bool ShouldShowBody(CameraPose pose, bool transitioning, float eyeToCameraDistance) =>
        CameraPoseRules.ShouldShowBody(pose.BodyVisible, pose.AimsAtFocus, transitioning, eyeToCameraDistance);

    public static CameraPose For(CameraMode mode, float thirdDistance, float thirdHeight, bool furnitureThirdPerson = false) =>
        For(mode, thirdDistance, thirdHeight, CameraThirdPersonProfile.Default, furnitureThirdPerson);

    public static CameraPose For(CameraMode mode, float thirdDistance, float thirdHeight, CameraThirdPersonProfile profile, bool furnitureThirdPerson = false)
    {
        if (mode == CameraMode.Mount)
            return new CameraPose(
                new Vector3(0f, 1.45f, 5.4f),
                fov: 78f,
                lookScale: 0.7f,
                bodyVisible: true,
                allowsMovement: false,
                aimsAtFocus: true);
        var spec = CameraPoseRules.For(
            mode,
            thirdDistance,
            thirdHeight,
            profile,
            furnitureThirdPerson,
            CharGenCamera.DefaultDistance,
            CharGenCamera.DefaultFov);
        return new CameraPose(
            new Vector3(spec.Offset.X, spec.Offset.Y, spec.Offset.Z),
            spec.PoseFovDeg,
            spec.LookScale,
            spec.YawLimit,
            spec.BodyVisible,
            spec.AllowsMovement,
            spec.AimsAtFocus);
    }
}

internal sealed class CharGenCameraHost
{
    private float _orbitYaw;
    private CharGenCameraState? _state;
    private Node3D? _lightRig;
    private readonly List<(OmniLight3D Light, Vector3 Offset, double Energy)> _lights = new();
    private static float KeyKelvin => (float)OpenCommonwealth.Lighting.LightingQuality.Settings.CharGenKeyKelvin;
    private const float CharGenMaxFarMeters = 12.0f;
    private Camera3D? _boundCamera;
    private float _previousCameraFar;
    private bool _cameraFarClamped;
    private WorldEnvironment? _cachedWorldEnv;
    private CameraAttributesPractical? _watchedWorldAttrs;
    private bool _worldAttrsDirty = true;
    private bool _hasLightRigCache;
    private Vector3 _lastRigAnchor;
    private Vector3 _lastRigFace;
    private float _lastRigYaw;
    private float _lastRigRadius;
    private float _lastRigEnergyScale;
    private float _lastRigKeyKelvin;
    private CameraAttributes? _previousCameraAttributes;
    private CameraAttributesPractical? _swapDofAttributes;
    private bool _dofApplied;
    private bool _exitHandoffCaptured;
    private Transform3D _exitStartTransform;
    private float _exitStartFov;
    private float _exitStartProgress;
    private static bool _warnedNoSpaceState;

    internal void PrepareEnter(CharGenCameraState? state)
    {
        _orbitYaw = 0f;
        _state = state;
        _exitHandoffCaptured = false;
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
            LightColor = Colors.White,
            LightTemperature = KeyKelvin,
            LightIntensityLumens = 1000.0f,
            LightEnergy = 1.8f,
            LightSize = 0.30f,
            LightSpecular = 1.0f,
            OmniRange = 4.2f,
            OmniAttenuation = 1.15f,
            OmniShadowMode = OmniLight3D.ShadowMode.Cube,
            ShadowEnabled = true,
            ShadowBias = 0.015f,
            ShadowNormalBias = 0.45f,
            ShadowBlur = 2.6f,
            Position = new Vector3(-0.70f, 2.15f, -0.86f),
        };
        var fill = new OmniLight3D
        {
            Name = "CharGenFillLight",
            LightColor = new Color(0.68f, 0.90f, 0.88f),
            LightIntensityLumens = 1000.0f,
            LightEnergy = 0.85f,
            LightSize = 0.35f,
            OmniRange = 5.5f,
            OmniAttenuation = 1.2f,
            ShadowEnabled = false,
            Position = new Vector3(0.95f, 1.62f, -0.88f),
        };
        var rim = new OmniLight3D
        {
            Name = "CharGenRimLight",
            LightColor = new Color(0.75f, 0.92f, 0.92f),
            LightIntensityLumens = 1000.0f,
            LightEnergy = 0.55f,
            LightSize = 0.25f,
            LightSpecular = 1.0f,
            OmniRange = 5.0f,
            OmniAttenuation = 1.2f,
            ShadowEnabled = false,
            Position = new Vector3(0.38f, 2.12f, 0.88f),
        };
        rig.AddChild(key);
        rig.AddChild(fill);
        rig.AddChild(rim);
        host.AddChild(rig);
        _lightRig = rig;
        _hasLightRigCache = false;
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
        var choreo = subject.GetNodeOrNull<Node>(ICharGenCameraPose.NodeName) as ICharGenCameraPose;
        if (choreo?.IsExitingMirror == true)
        {
            UpdateExitHandoff(host, camera, subject, choreo.ExitHandoffProgress);
            return true;
        }
        _exitHandoffCaptured = false;

        var spec = _state?.CurrentSpec ?? new CharGenCameraZoomSpec(
            CharGenCamera.DefaultDistance,
            CharGenCamera.DefaultCameraHeight,
            CharGenCamera.DefaultTargetHeight,
            CharGenCamera.DefaultFov);
        var lateralOffset = _state?.LateralPanOffset ?? 0f;
        bool headFocus = spec.TargetHeight >= 1.4f;
        bool hasFocusBone = TryGetFocusBoneWorldPosition(subject, headFocus, out var focusWorld);
        var frame = CharGenCamera.ComputeFocusedFrame(
            (float)origin.X,
            (float)origin.Y,
            (float)origin.Z,
            (float)focusWorld.X,
            (float)focusWorld.Y,
            (float)focusWorld.Z,
            hasFocusBone,
            (float)subject.GlobalRotation.Y,
            _orbitYaw,
            spec,
            lateralOffset);
        camera.Fov = CharGenCamera.ResolvePortraitFov(spec.Fov);
        var lookAt = new Vector3(frame.TargetX, frame.TargetY, frame.TargetZ);
        var desired = new Vector3(frame.PositionX, frame.PositionY, frame.PositionZ);
        float probeRadius = headFocus ? cameraRadius : Mathf.Min(cameraRadius, 0.08f);
        if (!headFocus)
            lookAt.Y = (float)(origin.Y + 0.94);
        var resolved = ResolvePosition(host, lookAt, desired, probeRadius);
        resolved = headFocus
            ? ResolveHeadPosition(host, lookAt, desired, resolved, cameraRadius)
            : ResolveBodyPosition(host, camera, lookAt, desired, resolved, probeRadius, spec.Fov);
        camera.GlobalPosition = resolved;
        UpdateLightRig(host, subject, cameraRadius, 1f);
        UpdateSwapRackFocus(camera, choreo, (float)resolved.DistanceTo(lookAt));
        if (camera.GlobalPosition.DistanceSquaredTo(lookAt) < 0.0001f) return true;
        camera.LookAt(lookAt, Vector3.Up);
        return true;
    }

    private Vector3 ResolveHeadPosition(Node3D host, Vector3 lookAt, Vector3 desired, Vector3 resolved, float cameraRadius)
    {
        if (resolved.DistanceTo(lookAt) < 0.45f)
        {
            var right = lookAt - desired;
            right.Y = 0f;
            right = right.LengthSquared() > 1e-6f ? right.Normalized().Cross(Vector3.Up) : Vector3.Right;
            var nudged = ResolvePosition(host, lookAt, desired + right * 0.28f, cameraRadius);
            if (nudged.DistanceTo(lookAt) > resolved.DistanceTo(lookAt))
                resolved = nudged;
        }
        if (resolved.Y < lookAt.Y - 0.12f)
            resolved.Y = (float)(lookAt.Y - 0.12);
        return resolved;
    }

    private Vector3 ResolveBodyPosition(
        Node3D host,
        Camera3D camera,
        Vector3 lookAt,
        Vector3 desired,
        Vector3 resolved,
        float probeRadius,
        float specFov)
    {
        float desiredDist = (float)desired.DistanceTo(lookAt);
        float bestDist = (float)resolved.DistanceTo(lookAt);
        if (bestDist < desiredDist * 0.85f)
        {
            var baseOffset = desired - lookAt;
            ReadOnlySpan<float> candidateAngles = [0.38f, -0.38f, 0.70f, -0.70f, 1.02f, -1.02f];
            foreach (var angle in candidateAngles)
            {
                var rotated = new Basis(Vector3.Up, angle) * baseOffset;
                var candidate = ResolvePosition(host, lookAt, lookAt + rotated, probeRadius);
                float dist = (float)candidate.DistanceTo(lookAt);
                if (dist > bestDist + 0.05f)
                {
                    bestDist = dist;
                    resolved = candidate;
                    if (bestDist >= desiredDist * 0.85f)
                        break;
                }
            }
        }
        if (bestDist < desiredDist * 0.95f)
        {
            float neededFov = Mathf.RadToDeg(2f * Mathf.Atan(1.02f / Mathf.Max(0.45f, bestDist)));
            float baseFov = CharGenCamera.ResolvePortraitFov(specFov);
            camera.Fov = Math.Clamp(MathF.Max(baseFov, neededFov), baseFov, MathF.Max(baseFov, 92f));
        }
        return resolved;
    }

    private void UpdateExitHandoff(Node3D host, Camera3D camera, Node3D subject, float progress)
    {
        if (!_exitHandoffCaptured)
        {
            _exitStartTransform = camera.GlobalTransform;
            _exitStartFov = (float)camera.Fov;
            _exitStartProgress = progress;
            _exitHandoffCaptured = true;
        }
        RestoreCameraAttributes(camera);
        float s = CameraPoseRules.ComputeExitHandoffWeight(progress, _exitStartProgress);

        var forward = -subject.GlobalTransform.Basis.Orthonormalized().Z;
        forward.Y = 0f;
        forward = forward.LengthSquared() > 1e-6f ? forward.Normalized() : Vector3.Forward;

        var targetPos = TryGetFocusBoneWorldPosition(subject, headFocus: true, out var headWorld)
            ? headWorld + forward * 0.04f
            : host.GlobalPosition;
        var targetBasis = Basis.LookingAt(forward, Vector3.Up).Orthonormalized();
        var startBasis = _exitStartTransform.Basis.Orthonormalized();
        float targetFov = CameraPoses.Scaled(CameraPoses.For(CameraMode.FirstPerson, 0f, 0f).PoseFovDeg);

        camera.GlobalPosition = _exitStartTransform.Origin.Lerp(targetPos, s);
        camera.GlobalBasis = startBasis.Slerp(targetBasis, s);
        camera.Fov = Mathf.Lerp(_exitStartFov, targetFov, s);
        UpdateLightRig(host, subject, 0.15f, 1f - s);

        if (subject.GetNodeOrNull<Node3D>("Body") is { } body && GodotObject.IsInstanceValid(body))
            body.Visible = s < 0.85f;
    }

    private void UpdateSwapRackFocus(Camera3D camera, ICharGenCameraPose? choreo, float focusDistance)
    {
        _boundCamera = camera;
        if (!_cameraFarClamped)
        {
            _previousCameraFar = (float)camera.Far;
            if (_previousCameraFar > CharGenMaxFarMeters)
                camera.Far = CharGenMaxFarMeters;
            _cameraFarClamped = true;
        }
        if (!_dofApplied)
        {
            _previousCameraAttributes = camera.Attributes;
            _cachedWorldEnv = ResolveWorldEnvironment(camera);
            _swapDofAttributes = BuildSwapDofAttributes(camera, _cachedWorldEnv);
            camera.Attributes = _swapDofAttributes;
            _dofApplied = true;
        }
        if (_swapDofAttributes is null) return;
        if (_cachedWorldEnv is null || !GodotObject.IsInstanceValid(_cachedWorldEnv))
            _cachedWorldEnv = ResolveWorldEnvironment(camera);
        if (_cachedWorldEnv?.CameraAttributes is CameraAttributesPractical worldAttrs)
        {
            WatchWorldAttrs(worldAttrs);
            if (_worldAttrsDirty)
            {
                _worldAttrsDirty = false;
                SyncExposureFrom(worldAttrs, _swapDofAttributes);
            }
        }
        float dist = MathF.Max(0.45f, focusDistance);
        if (choreo?.IsSwapping == true)
        {
            float pulse = MathF.Sin(choreo.SwapProgress * MathF.PI);
            _swapDofAttributes.DofBlurFarEnabled = true;
            _swapDofAttributes.DofBlurNearEnabled = true;
            _swapDofAttributes.DofBlurFarDistance = Mathf.Lerp(dist + 0.55f, dist + 0.18f, pulse);
            _swapDofAttributes.DofBlurNearDistance = MathF.Max(0.15f, Mathf.Lerp(dist - 0.45f, dist - 0.15f, pulse));
            _swapDofAttributes.DofBlurFarTransition = 0.65f;
            _swapDofAttributes.DofBlurNearTransition = 0.45f;
            _swapDofAttributes.DofBlurAmount = Mathf.Lerp(0.065f, 0.14f, pulse);
            return;
        }
        _swapDofAttributes.DofBlurFarEnabled = true;
        _swapDofAttributes.DofBlurNearEnabled = false;
        _swapDofAttributes.DofBlurFarDistance = dist + 0.65f;
        _swapDofAttributes.DofBlurFarTransition = 0.85f;
        _swapDofAttributes.DofBlurAmount = 0.065f;
    }

    private void WatchWorldAttrs(CameraAttributesPractical worldAttrs)
    {
        if (ReferenceEquals(_watchedWorldAttrs, worldAttrs)) return;
        UnwatchWorldAttrs();
        _watchedWorldAttrs = worldAttrs;
        _watchedWorldAttrs.Changed += OnWorldAttrsChanged;
        _worldAttrsDirty = true;
    }

    private void UnwatchWorldAttrs()
    {
        if (_watchedWorldAttrs is not null && GodotObject.IsInstanceValid(_watchedWorldAttrs))
            _watchedWorldAttrs.Changed -= OnWorldAttrsChanged;
        _watchedWorldAttrs = null;
        _worldAttrsDirty = true;
    }

    private void OnWorldAttrsChanged() => _worldAttrsDirty = true;

    private static StringName[]? _exposureProperties;

    private static void SyncExposureFrom(CameraAttributesPractical source, CameraAttributesPractical target)
    {
        _exposureProperties ??= ClassDB.ClassGetPropertyList(nameof(CameraAttributesPractical))
            .Where(p => ((PropertyUsageFlags)p["usage"].AsInt64()).HasFlag(PropertyUsageFlags.Storage))
            .Select(p => p["name"].AsString())
            .Where(n => !n.StartsWith("dof_", StringComparison.Ordinal) && n != "resource_name" && n != "resource_local_to_scene" && n != "script")
            .Select(n => new StringName(n))
            .ToArray();
        foreach (var name in _exposureProperties)
        {
            var value = source.Get(name);
            if (!Equals(target.Get(name).Obj, value.Obj)) target.Set(name, value);
        }
    }

    private static WorldEnvironment? ResolveWorldEnvironment(Camera3D camera) =>
        camera.GetTree()?.CurrentScene?.FindChild("WorldEnvironment", true, false) as WorldEnvironment;

    private static CameraAttributesPractical BuildSwapDofAttributes(Camera3D camera, WorldEnvironment? worldEnv)
    {
        var source = camera.Attributes as CameraAttributesPractical
            ?? worldEnv?.CameraAttributes as CameraAttributesPractical;
        var attrs = source is not null
            ? (CameraAttributesPractical)source.Duplicate()
            : new CameraAttributesPractical();
        attrs.DofBlurFarEnabled = true;
        attrs.DofBlurNearEnabled = true;
        attrs.DofBlurAmount = 0.02f;
        return attrs;
    }

    private void RestoreCameraAttributes(Camera3D? camera)
    {
        var target = camera ?? _boundCamera;
        if (_cameraFarClamped)
        {
            if (target is not null && GodotObject.IsInstanceValid(target) && _previousCameraFar > 0f)
                target.Far = _previousCameraFar;
            _cameraFarClamped = false;
            _previousCameraFar = 0f;
        }
        UnwatchWorldAttrs();
        _cachedWorldEnv = null;
        if (!_dofApplied) return;
        if (target is not null && GodotObject.IsInstanceValid(target))
            target.Attributes = _previousCameraAttributes is not null && GodotObject.IsInstanceValid(_previousCameraAttributes)
                ? _previousCameraAttributes
                : null;
        if (_swapDofAttributes is not null && GodotObject.IsInstanceValid(_swapDofAttributes))
            _swapDofAttributes.Dispose();
        _previousCameraAttributes = null;
        _swapDofAttributes = null;
        _boundCamera = null;
        _dofApplied = false;
    }

    internal void Release()
    {
        RestoreCameraAttributes(null);
        _exitHandoffCaptured = false;
        _hasLightRigCache = false;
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

    private void UpdateLightRig(Node3D host, Node3D subject, float cameraRadius, float energyScale = 1f)
    {
        if (_lightRig is null || !GodotObject.IsInstanceValid(_lightRig) || !_lightRig.IsInsideTree() || !subject.IsInsideTree())
            return;
        bool hasHead = TryGetFocusBoneWorldPosition(subject, headFocus: true, out var headWorld);
        var anchor = hasHead
            ? new Vector3(headWorld.X, subject.GlobalPosition.Y, headWorld.Z)
            : subject.GlobalPosition;
        _lightRig.GlobalPosition = anchor;
        _lightRig.GlobalRotation = new Vector3(0f, subject.GlobalRotation.Y, 0f);
        var face = hasHead ? headWorld : anchor + Vector3.Up * CharGenCamera.DefaultTargetHeight;
        float subjectYaw = (float)subject.GlobalRotation.Y;
        float keyKelvin = KeyKelvin;
        if (_hasLightRigCache
            && _lastRigAnchor.DistanceSquaredTo(anchor) < 1e-6f
            && _lastRigFace.DistanceSquaredTo(face) < 1e-6f
            && MathF.Abs(_lastRigYaw - subjectYaw) < 1e-4f
            && MathF.Abs(_lastRigRadius - cameraRadius) < 1e-4f
            && MathF.Abs(_lastRigEnergyScale - energyScale) < 1e-4f
            && MathF.Abs(_lastRigKeyKelvin - keyKelvin) < 1e-2f)
            return;
        _hasLightRigCache = true;
        _lastRigAnchor = anchor;
        _lastRigFace = face;
        _lastRigYaw = subjectYaw;
        _lastRigRadius = cameraRadius;
        _lastRigEnergyScale = energyScale;
        _lastRigKeyKelvin = keyKelvin;
        _lightRig.GlobalPosition = anchor;
        _lightRig.GlobalRotation = new Vector3(0f, subjectYaw, 0f);
        var yaw = new Basis(Vector3.Up, subjectYaw);
        if (_lights.Count > 0 && GodotObject.IsInstanceValid(_lights[0].Light) && Math.Abs(_lights[0].Light.LightTemperature - keyKelvin) > 1e-2)
            _lights[0].Light.LightTemperature = keyKelvin;
        foreach (var (light, offset, energy) in _lights)
        {
            if (!GodotObject.IsInstanceValid(light) || !light.IsInsideTree()) continue;
            var designed = anchor + yaw * offset;
            var placed = ResolvePosition(host, face, designed, cameraRadius);
            if (light.GlobalPosition.DistanceSquaredTo(placed) > 1e-6f)
                light.GlobalPosition = placed;
            double targetEnergy = CameraPoseRules.ComputeAttenuatedLightEnergy(
                energy, face.DistanceTo(designed), face.DistanceTo(placed), light.OmniAttenuation, energyScale);
            if (Math.Abs(light.LightEnergy - targetEnergy) > 1e-4)
                light.LightEnergy = targetEnergy;
        }
    }

    private static SphereShape3D? s_obstacleShape;
    private static PhysicsShapeQueryParameters3D? s_obstacleQuery;
    private static Godot.Collections.Array<Rid>? s_obstacleExclude;
    private static Rid s_obstacleExcludeRid;

    internal static void AvoidObstacles(Node3D host, Camera3D camera, float cameraRadius)
    {
        if (!GodotObject.IsInstanceValid(host) || !GodotObject.IsInstanceValid(camera) || !host.IsInsideTree() || !camera.IsInsideTree())
            return;
        Vector3 motion = camera.GlobalPosition - host.GlobalPosition;
        if (motion.LengthSquared() < 0.0001f) return;
        if (host.GetWorld3D() is not { } world || host.GetParentOrNull<CharacterBody3D>() is not { } player || !player.IsInsideTree())
            return;
        if (SpaceStateOf(world) is not { } space) return;
        var shape = s_obstacleShape ??= new SphereShape3D();
        shape.Radius = Mathf.Max(0.01f, cameraRadius);
        var playerRid = player.GetRid();
        var exclude = s_obstacleExclude ??= new Godot.Collections.Array<Rid> { default };
        bool created = s_obstacleQuery is null;
        var query = s_obstacleQuery ??= new PhysicsShapeQueryParameters3D { Shape = shape };
        if (created || s_obstacleExcludeRid != playerRid)
        {
            exclude[0] = playerRid;
            s_obstacleExcludeRid = playerRid;
            query.Exclude = exclude;
        }
        query.Transform = new Transform3D(Basis.Identity, host.GlobalPosition);
        query.Motion = motion;
        query.CollisionMask = player.CollisionMask;
        var fractions = space.CastMotion(query);
        if (fractions.Length > 0) camera.GlobalPosition = host.GlobalPosition + motion * fractions[0];
    }

    private static PhysicsDirectSpaceState3D? SpaceStateOf(World3D world)
    {
        if (world.DirectSpaceState is { } space) return space;
        if (!_warnedNoSpaceState)
        {
            _warnedNoSpaceState = true;
            GD.PushWarning("[CharGenCamera] World3D has no direct space state; camera collision clearance skipped.");
        }
        return null;
    }

    private static SphereShape3D? s_resolveShape;
    private static PhysicsShapeQueryParameters3D? s_resolveQuery;
    private static Godot.Collections.Array<Rid>? s_resolveExclude;
    private static Rid s_resolveExcludeRid;

    private static Vector3 ResolvePosition(Node3D host, Vector3 pivot, Vector3 desired, float cameraRadius)
    {
        if (!host.IsInsideTree()) return desired;
        Vector3 motion = desired - pivot;
        float desiredLength = (float)motion.Length();
        if (desiredLength < 0.0001f) return desired;
        var world = host.GetWorld3D();
        if (world is null || host.GetParentOrNull<CharacterBody3D>() is not { } player || !player.IsInsideTree()) return desired;
        if (SpaceStateOf(world) is not { } space) return desired;
        var shape = s_resolveShape ??= new SphereShape3D();
        shape.Radius = Mathf.Max(0.01f, cameraRadius);
        var playerRid = player.GetRid();
        var exclude = s_resolveExclude ??= new Godot.Collections.Array<Rid> { default };
        bool created = s_resolveQuery is null;
        var query = s_resolveQuery ??= new PhysicsShapeQueryParameters3D { Shape = shape };
        if (created || s_resolveExcludeRid != playerRid)
        {
            exclude[0] = playerRid;
            s_resolveExcludeRid = playerRid;
            query.Exclude = exclude;
        }
        query.Transform = new Transform3D(Basis.Identity, pivot);
        query.Motion = motion;
        query.CollisionMask = player.CollisionMask;
        var fractions = space.CastMotion(query);
        if (fractions.Length == 0) return desired;
        float distance = CharGenCamera.ApplyClearance(desiredLength, (float)fractions[0]);
        return pivot + motion.Normalized() * distance;
    }

    private static bool TryGetFocusBoneWorldPosition(Node3D subject, bool headFocus, out Vector3 worldPos)
    {
        worldPos = Vector3.Zero;
        if (subject.GetNodeOrNull<Skeleton3D>("Body/Model/Skeleton3D") is not { } skeleton || !skeleton.IsInsideTree())
            return false;
        int bone = headFocus
            ? OpenCommonwealth.Services.Hkx.SkeletonBoneLookup.FindHeadBone(skeleton)
            : OpenCommonwealth.Services.Hkx.SkeletonBoneLookup.FindBoneIgnoreCase(skeleton, "Pelvis", "COM", "Head", "HEAD");
        if (bone < 0) return false;
        var pos = skeleton.ToGlobal(skeleton.GetBoneGlobalPose(bone).Origin);
        if (!float.IsFinite((float)pos.X) || !float.IsFinite((float)pos.Y) || !float.IsFinite((float)pos.Z))
            return false;
        float relY = (float)(pos.Y - subject.GlobalPosition.Y);
        if (!CameraPoseRules.IsValidFocusBoneHeight(relY, headFocus))
            return false;
        worldPos = pos;
        return true;
    }
}
