using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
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
    [Export] public float GrabHoldSeconds = 0.6f;
    [Export] public float MaxCarrySize = 1.2f;
    [Export] public float AimSpread = 7f;
    [Export] public float CarryDistance = 1.6f;
    [Export] public float CarryMinDistance = 0.9f;
    [Export] public float CarryMaxDistance = 3.5f;
    [Export] public float CarryFollowSpeed = 12f;
    [Export] public float CarryRotateSpeed = 0.004f;
    [Export] public float CarryStickRotateSpeed = 2f;
    [Export] public float ThrowSpeed = 9f;
    [Export] public float ThrowSpinSpeed = 4f;

    public Node3D? Aimed { get; private set; }
    public Node3D? Carried => _carry.Carried;
    public bool AutoMove { get; private set; }

    public double HoldProgress =>
        Carried == null && !_grabbedThisHold && _activateHeld >= ActivationHold.MinShowSeconds && Aimed is { } aimed && IsInstanceValid(aimed)
            ? ActivationHold.Progress(_activateHeld, GrabHoldSeconds, PlayerCarryPhysics.CanCarry(aimed, MaxCarrySize))
            : 0;

    private readonly PlayerCarryPhysics _carry = new();
    private readonly List<PickHit<Node3D>> _hitsScratch = [];
    private readonly List<string> _groupScratch = [];
    private readonly Godot.Collections.Array<Rid> _playerExclude = new();
    private readonly Godot.Collections.Array<Rid> _areaExclude = new();
    private CharacterBody3D _player = null!;
    private CameraRig _rig = null!;
    private float _activateHeld;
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
        _grabbedThisHold = false;
        Aimed = null;
        if (_carry.CancelCarry() is { } held) EmitSignal(SignalName.Dropped, held);
    }

    public override void _ExitTree() => CancelInput();

    public void Tick(MovementIntent intent, float dt)
    {
        if (intent.Move.LengthSquared() > 0.01 || intent.WantJump) AutoMove = false;
        if (intent.ToggleAutoMove) AutoMove = !AutoMove;

        if (Carried != null)
        {
            _carry.TickCarry(
                _player, _rig, intent, dt,
                CarryMinDistance, CarryMaxDistance, CarryRotateSpeed, CarryStickRotateSpeed, ThrowSpeed, ThrowSpinSpeed,
                held => EmitSignal(SignalName.Dropped, held),
                held => EmitSignal(SignalName.Thrown, held),
                out bool dropped, out bool threw);
            if (dropped) { _grabbedThisHold = false; _activateHeld = 0f; }
            else if (threw) _grabbedThisHold = true;
            return;
        }

        Aimed = PickAimTarget(ActivateRange);
        TickActivate(intent, dt);
    }

    public void RefreshAim()
    {
        if (Carried == null) Aimed = PickAimTarget(ActivateRange);
    }

    public void PostMove(float dt)
    {
        if (GetWorld3D() is { } world && IsInstanceValid(_rig))
            _carry.PostMove(world, _rig, _gravity, CarryFollowSpeed, dt);
    }

    private void TickActivate(MovementIntent intent, float dt)
    {
        if (intent.HoldActivate)
        {
            _activateHeld += dt;
            if (!_grabbedThisHold && _activateHeld >= GrabHoldSeconds && Aimed is { } target && IsInstanceValid(target)
                && PlayerCarryPhysics.CanCarry(target, MaxCarrySize))
            {
                _grabbedThisHold = true;
                _carry.BeginCarry(target, CarryDistance);
                EmitSignal(SignalName.Grabbed, target);
            }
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

    public Node3D? PickAt(float range) => PickAimTarget(range);

    public Node3D? PickVatsTarget(float range)
    {
        var node = PickAimTarget(range);
        if (node is null || !node.IsInGroup("actors") || ActorCombat.Of(node) is null) return null;
        return node.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString().Length > 0 ? node : null;
    }

    private const int MaxAreaSkips = 16;

    private Node3D? PickAimTarget(float range)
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

        using var query = new PhysicsRayQueryParameters3D
        {
            Exclude = _playerExclude,
        };
        using var areaQuery = new PhysicsRayQueryParameters3D
        {
            CollisionMask = PhysicsLayers.ReachMask,
            CollideWithBodies = false,
            CollideWithAreas = true,
            HitFromInside = false,
        };

        try
        {
            foreach (var (direction, isCenter) in Cone(forward, cam.Basis.X, cam.Basis.Y, spread))
            {
                Vector3 to = eye + direction * range;
                query.From = eye;
                query.To = to;

                Node3D? bodyRef = null;
                double? bodyDist = null;
                PickTier bodyTier = PickTier.Ignore;
                query.CollisionMask = PhysicsLayers.ReachMask;
                var hit = space.IntersectRay(query);
                using (hit)
                {
                    if (hit.Count > 0)
                    {
                        bodyRef = ResolveReference(hit["collider"].As<Node>());
                        bodyDist = eye.DistanceTo(hit["position"].AsVector3());
                        if (IsOpenDoorBody(hit) && BehindOpenDoor(space, eye, to, out double behindDist) is { } behind)
                        {
                            bodyRef = behind;
                            bodyDist = behindDist;
                        }
                        if (bodyRef != null) bodyTier = ClassifyNode(bodyRef);
                    }
                }

                Node3D? areaRef = PickInteractableArea(space, areaQuery, playerRid, eye, to, out double areaDist);
                if (areaRef != null && InteractionPickPolicy.PreferAreaOverBody(areaDist, bodyDist, bodyTier))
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

    private Node3D? PickInteractableArea(
        PhysicsDirectSpaceState3D space,
        PhysicsRayQueryParameters3D query,
        Rid playerRid,
        Vector3 from,
        Vector3 to,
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
            if (ClassifyNode(area) == PickTier.Interactable)
            {
                distance = from.DistanceTo(hit["position"].AsVector3());
                return area;
            }
            _areaExclude.Add(area.GetRid());
            query.Exclude = _areaExclude;
        }
        return null;
    }

    private PickTier ClassifyNode(Node3D node)
    {
        _groupScratch.Clear();
        foreach (var group in node.GetGroups()) _groupScratch.Add(group.ToString());
        var baseType = node.HasMeta("fo4_base_type") ? node.GetMeta("fo4_base_type").AsString() : null;
        var baseName = node.HasMeta("fo4_base_name") ? node.GetMeta("fo4_base_name").AsString() : null;
        var activateText = baseType == ActivationTexts.BaseType ? ActivateTextLookup.Of(node) : null;
        bool isTriggerVolume = node is Area3D || _groupScratch.Contains("trigger_volumes");
        bool isDisabled = node.ProcessMode == ProcessModeEnum.Disabled;
        bool isParentOnly = node.HasMeta("fo4_form_key")
            && ScriptRuntimeAccess.Of(_player)?.ActivateParents.IsParentActivateOnly(node.GetMeta("fo4_form_key").AsString()) == true;
        bool canCarry = !isTriggerVolume && PlayerCarryPhysics.CanCarry(node, MaxCarrySize);
        var tier = InteractionPickPolicy.Classify(
            new PickCandidateInfo(_groupScratch, baseType, baseName, activateText, isTriggerVolume, isDisabled, isParentOnly, canCarry),
            ActivationPrompt.Offers);
        _groupScratch.Clear();
        return tier;
    }

    private static bool IsOpenDoorBody(Godot.Collections.Dictionary hit) =>
        hit["collider"].As<CollisionObject3D>() is { } body && (body.CollisionLayer & PhysicsLayers.Bit(PhysicsLayers.OpenDoor)) != 0;

    private Node3D? BehindOpenDoor(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 to, out double distance)
    {
        distance = double.PositiveInfinity;
        using var query = PhysicsRayQueryParameters3D.Create(from, to);
        query.Exclude = _playerExclude;
        query.CollisionMask = PhysicsLayers.ReachPastDoorsMask;
        using var hit = space.IntersectRay(query);
        if (hit.Count == 0) return null;
        var behind = ResolveReference(hit["collider"].As<Node>());
        if (behind == null) return null;
        if (!BehindOpenDoorRule.Wins(behind.GetGroups().Select(g => g.ToString()), behind.HasMeta("fo4_base_type") ? behind.GetMeta("fo4_base_type").AsString() : null))
            return null;
        if (ClassifyNode(behind) != PickTier.Interactable) return null;
        distance = from.DistanceTo(hit["position"].AsVector3());
        return behind;
    }

    private static IEnumerable<(Vector3 Direction, bool IsCenter)> Cone(Vector3 forward, Vector3 right, Vector3 up, float spread)
    {
        yield return (forward, true);
        float inner = Mathf.Tan(spread * 0.45f);
        yield return ((forward - up * inner).Normalized(), false);
        yield return ((forward + up * inner).Normalized(), false);
        yield return ((forward - right * inner).Normalized(), false);
        yield return ((forward + right * inner).Normalized(), false);
        float outer = Mathf.Tan(spread);
        yield return ((forward - up * outer).Normalized(), false);
        yield return ((forward + up * outer).Normalized(), false);
        yield return ((forward - right * outer).Normalized(), false);
        yield return ((forward + right * outer).Normalized(), false);
    }

    private static readonly string[] ReferenceGroups =
    {
        "containers", "doors", "teleport_doors", "furniture", "terminals", "actors", "activators", "movable",
    };

    private Node3D? ResolveReference(Node? collider)
    {
        Node? sceneRoot = GetTree()?.CurrentScene;
        Node3D? instanced = null;

        for (Node? n = collider; n != null && n != sceneRoot; n = n.GetParent())
        {
            if (n.HasMeta(CellCompiler.LayerFormKeyMetadata) || n.HasMeta(CellCompiler.CellFormKeyMetadata)) break;
            if (n is not Node3D node3d) continue;
            if (CarriesReferenceData(node3d)) return node3d;
            if (!string.IsNullOrEmpty(node3d.SceneFilePath) && node3d.GetParent() != sceneRoot) instanced = node3d;
        }
        return instanced ?? collider as Node3D;
    }

    private static bool CarriesReferenceData(Node3D node)
    {
        foreach (var name in node.GetMetaList())
            if (name.ToString().StartsWith("fo4_", System.StringComparison.Ordinal)) return true;
        foreach (var group in ReferenceGroups)
            if (node.IsInGroup(group)) return true;
        return false;
    }

    private static void DescribeAimed(Node3D reference)
    {
        string? resolved = reference.HasMeta("fo4_base_name") ? reference.GetMeta("fo4_base_name").AsString() : null;
        if (string.IsNullOrWhiteSpace(resolved) || NpcHeadParts.IsInternalNodeName(resolved))
            resolved = NpcDisplayNameLookup.Of(reference) ?? resolved;
        string label = !string.IsNullOrWhiteSpace(resolved) ? resolved
            : reference.HasMeta("fo4_base_editor_id") ? reference.GetMeta("fo4_base_editor_id").AsString()
            : reference.Name;

        if (reference.IsInGroup("teleport_doors") && reference.HasMeta("fo4_teleport_door"))
            GD.Print($"[Interact] {label} leads to {reference.GetMeta("fo4_teleport_door").AsString()}");
        else if (reference.IsInGroup("containers"))
            GD.Print($"[Interact] looting {label}");
        else
            GD.Print($"[Interact] activated {label}");
    }
}
