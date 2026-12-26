using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Furniture;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.Lists;

namespace OpenCommonwealth;

public enum PackageSeatOutcome
{
    NoFurniture,
    NoSeat,
    Seated,
}

internal sealed class PackageSeating
{
    private static readonly ConditionalWeakTable<Node3D, Node3D> LastSandboxObject = new();
    private FurniturePlayback? _furniture;
    private Transform3D? _beforeSeat;
    private Node3D? _seatFurniture;
    private FurnitureSlot? _seatMarker;
    private Vector3 _seatWorldOrigin;
    private double _seatWorldYaw;
    private bool _seatPending;
    private bool _roamAfterExit;
    private int _seatGeneration;
    private PhysicsBody3D? _suppressedActor;
    private readonly List<PhysicsBody3D> _suppressedFurnitureBodies = [];
    private readonly OpenCommonwealth.Core.SeatHold<Node3D> _held = new();

    internal Action<Node3D>? Sat { get => _held.Sat; set => _held.Sat = value; }

    internal Action<Node3D>? Left { get => _held.Left; set => _held.Left = value; }

    internal bool ExitPending => _seatPending;

    internal FurnitureState CurrentFurnitureState =>
        _furniture is not null && GodotObject.IsInstanceValid(_furniture) ? _furniture.State : FurnitureState.None;

    internal bool IsTransitional => PackageEvalGuard.IsTransitionalFurnitureState(CurrentFurnitureState, _seatPending);

    internal int SeatSlot { get; private set; } = -1;

    internal NpcLocoState SeatPose { get; private set; }

    internal bool InBed => SeatPose == NpcLocoState.Sleep;

    internal static NpcLocoState SnapPose(FurnitureUse use)
    {
        if (use == FurnitureUse.Sit) return NpcLocoState.Sit;
        if (use == FurnitureUse.Lay) return NpcLocoState.Sleep;
        if (use == FurnitureUse.Workbench || use == FurnitureUse.Lean) return NpcLocoState.Use;
        return NpcLocoState.Idle;
    }

    internal bool TryRequestExit(bool quick = false)
    {
        _roamAfterExit = false;
        if (_furniture is not null && GodotObject.IsInstanceValid(_furniture) && _furniture.State != FurnitureState.None)
        {
            _furniture.RequestExit(quick);
            _seatPending = true;
            return true;
        }
        _seatPending = false;
        return false;
    }

    internal bool TryRequestQuickExit() => TryRequestExit(quick: true);

    internal bool TryRequestSandboxExit()
    {
        if (!TryRequestExit()) return false;
        _roamAfterExit = true;
        return true;
    }

    internal bool TakeRoamAfterExit()
    {
        bool roam = _roamAfterExit;
        _roamAfterExit = false;
        return roam;
    }

    internal bool FinishPendingExit()
    {
        if (!_seatPending || (_furniture is not null && GodotObject.IsInstanceValid(_furniture) && _furniture.State != FurnitureState.None)) return false;
        _seatPending = false;
        return true;
    }

    internal string? HeldMarkerKey { get; private set; }

    internal int HeldSlot { get; private set; } = -1;

    private static readonly StringName BaseFormKeyMeta = new("fo4_base_form_key");
    private static readonly StringName CellFormKeyMeta = new(CellCompiler.CellFormKeyMetadata);
    private static readonly StringName BaseTypeMeta = new("fo4_base_type");
    private static readonly StringName FormKeyMeta = new("fo4_form_key");

    internal PackageSeatOutcome TrySeat(
        Node3D puppet,
        Node treeRoot,
        ActivePackage package,
        SeatRequest request)
    {
        if (package.Anchor?.RefKey is { } key && PackageRefIndex.Find(treeRoot, key) is { } furniture)
        {
            var direct = TrySeat(puppet, furniture, request);
            if (direct != PackageSeatOutcome.NoFurniture) return direct;
        }
        return TrySeatNearby(puppet, puppet.GlobalPosition, package, request);
    }

