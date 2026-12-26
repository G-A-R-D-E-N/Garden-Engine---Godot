using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Records;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public sealed class PackageRoamPicker
{
    private const int MaxRoamSamples = 4;

    private readonly Random _rng;

    internal PackageRoamPicker(Random rng)
    {
        _rng = rng;
    }

    internal bool TryPickRoamPoint(Node3D puppet, Vector3 home, float radius, float heightLimit, out Vector3 snapped)
    {
        snapped = Vector3.Zero;
        if (!IsRoamable(puppet, out var navMap)) return false;
        for (int attempt = 0; attempt < MaxRoamSamples; attempt++)
        {
            float angle = (float)(_rng.NextDouble() * Math.Tau);
            float distance = radius * MathF.Sqrt((float)_rng.NextDouble());
            var point = home + new Vector3(MathF.Cos(angle), 0f, MathF.Sin(angle)) * distance;
            snapped = NavigationServer3D.MapGetClosestPoint(navMap, point);
            if (IsRoamPointValid(home, snapped, radius, heightLimit)) return true;
        }
        return false;
    }

    private static bool IsRoamable(Node3D puppet, out Rid navMap)
    {
        navMap = default;
        if (!GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree()) return false;
        if (puppet.GetWorld3D() is not { } world || !NavMapState.IsMapReady(world.NavigationMap)) return false;
        navMap = world.NavigationMap;
        return true;
    }

    public static bool IsRoamPointValid(Vector3 home, Vector3 snapped, float radius, float heightLimit)
    {
        float maxVerticalGap = heightLimit > 0f ? heightLimit : CombatSteeringCandidates.DefaultMaxSnapVerticalGapMeters;
        if (!CombatSteeringCandidates.IsSnapOnFloor((float)home.Y, (float)snapped.Y, maxVerticalGap)) return false;
        return snapped.DistanceTo(home) <= radius + NavService.ReachTolerance;
    }
}

internal sealed class PackageWalkerLink
{
    private NavWalker? _walker;
    private Action? _onArrived;
    private Action? _onFailed;

    internal bool HasWalker => _walker != null && GodotObject.IsInstanceValid(_walker);

    internal bool IsMoving => HasWalker && _walker!.Moving;

    internal bool Link(NavWalker walker, Action onArrived, Action onFailed)
    {
        _onArrived = onArrived;
        _onFailed = onFailed;
        if (_walker == walker) return true;
        Detach();
        _walker = walker;
        walker.Arrived += HandleArrived;
        walker.Failed += HandleFailed;
        return true;
    }

    internal void Unbind()
    {
        _onArrived = null;
        _onFailed = null;
    }

    internal void Stop()
    {
        Detach();
        _walker?.Stop();
        _walker = null;
        _onArrived = null;
        _onFailed = null;
    }

    internal void Pause()
    {
        if (HasWalker) _walker!.Stop();
    }

    internal float MovingSpeed => HasWalker ? _walker!.Speed : 0f;

    private void Detach()
    {
        if (!HasWalker) return;
        _walker!.Arrived -= HandleArrived;
        _walker.Failed -= HandleFailed;
    }

    private void HandleArrived() => _onArrived?.Invoke();

    private void HandleFailed() => _onFailed?.Invoke();
}

internal sealed class PackageMovement
{
    private static NodePath? _locomotionPath;
    private readonly PackageRoamPicker _roamPicker;
    private readonly PackageWalkerLink _link = new();
    private Node3D? _cachedPuppet;
    private NpcLocomotion? _cachedLocomotion;

    internal PackageMovement(Random rng)
    {
        _roamPicker = new PackageRoamPicker(rng);
    }

    internal bool HasWalker => _link.HasWalker;

    internal bool IsMoving => _link.IsMoving;

