using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Vats;
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.UI;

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
    private float? _perception;
    private readonly Dictionary<string, Node3D> _nodes = new();
    private readonly Dictionary<string, ActorCombat> _combats = new();
    private readonly Dictionary<string, Skeleton3D?> _skeletons = new();
    private readonly Dictionary<(string Id, string Bone), bool> _sight = new();
    private Godot.Collections.Array<Rid>? _exclude;
    private ulong _sightStamp;

    public VatsScene(VatsPlayer player, Camera3D camera, Node3D? initial)
    {
        _player = player;
        _camera = camera;
        _initial = initial;
    }

    public string? InitialTargetId => AimedActorId();

    private string? AimedActorId() =>
        _initial is { } aimed && GodotObject.IsInstanceValid(aimed) && aimed.IsInGroup(ActorsGroup)
        && aimed.GetMeta(NpcPuppetSpawner.RefKeyMeta, "").AsString() is { Length: > 0 } id ? id : null;

    public Node3D? Target(string id) => _nodes.TryGetValue(id, out var node) && GodotObject.IsInstanceValid(node) ? node : null;

    // Invariant: a shooter exists only with a held ranged weapon; Perception falls back to VatsAssumptions, WeaponAccuracy is the conservative default and the cone stays null (no cone bonus).
    public VatsShooter? Shooter()
    {
        var playerBase = ActorRegistry.Player?.Node.GetMeta(NpcPuppetSpawner.BaseKeyMeta, "").AsString() ?? "";
        if (!PlayHost.HasRecords || !PlayHost.TryParseFormKey(playerBase, out var key)) return null;
        if (_player.Weapons().Weapon is not { } weapon || weapon.Kind != WeaponKind.Ranged) return null;
        var perception = PerceptionOf(key);
        return new VatsShooter(perception, 0, (int)_player.ActionPoints(), (int)_player.MaxActionPoints(), _player.CritMeter.Fraction, _player.CritMeter.HasCrit,
            weapon.AnimationType, (float)weapon.MaxRange, null, VatsAssumptions.ConservativeWeaponAccuracy);
    }

    private float PerceptionOf(Radicle.Interop.FormKey key)
    {
        if (_perception is { } cached) return cached;
        using var scope = PlayHost.ReadRecords();
        return (_perception = ActorValues.PlayerBase(scope.Records, key, ActorValues.Perception) ?? VatsAssumptions.ConservativePerception).Value;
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
        var origin = _camera.GlobalPosition;
        var range = _player.Weapons().Weapon?.MaxRange ?? 0;
        foreach (var node in _camera.GetTree().GetNodesInGroup(ActorsGroup).OfType<Node3D>())
        {
            if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree() || ActorCombat.Of(node) is not { } combat) continue;
            var id = node.GetMeta(NpcPuppetSpawner.RefKeyMeta, "").AsString();
            if (id.Length == 0 || node == ActorRegistry.Player?.Node || _camera.IsPositionBehind(node.GlobalPosition)) continue;
            var distance = origin.DistanceTo(node.GlobalPosition) * WorldScale.Fo4UnitsPerMeter;
            if (range > 0 && distance > range) continue;
            _nodes[id] = node;
            _combats[id] = combat;
            var state = combat.State;
            rows.Add(new VatsCandidate(id, node.Name, state.Level, state.Health ?? 0, !state.IsDead, NpcSnapshots.BaseKeyOf(node), (float)distance, []));
        }
        return rows;
    }

    // Invariant: null when the part has To Hit 0, no skeleton bone, no weapon AP cost, is outside the view or is not in line of sight; the line of sight is re-cast at most every SightIntervalMs, the rest is recomputed per call.
    public VatsPartState? PartState(VatsCandidate candidate, VatsBodyPart part)
    {
        if (!_nodes.TryGetValue(candidate.Id, out var node) || !GodotObject.IsInstanceValid(node) || part.Node is null || part.BaseHitChance <= 0) return null;
        if (_player.Weapons().Weapon is not { } weapon || VatsAssumptions.ApCost(weapon.ActionPointCost) is not { } apCost) return null;
        if (BonePosition(SkeletonOf(candidate.Id, node), part.Node) is not { } at || _camera.IsPositionBehind(at)) return null;
        var screen = _camera.UnprojectPosition(at);
        if (!_camera.GetViewport().GetVisibleRect().HasPoint(screen) || !InSight(candidate.Id, part.Node, at, node)) return null;
        var health = _combats.TryGetValue(candidate.Id, out var combat) ? combat.State.Health ?? 0 : 0;
        return new VatsPartState(1f, apCost, health, false, new VatsPoint(screen.X, screen.Y));
    }

    public VatsPoint? ViewSize => _camera.GetViewport().GetVisibleRect().Size is { X: > 0, Y: > 0 } size ? new VatsPoint(size.X, size.Y) : null;

    public bool StillValid() => GodotObject.IsInstanceValid(_player.Body) && _player.Body.IsInsideTree();

    private bool InSight(string id, string bone, Vector3 at, Node3D actor)
    {
        if (_sight.TryGetValue((id, bone), out var seen)) return seen;
        return _sight[(id, bone)] = ActorDetection.CanSee(_player.Body, _camera.GlobalPosition, at, actor, _exclude ??= ActorDetection.Colliders(_player.Body));
    }

    private Skeleton3D? SkeletonOf(string id, Node3D actor)
    {
        if (_skeletons.TryGetValue(id, out var cached) && (cached is null || GodotObject.IsInstanceValid(cached))) return cached;
        return _skeletons[id] = actor.FindChildren("*", nameof(Skeleton3D), true, false).OfType<Skeleton3D>().FirstOrDefault();
    }

    private static Vector3? BonePosition(Skeleton3D? skeleton, string bone)
    {
        var index = skeleton?.FindBone(bone) ?? -1;
        return index < 0 ? null : skeleton!.GlobalTransform * skeleton.GetBoneGlobalPose(index).Origin;
    }
}