    internal PackageSeatOutcome TrySeatNearby(
        Node3D puppet,
        Vector3 center,
        ActivePackage package,
        SeatRequest request)
    {
        var candidates = NearbyFurniture(puppet, center, package);
        bool sawAny = false;
        foreach (var candidate in candidates)
        {
            var outcome = TrySeat(puppet, candidate.Node, Posed(request, candidate.Use, center, package));
            if (outcome == PackageSeatOutcome.Seated) return PackageSeatOutcome.Seated;
            if (outcome == PackageSeatOutcome.NoSeat) sawAny = true;
        }
        return sawAny ? PackageSeatOutcome.NoSeat : PackageSeatOutcome.NoFurniture;
    }

    private static List<(Node3D Node, FurnitureUse Use, double DistSq)> NearbyFurniture(Node3D puppet, Vector3 center, ActivePackage package)
    {
        var candidates = new List<(Node3D Node, FurnitureUse Use, double DistSq)>();
        if (!GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree() || package.RadiusMeters <= 0f || FindSearchRoot(puppet) is not { } root)
            return candidates;
        CollectMatchingFurniture(root, center, package.RadiusMeters * package.RadiusMeters, package.Kind, candidates);
        if (package.Sandbox is { } sandbox)
            candidates.RemoveAll(c => (c.Use == FurnitureUse.Sit && !sandbox.AllowSitting && !sandbox.AllowEating) || (c.Use == FurnitureUse.Lay && !sandbox.AllowSleeping) || !SandboxMayUse(c.Node));
        candidates.Sort(static (a, b) => a.DistSq.CompareTo(b.DistSq));
        return candidates;
    }

    private static SeatRequest Posed(SeatRequest request, FurnitureUse use, Vector3 center, ActivePackage package) =>
        request with
        {
            Pose = SnapPose(use),
            HeightLimit = package.Sandbox is { HeightDifferenceMeters: > 0f } sandbox ? new SeatHeightLimit((float)center.Y, sandbox.HeightDifferenceMeters) : null,
        };

    internal readonly record struct SandboxSpot(Node3D Node, string? MarkerKey, SeatRequest Request);

    internal bool Occupy(Node3D puppet, SandboxSpot spot, bool reached, Func<string, bool> useMarker)
    {
        if (!TryOccupy(puppet, spot, reached, useMarker))
        {
            LastSandboxObject.Remove(puppet);
            return false;
        }
        LastSandboxObject.AddOrUpdate(puppet, spot.Node);
        return true;
    }

    private bool TryOccupy(Node3D puppet, SandboxSpot spot, bool reached, Func<string, bool> useMarker)
    {
        if (spot.MarkerKey is { } key) return reached && GodotObject.IsInstanceValid(spot.Node) && ActorEnableState.IsEnabled(spot.Node) && useMarker(key);
        return GodotObject.IsInstanceValid(spot.Node) && ActorEnableState.IsEnabled(spot.Node) && TrySeat(puppet, spot.Node, spot.Request) == PackageSeatOutcome.Seated;
    }

