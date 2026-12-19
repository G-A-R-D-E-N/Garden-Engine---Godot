using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Records;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public partial class PlayerInteraction : Node3D
{
    [Signal] public delegate void ActivatedEventHandler(Node3D reference);
    [Signal] public delegate void ActivatedNothingEventHandler();
    [Signal] public delegate void GrabbedEventHandler(Node3D reference);
    [Signal] public delegate void DroppedEventHandler(Node3D reference);
    [Signal] public delegate void ThrownEventHandler(Node3D reference);

    [Export] public float ActivateRange = 2.5f;
    [Export] public float AimSpread = 7f;

    public Node3D? Aimed { get; private set; }
    public Node3D? Carried => _carry.Carried;
    public bool AutoMove { get; private set; }

    public double HoldProgress
    {
        get
        {
            if (Carried != null || _grabbedThisHold || _grabHeld < ActivationHold.MinShowSeconds || Aimed is not { } aimed || !IsInstanceValid(aimed))
                return 0;
            var settings = Settings;
            return ActivationHold.Progress(_grabHeld, settings.HoldSecondsValue, CanCarryNow(aimed, settings));
        }
    }

    public CarrySettings Settings => _carrySettings.Current(
        PlayRecordAccess.HasRecords, PlayRecordAccess.RecordSessionId, PlayRecordAccess.IsRecordLockHeld);

    private static readonly StringName ActorsGroupSn = new("actors");
    private static readonly StringName MovableGroupSn = new("movable");
    private static readonly StringName TriggerVolumesGroupSn = new("trigger_volumes");
    private static readonly StringName TeleportDoorsGroupSn = new("teleport_doors");
    private static readonly StringName ContainersGroupSn = new("containers");
    private static readonly StringName BaseTypeMetaSn = new("fo4_base_type");
    private static readonly StringName BaseNameMetaSn = new("fo4_base_name");
    private static readonly StringName FormKeyMetaSn = new("fo4_form_key");
    private static readonly StringName BaseFormKeyMetaSn = new("fo4_base_form_key");
    private static readonly StringName BaseEditorIdMetaSn = new("fo4_base_editor_id");
    private static readonly StringName TeleportDoorMetaSn = new("fo4_teleport_door");
    private static readonly StringName RefKeyMetaSn = new(NpcPuppetMeta.RefKeyMeta);
    private static readonly StringName LayerFormKeyMetaSn = new(CellCompiler.LayerFormKeyMetadata);
    private static readonly StringName CellFormKeyMetaSn = new(CellCompiler.CellFormKeyMetadata);

    private readonly PlayerCarryPhysics _carry = new();
    private readonly PlayerCarryPhysics.CarryEvents _carryEvents = new();
    private readonly MovementReadSession<CarrySettings> _carrySettings =
        new(CarrySettings.Default, ReadCarrySettingsOnce, line => GD.Print($"[Carry] {line}"));
    private readonly List<PickHit<Node3D>> _hitsScratch = [];
    private readonly List<string> _groupScratch = [];
    private readonly Vector3[] _coneDirs = new Vector3[9];
    private readonly Godot.Collections.Array<Rid> _playerExclude = new();
    private readonly Godot.Collections.Array<Rid> _areaExclude = new();
    private readonly Dictionary<string, float?> _massCache = new(StringComparer.OrdinalIgnoreCase);
    private PhysicsRayQueryParameters3D? _bodyQuery;
    private PhysicsRayQueryParameters3D? _areaQuery;
    private PhysicsRayQueryParameters3D? _behindDoorQuery;
    private int _massCacheSession = -1;
    private CharacterBody3D _player = null!;
    private CameraRig _rig = null!;
    private float _activateHeld;
    private float _grabHeld;
    private bool _grabbedThisHold;
    private float _gravity = 9.8f;

    public override void _Ready()
    {
        _player = GetParent<CharacterBody3D>();
        _rig = _player.GetNode<CameraRig>("CameraRig");
        _gravity = (float)ProjectSettings.GetSetting("physics/3d/default_gravity", 9.8).AsDouble();
    }

    // Constraint: called by PlayerController after the jump GMST read.
    public void SetGravity(float gravity)
    {
        if (gravity > 0f && float.IsFinite(gravity)) _gravity = gravity;
    }

    public void CancelInput()
    {
        AutoMove = false;
        _activateHeld = 0f;
        _grabHeld = 0f;
        _grabbedThisHold = false;
        Aimed = null;
        if (_carry.CancelCarry() is { } held) EmitSignal(SignalName.Dropped, held);
    }

    public override void _ExitTree()
    {
        CancelInput();
        _bodyQuery?.Dispose();
        _bodyQuery = null;
        _areaQuery?.Dispose();
        _areaQuery = null;
        _behindDoorQuery?.Dispose();
        _behindDoorQuery = null;
    }

    public void Tick(MovementIntent intent, float dt)
    {
        if (intent.Move.LengthSquared() > 0.01 || intent.WantJump) AutoMove = false;
        if (intent.ToggleAutoMove) AutoMove = !AutoMove;
        var settings = Settings;

        if (Carried != null)
        {
            _activateHeld = 0f;
            _carryEvents.OnDropped = held => EmitSignal(SignalName.Dropped, held);
            _carryEvents.OnThrown = held => EmitSignal(SignalName.Thrown, held);
            _carry.TickCarry(_player, _rig, intent, dt, settings, _carryEvents);
            if (_carryEvents.Dropped) { _grabbedThisHold = false; _grabHeld = 0f; }
            else if (_carryEvents.Threw) _grabbedThisHold = true;
            return;
        }

        Aimed = PickAimTarget(settings.ActivateRangeValue, settings);
        TickActivate(intent, dt, settings);
    }

    public void RefreshAim()
    {
        if (Carried == null) Aimed = PickAimTarget(Settings.ActivateRangeValue, Settings);
    }

    public void PostMove(float dt)
    {
        if (GetWorld3D() is { } world && IsInstanceValid(_rig))
            _carry.PostMove(world, _rig, _gravity, Settings, dt);
    }

    private void TickActivate(MovementIntent intent, float dt, CarrySettings settings)
    {
        if (intent.HoldGrab)
        {
            _activateHeld = 0f;
            _grabHeld += dt;
            if (!_grabbedThisHold && _grabHeld >= settings.HoldSecondsValue && Aimed is { } target && IsInstanceValid(target)
                && CanCarryNow(target, settings))
            {
                _grabbedThisHold = true;
                _carry.BeginCarry(target, settings.StartDistanceValue);
                EmitSignal(SignalName.Grabbed, target);
            }
            return;
        }
        _grabHeld = 0f;

        if (intent.HoldActivate)
        {
            _activateHeld += dt;
            if (!_grabbedThisHold && _player is PlayerController { ArmorSession: { } armor } && armor.HoldToExit(_activateHeld, settings.HoldSecondsValue))
                _grabbedThisHold = true;
            return;
        }

        if (!_grabbedThisHold && _activateHeld > 0f && Aimed is { } aimed && IsInstanceValid(aimed))
        {
            EmitSignal(SignalName.Activated, aimed);
            if (IsInstanceValid(aimed)) DescribeAimed(aimed);
        }
        else if (!_grabbedThisHold && _activateHeld > 0f)
            EmitSignal(SignalName.ActivatedNothing);
        _grabbedThisHold = false;
        _activateHeld = 0f;
    }

    public Node3D? PickAt(float range) => PickAimTarget(range, Settings);

    public Node3D? PickAimedActor(float range)
    {
        if (!IsInstanceValid(_rig) || !IsInstanceValid(_rig.Camera) || !IsInstanceValid(_player) || GetWorld3D() is not { } world)
            return null;
        var cam = _rig.Camera.GlobalTransform;
        Vector3 eye = _rig.GlobalPosition;
        var space = world.DirectSpaceState;
        _playerExclude.Clear();
        _playerExclude.Add(_player.GetRid());
        var query = _behindDoorQuery ??= new PhysicsRayQueryParameters3D { CollisionMask = PhysicsLayers.ReachPastDoorsMask };
        query.Exclude = _playerExclude;
        query.From = eye;
        Node? sceneRoot = GetTree()?.CurrentScene;
        FillCone(-cam.Basis.Z, cam.Basis.X, cam.Basis.Y, Mathf.DegToRad(AimSpread), _coneDirs);
        Node3D? best = null;
        double bestDist = double.PositiveInfinity;
        ulong lastColliderId = 0;
        Node3D? lastActor = null;
        for (int i = 0; i < _coneDirs.Length; i++)
        {
            query.To = eye + _coneDirs[i] * range;
            using var hit = space.IntersectRay(query);
            if (hit.Count == 0) continue;
            var collider = hit["collider"].As<Node>();
            if (collider is null) continue;
            ulong cid = collider.GetInstanceId();
            Node3D? actor;
            if (cid == lastColliderId)
            {
                actor = lastActor;
            }
            else
            {
                lastColliderId = cid;
                var resolved = ResolveReference(collider, sceneRoot);
                actor = lastActor = resolved is not null && ActorCombat.Of(resolved) is not null ? resolved : null;
            }
            if (actor is null) continue;
            if (i == 0) return actor;
            double dist = eye.DistanceTo(hit["position"].AsVector3());
            if (dist < bestDist) { bestDist = dist; best = actor; }
        }
        return best;
    }

    public Node3D? PickVatsTarget(float range)
    {
        var node = PickAimTarget(range, Settings);
        if (node is null || !node.IsInGroup(ActorsGroupSn) || ActorCombat.Of(node) is null) return null;
        using var refKeyVar = node.GetMeta(RefKeyMetaSn, "");
        return refKeyVar.AsString().Length > 0 ? node : null;
    }

    private const int MaxAreaSkips = 16;

    private Node3D? PickAimTarget(float range, CarrySettings settings)
    {
        if (!IsInstanceValid(_rig) || !IsInstanceValid(_rig.Camera) || !IsInstanceValid(_player) || GetWorld3D() is not { } world)
            return null;
        var cam = _rig.Camera.GlobalTransform;
        Vector3 eye = _rig.GlobalPosition;
        Vector3 forward = -cam.Basis.Z;
        float spread = Mathf.DegToRad(AimSpread);
        var space = world.DirectSpaceState;
        var playerRid = _player.GetRid();
        _playerExclude.Clear();
        _playerExclude.Add(playerRid);
        _hitsScratch.Clear();

        var query = _bodyQuery ??= new PhysicsRayQueryParameters3D();
        query.Exclude = _playerExclude;
        var areaQuery = _areaQuery ??= new PhysicsRayQueryParameters3D
        {
            CollisionMask = PhysicsLayers.ReachMask,
            CollideWithBodies = false,
            CollideWithAreas = true,
            HitFromInside = false,
        };
        Node? sceneRoot = GetTree()?.CurrentScene;
        FillCone(forward, cam.Basis.X, cam.Basis.Y, spread, _coneDirs);

        var bodyCache = default(RayBodyCache);

        try
        {
            for (int i = 0; i < _coneDirs.Length; i++)
            {
                bool isCenter = i == 0;
                Vector3 to = eye + _coneDirs[i] * range;
                var (bodyRef, bodyDist, bodyTier) = ProbeBodyHit(
                    space, query, eye, to, settings, sceneRoot, ref bodyCache);

                Node3D? areaRef = PickInteractableArea(space, areaQuery, playerRid, eye, to, settings, out double areaDist);
                bool sameTarget = bodyRef == null || areaRef == null || bodyRef == areaRef || bodyRef.IsAncestorOf(areaRef) || areaRef.IsAncestorOf(bodyRef);
                if (areaRef != null && InteractionPickPolicy.PreferAreaOverBody(areaDist, bodyDist, bodyTier, sameTarget))
                {
                    if (isCenter) return areaRef;
                    _hitsScratch.Add(new PickHit<Node3D>(areaRef, PickTier.Interactable, false, areaDist));
                    continue;
                }

                if (bodyRef != null && bodyTier != PickTier.Ignore)
                {
                    if (isCenter && bodyTier == PickTier.Interactable) return bodyRef;
                    _hitsScratch.Add(new PickHit<Node3D>(bodyRef, bodyTier, isCenter, bodyDist ?? range));
                }
            }
            return _hitsScratch.Count == 0 ? null : InteractionPickPolicy.SelectBest(_hitsScratch);
        }
        finally
        {
            _hitsScratch.Clear();
        }
    }

    private struct RayBodyCache
    {
        public ulong ColliderId;
        public Node3D? BodyRef;
        public PickTier Tier;
    }

    private (Node3D? Ref, double? Dist, PickTier Tier) ProbeBodyHit(
        PhysicsDirectSpaceState3D space,
        PhysicsRayQueryParameters3D query,
        Vector3 eye,
        Vector3 to,
        CarrySettings settings,
        Node? sceneRoot,
        ref RayBodyCache bodyCache)
    {
        query.From = eye;
        query.To = to;
        query.CollisionMask = PhysicsLayers.ReachMask;
        using var hit = space.IntersectRay(query);
        if (hit.Count == 0) return (null, null, PickTier.Ignore);
        var collider = hit["collider"].As<Node>();
        double? bodyDist = eye.DistanceTo(hit["position"].AsVector3());
        bool isOpenDoor = IsOpenDoorBody(hit);
        if (!isOpenDoor && collider != null)
        {
            ulong cid = collider.GetInstanceId();
            if (cid == bodyCache.ColliderId)
                return (bodyCache.BodyRef, bodyDist, bodyCache.Tier);
            var resolved = ResolveReference(collider, sceneRoot);
            var tier = resolved != null ? ClassifyNode(resolved, settings) : PickTier.Ignore;
            bodyCache.ColliderId = cid;
            bodyCache.BodyRef = resolved;
            bodyCache.Tier = tier;
            return (resolved, bodyDist, tier);
        }
        var bodyRef = ResolveReference(collider, sceneRoot);
        if (isOpenDoor && BehindOpenDoor(space, eye, to, settings, sceneRoot, out double behindDist) is { } behind)
        {
            bodyRef = behind;
            bodyDist = behindDist;
        }
        var bodyTier = bodyRef != null ? ClassifyNode(bodyRef, settings) : PickTier.Ignore;
        return (bodyRef, bodyDist, bodyTier);
    }

    private Node3D? PickInteractableArea(
        PhysicsDirectSpaceState3D space,
        PhysicsRayQueryParameters3D query,
        Rid playerRid,
        Vector3 from,
        Vector3 to,
        CarrySettings settings,
        out double distance)
    {
        distance = double.PositiveInfinity;
        _areaExclude.Clear();
        _areaExclude.Add(playerRid);
        query.From = from;
        query.To = to;
        query.Exclude = _areaExclude;
        for (int i = 0; i < MaxAreaSkips; i++)
        {
            using var hit = space.IntersectRay(query);
            if (hit.Count == 0) return null;
            if (hit["collider"].As<Area3D>() is not { } area) return null;
            if (ClassifyNode(area, settings) == PickTier.Interactable)
            {
                distance = from.DistanceTo(hit["position"].AsVector3());
                return area;
            }
            _areaExclude.Add(area.GetRid());
            query.Exclude = _areaExclude;
        }
        return null;
    }

    private PickTier ClassifyNode(Node3D node, CarrySettings settings)
    {
        _groupScratch.Clear();
        foreach (var group in node.GetGroups()) _groupScratch.Add(group.ToString());
        string? baseType = ReadMetaString(node, BaseTypeMetaSn);
        string? baseName = ReadMetaString(node, BaseNameMetaSn);
        var activateText = baseType == ActivationTexts.BaseType ? ActivateTextLookup.Of(node) : null;
        bool isTriggerVolume = node is Area3D || node.IsInGroup(TriggerVolumesGroupSn);
        bool isDisabled = node.ProcessMode == ProcessModeEnum.Disabled;
        string? formKey = ReadMetaString(node, FormKeyMetaSn);
        bool isParentOnly = formKey != null
            && ScriptRuntimeAccess.Of(_player)?.IsParentActivateOnlyNonBlocking(formKey) == true;
        bool canCarry = !isTriggerVolume && CanCarryNow(node, settings);
        var tier = InteractionPickPolicy.Classify(
            new PickCandidateInfo(_groupScratch, baseType, baseName, activateText, isTriggerVolume, isDisabled, isParentOnly, canCarry),
            ActivationPrompt.Offers);
        _groupScratch.Clear();
        return tier;
    }

    private static string? ReadMetaString(Node node, StringName key)
    {
        if (!node.HasMeta(key)) return null;
        using var meta = node.GetMeta(key);
        return meta.AsString();
    }

    private bool CanCarryNow(Node3D node, CarrySettings settings)
    {
        if (!IsInstanceValid(node) || !PlayerCarryPhysics.CanCarry(node, settings.MaxSizeValue)) return false;
        var baseKey = ReadMetaString(node, BaseFormKeyMetaSn) ?? "";
        if (string.IsNullOrWhiteSpace(baseKey)) return true;
        var mass = ReadMassCached(baseKey);
        if (mass is { } known)
            return OpenCommonwealth.Services.Interaction.PlayerCarryRules.FitsMass(settings, known);
        return node.IsInGroup(MovableGroupSn);
    }

    private float? ReadMassCached(string baseKey)
    {
        var session = PlayRecordAccess.RecordSessionId;
        if (_massCacheSession != session)
        {
            _massCache.Clear();
            _massCacheSession = session;
        }
        if (_massCache.TryGetValue(baseKey, out var cached)) return cached;
        if (!PlayRecordAccess.TryReadRecords(records => OpenCommonwealth.Services.Interaction.PlayerCarryRules.TryMassOf(new RadicleRecordReader(records), baseKey), out var mass))
            return null;
        _massCache[baseKey] = mass;
        return mass;
    }

    private static CarrySettings ReadCarrySettingsOnce()
    {
        using var scope = new RecordReadScope();
        return CarrySettings.Read(new RadicleRecordReader(scope.Records));
    }

    private static bool IsOpenDoorBody(Godot.Collections.Dictionary hit) =>
        hit["collider"].As<CollisionObject3D>() is { } body && (body.CollisionLayer & PhysicsLayers.Bit(PhysicsLayers.OpenDoor)) != 0;

    private Node3D? BehindOpenDoor(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 to, CarrySettings settings, Node? sceneRoot, out double distance)
    {
        distance = double.PositiveInfinity;
        var query = _behindDoorQuery ??= new PhysicsRayQueryParameters3D
        {
            CollisionMask = PhysicsLayers.ReachPastDoorsMask,
        };
        query.From = from;
        query.To = to;
        query.Exclude = _playerExclude;
        using var hit = space.IntersectRay(query);
        if (hit.Count == 0) return null;
        var behind = ResolveReference(hit["collider"].As<Node>(), sceneRoot);
        if (behind == null) return null;
        if (!BehindOpenDoorRule.Wins(behind.GetGroups().Select(g => g.ToString()), ReadMetaString(behind, BaseTypeMetaSn)))
            return null;
        if (ClassifyNode(behind, settings) != PickTier.Interactable) return null;
        distance = from.DistanceTo(hit["position"].AsVector3());
        return behind;
    }

    private static void FillCone(Vector3 forward, Vector3 right, Vector3 up, float spread, Vector3[] dirs)
    {
        dirs[0] = forward;
        float inner = Mathf.Tan(spread * 0.45f);
        dirs[1] = (forward - up * inner).Normalized();
        dirs[2] = (forward + up * inner).Normalized();
        dirs[3] = (forward - right * inner).Normalized();
        dirs[4] = (forward + right * inner).Normalized();
        float outer = Mathf.Tan(spread);
        dirs[5] = (forward - up * outer).Normalized();
        dirs[6] = (forward + up * outer).Normalized();
        dirs[7] = (forward - right * outer).Normalized();
        dirs[8] = (forward + right * outer).Normalized();
    }

    private static readonly StringName[] ReferenceGroups =
    {
        new("containers"), new("doors"), new("teleport_doors"), new("furniture"),
        new("terminals"), new("actors"), new("activators"), new("movable"),
    };

    private static Node3D? ResolveReference(Node? collider, Node? sceneRoot)
    {
        Node3D? instanced = null;

        for (Node? n = collider; n != null && n != sceneRoot; n = n.GetParent())
        {
            if (n.HasMeta(LayerFormKeyMetaSn) || n.HasMeta(CellFormKeyMetaSn)) break;
            if (n is not Node3D node3d) continue;
            if (CarriesReferenceData(node3d)) return node3d;
            if (!string.IsNullOrEmpty(node3d.SceneFilePath) && node3d.GetParent() != sceneRoot) instanced = node3d;
        }
        return instanced ?? collider as Node3D;
    }

    private static bool CarriesReferenceData(Node3D node)
    {
        if (node.HasMeta(FormKeyMetaSn) || node.HasMeta(BaseFormKeyMetaSn) || node.HasMeta(BaseTypeMetaSn) || node.HasMeta(BaseNameMetaSn))
            return true;
        for (int i = 0; i < ReferenceGroups.Length; i++)
            if (node.IsInGroup(ReferenceGroups[i])) return true;
        foreach (var name in node.GetMetaList())
            if (name.ToString().StartsWith("fo4_", System.StringComparison.Ordinal)) return true;
        return false;
    }

    private static void DescribeAimed(Node3D reference)
    {
        string? resolved = ReadMetaString(reference, BaseNameMetaSn);
        if (string.IsNullOrWhiteSpace(resolved) || NpcHeadParts.IsInternalNodeName(resolved))
            resolved = NpcDisplayNameLookup.Of(reference) ?? resolved;
        string label = !string.IsNullOrWhiteSpace(resolved) ? resolved
            : ReadMetaString(reference, BaseEditorIdMetaSn) is { Length: > 0 } editorId ? editorId
            : reference.Name;

        if (reference.IsInGroup(TeleportDoorsGroupSn) && ReadMetaString(reference, TeleportDoorMetaSn) is { } dest)
            GD.Print($"[Interact] {label} leads to {dest}");
        else if (reference.IsInGroup(ContainersGroupSn))
            GD.Print($"[Interact] looting {label}");
        else
            GD.Print($"[Interact] activated {label}");
    }
}