public static class VatsLauncher
{
    public static bool Start(VatsPlayer player, Camera3D camera, Node3D? initial, Action<VatsOutcome> finished, Func<double>? roll = null, Action<Node3D>? focused = null)
    {
        var ui = GameUI.Current;
        var sources = UiRecordSources.Current();
        if (ui is null || sources is null || !PlayHost.HasRecords) return false;
        VatsMenuModel model;
        IBodyPartSource bodyParts;
        VatsScene scene;
        Node3D? focusedTarget;
        try
        {
            bodyParts = PlayHost.CreateBodyPartSource();
            VatsChanceSettings settings;
            using (PlayHost.ReadRecords())
                settings = VatsChanceSettings.Read(sources.Records);
            scene = new VatsScene(player, camera, initial);
            var host = new VatsHost(scene, bodyParts, settings);
            model = new VatsMenuModel(host);
            if (VatsTargetPicker.Resolve(model, scene.Target) is not { } target) return false;
            focusedTarget = target;
        }
        catch (Exception e) when (e is Radicle.Interop.RadicleException or InvalidOperationException)
        {
            GD.PrintErr($"[VATS] not opened: {e.Message}");
            return false;
        }
        var sink = new VatsShotSink(player, bodyParts);
        model.CriticalRequested += sink.ArmCritical;
        var run = new VatsPlaybackRun(model, sink, roll ?? (() => Random.Shared.NextDouble()));
        var menu = new VatsMenu(model) { PlaybackTick = run.Tick };
        menu.Finished += finished;
        focused?.Invoke(focusedTarget);
        if (focused is not null)
            VatsTargetPicker.Follow(model, scene.Target, focused);
        if (!ui.OpenMenu(menu))
            return false;
        VatsHudFeed.Attach(model, ui.Hud.State.Instruments);
        return true;
    }
}

public sealed class VatsShotSink(VatsPlayer player, IBodyPartSource? bodyParts = null) : IVatsShotSink
{
    private bool _critArmed;

    public bool CriticalArmed => _critArmed && player.CritMeter.HasCrit;

    public void ArmCritical() => _critArmed = true;

    public bool CanTarget(string targetId) => CombatOf(targetId) is { } combat && !combat.State.IsDead;

    public bool TryConsumeRound() => player.Weapons().TryConsumeRound();

    public void SpendActionPoints(int cost) => player.SpendActionPoints(cost);

    public void ApplyDamage(string targetId, string partId)
    {
        if (CombatOf(targetId) is not { } combat || player.Weapons().Weapon is not { } weapon) return;
        var part = PartOf(targetId, partId);
        var critBeforeShot = player.CritMeter.Capture();
        var critical = _critArmed && player.CritMeter.TrySpendCrit();
        _critArmed = false;
        var breakdown = VatsDamageCalculator.Compute(weapon.BaseDamage + weapon.AmmoDamage, part, new VatsShotModifiers(IsCritical: critical));
        var damage = (float)breakdown.FinalDamage;
        var landed = false;
        for (var i = 0; i < weapon.Pellets; i++) landed |= combat.Damage(damage, ActorRegistry.Player, player.Weapons().WeaponKey);
        if (landed) player.CritMeter.RecordHit(breakdown.PartDamage);
        else if (critical) player.CritMeter.Restore(critBeforeShot);
    }

    private VatsBodyPart? PartOf(string targetId, string partId)
    {
        if (bodyParts is null || ActorRegistry.Find(targetId) is not { } actor || !GodotObject.IsInstanceValid(actor.Node)) return null;
        try { return VatsBodyParts.PartById(VatsBodyParts.Targetable(bodyParts, NpcSnapshots.BaseKeyOf(actor.Node)), partId); }
        catch (Exception e)
        {
            GD.PrintErr($"[VATS] body part {partId} unread for {targetId}, the shot lands without its part multiplier: {e.Message}");
            return null;
        }
    }

    private static ActorCombat? CombatOf(string targetId) =>
        ActorRegistry.Find(targetId) is { } actor && GodotObject.IsInstanceValid(actor.Node) ? ActorCombat.Of(actor.Node) : null;
}