    internal static SandboxSpot? PickSandboxSpot(Node3D puppet, Vector3 center, ActivePackage package, SeatRequest request, SandboxNow? now = null)
    {
        var spots = new List<SandboxSpot>();
        foreach (var candidate in NearbyFurniture(puppet, center, package))
        {
            var posed = Posed(request, candidate.Use, center, package);
            if (FurnitureLookup.Of(candidate.Node)?.Slots is { Count: > 0 } slots
                && FindSeat(puppet, candidate.Node.GlobalPosition, candidate.Node, slots, FurnitureLookup.OccupancyKey(candidate.Node), posed) is not null)
                spots.Add(new(candidate.Node, null, posed));
        }
        if (package.Sandbox is { AllowIdleMarkers: true } sandbox && package.RadiusMeters > 0f && FindSearchRoot(puppet) is { } root)
        {
            CollectIdleMarkers(root, center, package.RadiusMeters, sandbox.HeightDifferenceMeters, request, spots);
            float apart = SandboxRoutine.Steps?.InterMarkerMinMeters ?? 0f;
            spots.RemoveAll(spot => spot.MarkerKey is not null && spot.Node.GlobalPosition.DistanceTo(puppet.GlobalPosition) < apart);
        }
        if (package.Sandbox is { OwnedRefsOnly: true })
            spots.RemoveAll(spot => !ActorOwnership.Owns(spot.Node, puppet, request.ActorRefKey));
        if (package.Sandbox is { AllowSitting: false } && now?.Activity is null or SandboxActivity.Sleep)
            spots.RemoveAll(spot => spot.MarkerKey is null && spot.Request.Pose == NpcLocoState.Sit);
        if (now is { } routine)
            SandboxSchedule.Narrow(spots, routine,
                static spot => spot.MarkerKey is null && spot.Request.Pose == NpcLocoState.Sleep,
                static spot => spot.MarkerKey is null && spot.Request.Pose == NpcLocoState.Sit);
        if (now?.Activity is null && LastSandboxObject.TryGetValue(puppet, out var last) && spots.Exists(spot => spot.Node != last))
            spots.RemoveAll(spot => spot.Node == last);
        return spots.Count == 0 ? null : spots[Random.Shared.Next(spots.Count)];
    }

    private static void CollectIdleMarkers(Node node, Vector3 center, float radius, float heightLimit, SeatRequest request, List<SandboxSpot> into)
    {
        if (node is Node3D spatial && spatial.HasMeta(BaseTypeMeta) && spatial.HasMeta(FormKeyMeta))
        {
            using var type = spatial.GetMeta(BaseTypeMeta);
            using var form = spatial.GetMeta(FormKeyMeta);
            var key = RuntimeFormKey.Normalize(form.AsString()) ?? form.AsString();
            if (type.AsString() == CellCompiler.IdleMarkerBaseType && spatial.GlobalPosition.DistanceTo(center) <= radius
                && (heightLimit <= 0f || MathF.Abs((float)(spatial.GlobalPosition.Y - center.Y)) <= heightLimit)
                && ActorEnableState.IsEnabled(spatial) && FurnitureReservationTable.Shared.IsFree(key, 0, request.ActorRefKey) && SandboxMayUse(spatial)
                && IdleMarkerAllowedForActor(key, request.ActorRefKey))
                into.Add(new(spatial, key, request));
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            CollectIdleMarkers(node.GetChild(i), center, radius, heightLimit, request, into);
    }

    private static bool IdleMarkerAllowedForActor(string markerKey, string actorRefKey)
    {
        var marker = GameInteractionRecords.IdleMarker(markerKey);
        if (marker is null) return true;
        var flags = marker.FlagSet;
        if ((flags & Radicle.Interop.IdleMarkerFlags.IgnoredBySandbox) != 0)
            return false;
        if (ActorRegistry.Find(actorRefKey)?.Node is { } puppet)
        {
            if (puppet.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName)?.Brain.Engaged == true)
                return false;
            var traits = TraitsOf(puppet, actorRefKey);
            if (traits.IsChild && (flags & Radicle.Interop.IdleMarkerFlags.Unknown5) == 0)
                return false;
        }
        return true;
    }

    private static bool SandboxMayUse(Node3D node)
    {
        if (!node.HasMeta(FormKeyMeta)) return true;
        using var form = node.GetMeta(FormKeyMeta);
        if (!PlayRecordAccess.TryParseFormKey(form.AsString(), out var reference)) return true;
        return !SandboxFacts.IsIgnored(reference);
    }

    internal static bool MatchesFurnitureUse(PackageProcedureKind kind, FurnitureUse use)
    {
        if (kind == PackageProcedureKind.Sleep) return use == FurnitureUse.Lay;
        if (kind == PackageProcedureKind.Sit || kind == PackageProcedureKind.Eat) return use == FurnitureUse.Sit || use == FurnitureUse.Lean;
        if (kind == PackageProcedureKind.Sandbox) return use is FurnitureUse.Sit or FurnitureUse.Workbench or FurnitureUse.Lay or FurnitureUse.Lean;
        return false;
    }

