using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Vats;
using OpenCommonwealth.Simulation.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using NifAnimFile = Radicle.Interop.NifAnimFile;
using NifAnimSequenceInfo = Radicle.Interop.NifAnimSequenceInfo;
using NifFile = Radicle.Interop.NifFile;

namespace OpenCommonwealth.UI.Vats;

internal sealed record VatsCameraData(
    IReadOnlyList<CameraPath> Paths,
    VatsShotTimings Timings,
    double? MinimumAttack,
    double? DollySeconds,
    double? DollyMinimum,
    double? CutAwayDistance,
    double? CheckStep,
    double? CheckSteps,
    double? CheckHeight,
    double? ModifierFadeSeconds,
    double AreaReach)
{
    private static (int Session, IReadOnlyList<CameraPath> Paths) _cached = (-1, Array.Empty<CameraPath>());

    public static VatsCameraData? Read(IRecordReader reader, double? minimumAttack)
    {
        if (VatsShotTimings.Read(reader) is not { } timings) return null;
        if (_cached.Session != GameLoader.SessionId) _cached = (GameLoader.SessionId, CameraRecords.ReadPaths(reader));
        double? Setting(string name) => GmstSettings.FloatOrNull(reader, name);
        return new VatsCameraData(_cached.Paths, timings, minimumAttack,
            Setting("fVATSCameraDollyTime"), Setting("fVATSCameraDollyMin"), Setting("fVATSCameraCutAwayDistance"),
            Setting("fVATSSmartCameraCheckStepDistance"), Setting("fVATSSmartCameraCheckStepCount"), Setting("fDialogueSmartCameraCheckHeightOffset"), Setting("fVATSImageSpaceTransitionTime"),
            VatsCameraConditions.AreaReach(_cached.Paths));
    }
}

