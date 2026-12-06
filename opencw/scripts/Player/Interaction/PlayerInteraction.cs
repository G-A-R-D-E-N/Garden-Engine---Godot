using System.Collections.Generic;
using System.Linq;
using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.TextTags;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.UI.Lockpick;
using OpenCommonwealth.Services.Ui.Character;
using Radicle.Interop;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.Services.Ui.Workshop;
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
    public Node3D? Carried { get; private set; }
    public bool AutoMove { get; private set; }

    public double HoldProgress =>
        Carried == null && !_grabbedThisHold && _activateHeld >= ActivationHold.MinShowSeconds && Aimed is { } aimed && IsInstanceValid(aimed)
            ? ActivationHold.Progress(_activateHeld, GrabHoldSeconds, CanCarry(aimed))
            : 0;

    private CharacterBody3D _player = null!;
    private CameraRig _rig = null!;
    private float _activateHeld;
    private bool _grabbedThisHold;
    private readonly List<(CollisionObject3D Body, uint Layer, uint Mask)> _carriedCollision = new();
    private float _carryDistance;
    private readonly List<Flight> _flying = new();
    private float _gravity = 9.8f;

    private sealed class Flight
    {
        public Node3D Node = null!;
        public readonly Godot.Collections.Array<Rid> Exclude = new();
        public Vector3 Velocity;
        public Vector3 Spin;
        public float Life;
    }

    public override void _Ready()
    {
        _player = GetParent<CharacterBody3D>();
        _rig = _player.GetNode<CameraRig>("CameraRig");
        _carryDistance = CarryDistance;
        _gravity = (float)ProjectSettings.GetSetting("physics/3d/default_gravity", 9.8).AsDouble();
    }

    public void CancelInput()
    {
        AutoMove = false;
        _activateHeld = 0f;
        _grabbedThisHold = false;
        Aimed = null;
        var held = Carried;
        Carried = null;
        RestoreCollision();
        if (held != null && IsInstanceValid(held)) EmitSignal(SignalName.Dropped, held);
    }

    public override void _ExitTree() => CancelInput();

    public void Tick(MovementIntent intent, float dt)
    {
        if (intent.Move.LengthSquared() > 0.01 || intent.WantJump) AutoMove = false;
        if (intent.ToggleAutoMove) AutoMove = !AutoMove;

        if (Carried != null)
        {
            TickCarry(intent, dt);
            return;
        }

        Aimed = Pick(ActivateRange);
        TickActivate(intent, dt);
    }

    public void RefreshAim()
    {
        if (Carried == null) Aimed = Pick(ActivateRange);
    }

    public void PostMove(float dt)
    {
        TickFlight(dt);

        var held = Carried;
        if (held == null || !IsInstanceValid(held))
        {
            if (held != null) { Carried = null; RestoreCollision(); }
            return;
        }

        Vector3 target = _rig.GlobalPosition - _rig.Camera.GlobalTransform.Basis.Z * _carryDistance;
        held.GlobalPosition = held.GlobalPosition.Lerp(target, Mathf.Min(1f, CarryFollowSpeed * dt));
    }

    private void TickActivate(MovementIntent intent, float dt)
    {
        if (intent.HoldActivate)
        {
            _activateHeld += dt;
            if (!_grabbedThisHold && _activateHeld >= GrabHoldSeconds && Aimed != null && CanCarry(Aimed))
            {
                _grabbedThisHold = true;
                BeginCarry(Aimed);
            }
            return;
        }

        if (!_grabbedThisHold && _activateHeld > 0f && Aimed is { } aimed)
        {
            EmitSignal(SignalName.Activated, aimed);
            if (IsInstanceValid(aimed)) Describe(aimed);
        }
        else if (!_grabbedThisHold && _activateHeld > 0f)
            EmitSignal(SignalName.ActivatedNothing);
        _grabbedThisHold = false;
        _activateHeld = 0f;
    }

    private bool CanCarry(Node3D reference)
    {
        foreach (var group in new[] { "containers", "doors", "teleport_doors", "furniture", "terminals", "actors" })
            if (reference.IsInGroup(group)) return false;
        if (reference.IsInGroup("movable")) return true;

        var size = MeasureSize(reference);
        return size > 0f && size <= MaxCarrySize;
    }

    private static float MeasureSize(Node3D reference)
    {
        float largest = 0f;
        foreach (var node in Descendants(reference))
            if (node is VisualInstance3D visual and not Light3D)
            {
                var extent = visual.GetAabb().Size;
                largest = Mathf.Max(largest, (float)Mathf.Max(extent.X, Mathf.Max(extent.Y, extent.Z)));
            }
        return largest;
    }

    private static IEnumerable<Node3D> Descendants(Node node)
    {
        if (node is Node3D self) yield return self;
        foreach (var child in node.GetChildren())
            foreach (var nested in Descendants(child)) yield return nested;
    }

    private void SuspendCollision(Node3D reference)
    {
        foreach (var node in Descendants(reference))
            if (node is CollisionObject3D body)
            {
                _carriedCollision.Add((body, body.CollisionLayer, body.CollisionMask));
                body.CollisionLayer = 0;
                body.CollisionMask = 0;
            }
    }

    private void RestoreCollision()
    {
        foreach (var (body, layer, mask) in _carriedCollision)
            if (IsInstanceValid(body))
            {
                body.CollisionLayer = layer;
                body.CollisionMask = mask;
            }
        _carriedCollision.Clear();
    }

    private void BeginCarry(Node3D reference)
    {
        Carried = reference;
        _flying.RemoveAll(f => f.Node == reference);
        SuspendCollision(reference);
        _carryDistance = CarryDistance;
        EmitSignal(SignalName.Grabbed, reference);
    }

    private void TickCarry(MovementIntent intent, float dt)
    {
        var held = Carried;
        if (held == null || !IsInstanceValid(held))
        {
            Carried = null;
            RestoreCollision();
            return;
        }

        if (intent.WantThrow) { Throw(held); return; }
        if (!intent.HoldActivate)
        {
            Carried = null;
            _grabbedThisHold = false;
            _activateHeld = 0f;
            RestoreCollision();
            EmitSignal(SignalName.Dropped, held);
            return;
        }

        _carryDistance = Mathf.Clamp(_carryDistance + intent.CarryDistanceDelta, CarryMinDistance, CarryMaxDistance);

        if (!intent.RotateCarried) return;
        held.RotateY((float)(intent.Look.X * CarryRotateSpeed + intent.LookStick.X * CarryStickRotateSpeed * dt));
        held.RotateObjectLocal(Vector3.Right, (float)(intent.Look.Y * CarryRotateSpeed + intent.LookStick.Y * CarryStickRotateSpeed * dt));
    }

    private void Throw(Node3D held)
    {
        var cam = _rig.Camera.GlobalTransform;
        Carried = null;
        _grabbedThisHold = true;
        RestoreCollision();
        var flight = new Flight
        {
            Node = held,
            Velocity = -cam.Basis.Z * ThrowSpeed + _player.Velocity,
            Spin = new Vector3(ThrowSpinSpeed, ThrowSpinSpeed * 0.5f, 0f),
        };
        flight.Exclude.Add(_player.GetRid());
        foreach (var node in Descendants(held))
            if (node is CollisionObject3D body) flight.Exclude.Add(body.GetRid());
        _flying.RemoveAll(f => f.Node == held);
        _flying.Add(flight);
        EmitSignal(SignalName.Thrown, held);
    }

    private void TickFlight(float dt)
    {
        for (var i = _flying.Count - 1; i >= 0; i--)
        {
            var flight = _flying[i];
            var flying = flight.Node;
            if (!IsInstanceValid(flying)) { _flying.RemoveAt(i); continue; }

            flight.Velocity.Y -= _gravity * dt;
            Vector3 from = flying.GlobalPosition;
            Vector3 step = flight.Velocity * dt;
            flight.Life += dt;

            var space = GetWorld3D().DirectSpaceState;
            var query = PhysicsRayQueryParameters3D.Create(from, from + step);
            query.Exclude = flight.Exclude;
            query.CollisionMask = PhysicsLayers.FlightMask;
            var hit = space.IntersectRay(query);

            if (hit.Count > 0)
            {
                flying.GlobalPosition = (Vector3)hit["position"];
                _flying.RemoveAt(i);
                continue;
            }

            flying.GlobalPosition = from + step;
            flying.Rotation += flight.Spin * dt;
            if (flight.Life > 12f) _flying.RemoveAt(i);
        }
    }

    public Node3D? PickAt(float range) => Pick(range);

    public Node3D? PickVatsTarget(float range)
    {
        var node = Pick(range);
        if (node is null || !node.IsInGroup("actors") || ActorCombat.Of(node) is null) return null;
        return node.GetMeta(NpcPuppetSpawner.RefKeyMeta, "").AsString().Length > 0 ? node : null;
    }

    private Node3D? Pick(float range)
    {
        var cam = _rig.Camera.GlobalTransform;
        Vector3 eye = _rig.GlobalPosition;
        Vector3 forward = -cam.Basis.Z;
        float spread = Mathf.DegToRad(AimSpread);

        foreach (var direction in Cone(forward, cam.Basis.X, cam.Basis.Y, spread))
        {
            var query = PhysicsRayQueryParameters3D.Create(eye, eye + direction * range);
            query.Exclude = new Godot.Collections.Array<Rid> { _player.GetRid() };
            query.CollisionMask = PhysicsLayers.ReachMask;
            var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
            if (hit.Count == 0) continue;

            var reference = ResolveReference(hit["collider"].As<Node>());
            if (IsOpenDoorBody(hit)) reference = BehindOpenDoor(eye, eye + direction * range) ?? reference;
            if (reference != null) return reference;
        }
        return null;
    }

    private static bool IsOpenDoorBody(Godot.Collections.Dictionary hit) =>
        hit["collider"].As<CollisionObject3D>() is { } body && (body.CollisionLayer & PhysicsLayers.Bit(PhysicsLayers.OpenDoor)) != 0;

    private Node3D? BehindOpenDoor(Vector3 from, Vector3 to)
    {
        var query = PhysicsRayQueryParameters3D.Create(from, to);
        query.Exclude = new Godot.Collections.Array<Rid> { _player.GetRid() };
        query.CollisionMask = PhysicsLayers.ReachPastDoorsMask;
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
        if (hit.Count == 0) return null;
        var behind = ResolveReference(hit["collider"].As<Node>());
        return behind != null && BehindOpenDoorRule.Wins(behind.GetGroups().Select(g => g.ToString()), behind.HasMeta("fo4_base_type") ? behind.GetMeta("fo4_base_type").AsString() : null) ? behind : null;
    }

    private static IEnumerable<Vector3> Cone(Vector3 forward, Vector3 right, Vector3 up, float spread)
    {
        yield return forward;
        yield return (forward - up * Mathf.Tan(spread)).Normalized();
        yield return (forward + up * Mathf.Tan(spread)).Normalized();
        yield return (forward - right * Mathf.Tan(spread)).Normalized();
        yield return (forward + right * Mathf.Tan(spread)).Normalized();
    }

    private static readonly string[] ReferenceGroups =
    {
        "containers", "doors", "teleport_doors", "furniture", "terminals", "actors", "movable",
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

    private static void Describe(Node3D reference)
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