    internal static FurnitureActorTraits TraitsOf(Node3D puppet, string actorRefKey)
    {
        bool powerArmor = NpcPowerArmor.InSuit(actorRefKey);
        string? raceId = null;
        if (ActorRegistry.Find(actorRefKey) is { } identity && GameLoader.TryParseKey(identity.NpcKey, out var npcKey))
        {
            PlayRecordAccess.TryReadRecords(records =>
            {
                if (records.Environment.Winner(npcKey) is { } npcRec
                    && records.Environment.NpcGameplay(npcRec).Race is { } raceKey
                    && records.Environment.Winner(raceKey) is { } raceRec)
                    return records.Environment.Info(raceRec).EditorId;
                return null;
            }, out raceId);
        }
        bool isChild = FurnitureEligibility.IsChildRace(raceId);
        bool isNonHuman = FurnitureEligibility.IsCreatureOrRobotRace(raceId);
        return new FurnitureActorTraits(
            IsPowerArmor: powerArmor,
            IsChild: isChild,
            IsHumanoid: !isNonHuman,
            IsRobot: isNonHuman && raceId is not null && (raceId.Contains("Protectron", StringComparison.OrdinalIgnoreCase) || raceId.Contains("Handy", StringComparison.OrdinalIgnoreCase) || raceId.Contains("SentryBot", StringComparison.OrdinalIgnoreCase) || raceId.Contains("Assaultron", StringComparison.OrdinalIgnoreCase) || raceId.Contains("Eyebot", StringComparison.OrdinalIgnoreCase)),
            IsCreature: isNonHuman);
    }

    private static Node? FindSearchRoot(Node3D puppet)
    {
        for (Node? cur = puppet.GetParent(); cur is not null && GodotObject.IsInstanceValid(cur); cur = cur.GetParent())
        {
            if (cur.HasMeta(CellFormKeyMeta)) return cur;
        }
        return puppet.GetParent();
    }