internal sealed class VatsShotCamera(
    VatsMenuModel model,
    VatsShotSink sink,
    VatsPlayer player,
    Camera3D view,
    IBodyPartSource bodyParts,
    IRecordReader records,
    Func<double> roll,
    VatsCameraData data) : IVatsPlaybackCamera
{
    private sealed record Motion(NifAnimFile Anim, NifAnimSequenceInfo Sequence, string[] Entries, List<LockpickRigNode> Nodes, string CameraNode);

    private sealed class TargetFacts(string baseKey, bool dead) : IConditionFacts
    {
        public bool? IsId(Radicle.Interop.FormKey form) =>
            PlayRecordAccess.TryParseFormKey(baseKey, out var own) ? own == form : null;

        public bool? IsDead => dead;
    }

    private static readonly HashSet<string> Unsupported = new();
    private readonly Dictionary<string, Motion?> _motions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, System.Numerics.Matrix4x4> _posed = new();
    private VatsShotTimeline? _timeline;
    private CameraShot? _shot;
    private Camera3D? _camera;
    private Node3D? _target;
    private VatsBodyPart? _part;
    private string? _ownBone;
    private Vector3 _fixedLocation;
    private Vector3 _lastTarget;
    private Vector3 _dollyFrom;
    private Basis _heading = Basis.Identity;
    private Basis? _fixedAim;
    private double _playbackSeconds;
    private string? _modifier;
    private bool _fatal;
    private bool _impactHeard;

    public VatsSnapshot? Queued { get; set; }

    public bool MayFire => _timeline?.MayFire ?? true;

    public bool Retired => _timeline?.Retired ?? true;

    private CameraShot? Active => _timeline is { Retired: false } ? _timeline.Shot : null;

    public double WorldMultiplier => Active?.GlobalTimeMultiplier is > 0 and var world ? world : 1;

    public double PlayerMultiplier => Active?.PlayerTimeMultiplier is > 0 and var own ? own : 1;

    public void Fired(bool skipped)
    {
        if (!skipped)
        {
            _timeline?.Fired();
            return;
        }
        Drop();
    }

    public void Begin(int index)
    {
        _timeline = null;
        _shot = null;
        try
        {
            using var scope = new RecordReadScope();
            Choose(index);
        }
        catch (Exception e) when (e is Radicle.Interop.RadicleException or InvalidOperationException)
        {
            GD.PushWarning($"[VATS] no shot camera: {e.Message}");
            _timeline = null;
        }
        if (_timeline is null) Drop();
    }

    public void Advance(double seconds)
    {
        _playbackSeconds += seconds;
        if (_timeline is null) return;
        _timeline.Advance(seconds);
        if (_timeline.Shot is not { } shot) return;
        try { Place(shot); }
        catch (Exception e) when (e is Radicle.Interop.RadicleException or InvalidOperationException or ArgumentException)
        {
            GD.PushWarning($"[VATS] shot camera {shot.Key} dropped: {e.Message}");
            Drop();
        }
    }

    public void Restore()
    {
        Drop();
        if (_camera is not null && GodotObject.IsInstanceValid(_camera)) _camera.QueueFree();
        _camera = null;
        foreach (var motion in _motions.Values) motion?.Anim.Dispose();
        _motions.Clear();
    }

    private void Choose(int index)
    {
        if (index >= model.Queue.Count || !GodotObject.IsInstanceValid(player.Body)) return;
        var queued = model.Queue[index];
        if (ActorRegistry.Find(queued.TargetId) is not { } actor || !GodotObject.IsInstanceValid(actor.Node)) return;
        if (player.Weapons().Weapon is not { } weapon) return;
        _target = actor.Node;
        _ownBone = ActorRegistry.Player?.Node is { } own && GodotObject.IsInstanceValid(own)
            ? VatsBodyParts.Targetable(bodyParts, NpcPuppetMeta.BaseKeyOf(own)).FirstOrDefault()?.Node
            : null;
        _part = sink.PartOf(queued.TargetId, queued.PartId);
        _lastTarget = TargetPoint();
        var toward = _lastTarget - player.Body.GlobalPosition;
        toward.Y = 0;
        _heading = toward.LengthSquared() > 0.0001f ? Basis.LookingAt(toward.Normalized(), Vector3.Up) : player.Body.GlobalBasis.Orthonormalized();

        var critical = sink.CriticalArmed;
        var snapshot = Queued ?? model.Snapshot;
        var part = snapshot.Targets.FirstOrDefault(t => t.Id == queued.TargetId)?.Parts.FirstOrDefault(p => p.Id == queued.PartId);
        var hit = part is not null && (critical || roll() * 100 < VatsMenuModel.DisplayChance(part.HitChance, snapshot.MaxChance));
        var fatal = hit && sink.PredictFatal(queued.TargetId, queued.PartId, critical);
        _fatal = fatal;
        var facts = new VatsCameraFacts
        {
            Hit = hit,
            Critical = critical,
            Fatal = fatal,
            Dismember = fatal && _part is { Severable: true },
            Distance = player.Body.GlobalPosition.DistanceTo(actor.Node.GlobalPosition) * WorldScale.Fo4UnitsPerMeter,
            QueuedTargets = model.Queue.Select(q => q.TargetId).Distinct().Count(),
            PlaybackSeconds = _playbackSeconds,
            RandomPercent = Random.Shared.Next(100),
        };
        var self = new PlayerLiveConditionFacts(records) { Weapons = player.Weapons() };
        var other = new TargetFacts(NpcPuppetMeta.BaseKeyOf(actor.Node), ActorCombat.Of(actor.Node)?.State.IsDead == true);
        var areas = new Dictionary<string, double?>();

        double? Area(string name) => areas.TryGetValue(name, out var known)
            ? known
            : areas[name] = VatsCameraConditions.Area(name, angle => AreaFree(angle, data.AreaReach), TargetVisible);

        double? World(RecordCondition condition, string name, bool onTarget) =>
            Area(name)
            ?? name switch
            {
                "IsActor" => 1,
                "GetLoadedAmmoCount" when !onTarget => player.Weapons().Clip,
                _ => ConditionFunctionProvider.Value(condition.Row, condition.Param1, onTarget ? (IConditionFacts)other : self),
            };

        bool Passes(IReadOnlyList<RecordCondition> conditions) =>
            VatsCameraConditions.Passes(conditions, facts, World, EngineLiveState.Store.GlobalValue, name =>
            {
                if (Unsupported.Add(name)) GD.PushWarning($"[VATS] camera condition {name} is not supported: it fails");
            });

        if (VatsCameraPaths.Select(data.Paths, Passes, Random.Shared.Next) is not { } path) return;
        var shots = path.Shots.Where(shot => Passes(shot.Conditions)).ToArray();
        var attack = weapon.Scaled(weapon.Kind == WeaponKind.Melee ? weapon.AttackSeconds : weapon.FireSeconds);
        var timeline = new VatsShotTimeline(shots, path.DynamicTiming, data.Timings,
            new VatsShotAction(weapon.Kind == WeaponKind.Melee, hit, attack, data.MinimumAttack ?? 0));
        if (!timeline.Retired) _timeline = timeline;
    }

    private void Place(CameraShot shot)
    {
        if (!GodotObject.IsInstanceValid(view) || !view.IsInsideTree() || !GodotObject.IsInstanceValid(player.Body)) return;
        var changed = !ReferenceEquals(shot, _shot);
        if (changed)
        {
            _shot = shot;
            _fixedAim = null;
            _fixedLocation = ObjectPoint(shot.Location);
            _dollyFrom = _camera is { Current: true } ? _camera.GlobalPosition : view.GlobalPosition;
            StartEffects(shot);
        }
        if (shot.FirstPerson || MotionOf(shot.Model) is not { } motion)
        {
            ShowView();
            return;
        }

        var anchor = shot.PositionFollowsLocation ? ObjectPoint(shot.Location) : _fixedLocation;
        var position = anchor + _heading * Offset(motion, _timeline!.ShotSeconds);
        var lookAt = ObjectPoint(shot.Target);
        if (data.CutAwayDistance is { } near && position.DistanceTo(lookAt) * WorldScale.Fo4UnitsPerMeter < near)
        {
            ShowView();
            return;
        }
        if (shot.Action != CameraShotAction.Shoot && data is { DollySeconds: > 0 and var seconds, DollyMinimum: { } least }
            && _dollyFrom.DistanceTo(position) * WorldScale.Fo4UnitsPerMeter > least)
        {
            if (changed && !(_fatal && shot.Action == CameraShotAction.Hit)) Sound("UIVATSCameraIn");
            position = _dollyFrom.Lerp(position, (float)Math.Min(1, _timeline.ShotSeconds / seconds));
        }

        var direction = lookAt - position;
        if (direction.LengthSquared() < 0.0001f || Math.Abs(direction.Normalized().Dot(Vector3.Up)) > 0.999f) return;
        var aim = shot.RotationFollowsTarget ? Basis.LookingAt(direction, Vector3.Up) : _fixedAim ??= Basis.LookingAt(direction, Vector3.Up);
        var camera = Camera();
        camera.GlobalTransform = new Transform3D(aim, position);
        if (!camera.Current) camera.MakeCurrent();
    }

    private void StartEffects(CameraShot shot)
    {
        if (_fatal && shot.Action == CameraShotAction.Hit)
        {
            _impactHeard = true;
            Sound("UIVATSCameraIn");
        }
        else if (_impactHeard && shot.Action != CameraShotAction.Hit)
        {
            _impactHeard = false;
            Sound("UIVATSCameraOut");
        }
        if (shot.ImageSpaceModifier is not { } modifier)
        {
            StopModifier();
            return;
        }
        if (data.ModifierFadeSeconds is not { } fade) return;
        PlayImageSpaceHost.EnsureResolver();
        PlayImageSpaceHost.Modifiers.ApplyCrossFade(modifier, fade);
        _modifier = modifier;
    }

    private void StopModifier()
    {
        if (_modifier is null) return;
        if (string.Equals(PlayImageSpaceHost.Modifiers.CurrentCrossFade, _modifier, StringComparison.OrdinalIgnoreCase))
            PlayImageSpaceHost.Modifiers.RemoveCrossFade(data.ModifierFadeSeconds ?? 0);
        _modifier = null;
    }

    private void Sound(string editorId)
    {
        if (GameUI.Current is { } ui && GodotObject.IsInstanceValid(ui)) MenuSounds.PlayEditorId(ui, editorId);
    }

    private void Drop()
    {
        _timeline = null;
        StopModifier();
        ShowView();
    }

    private Camera3D Camera()
    {
        if (_camera is not null && GodotObject.IsInstanceValid(_camera)) return _camera;
        _camera = new Camera3D
        {
            Name = "VatsShotCamera",
            TopLevel = true,
            Fov = view.Fov,
            Near = view.Near,
            Far = view.Far,
            CullMask = view.CullMask,
            Attributes = view.Attributes,
            Environment = view.Environment,
        };
        view.GetParent().AddChild(_camera);
        return _camera;
    }

    private void ShowView()
    {
        if (_camera is not null && GodotObject.IsInstanceValid(_camera) && _camera.Current && GodotObject.IsInstanceValid(view) && view.IsInsideTree())
            view.MakeCurrent();
    }

    private Vector3 TargetPoint()
    {
        if (_target is null || !GodotObject.IsInstanceValid(_target)) return _lastTarget;
        return (_part?.Node is { } bone ? ActorHitPart.BonePosition(_target, bone) : null) ?? _target.GlobalPosition;
    }

    private Vector3 ObjectPoint(CameraShotObject which)
    {
        if (which == CameraShotObject.Target) return _lastTarget = TargetPoint();
        var body = player.Body.GetNodeOrNull<Node3D>("Body") ?? player.Body;
        return (_ownBone is null ? null : ActorHitPart.BonePosition(body, _ownBone)) ?? player.Body.GlobalPosition;
    }

    private Vector3 Offset(Motion motion, double seconds)
    {
        var sequence = motion.Sequence;
        var rate = sequence.Frequency > 0 ? sequence.Frequency : 1;
        var time = (float)Math.Min(sequence.StopTime, sequence.StartTime + seconds * rate);
        _posed.Clear();
        foreach (var pose in PlatformRide.OwnPoses(motion.Entries, motion.Anim.Evaluate(sequence.Block, time), p => p.NodeName))
            if (motion.Nodes.FirstOrDefault(candidate => candidate.Name == pose.NodeName) is { } node)
                _posed[pose.NodeName] = PlatformRide.Local(node.Rest, pose.Translation, pose.Rotation, pose.Scale);
        var at = LockpickRig.Pivot(motion.Nodes, _posed, motion.CameraNode, WorldScale.Fo4ToGodot);
        return new Vector3(at.X, at.Y, at.Z);
    }

    private Motion? MotionOf(string? model)
    {
        if (model is null) return null;
        if (_motions.TryGetValue(model, out var known)) return known;
        return _motions[model] = ReadMotion(model);
    }

    private static Motion? ReadMotion(string model)
    {
        byte[] bytes;
        using (LoadSession.Hold())
        {
            var archive = LoadSession.Records;
            if (!ExplosionArtRules.TryResolveArchive(model, path => archive.Locate(path) is not null, path => archive.ReadArchive(path), out _, out bytes))
                return null;
        }
        var anim = NifAnimFile.FromBytes(bytes);
        foreach (var sequence in anim.Sequences)
        {
            var entries = sequence.Controlled.Where(c => c.ControllerType == "NiTransformController").Select(c => c.NodeName).ToArray();
            if (entries.Length == 0) continue;
            var file = NifFile.FromBytes(bytes);
            var nodes = file.Nodes.Select(node => new LockpickRigNode(node.Name, node.Parent?.Name, node.LocalMatrix)).ToList();
            var camera = file.Nodes.FirstOrDefault(node => node.Type == "NiCamera")?.Name ?? entries[0];
            return new Motion(anim, sequence, entries, nodes, camera);
        }
        anim.Dispose();
        return null;
    }

    private float AreaFreeLength(Vector3 from, Vector3 to)
    {
        var query = PhysicsRayQueryParameters3D.Create(from, to);
        query.Exclude = ActorDetection.Colliders(player.Body);
        var hit = player.Body.GetWorld3D().DirectSpaceState.IntersectRay(query);
        return (float)from.DistanceTo(hit.Count > 0 ? hit["position"].AsVector3() : to);
    }

    private Vector3 Eye() => view.GetParent() is Node3D rig ? rig.GlobalPosition : player.Body.GlobalPosition;

    private Vector3 Along(double degrees) => (-_heading.Z).Rotated(Vector3.Up, -Mathf.DegToRad((float)degrees));

    private double? AreaFree(double degrees, double reach)
    {
        var eye = Eye();
        return AreaFreeLength(eye, eye + Along(degrees) * (float)reach * WorldScale.Fo4ToGodot) * WorldScale.Fo4UnitsPerMeter;
    }

    private double? TargetVisible(double degrees)
    {
        if (data is not { CheckStep: { } step, CheckSteps: { } steps, CheckHeight: { } height }
            || _target is null || !GodotObject.IsInstanceValid(_target)) return null;
        var eye = Eye() + Vector3.Up * (float)height * WorldScale.Fo4ToGodot;
        var direction = Along(degrees);
        var torso = TargetPoint();
        var seen = 0.0;
        for (var i = 1; i <= steps; i++)
        {
            var from = eye + direction * (float)(step * i) * WorldScale.Fo4ToGodot;
            if (ActorDetection.CanSee(player.Body, from, torso, _target)) seen = step * i;
        }
        return seen;
    }
}
