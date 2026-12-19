using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Vats;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.Vats;

public sealed record VatsPlayer(
    Node3D Body,
    Func<WeaponController> Weapons,
    VatsCritMeter CritMeter,
    Func<float> ActionPoints,
    Func<float> MaxActionPoints,
    Action<float> SpendActionPoints);

public sealed class VatsScene : IVatsScene
{
    private const string ActorsGroup = "actors";
    private const ulong SightIntervalMs = 100;

    private readonly VatsPlayer _player;
    private readonly Camera3D _camera;
    private readonly Node3D? _initial;
    private readonly VatsSneakSettings _sneakSettings;
    private readonly int? _reloadCost;
    private float? _perception;
    private readonly Dictionary<string, Node3D> _nodes = new();
    private readonly Dictionary<string, ActorCombat> _combats = new();
    private readonly Dictionary<string, Skeleton3D?> _skeletons = new();
    private readonly Dictionary<(string Id, string Bone), bool> _sight = new();
    private Godot.Collections.Array<Rid>? _exclude;
    private ulong _sightStamp;

    public VatsScene(VatsPlayer player, Camera3D camera, Node3D? initial, VatsSneakSettings? sneakSettings = null, int? reloadCost = null)
    {
        _reloadCost = reloadCost;
        _player = player;
        _camera = camera;
        _initial = initial;
        _sneakSettings = sneakSettings ?? new VatsSneakSettings();
    }

    public string? InitialTargetId => AimedActorId();

    private string? AimedActorId()
    {
        if (_initial is not { } aimed || !GodotObject.IsInstanceValid(aimed) || !aimed.IsInGroup(ActorsGroup)) return null;
        using var idMeta = aimed.GetMeta(NpcPuppetMeta.RefKeyMeta, "");
        var id = idMeta.AsString();
        return id.Length > 0 ? id : null;
    }

    public Node3D? Target(string id) => _nodes.TryGetValue(id, out var node) && GodotObject.IsInstanceValid(node) ? node : null;

    public VatsShooter? Shooter()
    {
        var playerBase = "";
        if (ActorRegistry.Player?.Node is { } playerNode && GodotObject.IsInstanceValid(playerNode))
        {
            using var baseMeta = playerNode.GetMeta(NpcPuppetMeta.BaseKeyMeta, "");
            playerBase = baseMeta.AsString();
        }
        if (!PlayRecordAccess.HasRecords || !PlayRecordAccess.TryParseFormKey(playerBase, out var key)) return null;
        if (_player.Weapons().Weapon is not { } weapon || weapon.Kind is not (WeaponKind.Ranged or WeaponKind.Melee)) return null;
        var perception = PerceptionOf(key);
        var weapons = _player.Weapons();
        var magazine = weapon.Kind == WeaponKind.Ranged && weapon.CanReload && _reloadCost is { } cost
            ? new VatsMagazine(weapons.Clip, weapon.Capacity, weapons.Reserve, cost)
            : null;
        return new VatsShooter(perception, CrippledArmCount(), (int)_player.ActionPoints(), (int)_player.MaxActionPoints(), _player.CritMeter.Fraction, _player.CritMeter.HasCrit,
            weapon.AnimationType, (float)weapon.MaxRange, weapon.AimConeMaxDegrees, VatsAssumptions.ConservativeWeaponAccuracy, magazine);
    }

    private static int CrippledArmCount()
    {
        var limbs = PlayerLimbs.Current;
        var count = 0;
        if (limbs.IsCrippled(LimbKind.LeftArm)) count++;
        if (limbs.IsCrippled(LimbKind.RightArm)) count++;
        return count;
    }

    private float PerceptionOf(Radicle.Interop.FormKey key)
    {
        if (_perception is not { } basePerception)
        {
            using var scope = new RecordReadScope();
            basePerception = ActorValues.PlayerBase(scope.Records, key, ActorValues.Perception) ?? VatsAssumptions.ConservativePerception;
            _perception = basePerception;
        }
        var buff = PlayerHealth.Current?.Buff(TrackedActorValue.Perception) ?? 0.0;
        return MathF.Max(0f, basePerception + (double.IsFinite(buff) ? (float)buff : 0f));
    }