    internal bool WalkTo(Node3D puppet, Vector3 target, NavProfile? profile, Action onArrived, Action onFailed, bool run = false)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return false;
        var locomotion = puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName);
        var rawSpeed = (run ? locomotion?.RunSpeed : locomotion?.WalkSpeed) ?? NavWalker.DefaultSpeed;
        var speed = NpcMovementSpeeds.Scale(puppet, rawSpeed);
        _link.Unbind(); // a failed plan emits Failed inside WalkTo
        var walker = NavService.WalkTo(puppet, target, speed, profile);
        if (walker == null) return false;
        return _link.Link(walker, onArrived, onFailed);
    }

    internal static float? RoamRadiusMeters(ActivePackage package)
    {
        if (package.Kind == PackageProcedureKind.Patrol)
            return package.Patrol?.PointRadiusMeters is { } point && point > 0f ? point : null;
        if (package.Sandbox is { AllowWandering: false }) return null;
        return IsRoamKind(package.Kind) && package.RadiusMeters > 0f ? package.RadiusMeters : null;
    }

    private static bool IsRoamKind(PackageProcedureKind kind) =>
        kind is PackageProcedureKind.Sandbox or PackageProcedureKind.Wander;

    internal bool TryRoam(Node3D puppet, Vector3 home, ActivePackage package, NavProfile? profile, Action onArrived, Action onFailed)
    {
        if (RoamRadiusMeters(package) is not { } radius) return false;
        float heightLimit = package.Sandbox?.HeightDifferenceMeters ?? 0f;
        if (!_roamPicker.TryPickRoamPoint(puppet, home, radius, heightLimit, out var snapped)) return false;
        return WalkTo(puppet, snapped, profile, onArrived, onFailed);
    }

    private NpcLocomotion? LocomotionOf(Node3D puppet)
    {
        if (ReferenceEquals(_cachedPuppet, puppet) && _cachedLocomotion is { } cached
            && GodotObject.IsInstanceValid(cached) && ReferenceEquals(cached.GetParent(), puppet))
            return cached;
        _cachedPuppet = puppet;
        return _cachedLocomotion = puppet.GetNodeOrNull<NpcLocomotion>(_locomotionPath ??= new(NpcLocomotion.NodeName));
    }

    internal void FeedLocomotion(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return;
        if (LocomotionOf(puppet) is not { } locomotion) return;
        locomotion.SetVelocity(_link.IsMoving ? new Vector3(_link.MovingSpeed, 0f, 0f) : Vector3.Zero);
    }

    internal void PauseAndRelease(Node3D puppet)
    {
        _link.Pause();
        ReleaseLocomotion(puppet);
    }

    internal void Stop(Node3D? puppet)
    {
        _link.Stop();
        if (puppet != null && GodotObject.IsInstanceValid(puppet)
            && LocomotionOf(puppet) is { } locomotion)
        {
            locomotion.SetVelocity(Vector3.Zero);
            locomotion.Release();
        }
    }

    private void ReleaseLocomotion(Node3D puppet)
    {
        if (GodotObject.IsInstanceValid(puppet))
            LocomotionOf(puppet)?.Release();
    }
}

public static class NpcMovementSpeeds
{
    private const string SpeedMultValue = "SpeedMult";

    private static readonly OpenCommonwealth.Services.Ui.Records.MovementReadSession<MovementEncumbranceSettings?> EncumbranceSession =
        new(null, ReadEncumbranceOnce, line => GD.Print($"[Movement] {line}"));

    public static MovementEncumbranceSettings? EncumbranceSettings =>
        EncumbranceSession.Current(PlayRecordAccess.HasRecords, PlayRecordAccess.RecordSessionId, PlayRecordAccess.IsRecordLockHeld);

