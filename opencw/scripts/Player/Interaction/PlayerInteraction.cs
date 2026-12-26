using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Mods;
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
            if (Carried != null || _holdUsed || _held < ActivationHold.MinShowSeconds || Aimed is not { } aimed || !IsInstanceValid(aimed))
                return 0;
            var settings = Settings;
            return ActivationHold.Progress(_held, settings.GrabDelaySeconds, settings.CanGrab && PlayerCarryPhysics.CanCarry(aimed));
        }
    }

    public CarrySettings Settings => _carrySettings.Current(
        PlayRecordAccess.HasRecords, PlayRecordAccess.RecordSessionId, PlayRecordAccess.IsRecordLockHeld);

    private static readonly StringName ActorsGroupSn = new("actors");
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
        new(CarrySettings.None, ReadCarrySettingsOnce, line => GD.Print($"[Carry] {line}"));
    private readonly List<PickHit<Node3D>> _hitsScratch = [];
    private readonly List<string> _groupScratch = [];
    private readonly Vector3[] _coneDirs = new Vector3[9];
    private readonly Godot.Collections.Array<Rid> _playerExclude = new();
    private readonly Godot.Collections.Array<Rid> _areaExclude = new();
    private readonly Dictionary<ulong, Node3D?> _resolvedRefCache = new();
    private static readonly Dictionary<StringName, string> GroupNameStrings = new();
    private PhysicsRayQueryParameters3D? _bodyQuery;
    private PhysicsRayQueryParameters3D? _areaQuery;
    private PhysicsRayQueryParameters3D? _behindDoorQuery;
    private int _resolvedRefSession = -1;
    private int _aimTickSkip;
    private bool _usingAreaExclude;
    private Vector3 _lastAimEye;
    private Vector3 _lastAimFwd;
    private bool _hasLastAimPose;
    private CharacterBody3D _player = null!;
    private CameraRig _rig = null!;
    private float _held;
    private float _activateHeld;
    private bool _activateDown;
    private bool _holdUsed;
    private bool _grabTried;
    private bool _exitConsidered;
    private bool _keepCarry;
    private bool _keepCarryReleased;

    public bool HeavyCarry => Settings.HeavyWeight > 0f && _carry.CarriedMass > Settings.HeavyWeight;

    public override void _Ready()
    {
        _player = GetParent<CharacterBody3D>();
        _rig = _player.GetNode<CameraRig>("CameraRig");
    }

    public void CancelInput()
    {
        AutoMove = false;
        ResetPress();
        _holdUsed = false;
        _keepCarry = false;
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
            ResetPress();
            KeepCarryAfterRelease(ref intent);
            _carryEvents.OnDropped = held => EmitSignal(SignalName.Dropped, held);
            _carryEvents.OnThrown = held => EmitSignal(SignalName.Thrown, held);
            _carry.TickCarry(_player, _rig, intent, dt, settings, _carryEvents);
            if (_carryEvents.Dropped) _holdUsed = false;
            else if (_carryEvents.Threw) _holdUsed = true;
            return;
        }

        bool urgentAim = intent.Activate || intent.HoldActivate || intent.ActivateReleased
            || intent.HoldGrab || _held > 0f
            || (Aimed != null && !IsInstanceValid(Aimed));
        if (ShouldRunAimPick(urgentAim))
            Aimed = PickAimTarget(CarrySettings.ActivateRangeMeters, settings);
        TickActivate(intent, dt, settings);
    }

    private bool ShouldRunAimPick(bool urgentAim)
    {
        int tick = _aimTickSkip++;
        if (urgentAim) return true;
        if (!IsInstanceValid(_rig) || !IsInstanceValid(_rig.Camera)) return InteractionPickPolicy.ShouldRunAimPick(false, true, tick);
        Vector3 eye = _rig.GlobalPosition;
        Vector3 fwd = -_rig.Camera.GlobalTransform.Basis.Z;
        bool moved = !_hasLastAimPose || eye.DistanceSquaredTo(_lastAimEye) > 1e-6 || fwd.DistanceSquaredTo(_lastAimFwd) > 1e-6;
        return InteractionPickPolicy.ShouldRunAimPick(false, moved, tick);
    }

    public void RefreshAim()
    {
        if (Carried == null) Aimed = PickAimTarget(CarrySettings.ActivateRangeMeters, Settings);
    }

    public void PostMove(float dt)
    {
        if (_carry.PostMove(_player, _rig, Settings, dt) is not { } dropped) return;
        _holdUsed = true;
        EmitSignal(SignalName.Dropped, dropped);
    }

    private void TickActivate(MovementIntent intent, float dt, CarrySettings settings)
    {
        if (intent.HoldActivate || intent.HoldGrab)
        {
            _held += dt;
            _activateDown |= intent.HoldActivate;
            if (intent.HoldActivate) _activateHeld += dt;
            if (!_holdUsed && !_grabTried && settings.CanGrab && !PlayerControlLock.Current.ZKeyDisabled
                && _held >= settings.GrabDelaySeconds && Aimed is { } target && IsInstanceValid(target)
                && PlayerCarryPhysics.CanCarry(target))
                Grab(target, intent.HoldActivate, settings);
            if (intent.HoldActivate) ConsiderArmorExit(settings.ArmorExitDelaySeconds);
            return;
        }

        if (!_holdUsed && _activateDown && Aimed is { } aimed && IsInstanceValid(aimed))
        {
            EmitSignal(SignalName.Activated, aimed);
            if (IsInstanceValid(aimed)) DescribeAimed(aimed);
        }
        else if (!_holdUsed && _activateDown)
        {
            if (!TryDrinkFromWater()) EmitSignal(SignalName.ActivatedNothing);
        }
        _holdUsed = false;
        ResetPress();
    }

    internal static bool TryProbeWater(PlayerController player, CameraRig rig, out string? waterKey)
    {
        waterKey = null;
        if (!IsInstanceValid(player) || rig.Camera is null) return false;
        var waterTracker = PlayerWaterTracker.Of(player);
        bool wading = waterTracker is { InWater: true };
        bool lookingDown = -rig.Camera.GlobalBasis.Z.Y < -0.2f;
        bool surfaceInReach = false;
        waterKey = waterTracker?.WaterTypeKey;
        var forward = -rig.Camera.GlobalBasis.Z.Normalized();
        for (float d = 0.5f; d <= 2.5f; d += 0.5f)
        {
            var samplePos = rig.Camera.GlobalPosition + forward * d;
            var sample = GameWater.Sample(samplePos);
            if (sample.InWater)
            {
                surfaceInReach = true;
                if (sample.Valid && !string.IsNullOrWhiteSpace(sample.WaterTypeKey))
                    waterKey = sample.WaterTypeKey;
                break;
            }
        }
        return OpenCommonwealth.Services.Ui.Records.WaterDrinkRules.CanDrinkFromWater(surfaceInReach, wading, lookingDown)
            && !string.IsNullOrWhiteSpace(waterKey);
    }

    internal static bool HasEmptyBottleInSurvival(out string? bottleItemId)
    {
        bottleItemId = null;
        if (!OpenCommonwealth.Core.GameDifficulty.IsSurvival) return false;
        var items = OpenCommonwealth.Services.Ui.Trade.PlayerItems.Current;
        if (items.Entries.Count == 0 || !PlayRecordAccess.HasRecords) return false;
        string? foundId = null;
        PlayRecordAccess.TryReadActiveRecords(records =>
        {
            var reader = new OpenCommonwealth.Services.Ui.Records.RadicleRecordReader(records);
            foreach (var entry in items.Entries)
            {
                if (entry.Count <= 0) continue;
                var edid = reader.EditorId(entry.Id);
                if (edid is not null && edid.Contains("BottleEmpty", StringComparison.OrdinalIgnoreCase))
                {
                    foundId = entry.Id;
                    return true;
                }
            }
            return false;
        }, out _, _ => { });
        bottleItemId = foundId;
        return foundId is not null;
    }

    internal static bool HasEmptyBottleInSurvival() => HasEmptyBottleInSurvival(out _);

    private bool TryFillBottleFromWater(PlayerController player, string waterKey, string emptyBottleId)
    {
        var items = OpenCommonwealth.Services.Ui.Trade.PlayerItems.Current;
        if (!items.Remove(emptyBottleId, 1)) return false;
        string? filledId = null;
        bool isPurified = false;
        PlayRecordAccess.TryReadActiveRecords(records =>
        {
            var reader = new OpenCommonwealth.Services.Ui.Records.RadicleRecordReader(records);
            var contact = OpenCommonwealth.Services.Ui.Records.WaterContactSpell.Read(reader, waterKey);
            bool rad = false;
            for (int i = 0; i < contact.Effects.Count; i++)
                if (contact.Effects[i].Radiation && contact.Effects[i].Magnitude > 0) { rad = true; break; }
            isPurified = !rad;
            filledId = reader.FindEditorId(isPurified ? "WaterPurified" : "WaterDirty", "ALCH")
                ?? reader.FindEditorId("WaterDirty", "ALCH");
            return true;
        }, out _, _ => { });
        if (filledId is null)
        {
            items.Add(emptyBottleId, 1);
            return false;
        }
        items.Add(filledId, 1);
        player.NotifyActivation(OpenCommonwealth.Services.Ui.Records.WaterDrinkRules.FillPromptLabel);
        OpenCommonwealth.Services.Audio.MenuSounds.PlayEditorId(player, "NPCHumanDrinkWater");
        return true;
    }

    private bool TryDrinkFromWater()
    {
        if (_player is not PlayerController player || !IsInstanceValid(player)) return false;
        if (!TryProbeWater(player, _rig, out var waterKey) || string.IsNullOrWhiteSpace(waterKey)) return false;
        if (HasEmptyBottleInSurvival(out var emptyBottleId) && emptyBottleId is not null)
            return TryFillBottleFromWater(player, waterKey, emptyBottleId);
        var label = OpenCommonwealth.Services.Ui.Records.WaterDrinkRules.PromptLabel(false);
        var vitals = OpenCommonwealth.Services.Combat.PlayerHealth.Current;
        bool drank = PlayerSwimService.DrinkFromWater(
            waterKey,
            vitals,
            (effect, _) =>
            {
                if (effect.Duration <= 0 || PapyrusRuntime.Find(player)?.ActiveMagicEffects is not { } active) return false;
                return active.ReplaceEffect(PlayerIdentity.PlayerRefKey, waterKey, effect.EffectId, "", effect.Magnitude, effect.Duration, index: effect.Index, inactive: effect.Inactive);
            });
        if (drank)
        {
            player.NotifyActivation(label);
            OpenCommonwealth.Services.Audio.MenuSounds.PlayEditorId(player, "NPCHumanDrinkWater");
        }
        return drank;
    }

    private void ResetPress()
    {
        _held = 0f;
        _activateHeld = 0f;
        _activateDown = false;
        _grabTried = false;
        _exitConsidered = false;
    }

    private void ConsiderArmorExit(float delaySeconds)
    {
        if (_exitConsidered || delaySeconds <= 0f || _activateHeld < delaySeconds) return;
        _exitConsidered = true;
        if (_holdUsed || _player is not PlayerController { ArmorSession: { InArmor: true } armor } player) return;
        if (Aimed is { } picked && IsInstanceValid(picked) && !picked.IsInGroup(ActorsGroupSn)) return;
        if (!player.IsOnFloor() && !player.IsSwimming) return;
        if (SettlerCommands.Session is { Active: not null, Commanding: false }) return;
        _holdUsed = true;
        if (_rig.IsAiming || player.IsIronSights || _rig.Transition?.Active == true) return;
        if (!PowerArmorFrameBodies.CanPlaceAtPlayer(player))
        {
            if (GameText.Of("sPowerArmorCannotExit", "You can't exit your Power Armor here.") is { Length: > 0 } blocked)
                player.NotifyActivation(blocked);
            return;
        }
        if (PowerArmorExitChoreography.IsRunning(player)) return;
        if (_activateHeld >= delaySeconds && player.GetParent() is Node hostParent && IsInstanceValid(hostParent))
        {
            var frameHost = new Node3D { Name = "PowerArmorExitFrameHost" };
            hostParent.AddChild(frameHost);
            frameHost.GlobalTransform = player.GlobalTransform;
            bool started = PowerArmorExitChoreography.Ensure(player, _rig, () => player.AnimationBridge).BeginExit(
                frameHost,
                onComplete: () =>
                {
                    if (IsInstanceValid(frameHost)) frameHost.QueueFree();
                    if (IsInstanceValid(player) && armor.InArmor) armor.HoldToExit(delaySeconds, delaySeconds);
                },
                onCancel: () =>
                {
                    if (IsInstanceValid(frameHost)) frameHost.QueueFree();
                });
            if (started) return;
            if (IsInstanceValid(frameHost)) frameHost.QueueFree();
        }
        armor.HoldToExit(_activateHeld, delaySeconds);
    }

    private void KeepCarryAfterRelease(ref MovementIntent intent)
    {
        if (!_keepCarry) return;
        if (!intent.HoldActivate && !intent.HoldGrab)
        {
            _keepCarryReleased = true;
            intent.HoldGrab = true;
        }
        else if (_keepCarryReleased) _keepCarry = false;
    }

    private void Grab(Node3D target, bool byActivate, CarrySettings settings)
    {
        _grabTried = true;
        var radius = _player.GetNodeOrNull<CollisionShape3D>("Collision")?.Shape is CapsuleShape3D capsule ? capsule.Radius : 0f;
        if (!_carry.BeginCarry(target, _player, _rig, radius, CarrySettings.ActivateRangeMeters, settings.MaxMass))
        {
            if (GameText.Of(CarrySettings.TooHeavyMessageSetting, "") is { Length: > 0 } message && _player is PlayerController player)
                player.NotifyActivation(message);
        }
        else if (Carried != null)
        {
            _holdUsed = true;
            _keepCarry = byActivate && _player is PlayerController { ArmorSession.InArmor: true };
            _keepCarryReleased = false;
            EmitSignal(SignalName.Grabbed, target);
        }
    }

    public Node3D? PickAt(float range) => PickAimTarget(range, Settings);

    public Node3D? PickAimedActor(float range)
    {
        if (!IsInstanceValid(_rig) || !IsInstanceValid(_rig.Camera) || !IsInstanceValid(_player) || GetWorld3D() is not { } world)
            return null;
        var cam = _rig.Camera.GlobalTransform;
        Vector3 eye = _rig.GlobalPosition;
        Vector3 fwd = -cam.Basis.Z;
        if (!HasNpcInAimCone(eye, fwd, range, Mathf.DegToRad(AimSpread)))
            return null;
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
            var collider = hit[KeyCollider].As<Node>();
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
                var resolved = ResolveReferenceCached(collider, cid, sceneRoot);
                actor = lastActor = resolved is not null && ActorCombat.Of(resolved) is not null ? resolved : null;
            }
            if (actor is null) continue;
            if (i == 0) return actor;
            double dist = eye.DistanceTo(hit[KeyPosition].AsVector3());
            if (dist < bestDist) { bestDist = dist; best = actor; }
        }
        return best;
    }

    private static bool HasNpcInAimCone(Vector3 eye, Vector3 fwd, float range, float spreadRad)
    {
        if (ActorRegistry.HasReplacedLiveNpcs) return true;
        var npcs = ActorRegistry.Npcs();
        if (npcs.Length == 0) return false;
        if (spreadRad >= 0.45f) return true;
        double maxDist = range + 3.0;
        double tanSpread = Math.Tan(spreadRad + 0.15);
        double b = fwd.Y;
        double denom = 1.0 - b * b;
        for (int i = 0; i < npcs.Length; i++)
        {
            var node = npcs[i].Node;
            if (!IsInstanceValid(node)) continue;
            var pos = node.GlobalPosition;
            var r = eye - pos;
            double c = fwd.Dot(r);
            double f = r.Y;
            double t = denom > 1e-6 ? Math.Clamp((b * f - c) / denom, 0.0, maxDist) : Math.Clamp(-c, 0.0, maxDist);
            double u = Math.Clamp(b * t + f, 0.0, 4.0);
            t = Math.Clamp(b * u - c, 0.0, maxDist);
            double dx = r.X + fwd.X * t;
            double dy = f + b * t - u;
            double dz = r.Z + fwd.Z * t;
            double allow = t * tanSpread + 1.5;
            if (dx * dx + dy * dy + dz * dz <= allow * allow) return true;
        }
        return false;
    }

    public Node3D? PickVatsTarget(float range)
    {
        var node = PickAimTarget(range, Settings);
        if (node is null || !node.IsInGroup(ActorsGroupSn) || ActorCombat.Of(node) is null) return null;
        using var refKeyVar = node.GetMeta(RefKeyMetaSn, "");
        return refKeyVar.AsString().Length > 0 ? node : null;
    }

    private const int MaxAreaSkips = 16;

    private (PhysicsRayQueryParameters3D Body, PhysicsRayQueryParameters3D Area) PrepareAimQueries(Rid playerRid)
    {
        if (_playerExclude.Count != 1 || _playerExclude[0] != playerRid)
        {
            _playerExclude.Clear();
            _playerExclude.Add(playerRid);
            if (_bodyQuery != null) _bodyQuery.Exclude = _playerExclude;
            if (_areaQuery != null) _areaQuery.Exclude = _playerExclude;
            if (_behindDoorQuery != null) _behindDoorQuery.Exclude = _playerExclude;
        }
        var query = _bodyQuery ??= new PhysicsRayQueryParameters3D { CollisionMask = PhysicsLayers.ReachMask, Exclude = _playerExclude };
        var areaQuery = _areaQuery ??= new PhysicsRayQueryParameters3D
        {
            CollisionMask = PhysicsLayers.ReachMask,
            CollideWithBodies = false,
            CollideWithAreas = true,
            HitFromInside = false,
            Exclude = _playerExclude,
        };
        return (query, areaQuery);
    }

    private Node3D? PickAimTarget(float range, CarrySettings settings)
    {
        if (!IsInstanceValid(_rig) || !IsInstanceValid(_rig.Camera) || !IsInstanceValid(_player) || GetWorld3D() is not { } world)
            return null;
        var cam = _rig.Camera.GlobalTransform;
        Vector3 eye = _rig.GlobalPosition;
        Vector3 forward = -cam.Basis.Z;
        _lastAimEye = eye;
        _lastAimFwd = forward;
        _hasLastAimPose = true;
        float spread = Mathf.DegToRad(AimSpread);
        var space = world.DirectSpaceState;
        var playerRid = _player.GetRid();
        _hitsScratch.Clear();
        var (query, areaQuery) = PrepareAimQueries(playerRid);
        Node? sceneRoot = GetTree()?.CurrentScene;
        FillCone(forward, cam.Basis.X, cam.Basis.Y, spread, _coneDirs);

        var bodyCache = default(RayBodyCache);
        _usingAreaExclude = false;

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
            if (_usingAreaExclude)
            {
                areaQuery.Exclude = _playerExclude;
                _usingAreaExclude = false;
            }
            _hitsScratch.Clear();
        }
    }

    private struct RayBodyCache
    {
        public ulong ColliderId;
        public Node3D? BodyRef;
        public PickTier Tier;
    }

    private static readonly StringName KeyCollider = new("collider");
    private static readonly StringName KeyPosition = new("position");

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
        using var hit = space.IntersectRay(query);
        if (hit.Count == 0) return (null, null, PickTier.Ignore);
        var collider = hit[KeyCollider].As<Node>();
        double? bodyDist = eye.DistanceTo(hit[KeyPosition].AsVector3());
        if (collider != null)
        {
            ulong cid = collider.GetInstanceId();
            if (cid == bodyCache.ColliderId)
                return (bodyCache.BodyRef, bodyDist, bodyCache.Tier);
            if (!IsOpenDoorBody(collider))
            {
                var resolved = ResolveReferenceCached(collider, cid, sceneRoot);
                var tier = resolved != null ? ClassifyNode(resolved, settings) : PickTier.Ignore;
                bodyCache.ColliderId = cid;
                bodyCache.BodyRef = resolved;
                bodyCache.Tier = tier;
                return (resolved, bodyDist, tier);
            }
            var doorRef = ResolveReference(collider, sceneRoot);
            if (BehindOpenDoor(space, eye, to, settings, sceneRoot, out double behindDist) is { } behind)
            {
                doorRef = behind;
                bodyDist = behindDist;
            }
            var doorTier = doorRef != null ? ClassifyNode(doorRef, settings) : PickTier.Ignore;
            return (doorRef, bodyDist, doorTier);
        }
        return (null, bodyDist, PickTier.Ignore);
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
        query.From = from;
        query.To = to;
        for (int i = 0; i < MaxAreaSkips; i++)
        {
            using var hit = space.IntersectRay(query);
            if (hit.Count == 0) return null;
            if (hit[KeyCollider].As<Area3D>() is not { } area) return null;
            if (ClassifyNode(area, settings) == PickTier.Interactable)
            {
                distance = from.DistanceTo(hit[KeyPosition].AsVector3());
                return area;
            }
            InteractionPickPolicy.RecordSkippedArea(area.GetRid(), playerRid, _areaExclude, ref _usingAreaExclude);
            query.Exclude = _areaExclude;
        }
        return null;
    }

    private PickTier ClassifyNode(Node3D node, CarrySettings settings)
    {
        if (VehicleModSettings.Enabled && (node is IDriveableVehicle || VehicleCatalog.TryMatch(node, out _)))
            return PickTier.Interactable;
        _groupScratch.Clear();
        var groups = node.GetGroups();
        using var untypedGroups = (Godot.Collections.Array)groups;
        foreach (var group in groups)
        {
            if (!GroupNameStrings.TryGetValue(group, out var groupName))
                GroupNameStrings[group] = groupName = group.ToString();
            _groupScratch.Add(groupName);
        }
        string? baseType = ReadMetaString(node, BaseTypeMetaSn);
        string? baseName = ReadMetaString(node, BaseNameMetaSn);
        var activateText = baseType == ActivationTexts.BaseType ? ActivateTextLookup.Of(node) : null;
        bool isTriggerVolume = node is Area3D || node.IsInGroup(TriggerVolumesGroupSn);
        bool isDisabled = node.ProcessMode == ProcessModeEnum.Disabled;
        string? formKey = ReadMetaString(node, FormKeyMetaSn);
        bool isParentOnly = formKey != null
            && ScriptRuntimeAccess.Of(_player)?.IsParentActivateOnlyNonBlocking(formKey) == true;
        bool canCarry = !isTriggerVolume && PlayerCarryPhysics.CanCarry(node);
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

    private static CarrySettings ReadCarrySettingsOnce()
    {
        using var scope = new RecordReadScope();
        return CarrySettings.Read(new RadicleRecordReader(scope.Records));
    }

    private static bool IsOpenDoorBody(Node? collider) =>
        collider is CollisionObject3D body && (body.CollisionLayer & PhysicsLayers.Bit(PhysicsLayers.OpenDoor)) != 0;

    private Node3D? BehindOpenDoor(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 to, CarrySettings settings, Node? sceneRoot, out double distance)
    {
        distance = double.PositiveInfinity;
        var query = _behindDoorQuery ??= new PhysicsRayQueryParameters3D
        {
            CollisionMask = PhysicsLayers.ReachPastDoorsMask,
            Exclude = _playerExclude,
        };
        query.From = from;
        query.To = to;
        using var hit = space.IntersectRay(query);
        if (hit.Count == 0) return null;
        var behind = ResolveReference(hit[KeyCollider].As<Node>(), sceneRoot);
        if (behind == null) return null;
        if (!BehindOpenDoorRule.Wins(behind.GetGroups().Select(g => g.ToString()), ReadMetaString(behind, BaseTypeMetaSn)))
            return null;
        if (ClassifyNode(behind, settings) != PickTier.Interactable) return null;
        distance = from.DistanceTo(hit[KeyPosition].AsVector3());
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
        new("terminals"), new("actors"), new("activators"), new("movable"), new("vehicles"),
    };

    private Node3D? ResolveReferenceCached(Node collider, ulong cid, Node? sceneRoot)
    {
        int session = PlayRecordAccess.RecordSessionId;
        if (_resolvedRefSession != session || _resolvedRefCache.Count > 512)
        {
            _resolvedRefCache.Clear();
            _resolvedRefSession = session;
        }
        if (_resolvedRefCache.TryGetValue(cid, out var cached))
        {
            if (cached == null || (IsInstanceValid(cached) && cached.IsInsideTree()))
                return cached;
        }
        var resolved = ResolveReference(collider, sceneRoot);
        _resolvedRefCache[cid] = resolved;
        return resolved;
    }

    private static Node3D? ResolveReference(Node? collider, Node? sceneRoot)
    {
        Node3D? instanced = null;

        for (Node? n = collider; n != null && n != sceneRoot; n = n.GetParent())
        {
            if (VehicleModSettings.Enabled && n is IDriveableVehicle vehicle) return vehicle.Node;
            if (n.HasMeta(LayerFormKeyMetaSn) || n.HasMeta(CellFormKeyMetaSn)) break;
            if (n is not Node3D node3d) continue;
            if (CarriesReferenceData(node3d)) return node3d;
            if (!string.IsNullOrEmpty(node3d.SceneFilePath) && node3d.GetParent() != sceneRoot) instanced = node3d;
        }
        return instanced ?? collider as Node3D;
    }

    private static bool CarriesReferenceData(Node3D node)
    {
        if (VehicleModSettings.Enabled && (node is IDriveableVehicle || VehicleCatalog.TryMatch(node, out _))) return true;
        if (node.HasMeta(FormKeyMetaSn) || node.HasMeta(BaseFormKeyMetaSn) || node.HasMeta(BaseTypeMetaSn) || node.HasMeta(BaseNameMetaSn))
            return true;
        for (int i = 0; i < ReferenceGroups.Length; i++)
            if (node.IsInGroup(ReferenceGroups[i])) return true;
        var metaList = node.GetMetaList();
        using var untypedMeta = (Godot.Collections.Array)metaList;
        foreach (var name in metaList)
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