    public IReadOnlyList<VatsCandidate> Candidates()
    {
        _nodes.Clear();
        _combats.Clear();
        var now = Time.GetTicksMsec();
        if (now - _sightStamp >= SightIntervalMs)
        {
            _sight.Clear();
            _exclude = null;
            _sightStamp = now;
        }
        var rows = new List<VatsCandidate>();
        if (!GodotObject.IsInstanceValid(_camera) || !_camera.IsInsideTree() || !GodotObject.IsInstanceValid(_player.Body) || _camera.GetTree() is not { } tree) return rows;
        var melee = _player.Weapons().Weapon?.Kind == WeaponKind.Melee;
        var origin = melee ? _player.Body.GlobalPosition : _camera.GlobalPosition;
        var range = melee ? 0 : _player.Weapons().Weapon?.MaxRange ?? 0;
        foreach (var raw in tree.GetNodesInGroup(ActorsGroup))
        {
            if (raw is not Node3D node || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree() || ActorCombat.Of(node) is not { } combat) continue;
            string id;
            using (var idMeta = node.GetMeta(NpcPuppetMeta.RefKeyMeta, ""))
                id = idMeta.AsString();
            if (id.Length == 0 || node == ActorRegistry.Player?.Node || _camera.IsPositionBehind(node.GlobalPosition)) continue;
            var distance = origin.DistanceTo(node.GlobalPosition) * WorldScale.Fo4UnitsPerMeter;
            if (range > 0 && distance > range) continue;
            _nodes[id] = node;
            _combats[id] = combat;
            var state = combat.State;
            rows.Add(new VatsCandidate(id, node.Name, state.StateLevel, state.Health ?? 0, !state.IsDead, NpcPuppetMeta.BaseKeyOf(node), (float)distance, []));
        }
        return rows;
    }

    // Invariant: null when the part has To Hit 0, no skeleton bone, no weapon AP cost, is outside the view or is not in line of sight; the line of sight is re-cast at most every SightIntervalMs, the rest is recomputed per call.
    public VatsPartState? PartState(VatsCandidate candidate, VatsBodyPart part)
    {
        if (!GodotObject.IsInstanceValid(_camera) || !_camera.IsInsideTree() || _camera.GetViewport() is not { } viewport) return null;
        if (!_nodes.TryGetValue(candidate.Id, out var node) || !GodotObject.IsInstanceValid(node) || part.Node is null || part.BaseHitChance <= 0) return null;
        if (_player.Weapons().Weapon is not { } weapon) return null;
        var meleeCost = weapon.Kind == WeaponKind.Melee ? _sneakSettings.MeleeApCost(weapon.ActionPointCost) : null;
        if (VatsAssumptions.ApCost(meleeCost ?? weapon.ActionPointCost) is not { } apCost) return null;
        if (BonePosition(SkeletonOf(candidate.Id, node), part.Node) is not { } at || _camera.IsPositionBehind(at)) return null;
        var screen = _camera.UnprojectPosition(at);
        if (!viewport.GetVisibleRect().HasPoint(screen) || !InSight(candidate.Id, part.Node, at, node)) return null;
        var limb = LimbOf(candidate.Id, part);
        return new VatsPartState(1f, apCost, limb.Fraction, limb.Crippled, new VatsPoint(screen.X, screen.Y));
    }

    private ActorBodyPartCondition LimbOf(string id, VatsBodyPart part) =>
        _combats.TryGetValue(id, out var combat) && combat.Identity.Owner is { } owner && VatsShotSink.MapPart(part.PartType) is { } mapped
            ? ScriptRuntimeAccess.CurrentActorLimbs?.Invoke()?.Condition(owner, mapped) ?? ActorBodyPartCondition.Intact
            : ActorBodyPartCondition.Intact;

    public VatsPoint? ViewSize =>
        GodotObject.IsInstanceValid(_camera) && _camera.IsInsideTree() && _camera.GetViewport() is { } viewport
        && viewport.GetVisibleRect().Size is { X: > 0, Y: > 0 } size
            ? new VatsPoint(size.X, size.Y)
            : null;

    public bool StillValid() => GodotObject.IsInstanceValid(_player.Body) && _player.Body.IsInsideTree() && GodotObject.IsInstanceValid(_camera) && _camera.IsInsideTree();

    private bool InSight(string id, string bone, Vector3 at, Node3D actor)
    {
        if (_sight.TryGetValue((id, bone), out var seen)) return seen;
        if (!GodotObject.IsInstanceValid(_player.Body) || !GodotObject.IsInstanceValid(_camera) || !_camera.IsInsideTree()) return false;
        return _sight[(id, bone)] = ActorDetection.CanSee(_player.Body, _camera.GlobalPosition, at, actor, _exclude ??= ActorDetection.Colliders(_player.Body));
    }

    private Skeleton3D? SkeletonOf(string id, Node3D actor)
    {
        if (_skeletons.TryGetValue(id, out var cached) && (cached is null || GodotObject.IsInstanceValid(cached))) return cached;
        Skeleton3D? found = null;
        foreach (var child in actor.FindChildren("*", nameof(Skeleton3D), true, false))
        {
            if (child is Skeleton3D skeleton && GodotObject.IsInstanceValid(skeleton))
            {
                found = skeleton;
                break;
            }
        }
        return _skeletons[id] = found;
    }

    private static Vector3? BonePosition(Skeleton3D? skeleton, string bone)
    {
        if (skeleton is null || !GodotObject.IsInstanceValid(skeleton) || !skeleton.IsInsideTree()) return null;
        var index = skeleton.FindBone(bone);
        return index < 0 ? null : skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(index).Origin;
    }
}