    private static void CollectMatchingFurniture(
        Node node,
        Vector3 center,
        float radiusSq,
        PackageProcedureKind kind,
        List<(Node3D Node, FurnitureUse Use, double DistSq)> into)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        bool isMarkedRef = false;
        if (node is Node3D spatial && spatial.HasMeta(BaseFormKeyMeta))
        {
            isMarkedRef = true;
            double distSq = spatial.GlobalPosition.DistanceSquaredTo(center);
            if (distSq <= radiusSq && FurnitureLookup.Of(spatial) is { Slots.Count: > 0 } info && MatchesFurnitureUse(kind, info.Use))
                into.Add((spatial, info.Use, distSq));
        }
        if (!isMarkedRef && node is MeshInstance3D or MultiMeshInstance3D or CollisionShape3D
            or StaticBody3D or OccluderInstance3D or Light3D or AudioStreamPlayer3D or GpuParticles3D)
            return;
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            CollectMatchingFurniture(node.GetChild(i), center, radiusSq, kind, into);
    }

    internal readonly record struct SeatHeightLimit(float AnchorY, float MaxVerticalGap);

    internal readonly record struct SeatRequest(
        string ActorRefKey,
        ulong Occupant,
        NpcLocoState Pose,
        NpcLocomotion? Locomotion,
        Action OnEvict,
        Action? OnSnap = null,
        SeatHeightLimit? HeightLimit = null);

    internal PackageSeatOutcome TrySeat(
        Node3D puppet,
        Node3D furniture,
        SeatRequest request)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !GodotObject.IsInstanceValid(furniture)) return PackageSeatOutcome.NoFurniture;
        if (FurnitureLookup.Of(furniture) is not { Slots.Count: > 0 } info) return PackageSeatOutcome.NoFurniture;
        var traits = TraitsOf(puppet, request.ActorRefKey) with { Scripted = request.OnSnap is not null };
        bool hasSlotKeyword = false;
        if (HasKeywordSlot(info.Slots))
        {
            var actorKeywords = FurnitureClipSource.ActorKeywords(puppet);
            for (int i = 0; i < info.Slots.Count; i++)
            {
                if (info.Slots[i].Keyword is { } kw && actorKeywords.Contains(kw))
                {
                    hasSlotKeyword = true;
                    break;
                }
            }
        }
        if (!FurnitureEligibility.CanNpcUse(info, traits, allowWorkbench: true, hasMatchingSlotKeyword: hasSlotKeyword))
            return PackageSeatOutcome.NoSeat;
        var slots = info.Slots;
        var furnitureId = FurnitureLookup.OccupancyKey(furniture);
        var markerKey = MarkerKeyOf(furniture, furnitureId);
        if (!TryClaimSeat(puppet, furniture, slots, furnitureId, markerKey, request, out var seat))
            return PackageSeatOutcome.NoSeat;
        ApplySeatPlayback(puppet, furniture, slots.Count, furnitureId, seat, request);
        _held.Take(furniture);
        return PackageSeatOutcome.Seated;
    }

    private bool TryClaimSeat(
        Node3D puppet,
        Node3D furniture,
        IReadOnlyList<FurnitureSlot> slots,
        ulong furnitureId,
        string markerKey,
        SeatRequest request,
        out (Vector3 Position, double Yaw, int Slot) seat)
    {
        seat = default;
        if (FindSeat(puppet, puppet.GlobalPosition, furniture, slots, furnitureId, request) is not { } chosen)
            return false;
        if (!OpenCommonwealth.Core.SeatClaim.TryTake(
                () => FurnitureReservationTable.Shared.Reserve(markerKey, chosen.Slot, request.ActorRefKey),
                request.OnSnap,
                () => FurnitureOccupancy.Shared.TryReserve(furnitureId, chosen.Slot, request.Occupant, request.OnEvict),
                () => FurnitureReservationTable.Shared.Release(markerKey, chosen.Slot, request.ActorRefKey)))
            return false;
        SeatSlot = chosen.Slot;
        SeatPose = request.Pose;
        HeldMarkerKey = markerKey;
        HeldSlot = chosen.Slot;
        seat = chosen;
        return true;
    }

    private static (Vector3 Position, double Yaw, int Slot)? FindSeat(
        Node3D puppet,
        Vector3 from,
        Node3D furniture,
        IReadOnlyList<FurnitureSlot> slots,
        ulong furnitureId,
        SeatRequest request)
    {
        var markerKey = MarkerKeyOf(furniture, furnitureId);
        var keywords = HasKeywordSlot(slots) ? FurnitureClipSource.ActorKeywords(puppet) : null;
        return FurnitureLookup.SeatFor(furniture, from, slot => IsSlotEligible(furniture, slots, furnitureId, markerKey, slot, request), actorKeywords: keywords);
    }

    private static bool IsSlotEligible(
        Node3D furniture,
        IReadOnlyList<FurnitureSlot> slots,
        ulong furnitureId,
        string markerKey,
        int rawSlot,
        SeatRequest request)
    {
        if (!IsSlotFree(furnitureId, markerKey, rawSlot, request)) return false;
        if (request.HeightLimit is not { MaxVerticalGap: > 0f } limit || FurnitureSlots.FindByIndex(slots, rawSlot) is not { } marker) return true;
        var pose = FurnitureSlots.Local(marker);
        var worldPos = furniture.GlobalTransform * new Vector3((float)pose.X, (float)pose.Y, (float)pose.Z);
        return MathF.Abs((float)worldPos.Y - limit.AnchorY) <= limit.MaxVerticalGap;
    }

    private static bool IsSlotFree(ulong furnitureId, string markerKey, int slot, SeatRequest request) =>
        FurnitureOccupancy.Shared.IsFree(furnitureId, slot, request.Occupant)
        && FurnitureReservationTable.Shared.IsFree(markerKey, slot, request.ActorRefKey);

    private void ApplySeatPlayback(Node3D puppet, Node3D furniture, int slotCount, ulong furnitureId, (Vector3 Position, double Yaw, int Slot) seat, SeatRequest request)
    {
        SuppressFurnitureCollision(puppet, furniture);
        _beforeSeat = request.OnSnap == null ? puppet.GlobalTransform : null;
        _seatFurniture = furniture;
        _seatMarker = FurnitureSlots.FindByIndex(FurnitureLookup.Of(furniture)?.Slots, seat.Slot);
        _seatWorldOrigin = seat.Position;
        _seatWorldYaw = seat.Yaw;
        var seatPos = seat.Position;
        if (seatPos.Y > puppet.GlobalPosition.Y + 0.30f) seatPos.Y = puppet.GlobalPosition.Y;
        puppet.GlobalPosition = seatPos;
        puppet.GlobalRotation = new Vector3(0f, (float)seat.Yaw, 0f);
        if (_furniture is null || !GodotObject.IsInstanceValid(_furniture))
            _furniture = FurniturePlayback.Ensure(puppet);
        var playback = _furniture;
        int generation = ++_seatGeneration;
        FurnitureClipSource.PrepareAsync(puppet, furniture, clips =>
        {
            if (generation != _seatGeneration || SeatSlot != seat.Slot || !GodotObject.IsInstanceValid(puppet) || !GodotObject.IsInstanceValid(playback))
                return;
            var began = clips != null && playback.Begin(clips, request.OnSnap != null);
            if (began) playback.WhenPosed(() =>
            {
                if (GodotObject.IsInstanceValid(playback))
                    FurnitureOccupancy.Shared.JoinSync(furnitureId, slotCount, request.Occupant, playback.PlaySync);
            });
            LogSeatOutcome(request, furniture, seat.Slot, began, clips != null);
        }, slot: seat.Slot);
    }

    private void SuppressFurnitureCollision(Node3D puppet, Node3D furniture)
    {
        RestoreFurnitureCollision();
        var actorBody = puppet as PhysicsBody3D ?? FindActorBody(puppet);
        if (actorBody is null || !GodotObject.IsInstanceValid(actorBody)) return;
        _suppressedActor = actorBody;
        AddFurnitureExceptions(actorBody, furniture);
    }

    private static PhysicsBody3D? FindActorBody(Node root)
    {
        int count = root.GetChildCount();
        for (int i = 0; i < count; i++)
            if (root.GetChild(i) is PhysicsBody3D body && GodotObject.IsInstanceValid(body)) return body;
        return null;
    }

    private void AddFurnitureExceptions(PhysicsBody3D actorBody, Node node)
    {
        if (node is PhysicsBody3D body && GodotObject.IsInstanceValid(body) && !ReferenceEquals(body, actorBody))
        {
            actorBody.AddCollisionExceptionWith(body);
            _suppressedFurnitureBodies.Add(body);
        }
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++) AddFurnitureExceptions(actorBody, node.GetChild(i));
    }

    private void RestoreFurnitureCollision()
    {
        if (_suppressedActor is { } actorBody && GodotObject.IsInstanceValid(actorBody))
        {
            for (int i = 0; i < _suppressedFurnitureBodies.Count; i++)
            {
                var body = _suppressedFurnitureBodies[i];
                if (GodotObject.IsInstanceValid(body)) actorBody.RemoveCollisionExceptionWith(body);
            }
        }
        _suppressedFurnitureBodies.Clear();
        _suppressedActor = null;
    }

    private static void LogSeatOutcome(SeatRequest request, Node3D furniture, int slot, bool began, bool hasClips)
    {
        var clip = began ? "furniture enter/loop/exit clips" : request.Locomotion?.Request(request.Pose) == true ? $"locomotion {request.Pose} pose" : "none";
        var missing = clip == "furniture enter/loop/exit clips" ? "nothing" : !hasClips ? "furniture clips (reason in the stub line above)" : "furniture clips (not loadable)";
        if (clip == "none" && NpcLocomotionStates.IsPose(request.Pose)) missing += $", locomotion {request.Pose} clip";
        GD.Print($"[Package] {request.ActorRefKey}: seated slot {slot} of {furniture.Name} by transform; animation={clip}; missing={missing}.");
    }

    internal void Restore(Node3D? puppet, ulong occupant, bool restoreTransform, bool notify = true)
    {
        _seatGeneration++;
        RestoreFurnitureCollision();
        FurnitureOccupancy.Shared.Release(occupant);
        ReleaseReservation(null);
        SeatSlot = -1;
        _held.Release(notify);
        var back = _beforeSeat;
        var marker = _seatMarker;
        var seatOrigin = _seatWorldOrigin;
        var seatYaw = _seatWorldYaw;
        _beforeSeat = null;
        _seatFurniture = null;
        _seatMarker = null;
        if (!restoreTransform || puppet == null || !GodotObject.IsInstanceValid(puppet)) return;
        if (marker is not null && puppet.IsInsideTree() && TryPickUnobstructedExit(puppet, marker, seatOrigin, seatYaw, out var exitPos))
        {
            puppet.GlobalPosition = exitPos;
            puppet.GlobalRotation = new Vector3(0f, (float)seatYaw, 0f);
            return;
        }
        if (back is { } prev) puppet.GlobalTransform = prev;
    }

    private static bool TryPickUnobstructedExit(Node3D puppet, FurnitureSlot slot, Vector3 seatOrigin, double seatYaw, out Vector3 exitPos)
    {
        exitPos = seatOrigin;
        var world = puppet.GetWorld3D();
        if (world is null) return false;
        var navMap = world.NavigationMap;
        var offset = FurnitureSlots.PickExitOffset(slot, seatYaw, (wx, wz) =>
        {
            var candidate = new Vector3(seatOrigin.X + (float)wx, seatOrigin.Y, seatOrigin.Z + (float)wz);
            if (!NavMapState.TryGetClosestPoint(navMap, candidate, out var snapped)) return false;
            return snapped.DistanceTo(candidate) <= 1.0f && Math.Abs(snapped.Y - seatOrigin.Y) <= 1.2;
        });
        if (offset is not { } clear) return false;
        var target = new Vector3(seatOrigin.X + (float)clear.X, seatOrigin.Y, seatOrigin.Z + (float)clear.Z);
        exitPos = NavMapState.TryGetClosestPoint(navMap, target, out var finalPoint) ? finalPoint : target;
        return true;
    }

    internal void Reset(Node3D? puppet, ulong occupant, bool restoreTransform, bool notify = true)
    {
        if (_furniture != null && GodotObject.IsInstanceValid(_furniture)) _furniture.Reset();
        Restore(puppet, occupant, restoreTransform, notify);
        _seatPending = false;
        _roamAfterExit = false;
    }

    private void ReleaseReservation(string? actorRefKey)
    {
        if (HeldMarkerKey is not { } marker || HeldSlot < 0)
            return;
        if (actorRefKey is null)
            FurnitureReservationTable.Shared.Release(marker, HeldSlot);
        else
            FurnitureReservationTable.Shared.Release(marker, HeldSlot, actorRefKey);
        HeldMarkerKey = null;
        HeldSlot = -1;
    }

    private static string MarkerKeyOf(Node3D furniture, ulong furnitureId)
    {
        if (furniture.HasMeta("fo4_form_key"))
        {
            using var meta = furniture.GetMeta("fo4_form_key");
            var text = meta.AsString();
            if (!string.IsNullOrWhiteSpace(text)) return text;
        }
        return furnitureId.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static bool HasKeywordSlot(IReadOnlyList<FurnitureSlot> slots)
    {
        for (int i = 0; i < slots.Count; i++)
            if (slots[i].Keyword != null) return true;
        return false;
    }
}
