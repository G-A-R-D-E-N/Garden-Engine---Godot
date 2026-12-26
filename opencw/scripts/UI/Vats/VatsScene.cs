using Godot;
using OpenCommonwealth.Core;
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
    private readonly Dictionary<(string Id, string Bone), float> _visibility = new();
    private Godot.Collections.Array<Rid>? _exclude;
    private ulong _sightStamp;

    public VatsScene(VatsPlayer player, Camera3D camera, Node3D? initial, VatsSneakSettings? sneakSettings = null, int? reloadCost = null)
    {
        _reloadCost = reloadCost;
        _player = player;
        _camera = camera;
        _initial = initial;
        _sneakSettings = sneakSettings ?? new VatsSneakSettings();
        PreserveRealTimeClock();
    }

    public bool IsRealTimeMode => NetSessionController.Active?.ActiveVatsMode == VatsMode.RealTime;

    private void PreserveRealTimeClock()
    {
        if (IsRealTimeMode && Math.Abs(Engine.TimeScale - 1.0) > 1e-6)
            Engine.TimeScale = 1.0;
    }

    public VatsWeaponAccuracySettings AccuracySettings { get; init; } = new();

    public VatsBurstSettings BurstSettings { get; init; } = new();

    public string? InitialTargetId => AimedActorId();

    public bool HasAwareness { get; init; }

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
        if ((ActorRegistry.LocalPlayer ?? ActorRegistry.Player)?.Node is { } playerNode && GodotObject.IsInstanceValid(playerNode))
        {
            using var baseMeta = playerNode.GetMeta(NpcPuppetMeta.BaseKeyMeta, "");
            playerBase = baseMeta.AsString();
        }
        if (!PlayRecordAccess.HasRecords || !PlayRecordAccess.TryParseFormKey(playerBase, out var key)) return null;
        if (_player.Weapons().Weapon is not { } weapon || weapon.Kind is not (WeaponKind.Ranged or WeaponKind.Melee)) return null;
        var perception = PerceptionOf(key);
        var weapons = _player.Weapons();
        var magazine = weapon.Kind == WeaponKind.Ranged && weapon.CanReload && _reloadCost is { } cost
            ? new VatsMagazine(weapons.Clip, weapon.Capacity, weapons.Reserve, PlayerHealth.GodMode ? 0 : ReloadApCost(weapons, cost), BurstSettings.Rounds(weapon))
            : null;
        var accuracy = WeaponAccuracyOf(weapons, weapon);
        return new VatsShooter(perception, CrippledArmCount(), (int)_player.ActionPoints(), (int)_player.MaxActionPoints(), _player.CritMeter.Fraction, _player.CritMeter.HasCrit,
            weapon.AnimationType, (float)weapon.MaxRange, weapon.AimConeMinDegrees, accuracy, magazine);
    }

    internal static int ReloadApCost(WeaponController weapons, int baseCost)
    {
        var adjusted = VatsActionPoints.Adjust(
            ActionPointsAction.Reload,
            baseCost,
            inVats: true,
            godMode: PlayerHealth.GodMode,
            reloadPerk: weapons.Perks is { } perks ? factor => perks.VatsReloadActionPoints("Player", factor) : null);
        return Math.Max(0, (int)Math.Round(adjusted, MidpointRounding.AwayFromZero));
    }

    private float WeaponAccuracyOf(WeaponController weapons, WeaponInfo weapon)
    {
        var hasAim = weapon.AimConeMinDegrees is not null || weapon.AimConeMaxDegrees is not null || weapon.Recoil is not null;
        var interval = weapon.Scaled(weapon.FireSeconds);
        var shotsPerSecond = double.IsFinite(interval) && interval > 0.0 ? (float)(1.0 / interval) : 0f;
        var conePerk = weapons.Perks?.ApplyOr(VatsPerkEntryPoints.ModWeaponAttackCone, "Player", 1.0) ?? 1.0;
        return VatsWeaponAccuracy.Compute(AccuracySettings, new VatsWeaponAccuracyInput
        {
            HasAimModel = hasAim,
            MinConeDegrees = weapon.AimConeMinDegrees ?? 0f,
            MaxConeDegrees = weapon.AimConeMaxDegrees ?? 0f,
            IronSightsMultiplier = weapon.AimConeIronSightsMultiplier ?? 1f,
            RecoilMinPerShot = (float)(weapon.Recoil?.MinPerShot ?? 0.0),
            RecoilMaxPerShot = (float)(weapon.Recoil?.MaxPerShot ?? 0.0),
            RunawayRecoilShots = weapon.Recoil?.RunawayShots ?? 0,
            ShotsPerSecond = shotsPerSecond,
            ZoomFovMultiplier = weapon.ZoomFovMultiplier ?? 1f,
            AccuracyBonus = weapon.AccuracyBonus,
            ConePerkModifier = double.IsFinite(conePerk) ? (float)conePerk : 1f,
            IsMelee = weapon.Kind == WeaponKind.Melee,
        });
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
        PreserveRealTimeClock();
        _nodes.Clear();
        _combats.Clear();
        var now = Time.GetTicksMsec();
        if (now - _sightStamp >= SightIntervalMs)
        {
            _visibility.Clear();
            _exclude = null;
            _sightStamp = now;
        }
        var rows = new List<VatsCandidate>();
        if (!GodotObject.IsInstanceValid(_camera) || !_camera.IsInsideTree() || !GodotObject.IsInstanceValid(_player.Body) || _camera.GetTree() is not { } tree) return rows;
        var melee = _player.Weapons().Weapon?.Kind == WeaponKind.Melee;
        var origin = melee ? _player.Body.GlobalPosition : _camera.GlobalPosition;
        var range = melee ? 0 : _player.Weapons().Weapon?.MaxRange ?? 0;
        var localPlayerNode = (ActorRegistry.LocalPlayer ?? ActorRegistry.Player)?.Node;
        var pvpEnabled = NetSessionController.Active?.ActivePvpMode is { } pvpMode && pvpMode != PvpMode.Off;
        foreach (var raw in tree.GetNodesInGroup(ActorsGroup))
        {
            if (raw is not Node3D node || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree() || ActorCombat.Of(node) is not { } combat) continue;
            string id;
            using (var idMeta = node.GetMeta(NpcPuppetMeta.RefKeyMeta, ""))
                id = idMeta.AsString();
            if (id.Length == 0 || node == localPlayerNode || node == _player.Body || _camera.IsPositionBehind(node.GlobalPosition)) continue;
            if (ActorRegistry.IsAnyPlayer(id) && !pvpEnabled) continue;
            var distance = origin.DistanceTo(node.GlobalPosition) * WorldScale.Fo4UnitsPerMeter;
            if (range > 0 && distance > range) continue;
            _nodes[id] = node;
            _combats[id] = combat;
            var state = combat.State;
            rows.Add(new VatsCandidate(id, node.Name, state.StateLevel, state.Health ?? 0, !state.IsDead, NpcPuppetMeta.BaseKeyOf(node), (float)distance, ResistancesOf(combat))
            {
                MeleeTargetState = MeleeTargetStateOf(node),
            });
        }
        return rows;
    }

    private IReadOnlyList<VatsResistance> ResistancesOf(ActorCombat combat)
    {
        if (!HasAwareness)
            return [];
        var profile = ActorResistance.ProfileFor(combat.State, combat.Identity.NpcKey, ActorCombat.ResistanceReader ?? (_ => null));
        return VatsAwareness.ResistancesOf(profile);
    }

    private static VatsMeleeTargetState MeleeTargetStateOf(Node3D node)
    {
        var inFurniture = node.GetNodeOrNull<FurniturePlayback>(FurniturePlayback.NodeName) is { State: not FurnitureState.None };
        var interacting = inFurniture || NpcSnapshots.SleepProbe(node);
        var swimming = GameWater.ActorFor(node) is { Swimming: true };
        return new VatsMeleeTargetState(IsSwimming: swimming, HasInteraction: interacting, InteractionFlagSet: interacting, SitSleepState: interacting ? 1 : 0);
    }

    // Invariant: null when the part has To Hit 0, no skeleton bone, no weapon AP cost, is outside the view or has zero visibility; line-of-sight visibility fraction is re-cast at most every SightIntervalMs, the rest is recomputed per call.
    public VatsPartState? PartState(VatsCandidate candidate, VatsBodyPart part)
    {
        if (!GodotObject.IsInstanceValid(_camera) || !_camera.IsInsideTree() || _camera.GetViewport() is not { } viewport) return null;
        if (!_nodes.TryGetValue(candidate.Id, out var node) || !GodotObject.IsInstanceValid(node) || part.Node is null || part.BaseHitChance <= 0) return null;
        if (_player.Weapons().Weapon is not { } weapon) return null;
        if (!PlayerHealth.GodMode && (!double.IsFinite(weapon.ActionPointCost) || weapon.ActionPointCost <= 0)) return null;
        var meleeMult = weapon.Kind == WeaponKind.Melee && _sneakSettings.MeleeApMultiplierRead ? _sneakSettings.MeleeApMultiplier : 1.0;
        var adjustedCost = VatsActionPoints.Adjust(
            VatsActionPoints.ActionForWeapon(weapon.AnimationType),
            weapon.ActionPointCost,
            inVats: true,
            godMode: PlayerHealth.GodMode,
            vatsMeleeMult: meleeMult);
        if (!PlayerHealth.GodMode && _player.Weapons().Perks is { } vatsPerks)
            adjustedCost = vatsPerks.VatsAttackActionPoints("Player", adjustedCost, candidate.Id);
        int? resolvedAp = !PlayerHealth.GodMode && double.IsFinite(adjustedCost) && adjustedCost == 0
            ? 0
            : VatsAssumptions.ApCost(adjustedCost, PlayerHealth.GodMode);
        if (resolvedAp is not { } apCost) return null;
        if (BonePosition(SkeletonOf(candidate.Id, node), part.Node) is not { } at || _camera.IsPositionBehind(at)) return null;
        var screen = _camera.UnprojectPosition(at);
        if (!viewport.GetVisibleRect().HasPoint(screen)) return null;
        var visibility = VisibilityOf(candidate.Id, part, at, node);
        if (!(visibility > 0f)) return null;
        var limb = LimbOf(candidate.Id, part);
        return new VatsPartState(visibility, apCost, limb.Fraction, limb.Crippled, new VatsPoint(screen.X, screen.Y));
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

    public bool StillValid()
    {
        PreserveRealTimeClock();
        return GodotObject.IsInstanceValid(_player.Body) && _player.Body.IsInsideTree() && GodotObject.IsInstanceValid(_camera) && _camera.IsInsideTree();
    }

    private float VisibilityOf(string id, VatsBodyPart part, Vector3 at, Node3D actor)
    {
        var bone = part.Node!;
        if (_visibility.TryGetValue((id, bone), out var cached)) return cached;
        if (!GodotObject.IsInstanceValid(_player.Body) || !GodotObject.IsInstanceValid(_camera) || !_camera.IsInsideTree()) return 0f;
        var exclude = _exclude ??= ActorDetection.Colliders(_player.Body);
        var eye = _camera.GlobalPosition;
        var basis = _camera.GlobalTransform.Basis;
        var right = basis.X;
        var up = basis.Y;
        var radius = BoneSpanRadius(SkeletonOf(id, actor), bone, at);
        var visibility = VatsPartVisibility.Fraction(
            (dx, dy) => ActorDetection.CanSee(_player.Body, eye, at + right * dx + up * dy, actor, exclude),
            radius);
        if (visibility <= 0f && _player.Weapons().Perks?.VatsPenetration("Player", 0.0, id) > 0.0)
            visibility = 1.0f;
        return _visibility[(id, bone)] = visibility;
    }

    // Derives sampling radius from actual skeleton bone hierarchy (half the distance to child/parent bone),
    // falling back to 0 (single center ray) when the bone has no measurable span.
    private static float BoneSpanRadius(Skeleton3D? skeleton, string bone, Vector3 at)
    {
        if (skeleton is null || !GodotObject.IsInstanceValid(skeleton) || !skeleton.IsInsideTree()) return 0f;
        var index = skeleton.FindBone(bone);
        if (index < 0) return 0f;
        var transform = skeleton.GlobalTransform;
        var children = skeleton.GetBoneChildren(index);
        double span = 0.0;
        for (int i = 0; i < children.Length; i++)
        {
            var d = at.DistanceTo(transform * skeleton.GetBoneGlobalPose(children[i]).Origin);
            if (double.IsFinite(d) && d > span) span = d;
        }
        if (!(span > 0.0))
        {
            var parent = skeleton.GetBoneParent(index);
            if (parent >= 0)
            {
                var d = at.DistanceTo(transform * skeleton.GetBoneGlobalPose(parent).Origin);
                if (double.IsFinite(d) && d > 0.0) span = d;
            }
        }
        return (float)(span * 0.5);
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