    public static float Scale(Node3D puppet, float baseSpeed, bool weaponDrawn = false, float? equippedWeight = null)
    {
        if (!float.IsFinite(baseSpeed) || baseSpeed <= 0f || !GodotObject.IsInstanceValid(puppet))
            return baseSpeed;
        float? speedMult = null;
        bool leftCrippled = false;
        bool rightCrippled = false;
        var runtime = ScriptRuntimeAccess.Of(puppet);
        var actors = runtime?.Session?.Services?.ActorState;
        var refKey = ActorCombat.Of(puppet)?.Identity.RefKey ?? (puppet.HasMeta("fo4_form_key") ? puppet.GetMeta("fo4_form_key").AsString() : "");
        if (actors is not null && refKey.Length > 0)
            speedMult = ReadActorValue(actors, refKey, SpeedMultValue);
        if (ActorRegistry.TryOwner(puppet, out var owner) && ScriptRuntimeAccess.CurrentActorLimbs?.Invoke() is { } limbs)
        {
            leftCrippled = limbs.Condition(owner, OpenCommonwealth.Services.Papyrus.Actors.ActorBodyPart.LeftLeg).Crippled;
            rightCrippled = limbs.Condition(owner, OpenCommonwealth.Services.Papyrus.Actors.ActorBodyPart.RightLeg).Crippled;
        }
        var weight = equippedWeight ?? (refKey.Length > 0 ? ReadEquippedWeight(runtime as PapyrusRuntime, refKey, weaponDrawn) : 0f);
        var legMult = MovementSpeedModifiers.CrippledLegMultiplier(
            leftCrippled,
            rightCrippled,
            (float)PlayerLimbs.Current.OneLegCrippledSpeedMult,
            (float)PlayerLimbs.Current.BothLegsCrippledSpeedMult);
        return baseSpeed * MovementSpeedModifiers.TotalMultiplier(weight, weaponDrawn, speedMult, legMult, EncumbranceSettings);
    }

    private static float ReadEquippedWeight(PapyrusRuntime? runtime, string refKey, bool weaponDrawn)
    {
        if (runtime is null) return 0f;
        var items = OpenCommonwealth.UI.UiRecordSources.Current()?.Items;
        if (items is null) return 0f;
        var worn = runtime.Equipment.WornBy(refKey);
        if (worn.Count == 0) return 0f;
        var mods = PlayerWeaponRecords.ModRecords();
        double total = 0.0;
        for (int i = 0; i < worn.Count; i++)
        {
            var id = worn[i];
            var record = items.Find(id);
            if (record?.CarryWeight is not { } baseWeight || !double.IsFinite(baseWeight) || baseWeight < 0.0) continue;
            if (!weaponDrawn && string.Equals(record.Signature, "WEAP", StringComparison.OrdinalIgnoreCase)) continue;
            var itemMods = WeaponHitEffectsHost.ModsOf(refKey, id);
            var formType = OpenCommonwealth.Services.Ui.PipBoy.PlayerInventoryItems.FormTypeOf(record.Signature);
            var itemWeight = itemMods.Count == 0
                ? baseWeight
                : ObjectModMath.FoldItem(
                    baseWeight,
                    0,
                    ObjectModMath.RowsFor(itemMods, mods, formType),
                    formType).Weight;
            if (double.IsFinite(itemWeight) && itemWeight > 0.0)
                total += itemWeight;
        }
        return double.IsFinite(total) && total > 0.0 ? (float)total : 0f;
    }

    private static float? ReadActorValue(OpenCommonwealth.Core.IActorStateService actors, string refKey, string editorId)
    {
        if (actors.TryGetActorValue(refKey, editorId, out var direct) && double.IsFinite(direct.CurrentValue))
            return (float)direct.CurrentValue;
        var key = actors.ActorValueFormKey(editorId);
        if (key is not null && actors.TryGetActorValue(refKey, key, out var mapped) && double.IsFinite(mapped.CurrentValue))
            return (float)mapped.CurrentValue;
        return null;
    }

    internal static MovementEncumbranceSettings? ReadEncumbranceOnce()
    {
        using var scope = new RecordReadScope();
        var reader = new RadicleRecordReader(scope.Records);
        return MovementEncumbranceSettings.Read(name =>
            OpenCommonwealth.Services.Ui.Records.GmstSettings.FloatValue(reader, name) is { } value && float.IsFinite((float)value) ? (float)value : null);
    }
}
