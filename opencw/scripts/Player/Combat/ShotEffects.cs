using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal static partial class ShotEffects
{
    private const double FallbackMuzzleFlashSeconds = 0.25;
    private const int MaxShellCasings = 24;
    private const double ShellCasingLifetimeSeconds = 2.0;

    private readonly record struct ShotVisuals(ParticleEffectEvent? Muzzle, MuzzleLightSpec? MuzzleLight, TracerColor Tracer, string? CasingModel = null);

    private readonly record struct ShotEffectRequest(CameraRig Rig, Node? Owner, Transform3D Camera, string WeaponKey, string? ProjectileOverride, Vector3? Target, float Range);

    private static readonly Dictionary<string, ShotVisuals> VisualsCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> WarnedModels = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<Node3D> LiveCasings = new();
    private static CylinderMesh? _casingMesh;
    private static StandardMaterial3D? _casingMaterial;
    private static int _recordSession = int.MinValue;
    private static bool _readErrorLogged;

    public static void Play(PlayerHitContext context, bool hit, Vector3 at, float range)
    {
        if (LiveVisualEffects.Active is not { } effects) return;
        PlayCore(effects, new ShotEffectRequest(context.Rig, context.Owner, context.Rig.Camera.GlobalTransform, context.Attack.WeaponKey, context.ProjectileKey, hit ? at : null, range));
    }

    public static void PlayVats(CameraRig rig, string weaponKey, string? projectileOverride, Vector3? targetPosition, float range)
    {
        if (LiveVisualEffects.Active is not { } effects || !GodotObject.IsInstanceValid(rig.Camera)) return;
        PlayCore(effects, new ShotEffectRequest(rig, rig.GetParent(), rig.Camera.GlobalTransform, weaponKey, projectileOverride, targetPosition, range));
    }

    private static void PlayCore(LiveVisualEffects effects, in ShotEffectRequest request)
    {
        var forward = -request.Camera.Basis.Z;
        var muzzle = MuzzleOf(request.Rig, request.Owner, request.Camera);
        var visuals = VisualsOf(request.WeaponKey, request.ProjectileOverride);
        PlayMuzzleFlash(effects, request.WeaponKey, visuals.Muzzle, visuals.MuzzleLight, muzzle, forward);
        if (!string.IsNullOrWhiteSpace(visuals.CasingModel))
            EjectShellCasing(effects, request.Camera, muzzle);
        effects.PlayTracer(muzzle, request.Target ?? request.Camera.Origin + forward * request.Range, visuals.Tracer);
    }

    private static void PlayMuzzleFlash(LiveVisualEffects effects, string weaponKey, ParticleEffectEvent? template, MuzzleLightSpec? lightSpec, Vector3 muzzle, Vector3 forward)
    {
        var duration = template is { DurationSeconds: > 0.0 } ? template.DurationSeconds : FallbackMuzzleFlashSeconds;
        if (template is not null)
        {
            var played = effects.PlayParticles(template with
            {
                Position = ToEngine(muzzle),
                Direction = new EngineVector3(forward.X, -forward.Z, forward.Y),
                DurationSeconds = duration,
            });
            if (!played && !PlayMuzzleMeshCard(effects, template.ModelPath, muzzle, forward, duration) && WarnedModels.Add(template.ModelPath))
                GD.PushWarning($"[ShotEffects] Failed to play muzzle flash model '{template.ModelPath}' for {weaponKey}.");
        }
        if (lightSpec is { } light)
            SpawnMuzzleLight(effects, muzzle, light);
    }

    private static bool PlayMuzzleMeshCard(LiveVisualEffects effects, string modelPath, Vector3 muzzle, Vector3 forward, double duration)
    {
        if (string.IsNullOrWhiteSpace(modelPath) || ExplosionArt.Build(modelPath) is not { } card) return false;
        var parent = effects.GetTree()?.CurrentScene as Node3D ?? effects;
        if (!GodotObject.IsInstanceValid(parent)) { card.Free(); return false; }
        parent.AddChild(card);
        card.GlobalPosition = muzzle;
        if (forward.IsFinite() && forward.LengthSquared() > 1e-6f)
        {
            var up = Math.Abs(forward.Y) < 0.99f ? Vector3.Up : Vector3.Right;
            card.Basis = Basis.LookingAt(forward.Normalized(), up);
        }
        var timer = parent.GetTree()?.CreateTimer(Math.Clamp(duration, 0.03, 1.5));
        if (timer is not null)
            timer.Timeout += () => { if (GodotObject.IsInstanceValid(card)) card.QueueFree(); };
        return true;
    }

    private static void SpawnMuzzleLight(LiveVisualEffects effects, Vector3 muzzle, MuzzleLightSpec spec)
    {
        var parent = effects.GetTree()?.CurrentScene as Node3D ?? effects;
        if (!GodotObject.IsInstanceValid(parent)) return;
        float range = spec.RadiusUnits * WorldScale.Fo4ToGodot;
        double duration = spec.DurationSeconds;
        if (!float.IsFinite(range) || range <= 0f || !double.IsFinite(duration) || duration <= 0.0) return;
        var omni = new OmniLight3D
        {
            Name = "MuzzleFlashLight",
            LightColor = new Color(spec.Red, spec.Green, spec.Blue),
            LightEnergy = 2.5f,
            OmniRange = range,
            OmniAttenuation = 1.5f,
            ShadowEnabled = false,
        };
        parent.AddChild(omni);
        omni.GlobalPosition = muzzle;
        var tween = omni.CreateTween();
        tween.TweenProperty(omni, "light_energy", 0.0f, duration);
        tween.TweenCallback(Callable.From(() => { if (GodotObject.IsInstanceValid(omni)) omni.QueueFree(); }));
    }

    private static void EjectShellCasing(LiveVisualEffects effects, Transform3D camera, Vector3 muzzle)
    {
        var parent = effects.GetTree()?.CurrentScene as Node3D ?? effects;
        if (!GodotObject.IsInstanceValid(parent)) return;
        while (LiveCasings.Count >= MaxShellCasings)
        {
            var oldest = LiveCasings.Dequeue();
            if (GodotObject.IsInstanceValid(oldest)) oldest.QueueFree();
        }
        _casingMesh ??= new CylinderMesh { TopRadius = 0.005f, BottomRadius = 0.005f, Height = 0.022f, RadialSegments = 6 };
        _casingMaterial ??= new StandardMaterial3D
        {
            AlbedoColor = new Color(0.83f, 0.68f, 0.32f),
            Metallic = 0.9f,
            Roughness = 0.32f,
        };
        var forward = -camera.Basis.Z.Normalized();
        var right = camera.Basis.X.Normalized();
        var up = camera.Basis.Y.Normalized();
        var origin = muzzle - forward * 0.18f + right * 0.06f;
        var casing = new ShellCasingNode(right * (1.8f + GD.Randf() * 0.8f) + up * (1.2f + GD.Randf() * 0.5f) - forward * (0.2f + GD.Randf() * 0.3f), ShellCasingLifetimeSeconds)
        {
            Name = "ShellCasing",
            Mesh = _casingMesh,
            MaterialOverride = _casingMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        parent.AddChild(casing);
        casing.GlobalPosition = origin;
        LiveCasings.Enqueue(casing);
    }

    private sealed partial class ShellCasingNode(Vector3 initialVelocity, double lifetime) : MeshInstance3D
    {
        private Vector3 _velocity = initialVelocity;
        private Vector3 _spin = new(14f + GD.Randf() * 10f, 8f + GD.Randf() * 8f, 12f + GD.Randf() * 10f);
        private double _age;
        private int _bounces;
        private bool _settled;

        public override void _Process(double delta)
        {
            float dt = (float)Math.Clamp(delta, 0.0, 0.05);
            _age += delta;
            if (_age >= lifetime)
            {
                SetProcess(false);
                QueueFree();
                return;
            }
            if (_settled) return;
            _velocity.Y -= 9.81f * dt;
            var from = GlobalPosition;
            var next = from + _velocity * dt;
            var space = GetWorld3D()?.DirectSpaceState;
            if (space is not null)
            {
                var query = PhysicsRayQueryParameters3D.Create(from, next, OpenCommonwealth.Services.Physics.PhysicsLayers.PlayerMask);
                var hit = space.IntersectRay(query);
                if (hit.Count > 0)
                {
                    var normal = hit["normal"].AsVector3().Normalized();
                    var hitPos = hit["position"].AsVector3();
                    GlobalPosition = hitPos + normal * 0.01f;
                    float impactSpeed = (float)_velocity.Length();
                    _velocity = _velocity.Bounce(normal) * 0.42f;
                    _spin *= 0.55f;
                    if (_bounces < 3 && impactSpeed > 0.35f)
                    {
                        var surface = OpenCommonwealth.Services.Audio.CombatSounds.SurfaceAlong?.Invoke(from, next);
                        OpenCommonwealth.Services.Audio.CombatSounds.PlayCasingImpact(this, hitPos, surface);
                        _bounces++;
                    }
                    if (_velocity.LengthSquared() < 0.08f && normal.Y > 0.6f)
                        _settled = true;
                    return;
                }
            }
            GlobalPosition = next;
            Rotation += _spin * dt;
        }
    }

    private static ShotVisuals VisualsOf(string weaponKey, string? projectileOverride)
    {
        var session = PlayRecordAccess.RecordSessionId;
        if (session != _recordSession)
        {
            VisualsCache.Clear();
            WarnedModels.Clear();
            _readErrorLogged = false;
            _recordSession = session;
        }
        var cacheKey = string.IsNullOrEmpty(projectileOverride) ? weaponKey : $"{weaponKey}|{projectileOverride}";
        if (VisualsCache.TryGetValue(cacheKey, out var cached)) return cached;
        var readFailed = false;
        if (!PlayRecordAccess.TryReadActiveRecords(
                records =>
                {
                    var reader = new RadicleRecordReader(records)
                    {
                        OnFailure = ex =>
                        {
                            readFailed = true;
                            WarnReadErrorOnce(weaponKey, ex);
                        },
                    };
                    var muzzle = ProjectileEffectRecords.MuzzleFor(reader, weaponKey, default, default, projectileOverride);
                    var muzzleLight = ProjectileEffectRecords.MuzzleLightFor(reader, weaponKey, projectileOverride);
                    var color = ProjectileEffectRecords.TracerColorFor(reader, weaponKey, projectileOverride) ?? TracerColor.Neutral;
                    var ammoKey = reader.Scalar(weaponKey, "WEAP\\Ammo");
                    var casingModel = !string.IsNullOrEmpty(ammoKey) && reader.Signature(ammoKey) == "AMMO"
                        ? reader.Text(ammoKey, "AMMO\\CasingModel") ?? reader.Scalar(ammoKey, "AMMO\\CasingModel")
                        : null;
                    if (reader.FailureCount > 0) readFailed = true;
                    return new ShotVisuals(muzzle, muzzleLight, color, string.IsNullOrWhiteSpace(casingModel) ? null : casingModel.Trim());
                },
                out var visuals,
                ex => WarnReadErrorOnce(weaponKey, ex)))
        {
            return new ShotVisuals(null, null, TracerColor.Neutral);
        }
        if (!readFailed) VisualsCache[cacheKey] = visuals;
        return visuals;
    }

    private static void WarnReadErrorOnce(string weaponKey, Exception ex)
    {
        if (_readErrorLogged) return;
        _readErrorLogged = true;
        GD.PushWarning($"[ShotEffects] Failed reading muzzle/tracer records for {weaponKey}: {ex.Message}");
    }

    private static Vector3 MuzzleOf(CameraRig rig, Node? owner, Transform3D cam)
    {
        var firstPerson = rig.Mode is CameraMode.FirstPerson or CameraMode.IronSights;
        Node? primary = firstPerson ? rig.Camera : owner;
        Node? secondary = firstPerson ? owner : rig.Camera;
        if (TryRigMuzzle(primary, out var rigMuzzle) || TryRigMuzzle(secondary, out rigMuzzle))
            return rigMuzzle;
        var origin = MuzzleOrigin.Compute(ToNumerics(cam.Origin), ToNumerics(-cam.Basis.Z), ToNumerics(cam.Basis.X), ToNumerics(cam.Basis.Y));
        return new Vector3(origin.X, origin.Y, origin.Z);
    }

    private static bool TryRigMuzzle(Node? root, out Vector3 worldPos)
    {
        worldPos = default;
        if (root is null || !GodotObject.IsInstanceValid(root)) return false;
        if (FindVisibleSkeleton(root) is not { } skeleton) return false;
        if (FindVisibleMuzzleNode(skeleton) is { } muzzleNode && muzzleNode.GlobalPosition.IsFinite())
        {
            worldPos = muzzleNode.GlobalPosition;
            return true;
        }
        var bone = MuzzleOrigin.ResolveBoneIndex(skeleton.FindBone);
        if (bone < 0) return false;
        var pos = skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(bone).Origin;
        if (!pos.IsFinite()) return false;
        worldPos = pos;
        return true;
    }

    private static Skeleton3D? FindVisibleSkeleton(Node root)
    {
        for (int i = 0, count = root.GetChildCount(); i < count; i++)
        {
            var child = root.GetChild(i);
            if (!GodotObject.IsInstanceValid(child)) continue;
            if (child is Skeleton3D skeleton && skeleton.IsInsideTree() && skeleton.IsVisibleInTree())
                return skeleton;
            if (FindVisibleSkeleton(child) is { } nested)
                return nested;
        }
        return null;
    }

    private static Node3D? FindVisibleMuzzleNode(Node root)
    {
        for (int i = 0, count = root.GetChildCount(); i < count; i++)
        {
            var child = root.GetChild(i);
            if (!GodotObject.IsInstanceValid(child)) continue;
            if (child is Node3D n3 && n3.IsInsideTree() && n3.IsVisibleInTree()
                && n3.Name.ToString().Contains("Muzzle", StringComparison.OrdinalIgnoreCase))
                return n3;
            if (FindVisibleMuzzleNode(child) is { } nested)
                return nested;
        }
        return null;
    }

    private static System.Numerics.Vector3 ToNumerics(Vector3 value) => new((float)value.X, (float)value.Y, (float)value.Z);

    private static EngineVector3 ToEngine(Vector3 value) =>
        new((double)value.X / WorldScale.Fo4ToGodot, -(double)value.Z / WorldScale.Fo4ToGodot, (double)value.Y / WorldScale.Fo4ToGodot);
}
